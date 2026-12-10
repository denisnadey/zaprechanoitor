using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Zapret.Core.Ipc;

namespace Zapret.App;

/// <summary>Renders every screen with sample data to PNG files (CI artifact, design review).</summary>
public static class Screens
{
    public static async Task RenderAllAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var demo = new List<AppDto>
        {
            new() { Id = "a", Name = "Мессенджер", ExePath = @"C:\demo\messenger.exe", Blocked = true, EffectivelyBlocked = true, BlockedAttempts = 128 },
            new() { Id = "b", Name = "Игровой лаунчер", ExePath = @"C:\demo\launcher.exe", Blocked = true, EffectivelyBlocked = true, BlockedAttempts = 2041, HelperCount = 3, SystemHelpersSeen = { "cmd.exe" },
                    Helpers = { @"C:\Games\Launcher\updater\patcher.exe", @"C:\Users\anna\AppData\Local\Overlay\overlay.exe", @"C:\Program Files\Anticheat\ac.exe" },
                    IndependentSeen = { @"C:\Program Files\Browser\browser.exe" } },
            new() { Id = "c", Name = "Фоторедактор", ExePath = @"C:\demo\photo.exe", Blocked = false, EffectivelyBlocked = false },
            new() { Id = "d", Name = "Музыкальный плеер", ExePath = @"C:\demo\music.exe", Blocked = true, EffectivelyBlocked = false, AllowUntilUtc = DateTime.UtcNow.AddMinutes(10) },
        };

        var main = new MainWindow { DemoMode = true, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
        main.Show();
        main.Apply(demo);
        await Settle();
        Save(main, Path.Combine(dir, "1-main.png"));

        main.Apply(new List<AppDto>());
        await Settle();
        Save(main, Path.Combine(dir, "2-main-empty.png"));

        var picker = new PickerWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
        picker.SetDemoData(
            new List<CatalogEntry> { new(@"C:\demo\browser.exe", "Браузер", true), new(@"C:\demo\messenger.exe", "Мессенджер", true), new(@"C:\demo\game.exe", "Игра про котиков", true) },
            new List<CatalogEntry> { new(@"C:\demo\a.exe", "Аудиоредактор", false), new(@"C:\demo\b.exe", "Бухгалтерия", false), new(@"C:\demo\c.exe", "Видеоплеер", false), new(@"C:\demo\d.exe", "Графический редактор", false), new(@"C:\demo\e.exe", "Почта", false), new(@"C:\demo\f.exe", "Торрент-клиент", false) });
        picker.Show();
        await Settle();
        Save(picker, Path.Combine(dir, "3-picker.png"));
        picker.Close();

        var running = new RunningDialog(demo[1]) { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
        running.Show();
        await Settle();
        Save(running, Path.Combine(dir, "4-running.png"));
        running.Close();

        var refuse = new BadgerDialog("Это часть Windows", Zapret.Core.Rules.PathPolicy.HumanMessage(Zapret.Core.Rules.ProtectionReason.PartOfWindows), "НЕЛЬЗЯ!")
        { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
        refuse.AddButton("Понятно", true, (Brush)Application.Current.FindResource("Rust"), refuse.Close);
        refuse.Show();
        await Settle();
        Save(refuse, Path.Combine(dir, "5-refuse.png"));
        refuse.Close();

        var helpers = new HelpersDialog(demo[1], _ => Task.FromResult(true)) { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
        helpers.Show();
        await Settle();
        Save(helpers, Path.Combine(dir, "7-helpers.png"));
        helpers.Close();

        main.Close();
    }

    private static async Task Settle()
    {
        for (int i = 0; i < 5; i++)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(150);
        }
    }

    private static void Save(Window w, string path)
    {
        var visual = (FrameworkElement)w.Content;
        var dpi = VisualTreeHelper.GetDpi(visual);
        int width = (int)Math.Ceiling(visual.ActualWidth * dpi.DpiScaleX);
        int height = (int)Math.Ceiling(visual.ActualHeight * dpi.DpiScaleY);
        var rtb = new RenderTargetBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen())
            dc.DrawRectangle(w.Background, null, new Rect(0, 0, visual.ActualWidth, visual.ActualHeight));
        rtb.Render(bg);
        rtb.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
