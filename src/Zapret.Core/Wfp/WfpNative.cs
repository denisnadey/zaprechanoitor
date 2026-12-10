using System.Runtime.InteropServices;

namespace Zapret.Core.Wfp;

/// <summary>
/// Minimal P/Invoke surface of the Windows Filtering Platform management API (fwpuclnt.dll).
/// Layouts follow fwptypes.h / fwpmtypes.h for x64.
/// </summary>
internal static class WfpNative
{
    private const string Fwp = "fwpuclnt.dll";

    public const uint RPC_C_AUTHN_WINNT = 10;
    public const uint FWP_E_ALREADY_EXISTS = 0x80320009;
    public const uint FWP_E_FILTER_NOT_FOUND = 0x80320003;
    public const uint FWP_E_PROVIDER_NOT_FOUND = 0x80320005;
    public const uint FWP_E_SUBLAYER_NOT_FOUND = 0x80320007;
    public const uint FWP_E_IN_USE = 0x80320006;

    // FWP_DATA_TYPE
    public const uint FWP_EMPTY = 0;
    public const uint FWP_UINT8 = 1;
    public const uint FWP_UINT32 = 3;
    public const uint FWP_UINT64 = 4;
    public const uint FWP_BYTE_BLOB_TYPE = 12;

    // FWP_MATCH_TYPE
    public const uint FWP_MATCH_EQUAL = 0;
    public const uint FWP_MATCH_FLAGS_NONE_SET = 8;

    public const uint FWP_CONDITION_FLAG_IS_LOOPBACK = 0x00000001;

    public const uint FWP_ACTION_FLAG_TERMINATING = 0x00001000;
    public const uint FWP_ACTION_BLOCK = 0x00000001 | FWP_ACTION_FLAG_TERMINATING;
    public const uint FWP_ACTION_PERMIT = 0x00000002 | FWP_ACTION_FLAG_TERMINATING;

    public const uint FWPM_FILTER_FLAG_PERSISTENT = 0x00000001;
    public const uint FWPM_FILTER_FLAG_CLEAR_ACTION_RIGHT = 0x00000008;
    public const uint FWPM_SUBLAYER_FLAG_PERSISTENT = 0x00000001;
    public const uint FWPM_PROVIDER_FLAG_PERSISTENT = 0x00000001;

    // FWPM_ENGINE_OPTION
    public const uint FWPM_ENGINE_COLLECT_NET_EVENTS = 0;

    // FWPM_NET_EVENT_TYPE
    public const uint FWPM_NET_EVENT_TYPE_CLASSIFY_DROP = 3;

    public static readonly Guid FWPM_LAYER_ALE_AUTH_CONNECT_V4 = new("c38d57d1-05a7-4c33-904f-7fbceee60e82");
    public static readonly Guid FWPM_LAYER_ALE_AUTH_CONNECT_V6 = new("4a72393b-319f-44bc-84c3-ba54dcb3b6b4");
    public static readonly Guid FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V4 = new("e1cd9fe7-f4b5-4273-96c0-592e487b8650");
    public static readonly Guid FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V6 = new("a3b42c97-9f04-4672-b87e-cee9c483257f");
    public static readonly Guid FWPM_CONDITION_ALE_APP_ID = new("d78e1e87-8644-4ea5-9437-d809ecefc971");
    public static readonly Guid FWPM_CONDITION_FLAGS = new("632ce23b-5167-435c-86d7-e903684aa80c");

