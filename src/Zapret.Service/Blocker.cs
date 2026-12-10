using System.Collections.Concurrent;
using System.Diagnostics;
using Zapret.Core.Ipc;
using Zapret.Core.Native;
using Zapret.Core.Rules;
using Zapret.Core.Wfp;

namespace Zapret.Service;

/// <summary>
/// The heart of the service: keeps WFP filters in sync with the rule list and extends
/// blocks to child processes of blocked programs.
/// </summary>
public sealed class Blocker : IDisposable
{
    private const int MaxExesPerFolder = 2000;
    private static readonly HashSet<string> IgnoredSystemChildren = new(StringComparer.OrdinalIgnoreCase) { "conhost.exe", "WerFault.exe", "WerFaultSecure.exe", "OpenConsole.exe" };

    private readonly object _gate = new();
    private readonly string _rulesPath = Path.Combine(JsonStore.DataDir, "rules.json");
    private readonly string _appliedPath = Path.Combine(JsonStore.DataDir, "applied.json");
    private readonly PathPolicy _policy;
    private readonly Zapret.Core.Shell.IndependentApps _independent = new();

    private RuleFile _rules = new();
    private AppliedFile _applied = new();
    private WfpEngine? _wfp;

    private readonly Dictionary<string, List<string>> _folderExes = new();   // ruleId -> exes found in its folder
    private readonly Dictionary<int, string> _trackedPids = new();            // pid -> ruleId
    private readonly Dictionary<int, string> _pidPaths = new();               // pid -> image path (all processes)

    private readonly ConcurrentDictionary<ulong, string> _filterOwner = new(); // WFP filter id -> ruleId
    private readonly ConcurrentDictionary<string, long> _pendingDrops = new();
    private bool _rulesDirty;

    public bool DropEventsActive { get; private set; }
    public bool EtwActive { get; set; }

    public Blocker(PathPolicy policy)
    {
        _policy = policy;
    }

    // ---------------------------------------------------------------- lifecycle

    public void Start()
    {
        Directory.CreateDirectory(JsonStore.DataDir);
        try { _independent.Refresh(); } catch (Exception e) { Log.Warn("Start menu scan failed: " + e.Message); }
        _rules = JsonStore.Load<RuleFile>(_rulesPath);
        _applied = JsonStore.Load<AppliedFile>(_appliedPath);
        _wfp = new WfpEngine();
        _wfp.EnsureProviderAndSublayer();
        _wfp.TryEnableNetEventCollection();
        lock (_gate)
        {
            foreach (var r in _rules.Rules) ScanFolder(r);
            FullResync();
        }
        _wfp.Diag = Log.Info;
        DropEventsActive = _wfp.TrySubscribeDrops(OnDrop);
        Log.Info($"Blocker started: {_rules.Rules.Count} rules, {_applied.Filters.Count} filters, drop events: {DropEventsActive}");
    }

    public void Dispose()
    {
        lock (_gate)
        {
            FlushCounters();
            _wfp?.Dispose();
            _wfp = null;
        }
    }

    /// <summary>Removes every filter and our sublayer/provider (uninstall).</summary>
    public static void Cleanup()
    {
        var applied = JsonStore.Load<AppliedFile>(Path.Combine(JsonStore.DataDir, "applied.json"));
        using var wfp = new WfpEngine();
        wfp.InTransaction(() =>
        {
            foreach (var f in applied.Filters) wfp.DeleteFilter(f.Key);
        });
        wfp.RemoveProviderAndSublayer();
        JsonStore.Save(Path.Combine(JsonStore.DataDir, "applied.json"), new AppliedFile());
        var rules = JsonStore.Load<RuleFile>(Path.Combine(JsonStore.DataDir, "rules.json"));
        foreach (var r in rules.Rules) r.Blocked = false;
        JsonStore.Save(Path.Combine(JsonStore.DataDir, "rules.json"), rules);
    }

    // ---------------------------------------------------------------- filters

