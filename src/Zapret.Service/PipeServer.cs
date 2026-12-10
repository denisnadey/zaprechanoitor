using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Zapret.Core.Ipc;

namespace Zapret.Service;

/// <summary>
/// Named pipe that the window, tray and zapretctl use. Only local interactive users,
/// administrators and SYSTEM may connect; network logons are denied.
/// </summary>
public sealed class PipeServer
{
    private readonly Blocker _blocker;

    public PipeServer(Blocker blocker) => _blocker = blocker;

    private static PipeSecurity MakeSecurity()
    {
        var sec = new PipeSecurity();
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return sec;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var security = MakeSecurity();
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = NamedPipeServerStreamAcl.Create(PipeNames.Main, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
                await pipe.WaitForConnectionAsync(ct);
                var client = pipe;
                pipe = null;
                _ = Task.Run(() => ServeAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception e)
            {
                Log.Error("Pipe accept failed", e);
                await Task.Delay(500, ct).ContinueWith(_ => { });
            }
            finally
            {
                pipe?.Dispose();
            }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using (pipe)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                var line = await Wire.ReadLineAsync(pipe, timeout.Token);
                if (line is null) return;
                Response resp;
                try
                {
                    var req = JsonSerializer.Deserialize<Request>(line, Wire.Json);
                    resp = req is null ? Response.Fail("bad_request", "Пустой запрос.") : await Task.Run(() => _blocker.Handle(req), ct);
                }
                catch (JsonException)
                {
                    resp = Response.Fail("bad_request", "Не удалось прочитать запрос.");
                }
                await Wire.WriteLineAsync(pipe, resp, timeout.Token);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException)
            {
                // client went away
            }
        }
    }
}