    [StructLayout(LayoutKind.Sequential)]
    public struct FWPM_DISPLAY_DATA0
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string? name;
        [MarshalAs(UnmanagedType.LPWStr)] public string? description;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FWP_BYTE_BLOB
    {
        public uint size;
        public IntPtr data;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FWP_VALUE0
    {
        public uint type;
        public IntPtr value; // union; for UINT8/UINT32 the value is stored inline in the low bytes
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FWPM_FILTER_CONDITION0
    {
        public Guid fieldKey;
        public uint matchType;
        public FWP_VALUE0 conditionValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FWPM_ACTION0
    {
        public uint type;
        public Guid filterType;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FWPM_FILTER0
    {
        public Guid filterKey;
        public FWPM_DISPLAY_DATA0 displayData;
        public uint flags;
        public IntPtr providerKey;          // GUID*
        public FWP_BYTE_BLOB providerData;
        public Guid layerKey;
        public Guid subLayerKey;
        public FWP_VALUE0 weight;
        public uint numFilterConditions;
        public IntPtr filterCondition;      // FWPM_FILTER_CONDITION0*
        public FWPM_ACTION0 action;
        public ulong rawContextLo;          // union { UINT64 rawContext; GUID providerContextKey; }
        public ulong rawContextHi;
        public IntPtr reserved;
        public ulong filterId;
        public FWP_VALUE0 effectiveWeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FWPM_SUBLAYER0
    {
        public Guid subLayerKey;
        public FWPM_DISPLAY_DATA0 displayData;
        public uint flags;
        public IntPtr providerKey;
        public FWP_BYTE_BLOB providerData;
        public ushort weight;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FWPM_PROVIDER0
    {
        public Guid providerKey;
        public FWPM_DISPLAY_DATA0 displayData;
        public uint flags;
        public FWP_BYTE_BLOB providerData;
        [MarshalAs(UnmanagedType.LPWStr)] public string? serviceName;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FWPM_NET_EVENT_SUBSCRIPTION0
    {
        public IntPtr enumTemplate;
        public uint flags;
        public Guid sessionKey;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    public delegate void FWPM_NET_EVENT_CALLBACK0(IntPtr context, IntPtr ev);

    [DllImport(Fwp)]
    public static extern uint FwpmEngineOpen0(string? serverName, uint authnService, IntPtr authIdentity, IntPtr session, out IntPtr engineHandle);

    [DllImport(Fwp)]
    public static extern uint FwpmEngineClose0(IntPtr engineHandle);

    [DllImport(Fwp)]
    public static extern uint FwpmEngineSetOption0(IntPtr engineHandle, uint option, ref FWP_VALUE0 newValue);

    [DllImport(Fwp)]
    public static extern uint FwpmTransactionBegin0(IntPtr engineHandle, uint flags);

    [DllImport(Fwp)]
    public static extern uint FwpmTransactionCommit0(IntPtr engineHandle);

    [DllImport(Fwp)]
    public static extern uint FwpmTransactionAbort0(IntPtr engineHandle);

    [DllImport(Fwp)]
    public static extern uint FwpmProviderAdd0(IntPtr engineHandle, ref FWPM_PROVIDER0 provider, IntPtr sd);

    [DllImport(Fwp)]
    public static extern uint FwpmProviderDeleteByKey0(IntPtr engineHandle, ref Guid key);

    [DllImport(Fwp)]
    public static extern uint FwpmSubLayerAdd0(IntPtr engineHandle, ref FWPM_SUBLAYER0 subLayer, IntPtr sd);

    [DllImport(Fwp)]
    public static extern uint FwpmSubLayerDeleteByKey0(IntPtr engineHandle, ref Guid key);

    [DllImport(Fwp)]
    public static extern uint FwpmFilterAdd0(IntPtr engineHandle, ref FWPM_FILTER0 filter, IntPtr sd, out ulong id);

    [DllImport(Fwp)]
    public static extern uint FwpmFilterDeleteByKey0(IntPtr engineHandle, ref Guid key);

    [DllImport(Fwp)]
    public static extern uint FwpmFilterGetByKey0(IntPtr engineHandle, ref Guid key, out IntPtr filter);

    [DllImport(Fwp, CharSet = CharSet.Unicode)]
    public static extern uint FwpmGetAppIdFromFileName0(string fileName, out IntPtr appId);

    [DllImport(Fwp)]
    public static extern void FwpmFreeMemory0(ref IntPtr p);

    /// <summary>Windows 10+: the callback receives FWPM_NET_EVENT3 (header FWPM_NET_EVENT_HEADER3).</summary>
    [DllImport(Fwp)]
    public static extern uint FwpmNetEventSubscribe2(IntPtr engineHandle, ref FWPM_NET_EVENT_SUBSCRIPTION0 subscription,
        FWPM_NET_EVENT_CALLBACK0 callback, IntPtr context, out IntPtr eventsHandle);

    [DllImport(Fwp)]
    public static extern uint FwpmNetEventUnsubscribe0(IntPtr engineHandle, IntPtr eventsHandle);

    // FWPM_NET_EVENT3 delivered to FWPM_NET_EVENT_CALLBACK2 (x64), measured on Windows Server 2025:
    // FWPM_NET_EVENT_HEADER2 is 104 bytes (header0 fields, addressFamily, packageSid), then
    // FWPM_NET_EVENT_TYPE (4) + padding, then the union pointer at 112.
    // FWPM_NET_EVENT_CLASSIFY_DROP2 starts with UINT64 filterId.
    public const int NetEventTypeOffset = 104;
    public const int NetEventUnionOffset = 112;
}

public sealed class WfpException : Exception
{
    public uint Code { get; }
    public WfpException(string op, uint code) : base($"{op} failed: 0x{code:X8}") { Code = code; }
}
