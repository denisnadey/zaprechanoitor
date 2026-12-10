using System.Collections.Concurrent;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using Zapret.Core.Native;

namespace Zapret.Service;

/// <summary>
/// Reports process starts/stops to the blocker. Primary source: ETW provider
/// Microsoft-Windows-Kernel-Process (milliseconds of latency). Safety net: a
/// Toolhelp snapshot every 500 ms, so nothing is missed if ETW is unavailable.
/// </summary>
public sealed class ProcessWatcher : IDisposable
{
    private const string SessionName = "Zapretoinator-ProcessWatch";
    private static readonly Guid KernelProcessProvider = new("22fb2cd6-0e7b-422b-a0c7-2fad1fd0e716");

    private readonly Blocker _blocker;
    private readonly ConcurrentDictionary<int, byte> _known = new();
    private TraceEventSession? _session;
    private Thread? _etwThread;
    private volatile bool _stopping;

    public ProcessWatcher(Blocker blocker) => _blocker = blocker;

    public void Start(CancellationToken ct)
    {
        _blocker.RescanProcesses();
        foreach (var p in ProcessNative.Snapshot()) _known[p.Pid] = 0;
        StartEtw();
        var poll = new Thread(() => PollLoop(ct)) { IsBackground = true, Name = "proc-poll" };
        poll.Start();
    }

    private void StartEtw()
    {
        try
        {
            TraceEventSession.GetActiveSession(SessionName)?.Stop(true);
            _session = new TraceEventSession(SessionName) { StopOnDispose = true };
            _session.EnableProvider(KernelProcessProvider, TraceEventLevel.Informational, 0x10 /* WINEVENT_KEYWORD_PROCESS */);
            var parser = new RegisteredTraceEventParser(_session.Source);
            parser.All += OnEvent;
            _etwThread = new Thread(() =>
            {
                try { _session.Source.Process(); }
                catch (Exception e) { if (!_stopping) Log.Error("ETW processing stopped", e); }
                _blocker.EtwActive = false;
            }) { IsBackground = true, Name = "etw" };
            _etwThread.Start();
            _blocker.EtwActive = true;
            Log.Info("ETW process watch started");
        }
        catch (Exception e)
        {
            _blocker.EtwActive = false;
            Log.Warn("ETW unavailable, falling back to polling only: " + e.Message);
        }
    }

    private void OnEvent(TraceEvent e)
    {
        try
        {
            var id = (int)e.ID;
            if (id == 1)
            {
                int pid = Convert.ToInt32(e.PayloadByName("ProcessID"));
                int ppid = Convert.ToInt32(e.PayloadByName("ParentProcessID"));
                if (!_known.TryAdd(pid, 0)) return;
                var path = ProcessNative.ImagePath(pid);
                if (path is null && e.PayloadByName("ImageName") is string img) path = ProcessNative.DevicePathToDos(img);
                _blocker.OnProcessStart(pid, ppid, path);
            }
            else if (id == 2)
            {
                int pid = Convert.ToInt32(e.PayloadByName("ProcessID"));
                _known.TryRemove(pid, out _);
                _blocker.OnProcessStop(pid);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("ETW event handling failed: " + ex.Message);
        }
    }

    private void PollLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !_stopping)
        {
            try
            {
                var snap = ProcessNative.Snapshot();
                var alive = new HashSet<int>(snap.Count);
                // parents first, so a whole new tree is tracked in one pass
                foreach (var p in snap.OrderBy(p => p.Pid == p.ParentPid ? 0 : 1))
                {
                    alive.Add(p.Pid);
                    if (_known.TryAdd(p.Pid, 0))
                        _blocker.OnProcessStart(p.Pid, p.ParentPid, ProcessNative.ImagePath(p.Pid));
                }
                foreach (var pid in _known.Keys)
                {
                    if (alive.Contains(pid)) continue;
                    _known.TryRemove(pid, out _);
                    _blocker.OnProcessStop(pid);
                }
            }
            catch (Exception e)
            {
                Log.Warn("Process poll failed: " + e.Message);
            }
            // fast while a blocked program is alive (to catch its new children quickly), lazy otherwise
            ct.WaitHandle.WaitOne(_blocker.HasTrackedProcesses ? 30 : 500);
        }
    }

    public void Dispose()
    {
        _stopping = true;
        try { _session?.Dispose(); } catch { }
    }
}
