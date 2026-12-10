using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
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
            // Real-time ETW delivers buffers only once a second by default; force a flush often
            // so a new child process is reported within tens of milliseconds.
            new Thread(FlushLoop) { IsBackground = true, Name = "etw-flush" }.Start();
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

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ControlTraceW(ulong traceHandle, string instanceName, IntPtr properties, uint controlCode);

    private void FlushLoop()
    {
        const int size = 120 + 1024 * 2;          // EVENT_TRACE_PROPERTIES + room for the name
        var props = Marshal.AllocHGlobal(size);
        try
        {
            while (!_stopping)
            {
                unsafe { new Span<byte>((void*)props, size).Clear(); }
                Marshal.WriteInt32(props, 0, size);   // Wnode.BufferSize
                Marshal.WriteInt32(props, 116, 120);  // LoggerNameOffset
                ControlTraceW(0, SessionName, props, 3 /* EVENT_TRACE_CONTROL_FLUSH */);
                Thread.Sleep(40);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(props);
        }
    }

    private long _polls, _pollTicks;

    private void PollLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !_stopping)
        {
            var t0Outer = Stopwatch.GetTimestamp();
            try
            {
                var snap = ProcessNative.Snapshot();
                var alive = new HashSet<int>(snap.Count);
                var fresh = new List<ProcInfo>();
                foreach (var p in snap)
                {
                    alive.Add(p.Pid);
                    if (!_known.ContainsKey(p.Pid)) fresh.Add(p);
                }
                // parents before children, so a whole new tree is tracked in one pass
                var freshPids = fresh.Select(p => p.Pid).ToHashSet();
                var done = new HashSet<int>();
                while (fresh.Count > 0)
                {
                    var ready = fresh.Where(p => !freshPids.Contains(p.ParentPid) || done.Contains(p.ParentPid) || p.ParentPid == p.Pid).ToList();
                    if (ready.Count == 0) ready = fresh.ToList(); // cycle from pid reuse: just go
                    foreach (var p in ready)
                    {
                        fresh.Remove(p);
                        done.Add(p.Pid);
                        if (_known.TryAdd(p.Pid, 0))
                            _blocker.OnProcessStart(p.Pid, p.ParentPid, ProcessNative.ImagePath(p.Pid));
                    }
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
            _pollTicks += Stopwatch.GetTimestamp() - t0Outer;
            if (++_polls % 3000 == 0)
                Log.Info($"process poll: {_polls} rounds, avg {(double)_pollTicks / _polls / Stopwatch.Frequency * 1000:F2} ms");
            ct.WaitHandle.WaitOne(_blocker.HasTrackedProcesses ? 20 : 100);
        }
    }

    public void Dispose()
    {
        _stopping = true;
        try { _session?.Dispose(); } catch { }
    }
}
