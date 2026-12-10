using System.Runtime.InteropServices;
using static Zapret.Core.Wfp.WfpNative;

namespace Zapret.Core.Wfp;

/// <summary>
/// Owns a WFP engine session and knows how to add/remove Zapretoinator's block filters.
/// All filters live in our own persistent provider and sublayer, so they survive reboots
/// and keep working even if the service is stopped.
/// </summary>
public sealed class WfpEngine : IDisposable
{
    public static readonly Guid ProviderKey = new("6f0c3a55-7a1e-4b8e-9d3a-2b7f5a0c9e11");
    public static readonly Guid SubLayerKey = new("6f0c3a55-7a1e-4b8e-9d3a-2b7f5a0c9e12");

    public static readonly Guid[] Layers =
    {
        FWPM_LAYER_ALE_AUTH_CONNECT_V4,
        FWPM_LAYER_ALE_AUTH_CONNECT_V6,
        FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V4,
        FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V6,
    };

    private IntPtr _engine;
    private IntPtr _netEvents;
    private FWPM_NET_EVENT_CALLBACK0? _callbackKeepAlive;
    private Action<ulong>? _onDrop;
    private long _eventsSeen;
    private long _dropsSeen;
    public Action<string>? Diag { get; set; }
    private readonly Dictionary<string, int> _typeHistogram = new();

    /// <summary>Diagnostics: "type@136/value@88 = count" pairs.</summary>
    public string NetEventHistogram { get { lock (_typeHistogram) return string.Join(", ", _typeHistogram.Select(kv => $"{kv.Key}={kv.Value}")); } }

    /// <summary>Diagnostics: (all net events, classify-drop events) delivered so far.</summary>
    public (long Events, long Drops) NetEventStats => (Interlocked.Read(ref _eventsSeen), Interlocked.Read(ref _dropsSeen));

    public WfpEngine()
    {
        Check("FwpmEngineOpen0", FwpmEngineOpen0(null, RPC_C_AUTHN_WINNT, IntPtr.Zero, IntPtr.Zero, out _engine));
    }

    private static void Check(string op, uint rc)
    {
        if (rc != 0) throw new WfpException(op, rc);
    }

    /// <summary>Creates our persistent provider and sublayer if they don't exist.</summary>
    public void EnsureProviderAndSublayer()
    {
        var provider = new FWPM_PROVIDER0
        {
            providerKey = ProviderKey,
            displayData = new FWPM_DISPLAY_DATA0 { name = "Zapretoinator", description = "Запрещатороинатор: блокировка интернета для программ" },
            flags = FWPM_PROVIDER_FLAG_PERSISTENT,
        };
        var rc = FwpmProviderAdd0(_engine, ref provider, IntPtr.Zero);
        if (rc != 0 && rc != FWP_E_ALREADY_EXISTS) Check("FwpmProviderAdd0", rc);

        var providerKeyPtr = Marshal.AllocHGlobal(16);
        try
        {
            Marshal.StructureToPtr(ProviderKey, providerKeyPtr, false);
            var sub = new FWPM_SUBLAYER0
            {
                subLayerKey = SubLayerKey,
                displayData = new FWPM_DISPLAY_DATA0 { name = "Zapretoinator sublayer", description = "Block rules of Zapretoinator" },
                flags = FWPM_SUBLAYER_FLAG_PERSISTENT,
                providerKey = providerKeyPtr,
                weight = 0xFFFF,
            };
            rc = FwpmSubLayerAdd0(_engine, ref sub, IntPtr.Zero);
            if (rc != 0 && rc != FWP_E_ALREADY_EXISTS) Check("FwpmSubLayerAdd0", rc);
        }
        finally
        {
            Marshal.FreeHGlobal(providerKeyPtr);
        }
    }

    public void TryEnableNetEventCollection()
    {
        var v = new FWP_VALUE0 { type = FWP_UINT32, value = (IntPtr)1 };
        FwpmEngineSetOption0(_engine, FWPM_ENGINE_COLLECT_NET_EVENTS, ref v);
    }

    public void BeginTransaction() => Check("FwpmTransactionBegin0", FwpmTransactionBegin0(_engine, 0));
    public void Commit() => Check("FwpmTransactionCommit0", FwpmTransactionCommit0(_engine));
    public void Abort() => FwpmTransactionAbort0(_engine);

    public void InTransaction(Action body)
    {
        BeginTransaction();
        try
        {
            body();
            Commit();
        }
        catch
        {
            Abort();
            throw;
        }
    }

