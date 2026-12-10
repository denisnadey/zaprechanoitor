using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Zapret.Core.Ipc;
using Zapret.Core.Shell;
using Zapret.Core.Rules;

namespace Zapret.App;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<AppCardVm> _cards = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private bool _busy;
    private bool _trayHintShown;

    /// <summary>Set by the demo renderer to show sample data without a service.</summary>
    public bool DemoMode { get; set; }

    public event Action<IReadOnlyList<AppDto>>? AppsChanged;

    public MainWindow()
    {
        InitializeComponent();
        Cards.ItemsSource = _cards;
        _timer.Tick += async (_, _) => await RefreshAsync();
        Loaded += async (_, _) =>
        {
            if (DemoMode) return;
            await RefreshAsync();
            _timer.Start();
        };
        DragEnter += OnDragOver;
        DragOver += OnDragOver;
        DragLeave += (_, _) => DropZone.Tag = null;
        Drop += OnDrop;
    }

    // ------------------------------------------------------------------ data

    public async Task RefreshAsync()
    {
        if (_busy || DemoMode) return;
        _busy = true;
        try
        {
            var resp = await ServiceClient.SendAsync(new Request { Cmd = "list" }, 4000);
            if (!resp.Ok)
            {
                FooterText.Text = resp.Error ?? "Служба не отвечает.";
                FooterText.Foreground = (System.Windows.Media.Brush)FindResource("Red");
                return;
            }
            FooterText.Text = "Барсуки на посту. Запреты останутся и после перезагрузки.";
            FooterText.Foreground = (System.Windows.Media.Brush)FindResource("Ink");
            Apply(resp.Apps ?? new List<AppDto>());
        }
        finally
        {
            _busy = false;
        }
    }

    public void Apply(IReadOnlyList<AppDto> apps)
    {
        // update in place to avoid flicker; newest first like a stack of papers
        var ordered = apps.OrderByDescending(a => a.EffectivelyBlocked).ThenBy(a => a.Name).ToList();
        for (int i = _cards.Count - 1; i >= 0; i--)
            if (ordered.All(a => a.Id != _cards[i].Id)) _cards.RemoveAt(i);
        for (int i = 0; i < ordered.Count; i++)
        {
            var dto = ordered[i];
            var existing = _cards.FirstOrDefault(c => c.Id == dto.Id);
            if (existing is null)
            {
                _cards.Insert(Math.Min(i, _cards.Count), new AppCardVm(dto, i));
            }
            else
            {
                existing.Update(dto);
                var at = _cards.IndexOf(existing);
                if (at != i && i < _cards.Count) _cards.Move(at, i);
            }
        }
        var blocked = apps.Count(a => a.EffectivelyBlocked);
        Summary.Text = apps.Count == 0
            ? "Все гуляют по интернету. Барсук скучает."
            : blocked == 0
                ? "Сейчас все гуляют по интернету. Жми на кнопку у программы, чтобы запретить."
                : $"Сейчас под запретом: {blocked} из {apps.Count}. Жми на кнопку, чтобы передумать.";
        EmptyText.Visibility = apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AppsChanged?.Invoke(apps);
    }

    // ------------------------------------------------------------------ adding

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        DropZone.Tag = e.Effects == DragDropEffects.Copy ? "drag" : null;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        DropZone.Tag = null;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        foreach (var f in files.Take(10))
            await AddProgramAsync(f, null);
    }

    private async void Pick_Click(object sender, RoutedEventArgs e)
    {
        var picker = new PickerWindow { Owner = this };
        if (picker.ShowDialog() == true && picker.Selected is { } sel)
            await AddProgramAsync(sel.Path, sel.Name);
    }

    /// <summary>Main entry for "block this program": from drop, picker, Explorer menu.</summary>
    public async Task AddProgramAsync(string dropped, string? name)
    {
        var exe = ShortcutResolver.ToExe(dropped);
        if (exe is null)
        {
            BadgerMessage.Show(this, "Барсук не понял ярлык", "Этот ярлык ведёт не на программу. Попробуй перетащить сам .exe файл или выбери программу из списка.");
            return;
        }
        var resp = await ServiceClient.SendAsync(new Request { Cmd = "add", Path = exe.Value.Path, Name = name ?? exe.Value.Name, Blocked = true }, 20000);
        if (!resp.Ok)
        {
            var title = resp.ErrorCode switch
            {
                nameof(ProtectionReason.PartOfWindows) => "Это часть Windows",
                nameof(ProtectionReason.Zapretoinator) => "Это же я!",
                nameof(ProtectionReason.NotAnExe) => "Это не программа",
                nameof(ProtectionReason.NotFound) => "Файл не найден",
                _ => "Не получилось",
            };
            BadgerMessage.Show(this, title, resp.Error ?? "");
            return;
        }
        await RefreshAsync();
        if (resp.App is { RunningProcesses: > 0 } app) AskAboutRunning(app);
    }

    private void AskAboutRunning(AppDto app)
    {
        var dlg = new RunningDialog(app) { Owner = this };
        dlg.ShowDialog();
        switch (dlg.Choice)
        {
            case RunningDialog.Result.CutNow:
                _ = ServiceClient.SendAsync(new Request { Cmd = "kill", Id = app.Id });
                break;
            case RunningDialog.Result.Restart:
                try { ProgramCatalog.Restart(app.ExePath); }
                catch (Exception ex) { BadgerMessage.Show(this, "Не получилось перезапустить", ex.Message); }
                break;
        }
    }

    // ------------------------------------------------------------------ card actions

    private async void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not AppCardVm card || DemoMode) return;
        var block = !card.Blocked;
        var resp = await ServiceClient.SendAsync(new Request { Cmd = "set", Id = card.Id, Blocked = block });
        if (!resp.Ok)
        {
            BadgerMessage.Show(this, "Не получилось", resp.Error ?? "");
            return;
        }
        await RefreshAsync();
        if (block && resp.App is { RunningProcesses: > 0 } app) AskAboutRunning(app);
    }

    private async void Allow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not AppCardVm card || DemoMode) return;
        var seconds = card.TemporarilyAllowed ? 0 : 600;
        await ServiceClient.SendAsync(new Request { Cmd = "allow", Id = card.Id, Seconds = seconds });
        await RefreshAsync();
    }

    private async void Helpers_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not AppCardVm card || DemoMode) return;
        var dlg = new HelpersDialog(card.Dto, async helper =>
        {
            var resp = await ServiceClient.SendAsync(new Request { Cmd = "releaseHelper", Id = card.Id, Name = helper });
            return resp.Ok;
        }) { Owner = this };
        dlg.ShowDialog();
        await RefreshAsync();
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not AppCardVm card || DemoMode) return;
        if (!BadgerMessage.Confirm(this, "Убрать из списка?", $"«{card.Name}» снова сможет ходить в интернет, и карточка исчезнет.", "Убрать", "Оставить"))
            return;
        await ServiceClient.SendAsync(new Request { Cmd = "remove", Id = card.Id });
        await RefreshAsync();
    }

    private async void ReleaseAll_Click(object sender, RoutedEventArgs e)
    {
        if (DemoMode) return;
        if (!BadgerMessage.Confirm(this, "Отпустить всех?", "Все программы из списка снова получат интернет. Список останется, запретить можно той же кнопкой.", "Отпустить всех", "Не надо"))
            return;
        await ServiceClient.SendAsync(new Request { Cmd = "unblockAll" });
        await RefreshAsync();
    }

    // ------------------------------------------------------------------ chrome

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        if (!_trayHintShown)
        {
            _trayHintShown = true;
            (Application.Current as App)?.ShowTrayHint();
        }
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        Frame.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
    }
}
