using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Zapret.Core.Rules;
using Zapret.Service;

if (args.Contains("--cleanup"))
{
    // Called by the uninstaller: lift every block and remove our WFP objects.
    try
    {
        Blocker.Cleanup();
        Log.Info("Cleanup done: all blocks removed");
        return 0;
    }
    catch (Exception e)
    {
        Log.Error("Cleanup failed", e);
        Console.Error.WriteLine(e);
        return 1;
    }
}

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "ZapretSvc");
builder.Services.AddSingleton(_ => new Blocker(PathPolicy.ForCurrentMachine(AppContext.BaseDirectory)));
builder.Services.AddHostedService<BlockerHost>();
var host = builder.Build();
await host.RunAsync();
return 0;

namespace Zapret.Service
{
    public sealed class BlockerHost : BackgroundService
    {
        private readonly Blocker _blocker;
        public BlockerHost(Blocker blocker) => _blocker = blocker;

        protected override async Task ExecuteAsync(CancellationToken ct)
        {
            Log.Info($"Service starting, version {typeof(Blocker).Assembly.GetName().Version}");
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    _blocker.Start();
                    break;
                }
                catch (Exception e)
                {
                    Log.Error("Blocker start failed, retrying in 5 s", e);
                    await Task.Delay(5000, ct);
                }
            }
            using var watcher = new ProcessWatcher(_blocker);
            watcher.Start(ct);
            var pipe = new PipeServer(_blocker).RunAsync(ct);
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    _blocker.Tick();
                    await Task.Delay(1000, ct);
                }
            }
            catch (OperationCanceledException) { }
            await pipe.ContinueWith(_ => { });
            _blocker.Dispose();
            Log.Info("Service stopped");
        }
    }
}
