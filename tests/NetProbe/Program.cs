using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

// NetProbe: a tiny "program" used by integration tests. Exit code 0 = network reached, 1 = blocked.
//   tcp <host> <port> [timeoutMs]         one TCP connect
//   udpdns <server>                       raw DNS query over UDP (bypasses the Windows DNS service)
//   loopback                              connect to a listener on 127.0.0.1 inside this process
//   delay <ms> <mode...>                  sleep, then run another mode
//   spawn <childExe> <mode...>            run childExe with the given args, return its exit code
//   loop <host> <port> <logFile> <seconds> try a fresh TCP connect every 500 ms, log OK/FAIL lines
//   hold <host> <port> <readyFile> <seconds> open one connection and keep it, then exit
static int Run(string[] a)
{
    switch (a[0])
    {
        case "tcp": return Tcp(a[1], int.Parse(a[2]), a.Length > 3 ? int.Parse(a[3]) : 4000) ? 0 : 1;
        case "udpdns": return UdpDns(a[1]) ? 0 : 1;
        case "loopback": return Loopback() ? 0 : 1;
        case "delay": Thread.Sleep(int.Parse(a[1])); return Run(a[2..]);
        case "spawn":
        {
            var psi = new ProcessStartInfo(a[1]) { UseShellExecute = false };
            foreach (var x in a[2..]) psi.ArgumentList.Add(x);
            using var p = Process.Start(psi)!;
            p.WaitForExit();
            Console.WriteLine($"child {a[1]} exit {p.ExitCode}");
            return p.ExitCode;
        }
        case "loop":
        {
            var end = DateTime.UtcNow.AddSeconds(int.Parse(a[4]));
            while (DateTime.UtcNow < end)
            {
                var ok = Tcp(a[1], int.Parse(a[2]), 1500);
                File.AppendAllText(a[3], $"{DateTime.UtcNow:O} {(ok ? "OK" : "FAIL")}{Environment.NewLine}");
                Thread.Sleep(500);
            }
            return 0;
        }
        case "hold":
        {
            using var c = new TcpClient();
            c.Connect(a[1], int.Parse(a[2]));
            File.WriteAllText(a[3], "ready");
            Thread.Sleep(int.Parse(a[4]) * 1000);
            return 0;
        }
        default: Console.Error.WriteLine("unknown mode"); return 2;
    }
}

static bool Tcp(string host, int port, int timeoutMs)
{
    try
    {
        using var c = new TcpClient();
        var t = c.ConnectAsync(host, port);
        if (!t.Wait(timeoutMs)) { Console.WriteLine($"tcp {host}:{port} timeout"); return false; }
        Console.WriteLine($"tcp {host}:{port} OK");
        return true;
    }
    catch (Exception e)
    {
        Console.WriteLine($"tcp {host}:{port} FAIL {e.GetBaseException().Message}");
        return false;
    }
}

static bool UdpDns(string server)
{
    try
    {
        using var u = new UdpClient();
        u.Client.ReceiveTimeout = 3000;
        // standard query for example.com A
        byte[] q = { 0x12, 0x34, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 7, (byte)'e', (byte)'x', (byte)'a', (byte)'m', (byte)'p', (byte)'l', (byte)'e', 3, (byte)'c', (byte)'o', (byte)'m', 0, 0, 1, 0, 1 };
        u.Send(q, q.Length, new IPEndPoint(IPAddress.Parse(server), 53));
        var ep = new IPEndPoint(IPAddress.Any, 0);
        var r = u.Receive(ref ep);
        Console.WriteLine($"udpdns {server} OK {r.Length} bytes");
        return r.Length > 12 && r[0] == 0x12 && r[1] == 0x34;
    }
    catch (Exception e)
    {
        Console.WriteLine($"udpdns {server} FAIL {e.GetBaseException().Message}");
        return false;
    }
}

static bool Loopback()
{
    var l = new TcpListener(IPAddress.Loopback, 0);
    l.Start();
    var port = ((IPEndPoint)l.LocalEndpoint).Port;
    var ok = Tcp("127.0.0.1", port, 3000);
    l.Stop();
    return ok;
}

return Run(args);