    private void ScanFolder(AppRule r)
    {
        var list = new List<string>();
        if (r.Folder is not null && Directory.Exists(r.Folder))
        {
            try
            {
                var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6 };
                foreach (var f in Directory.EnumerateFiles(r.Folder, "*.exe", opts))
                {
                    if (_policy.Check(f) != ProtectionReason.None) continue;
                    list.Add(PathPolicy.Normalize(f));
                    if (list.Count >= MaxExesPerFolder) break;
                }
            }
            catch (Exception e)
            {
                Log.Warn($"Folder scan failed for {r.Folder}: {e.Message}");
            }
        }
        _folderExes[r.Id] = list;
    }

    private IEnumerable<string> ExesOf(AppRule r)
    {
        yield return PathPolicy.Normalize(r.ExePath);
        foreach (var h in r.Helpers) yield return PathPolicy.Normalize(h);
        if (_folderExes.TryGetValue(r.Id, out var fx))
            foreach (var f in fx) yield return f;
    }

    private Dictionary<string, (string Path, string RuleId)> Desired()
    {
        var now = DateTime.UtcNow;
        var map = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in _rules.Rules)
        {
            if (!r.IsEffectivelyBlocked(now)) continue;
            foreach (var exe in ExesOf(r))
            {
                if (!map.ContainsKey(exe) && File.Exists(exe)) map[exe] = (exe, r.Id);
            }
        }
        return map;
    }

    /// <summary>Deletes everything we know about and re-adds from the rule list, atomically.</summary>
    private void FullResync()
    {
        var desired = Desired();
        var added = new List<AppliedFilter>();
        _wfp!.InTransaction(() =>
        {
            foreach (var f in _applied.Filters) _wfp.DeleteFilter(f.Key);
            foreach (var (_, d) in desired) AddFiltersSafe(d.Path, d.RuleId, added);
        });
        _applied.Filters = added;
        RebuildFilterOwners();
        JsonStore.Save(_appliedPath, _applied);
    }

    private void AddFiltersSafe(string exe, string ruleId, List<AppliedFilter> into)
    {
        try
        {
            into.AddRange(_wfp!.AddBlockFiltersForExe(exe, ruleId));
        }
        catch (WfpException e)
        {
            Log.Warn($"Cannot add filters for {exe}: {e.Message}");
        }
    }

    /// <summary>Adds missing filters and removes stale ones.</summary>
    private void Reconcile()
    {
        var desired = Desired();
        var byExe = _applied.Filters.GroupBy(f => f.ExePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var toRemove = new List<AppliedFilter>();
        var toAdd = new List<(string Path, string RuleId)>();
        foreach (var (exe, filters) in byExe)
        {
            if (!desired.TryGetValue(exe, out var d) || filters[0].RuleId != d.RuleId)
                toRemove.AddRange(filters);
        }
        foreach (var (exe, d) in desired)
        {
            if (!byExe.TryGetValue(exe, out var filters) || filters[0].RuleId != d.RuleId)
                toAdd.Add(d);
        }
        if (toRemove.Count == 0 && toAdd.Count == 0) return;

        var added = new List<AppliedFilter>();
        _wfp!.InTransaction(() =>
        {
            foreach (var f in toRemove) _wfp.DeleteFilter(f.Key);
            foreach (var d in toAdd) AddFiltersSafe(d.Path, d.RuleId, added);
        });
        var removedKeys = toRemove.Select(f => f.Key).ToHashSet();
        _applied.Filters = _applied.Filters.Where(f => !removedKeys.Contains(f.Key)).Concat(added).ToList();
        RebuildFilterOwners();
        JsonStore.Save(_appliedPath, _applied);
        Log.Info($"Reconcile: +{toAdd.Count} exes, -{toRemove.Select(f => f.ExePath).Distinct().Count()} exes, total filters {_applied.Filters.Count}");
    }

    private void RebuildFilterOwners()
    {
        _filterOwner.Clear();
        foreach (var f in _applied.Filters) _filterOwner[f.Id] = f.RuleId;
    }

    private void SaveRules()
    {
        JsonStore.Save(_rulesPath, _rules);
        _rulesDirty = false;
    }

    // ---------------------------------------------------------------- drop counter

    private long _unmatchedDrops;

    private void OnDrop(ulong filterId)
    {
        if (_filterOwner.TryGetValue(filterId, out var ruleId))
            _pendingDrops.AddOrUpdate(ruleId, 1, (_, v) => v + 1);
        else
            Interlocked.Increment(ref _unmatchedDrops);
    }

    private void FlushCounters()
    {
        foreach (var key in _pendingDrops.Keys.ToList())
        {
            if (!_pendingDrops.TryRemove(key, out var n)) continue;
            var r = Find(key);
            if (r is null) continue;
            r.BlockedAttempts += n;
            _rulesDirty = true;
        }
    }

    // ---------------------------------------------------------------- periodic

    private DateTime _lastSave = DateTime.UtcNow;

    private int _refreshing;

    public void Tick()
    {
        if (_independent.IsStale && Interlocked.Exchange(ref _refreshing, 1) == 0)
            Task.Run(() =>
            {
                try { _independent.Refresh(); }
                catch (Exception e) { Log.Warn("Start menu scan failed: " + e.Message); }
                finally { Interlocked.Exchange(ref _refreshing, 0); }
            });
        lock (_gate)
        {
            if (_wfp is null) return;
            var now = DateTime.UtcNow;
            bool changed = false;
            foreach (var r in _rules.Rules)
            {
                if (r.AllowUntilUtc is not null && r.AllowUntilUtc <= now)
                {
                    r.AllowUntilUtc = null;
                    changed = true;
                    Log.Info($"Temporary allow expired for {r.Name}");
                }
            }
            FlushCounters();
            if (changed)
            {
                SaveRules();
                Reconcile();
                KillForBlockedRules();
            }
            else if (_rulesDirty && (now - _lastSave).TotalSeconds >= 3)
            {
                SaveRules();
                _lastSave = now;
            }
        }
    }

    private void KillForBlockedRules()
    {
        var now = DateTime.UtcNow;
        foreach (var r in _rules.Rules.Where(r => r.IsEffectivelyBlocked(now)))
            KillConnectionsOf(r);
    }

    // ---------------------------------------------------------------- process tracking

    private AppRule? Find(string id) => _rules.Rules.FirstOrDefault(r => r.Id == id);

    private AppRule? OwnerOfExe(string exe)
    {
        foreach (var r in _rules.Rules)
        {
            if (string.Equals(PathPolicy.Normalize(r.ExePath), exe, StringComparison.OrdinalIgnoreCase)) return r;
            if (r.Helpers.Any(h => string.Equals(PathPolicy.Normalize(h), exe, StringComparison.OrdinalIgnoreCase))) return r;
            if (r.Folder is not null && PathPolicy.IsUnder(exe, r.Folder) && _policy.Check(exe) == ProtectionReason.None) return r;
        }
        return null;
    }

    public void OnProcessStart(int pid, int parentPid, string? path)
    {
        lock (_gate)
        {
            if (_wfp is null) return;
            HandleStart(pid, parentPid, path, reconcile: true);
        }
    }

    public void OnProcessStop(int pid)
    {
        lock (_gate)
        {
            _trackedPids.Remove(pid);
            _pidPaths.Remove(pid);
        }
    }

    private bool HandleStart(int pid, int parentPid, string? path, bool reconcile)
    {
        if (string.IsNullOrEmpty(path)) return false;
        var exe = PathPolicy.Normalize(path);
        _pidPaths[pid] = exe;

        var owner = OwnerOfExe(exe);
        if (owner is not null)
        {
            _trackedPids[pid] = owner.Id;
            if (owner.Folder is not null && _folderExes.TryGetValue(owner.Id, out var fx) &&
                PathPolicy.IsUnder(exe, owner.Folder) && !fx.Contains(exe, StringComparer.OrdinalIgnoreCase))
            {
                fx.Add(exe); // a brand-new exe appeared in the program folder (e.g. after an update)
                if (reconcile)
                {
                    using var frozenNew = ProcessNative.Freeze(pid);
                    Reconcile();
                }
                return true;
            }
            return false;
        }

        if (!_trackedPids.TryGetValue(parentPid, out var ruleId)) return false;
        var rule = Find(ruleId);
        if (rule is null) return false;

        // freeze first: everything below may decide to block it, and it must not connect meanwhile
        using var frozen = reconcile ? ProcessNative.Freeze(pid) : null;

        if (rule.IgnoredHelpers.Contains(exe, StringComparer.OrdinalIgnoreCase)) return false;
        if (_policy.Check(exe) == ProtectionReason.None && _independent.Contains(exe) &&
            (rule.Folder is null || !PathPolicy.IsUnder(exe, rule.Folder)))
        {
            // a separate program of its own (browser opened by a link…): leave it and its children alone
            if (!rule.IndependentSeen.Contains(exe, StringComparer.OrdinalIgnoreCase))
            {
                rule.IndependentSeen.Add(exe);
                SaveRules();
                Log.Info($"{rule.Name} opened separate program {exe}; not blocking it");
            }
            return false;
        }
        _trackedPids[pid] = ruleId; // follow the tree even through system helpers

        var reason = _policy.Check(exe);
        if (reason == ProtectionReason.PartOfWindows)
        {
            var name = Path.GetFileName(exe);
            if (IgnoredSystemChildren.Contains(name)) return false; // console host / crash reporter: no network
            if (!rule.SystemHelpersSeen.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                rule.SystemHelpersSeen.Add(name);
                SaveRules();
                Log.Info($"{rule.Name} started system helper {name}; it cannot be blocked globally");
            }
            return false;
        }
        if (reason != ProtectionReason.None) return false;

        // Program the user already runs on their own (e.g. a browser opened from a link) must not be swallowed.
        bool runningElsewhere = _pidPaths.Any(kv => kv.Key != pid &&
            string.Equals(kv.Value, exe, StringComparison.OrdinalIgnoreCase) && !_trackedPids.ContainsKey(kv.Key));
        if (runningElsewhere)
        {
            var name = Path.GetFileName(exe);
            if (!rule.SystemHelpersSeen.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                rule.SystemHelpersSeen.Add(name);
                SaveRules();
            }
            Log.Info($"{rule.Name} started {exe}, but it is also running on its own; not blocking it");
            return false;
        }

        rule.Helpers.Add(exe);
        SaveRules();
        Log.Info($"Child process {exe} (pid {pid}) of {rule.Name} is now blocked too");
        if (reconcile) Reconcile();
        return true;
    }

    /// <summary>Rebuilds the process tree from a full snapshot (used at start and after rule changes).</summary>
    public void RescanProcesses()
    {
        var snap = ProcessNative.Snapshot();
        var paths = new Dictionary<int, string?>();
        foreach (var p in snap) paths[p.Pid] = ProcessNative.ImagePath(p.Pid);
        lock (_gate)
        {
            if (_wfp is null) return;
            _trackedPids.Clear();
            _pidPaths.Clear();
            foreach (var p in snap)
                if (paths[p.Pid] is { } path) _pidPaths[p.Pid] = PathPolicy.Normalize(path);

            bool needReconcile = false;
            foreach (var p in snap)
            {
                if (paths[p.Pid] is not { } path) continue;
                var owner = OwnerOfExe(PathPolicy.Normalize(path));
                if (owner is not null) _trackedPids[p.Pid] = owner.Id;
            }
            // walk descendants until nothing changes
            bool progress = true;
            while (progress)
            {
                progress = false;
                foreach (var p in snap)
                {
                    if (_trackedPids.ContainsKey(p.Pid) || !_trackedPids.ContainsKey(p.ParentPid) || p.ParentPid == 0) continue;
                    needReconcile |= HandleStart(p.Pid, p.ParentPid, paths[p.Pid], reconcile: false);
                    if (_trackedPids.ContainsKey(p.Pid)) progress = true;
                }
            }
            if (needReconcile) Reconcile();
        }
    }

    public int KnownPidCount { get { lock (_gate) return _pidPaths.Count; } }

    /// <summary>True while any blocked program has live processes: the watcher then polls much faster.</summary>
    public bool HasTrackedProcesses { get { lock (_gate) return _trackedPids.Count > 0; } }

    // ---------------------------------------------------------------- commands

    private AppDto ToDto(AppRule r)
    {
        var now = DateTime.UtcNow;
        _pendingDrops.TryGetValue(r.Id, out var pending);
        return new AppDto
        {
            Id = r.Id,
            Name = r.Name,
            ExePath = r.ExePath,
            Folder = r.Folder,
            Blocked = r.Blocked,
            EffectivelyBlocked = r.IsEffectivelyBlocked(now),
            AllowUntilUtc = r.AllowUntilUtc,
            BlockedAttempts = r.BlockedAttempts + pending,
            HelperCount = r.Helpers.Count,
            Helpers = r.Helpers.ToList(),
            IndependentSeen = r.IndependentSeen.ToList(),
            BlockedExeCount = ExesOf(r).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            SystemHelpersSeen = r.SystemHelpersSeen.ToList(),
            RunningProcesses = _trackedPids.Count(kv => kv.Value == r.Id),
        };
    }

    private int KillConnectionsOf(AppRule r)
    {
        var pids = _trackedPids.Where(kv => kv.Value == r.Id).Select(kv => kv.Key).ToHashSet();
        var n = TcpNative.KillConnections(pids);
        if (n > 0) Log.Info($"Killed {n} open connections of {r.Name}");
        return n;
    }

    public Response Handle(Request req)
    {
        var resp = HandleLocked(req);
        if (resp.Ok && req.Cmd is "add" or "set" or "allow")
        {
            // pick up children of an already running program that live outside its folder
            try { RescanProcesses(); } catch (Exception e) { Log.Warn("Rescan failed: " + e.Message); }
            if (resp.App is not null)
                lock (_gate)
                {
                    var r = Find(resp.App.Id);
                    if (r is not null)
                    {
                        if (req.Kill == true && r.IsEffectivelyBlocked(DateTime.UtcNow))
                            resp.Killed = (resp.Killed ?? 0) + KillConnectionsOf(r);
                        resp.App = ToDto(r);
                    }
                }
        }
        return resp;
    }

    private Response HandleLocked(Request req)
    {
        try
        {
            lock (_gate)
            {
                if (_wfp is null) return Response.Fail("not_ready", "Служба ещё запускается.");
                FlushCounters();
                switch (req.Cmd)
                {
                    case "ping":
                    case "status":
                        return new Response
                        {
                            Ok = true,
                            Version = typeof(Blocker).Assembly.GetName().Version?.ToString(),
                            FilterCount = _applied.Filters.Count,
                            EtwActive = EtwActive,
                            DropEventsActive = DropEventsActive,
                            NetEvents = _wfp.NetEventStats.Events,
                            NetDrops = _wfp.NetEventStats.Drops,
                            ForeignDrops = Interlocked.Read(ref _unmatchedDrops),
                            NetEventTypes = _wfp.NetEventHistogram,
                        };
                    case "list":
                        return new Response { Ok = true, Apps = _rules.Rules.Select(ToDto).ToList() };
                    case "add":
                        return Add(req);
                    case "set":
                        return WithRule(req, r =>
                        {
                            r.Blocked = req.Blocked ?? !r.Blocked;
                            r.AllowUntilUtc = null;
                            SaveRules();
                            Reconcile();
                            int killed = r.Blocked && req.Kill == true ? KillConnectionsOf(r) : 0;
                            return new Response { Ok = true, App = ToDto(r), Killed = killed };
                        });
                    case "allow":
                        return WithRule(req, r =>
                        {
                            var s = req.Seconds ?? 600;
                            r.AllowUntilUtc = s > 0 ? DateTime.UtcNow.AddSeconds(s) : null;
                            SaveRules();
                            Reconcile();
                            if (s <= 0 && r.IsEffectivelyBlocked(DateTime.UtcNow)) KillConnectionsOf(r);
                            return new Response { Ok = true, App = ToDto(r) };
                        });
                    case "allowAll":
                    {
                        var s = req.Seconds ?? 600;
                        foreach (var r in _rules.Rules.Where(r => r.Blocked))
                            r.AllowUntilUtc = s > 0 ? DateTime.UtcNow.AddSeconds(s) : null;
                        SaveRules();
                        Reconcile();
                        return new Response { Ok = true, Apps = _rules.Rules.Select(ToDto).ToList() };
                    }
                    case "unblockAll":
                        foreach (var r in _rules.Rules)
                        {
                            r.Blocked = false;
                            r.AllowUntilUtc = null;
                        }
                        SaveRules();
                        Reconcile();
                        return new Response { Ok = true, Apps = _rules.Rules.Select(ToDto).ToList() };
                    case "remove":
                        return WithRule(req, r =>
                        {
                            _rules.Rules.Remove(r);
                            _folderExes.Remove(r.Id);
                            foreach (var pid in _trackedPids.Where(kv => kv.Value == r.Id).Select(kv => kv.Key).ToList())
                                _trackedPids.Remove(pid);
                            SaveRules();
                            Reconcile();
                            return new Response { Ok = true };
                        });
                    case "releaseHelper":
                        return WithRule(req, r =>
                        {
                            var h = PathPolicy.Normalize(req.Name ?? "");
                            var removed = r.Helpers.RemoveAll(x => string.Equals(PathPolicy.Normalize(x), h, StringComparison.OrdinalIgnoreCase));
                            if (removed == 0) return Response.Fail("not_found", "Такого помощника у программы нет.");
                            if (!r.IgnoredHelpers.Contains(h, StringComparer.OrdinalIgnoreCase)) r.IgnoredHelpers.Add(h);
                            foreach (var pid in _trackedPids.Where(kv => kv.Value == r.Id && string.Equals(_pidPaths.GetValueOrDefault(kv.Key), h, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList())
                                _trackedPids.Remove(pid);
                            SaveRules();
                            Reconcile();
                            return new Response { Ok = true, App = ToDto(r) };
                        });
                    case "kill":
                        return WithRule(req, r => new Response { Ok = true, Killed = KillConnectionsOf(r), App = ToDto(r) });
                    default:
                        return Response.Fail("unknown_command", $"Неизвестная команда: {req.Cmd}");
                }
            }
        }
        catch (Exception e)
        {
            Log.Error($"Command {req.Cmd} failed", e);
            return Response.Fail("internal", "Что-то пошло не так: " + e.Message);
        }
    }

    private Response WithRule(Request req, Func<AppRule, Response> body)
    {
        var r = req.Id is null ? null : Find(req.Id);
        if (r is null && req.Path is not null)
            r = _rules.Rules.FirstOrDefault(x => string.Equals(PathPolicy.Normalize(x.ExePath), PathPolicy.Normalize(req.Path), StringComparison.OrdinalIgnoreCase));
        return r is null ? Response.Fail("not_found", "Такой программы нет в списке.") : body(r);
    }

    private Response Add(Request req)
    {
        if (string.IsNullOrWhiteSpace(req.Path)) return Response.Fail("bad_request", "Не указан путь к программе.");
        var exe = PathPolicy.Normalize(req.Path);
        try { exe = Path.GetFullPath(exe); } catch { }

        var reason = _policy.Check(exe);
        if (reason == ProtectionReason.None && !File.Exists(exe)) reason = ProtectionReason.NotFound;
        if (reason != ProtectionReason.None)
            return Response.Fail(reason.ToString(), PathPolicy.HumanMessage(reason));

        var existing = _rules.Rules.FirstOrDefault(x => string.Equals(PathPolicy.Normalize(x.ExePath), exe, StringComparison.OrdinalIgnoreCase));
        var rule = existing ?? new AppRule
        {
            ExePath = exe,
            Name = string.IsNullOrWhiteSpace(req.Name) ? FriendlyName(exe) : req.Name!,
            Folder = _policy.ScopeFolderFor(exe),
        };
        rule.Blocked = req.Blocked ?? true;
        rule.AllowUntilUtc = null;
        if (existing is null) _rules.Rules.Add(rule);
        ScanFolder(rule);
        SaveRules();

        // processes of this program that are already running
        foreach (var (pid, path) in _pidPaths.ToList())
            if (OwnerOfExe(path)?.Id == rule.Id) _trackedPids[pid] = rule.Id;
        Reconcile();
        int killed = rule.Blocked && req.Kill == true ? KillConnectionsOf(rule) : 0;
        Log.Info($"Added {rule.Name} ({exe}), folder={rule.Folder ?? "-"}, blocked={rule.Blocked}");
        return new Response { Ok = true, App = ToDto(rule), Killed = killed };
    }

    public static string FriendlyName(string exe)
    {
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(exe);
            var name = !string.IsNullOrWhiteSpace(vi.FileDescription) ? vi.FileDescription : vi.ProductName;
            if (!string.IsNullOrWhiteSpace(name) && name.Length <= 60) return name.Trim();
        }
        catch { }
        return Path.GetFileNameWithoutExtension(exe);
    }
}