    /// <summary>
    /// Adds block filters (outbound + inbound, IPv4 + IPv6) for one executable.
    /// Loopback traffic stays allowed. Returns the created filters.
    /// </summary>
    public List<AppliedFilter> AddBlockFiltersForExe(string exePath, string ruleId)
    {
        var result = new List<AppliedFilter>();
        Check("FwpmGetAppIdFromFileName0", FwpmGetAppIdFromFileName0(exePath, out var appId));
        var conds = IntPtr.Zero;
        var providerKeyPtr = Marshal.AllocHGlobal(16);
        try
        {
            Marshal.StructureToPtr(ProviderKey, providerKeyPtr, false);
            int condSize = Marshal.SizeOf<FWPM_FILTER_CONDITION0>();
            conds = Marshal.AllocHGlobal(condSize * 2);
            var appCond = new FWPM_FILTER_CONDITION0
            {
                fieldKey = FWPM_CONDITION_ALE_APP_ID,
                matchType = FWP_MATCH_EQUAL,
                conditionValue = new FWP_VALUE0 { type = FWP_BYTE_BLOB_TYPE, value = appId },
            };
            var loopCond = new FWPM_FILTER_CONDITION0
            {
                fieldKey = FWPM_CONDITION_FLAGS,
                matchType = FWP_MATCH_FLAGS_NONE_SET,
                conditionValue = new FWP_VALUE0 { type = FWP_UINT32, value = (IntPtr)FWP_CONDITION_FLAG_IS_LOOPBACK },
            };
            Marshal.StructureToPtr(appCond, conds, false);
            Marshal.StructureToPtr(loopCond, conds + condSize, false);

            foreach (var layer in Layers)
            {
                var key = Guid.NewGuid();
                var filter = new FWPM_FILTER0
                {
                    filterKey = key,
                    displayData = new FWPM_DISPLAY_DATA0 { name = "Zapretoinator block", description = $"{ruleId}|{exePath}" },
                    flags = FWPM_FILTER_FLAG_PERSISTENT | FWPM_FILTER_FLAG_CLEAR_ACTION_RIGHT,
                    providerKey = providerKeyPtr,
                    layerKey = layer,
                    subLayerKey = SubLayerKey,
                    weight = new FWP_VALUE0 { type = FWP_EMPTY },
                    numFilterConditions = 2,
                    filterCondition = conds,
                    action = new FWPM_ACTION0 { type = FWP_ACTION_BLOCK },
                };
                Check("FwpmFilterAdd0", FwpmFilterAdd0(_engine, ref filter, IntPtr.Zero, out var id));
                result.Add(new AppliedFilter { Key = key, Id = id, ExePath = exePath, RuleId = ruleId });
            }
        }
        finally
        {
            if (conds != IntPtr.Zero) Marshal.FreeHGlobal(conds);
            Marshal.FreeHGlobal(providerKeyPtr);
            FwpmFreeMemory0(ref appId);
        }
        return result;
    }

    /// <summary>Deletes a filter by key; returns false if it did not exist.</summary>
    public bool DeleteFilter(Guid key)
    {
        var rc = FwpmFilterDeleteByKey0(_engine, ref key);
        if (rc == FWP_E_FILTER_NOT_FOUND) return false;
        Check("FwpmFilterDeleteByKey0", rc);
        return true;
    }

    public bool FilterExists(Guid key)
    {
        var rc = FwpmFilterGetByKey0(_engine, ref key, out var p);
        if (rc == 0)
        {
            FwpmFreeMemory0(ref p);
            return true;
        }
        return false;
    }

    /// <summary>Removes sublayer and provider (used by uninstall). Fails silently if still in use.</summary>
    public void RemoveProviderAndSublayer()
    {
        var s = SubLayerKey;
        FwpmSubLayerDeleteByKey0(_engine, ref s);
        var p = ProviderKey;
        FwpmProviderDeleteByKey0(_engine, ref p);
    }

    /// <summary>Subscribes to WFP drop events; the callback receives the id of the filter that dropped.</summary>
    public bool TrySubscribeDrops(Action<ulong> onDrop)
    {
        _onDrop = onDrop;
        _callbackKeepAlive = OnNetEvent;
        var sub = new FWPM_NET_EVENT_SUBSCRIPTION0 { enumTemplate = IntPtr.Zero, flags = 0, sessionKey = Guid.Empty };
        var rc = FwpmNetEventSubscribe2(_engine, ref sub, _callbackKeepAlive, IntPtr.Zero, out _netEvents);
        return rc == 0;
    }

    private void OnNetEvent(IntPtr context, IntPtr ev)
    {
        try
        {
            if (ev == IntPtr.Zero) return;
            var type = (uint)Marshal.ReadInt32(ev, NetEventTypeOffset);
            var seen = Interlocked.Increment(ref _eventsSeen);
            if (seen <= 8 && Diag is not null)
            {
                var bytes = new byte[208];
                Marshal.Copy(ev, bytes, 0, bytes.Length);
                Diag($"net event #{seen}: {Convert.ToHexString(bytes)}");
            }
            lock (_typeHistogram)
            {
                var key = $"{type}/{(uint)Marshal.ReadInt32(ev, 88)}";
                _typeHistogram[key] = _typeHistogram.TryGetValue(key, out var c) ? c + 1 : 1;
            }
            if (type != FWPM_NET_EVENT_TYPE_CLASSIFY_DROP) return;
            Interlocked.Increment(ref _dropsSeen);
            var drop = Marshal.ReadIntPtr(ev, NetEventUnionOffset);
            if (drop == IntPtr.Zero) return;
            var filterId = (ulong)Marshal.ReadInt64(drop, 0);
            _onDrop?.Invoke(filterId);
        }
        catch
        {
            // never throw into native code
        }
    }

    public void Dispose()
    {
        if (_netEvents != IntPtr.Zero)
        {
            FwpmNetEventUnsubscribe0(_engine, _netEvents);
            _netEvents = IntPtr.Zero;
        }
        if (_engine != IntPtr.Zero)
        {
            FwpmEngineClose0(_engine);
            _engine = IntPtr.Zero;
        }
    }
}

public sealed class AppliedFilter
{
    public Guid Key { get; set; }
    public ulong Id { get; set; }
    public string ExePath { get; set; } = "";
    public string RuleId { get; set; } = "";
}
