using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Zapret.Core.Ipc;

public static class PipeNames
{
    public const string Main = "Zapretoinator.v1";
}

public sealed class Request
{
    public string Cmd { get; set; } = "";
    public string? Id { get; set; }
    public string? Path { get; set; }
    public string? Name { get; set; }
    public bool? Blocked { get; set; }
    public bool? Kill { get; set; }
    public int? Seconds { get; set; }
}

public sealed class AppDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string? Folder { get; set; }
    public bool Blocked { get; set; }
    public bool EffectivelyBlocked { get; set; }
    public DateTime? AllowUntilUtc { get; set; }
    public long BlockedAttempts { get; set; }
    public int HelperCount { get; set; }
    public List<string> Helpers { get; set; } = new();
    public List<string> IndependentSeen { get; set; } = new();
    public int BlockedExeCount { get; set; }
    public List<string> SystemHelpersSeen { get; set; } = new();
    public int RunningProcesses { get; set; }
}

public sealed class Response
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string? ErrorCode { get; set; }
    public List<AppDto>? Apps { get; set; }
    public AppDto? App { get; set; }
    public int? Killed { get; set; }
    public string? Version { get; set; }
    public int? FilterCount { get; set; }
    public bool? EtwActive { get; set; }
    public bool? DropEventsActive { get; set; }
    public long? NetEvents { get; set; }
    public long? NetDrops { get; set; }
    public long? ForeignDrops { get; set; }
    public string? NetEventTypes { get; set; }

    public static Response Fail(string code, string message) => new() { Ok = false, ErrorCode = code, Error = message };
}

public static class Wire
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static async Task WriteLineAsync(Stream s, object value, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, Json) + "\n");
        await s.WriteAsync(bytes, ct);
        await s.FlushAsync(ct);
    }

    public static async Task<string?> ReadLineAsync(Stream s, CancellationToken ct)
    {
        var buf = new List<byte>(512);
        var one = new byte[1];
        while (true)
        {
            int n = await s.ReadAsync(one, ct);
            if (n == 0) return buf.Count == 0 ? null : Encoding.UTF8.GetString(buf.ToArray());
            if (one[0] == (byte)'\n') return Encoding.UTF8.GetString(buf.ToArray());
            buf.Add(one[0]);
            if (buf.Count > 1 << 20) throw new InvalidDataException("line too long");
        }
    }
}

/// <summary>Client used by the window, the tray and zapretctl to talk to the service.</summary>
public static class ServiceClient
{
    public static async Task<Response> SendAsync(Request req, int timeoutMs = 8000)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeNames.Main, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(Math.Min(timeoutMs, 3000), cts.Token);
            await Wire.WriteLineAsync(pipe, req, cts.Token);
            var line = await Wire.ReadLineAsync(pipe, cts.Token);
            if (line is null) return Response.Fail("no_answer", "Служба не ответила.");
            return JsonSerializer.Deserialize<Response>(line, Wire.Json) ?? Response.Fail("bad_answer", "Непонятный ответ службы.");
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            return Response.Fail("service_unavailable", "Барсук-охранник спит: служба Запрещатороинатора не запущена.");
        }
    }

    public static Response Send(Request req, int timeoutMs = 8000) => SendAsync(req, timeoutMs).GetAwaiter().GetResult();
}
