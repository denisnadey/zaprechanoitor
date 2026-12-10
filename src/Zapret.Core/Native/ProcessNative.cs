using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace Zapret.Core.Native;

public readonly record struct ProcInfo(int Pid, int ParentPid, string ExeName);

public static class ProcessNative
{
    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W pe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W pe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, StringBuilder buf, ref uint size);

    private const uint PROCESS_SUSPEND_RESUME = 0x0800;

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr h);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr h);

    /// <summary>
    /// Freezes a process until the returned object is disposed. Used to hold a freshly started
    /// child still while its block filter is being installed, so it can't sneak out first.
    /// </summary>
    public static IDisposable Freeze(int pid)
    {
        var h = OpenProcess(PROCESS_SUSPEND_RESUME, false, pid);
        if (h == IntPtr.Zero) return new Frozen(IntPtr.Zero);
        if (NtSuspendProcess(h) != 0)
        {
            CloseHandle(h);
            return new Frozen(IntPtr.Zero);
        }
        return new Frozen(h);
    }

    private sealed class Frozen : IDisposable
    {
        private IntPtr _h;
        public Frozen(IntPtr h) => _h = h;
        public void Dispose()
        {
            if (_h == IntPtr.Zero) return;
            NtResumeProcess(_h);
            CloseHandle(_h);
            _h = IntPtr.Zero;
        }
    }

    public static List<ProcInfo> Snapshot()
    {
        var list = new List<ProcInfo>(512);
        var snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == INVALID_HANDLE_VALUE || snap == IntPtr.Zero) return list;
        try
        {
            var pe = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snap, ref pe)) return list;
            do
            {
                list.Add(new ProcInfo((int)pe.th32ProcessID, (int)pe.th32ParentProcessID, pe.szExeFile));
            } while (Process32NextW(snap, ref pe));
        }
        finally
        {
            CloseHandle(snap);
        }
        return list;
    }

    public static string? ImagePath(int pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString(0, (int)size) : null;
        }
        finally
        {
            CloseHandle(h);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDeviceW(string? deviceName, StringBuilder target, int max);

    /// <summary>Converts \Device\HarddiskVolume3\x\y.exe to C:\x\y.exe.</summary>
    public static string? DevicePathToDos(string devicePath)
    {
        if (string.IsNullOrEmpty(devicePath)) return null;
        if (devicePath.Length > 2 && devicePath[1] == ':') return devicePath;
        foreach (var drive in Environment.GetLogicalDrives())
        {
            var letter = drive.TrimEnd('\\');
            var sb = new StringBuilder(512);
            if (QueryDosDeviceW(letter, sb, sb.Capacity) == 0) continue;
            var dev = sb.ToString();
            if (devicePath.StartsWith(dev + "\\", StringComparison.OrdinalIgnoreCase))
                return letter + devicePath[dev.Length..];
        }
        return null;
    }
}

/// <summary>Kills established TCP connections of given processes (IPv4 via SetTcpEntry).</summary>
public static class TcpNative
{
    private const int AF_INET = 2;
    private const int TCP_TABLE_OWNER_PID_ALL = 5;
    private const uint MIB_TCP_STATE_DELETE_TCB = 12;

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_TCPROW_OWNER_PID
    {
        public uint state;
        public uint localAddr;
        public uint localPort;
        public uint remoteAddr;
        public uint remotePort;
        public uint owningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_TCPROW
    {
        public uint state;
        public uint localAddr;
        public uint localPort;
        public uint remoteAddr;
        public uint remotePort;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll")]
    private static extern uint SetTcpEntry(ref MIB_TCPROW row);

    public static int KillConnections(ISet<int> pids)
    {
        if (pids.Count == 0) return 0;
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0);
        if (size <= 0) return 0;
        var buf = Marshal.AllocHGlobal(size);
        int killed = 0;
        try
        {
            if (GetExtendedTcpTable(buf, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0) != 0) return 0;
            int count = Marshal.ReadInt32(buf);
            int rowSize = Marshal.SizeOf<MIB_TCPROW_OWNER_PID>();
            for (int i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MIB_TCPROW_OWNER_PID>(buf + 4 + i * rowSize);
                if (!pids.Contains((int)row.owningPid)) continue;
                if (row.state is 1 or 2) continue; // CLOSED / LISTEN
                if ((row.remoteAddr & 0xFF) == 127) continue; // keep loopback
                var kill = new MIB_TCPROW
                {
                    state = MIB_TCP_STATE_DELETE_TCB,
                    localAddr = row.localAddr,
                    localPort = row.localPort,
                    remoteAddr = row.remoteAddr,
                    remotePort = row.remotePort,
                };
                if (SetTcpEntry(ref kill) == 0) killed++;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
        return killed;
    }
}
