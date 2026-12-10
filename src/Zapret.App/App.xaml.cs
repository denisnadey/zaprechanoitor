using System.IO;
using System.Threading;
using System.Windows;
using Zapret.Core.Ipc;
using Zapret.Core.Shell;
using Forms = System.Windows.Forms;

namespace Zapret.App;

public partial class App : Application
{
    private const string MutexName = "Local\\Zapretoinator.App";
    private const string ShowEventName = "Local\\Zapretoinator.App.Show";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private MainWindow? _main;
    private TrayIcon? _tray;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var ru = new System.Globalization.CultureInfo("ru-RU");
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = ru;
        System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = ru;
        Thread.CurrentThread.CurrentCulture = ru;
        Thread.CurrentThread.CurrentUICulture = ru;
        var args = e.Args;

        // Screenshot mode for CI and design review: renders every screen with sample data and exits.
        var renderAt = Array.IndexOf(args, "--render");
        if (renderAt >= 0)
        {
            var dir = renderAt + 1 < args.Length ? args[renderAt + 1] : "screenshots";
            int code = 0;
            try { await Screens.RenderAllAsync(dir); }
            catch (Exception ex) { File.WriteAllText(Path.Combine(dir, "render-error.txt"), ex.ToString()); code = 1; }
            Shutdown(code);
            return;
        }

        string? blockPath = null;
        var blockAt = Array.IndexOf(args, "--block");
        if (blockAt >= 0 && blockAt + 1 < args.Length) blockPath = args[blockAt + 1];
        bool startHidden = args.Contains("--tray");

        _mutex = new Mutex(true, MutexName, out var first);
        if (!first)
        {
            // Another window is already running: hand over the request and wake it up.
            if (blockPath is not null)
            {
                var exe = ShortcutResolver.ToExe(blockPath);
                if (exe is not null)
                {
                    var resp = await ServiceClient.SendAsync(new Request { Cmd = "add", Path = exe.Value.Path, Name = exe.Value.Name, Blocked = true }, 20000);
                    if (!resp.Ok) BadgerMessage.Show(null, "Не получилось", resp.Error ?? "");
                }
            }
            try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }
            Shutdown();
            return;
        }

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        new Thread(() =>
        {
            while (_showEvent.WaitOne())
                Dispatcher.BeginInvoke(ShowMain);
        }) { IsBackground = true }.Start();

        _main = new MainWindow();
        _tray = new TrayIcon(this);
        _main.AppsChanged += apps => _tray.Update(apps);
        if (!startHidden) _main.Show();
        if (blockPath is not null)
        {
            _main.Show();
            await _main.AddProgramAsync(blockPath, null);
        }
        if (startHidden) await _main.RefreshAsync();
    }

    public void ShowMain()
    {
        if (_main is null) return;
        _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
        _ = _main.RefreshAsync();
    }

    public void ShowTrayHint() => _tray?.Balloon("Барсук остался в трее", "Окно спрятано, а запреты продолжают работать. Правый клик по барсуку покажет меню.");

    public async Task SendAndRefresh(Request req)
    {
        var resp = await ServiceClient.SendAsync(req);
        if (!resp.Ok) BadgerMessage.Show(_main, "Не получилось", resp.Error ?? "");
        if (_main is not null) await _main.RefreshAsync();
    }

    public void ExitUi()
    {
        _tray?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        base.OnExit(e);
    }
}

/// <summary>Tray icon: green-shield-like badger, red dot while something is blocked.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon = new();
    private readonly App _app;
    private readonly System.Drawing.Icon _normal;
    private readonly System.Drawing.Icon _active;
    private IReadOnlyList<AppDto> _apps = Array.Empty<AppDto>();

    public TrayIcon(App app)
    {
        _app = app;
        var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/badger.ico"))!.Stream;
        _normal = new System.Drawing.Icon(stream, 32, 32);
        _active = WithRedDot(_normal);
        _icon.Icon = _normal;
        _icon.Text = "Запрещатороинатор";
        _icon.Visible = true;
        _icon.DoubleClick += (_, _) => _app.ShowMain();
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) _app.ShowMain(); };
        _icon.ContextMenuStrip = new Forms.ContextMenuStrip();
        _icon.ContextMenuStrip.Opening += (_, _) => BuildMenu();
        BuildMenu();
    }

    private static System.Drawing.Icon WithRedDot(System.Drawing.Icon baseIcon)
    {
        using var bmp = baseIcon.ToBitmap();
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.FillEllipse(System.Drawing.Brushes.White, 17, 17, 15, 15);
            using var red = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(0xB4, 0x23, 0x18));
            g.FillEllipse(red, 19, 19, 11, 11);
        }
        return System.Drawing.Icon.FromHandle(bmp.GetHicon());
    }

    public void Update(IReadOnlyList<AppDto> apps)
    {
        _apps = apps;
        var blocked = apps.Count(a => a.EffectivelyBlocked);
        _icon.Icon = blocked > 0 ? _active : _normal;
        var text = blocked > 0 ? $"Запрещатороинатор: без интернета {blocked}" : "Запрещатороинатор: всё разрешено";
        _icon.Text = text.Length > 63 ? text[..63] : text;
    }

    private void BuildMenu()
    {
        var m = _icon.ContextMenuStrip!;
        m.Items.Clear();
        var blocked = _apps.Where(a => a.EffectivelyBlocked).ToList();
        m.Items.Add(new Forms.ToolStripMenuItem(blocked.Count == 0 ? "Сейчас никто не запрещён" : "Без интернета:") { Enabled = false });
        foreach (var a in blocked.Take(12))
            m.Items.Add(new Forms.ToolStripMenuItem("   " + a.Name) { Enabled = false });
        m.Items.Add(new Forms.ToolStripSeparator());
        m.Items.Add("Открыть Запрещатороинатор", null, (_, _) => _app.ShowMain());
        if (blocked.Count > 0)
        {
            m.Items.Add("Разрешить всем на 10 минут", null, async (_, _) => await _app.SendAndRefresh(new Request { Cmd = "allowAll", Seconds = 600 }));
            m.Items.Add("Отпустить всех", null, async (_, _) => await _app.SendAndRefresh(new Request { Cmd = "unblockAll" }));
        }
        m.Items.Add(new Forms.ToolStripSeparator());
        m.Items.Add("Закрыть окно (запреты останутся)", null, (_, _) => _app.ExitUi());
    }

    public void Balloon(string title, string text) => _icon.ShowBalloonTip(4000, title, text, Forms.ToolTipIcon.Info);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
