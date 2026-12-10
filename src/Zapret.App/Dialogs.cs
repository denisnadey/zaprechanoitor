using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Zapret.Core.Ipc;

namespace Zapret.App;

/// <summary>Hand-drawn dialog: guard badger with a sign on the left, words and big buttons on the right.</summary>
public class BadgerDialog : Window
{
    protected readonly StackPanel ButtonsPanel = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
    protected readonly StackPanel Body = new();

    public BadgerDialog(string title, string text, string sign)
    {
        Title = title;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = R("Paper");
        FontFamily = (FontFamily)Application.Current.FindResource("BodyFont");
        Foreground = R("Ink");
        UseLayoutRounding = true;

        var grid = new Grid { Margin = new Thickness(24, 20, 24, 22) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var guard = new ContentControl
        {
            Template = (ControlTemplate)Application.Current.FindResource("GuardBadgerTemplate"),
            Tag = sign,
            Width = 120,
            Height = 128,
            Focusable = false,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 4, 18, 0),
        };
        grid.Children.Add(guard);

        Body.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = (FontFamily)Application.Current.FindResource("HandFont"),
            FontWeight = FontWeights.Bold,
            FontSize = 36,
            TextWrapping = TextWrapping.Wrap,
        });
        Body.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = R("InkSoft"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
        });
        Body.Children.Add(ButtonsPanel);
        Grid.SetColumn(Body, 1);
        grid.Children.Add(Body);

        var pattern = new BadgerPattern { Opacity = 0.12 };
        var root = new Grid();
        root.Children.Add(pattern);
        root.Children.Add(grid);
        Content = new Border { BorderBrush = R("Ink"), BorderThickness = new Thickness(3), Child = root };
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    protected static Brush R(string key) => (Brush)Application.Current.FindResource(key);

    public Button AddButton(string text, bool primary, Brush? bg, Action onClick)
    {
        var b = new Button
        {
            Content = text,
            Style = (Style)Application.Current.FindResource(primary ? "InkButton" : "PaperButton"),
            Margin = new Thickness(10, 0, 0, 0),
            MinWidth = 120,
        };
        if (bg is not null) b.Background = bg;
        b.Click += (_, _) => onClick();
        ButtonsPanel.Children.Add(b);
        if (primary) Loaded += (_, _) => b.Focus();
        return b;
    }
}

public static class BadgerMessage
{
    public static void Show(Window? owner, string title, string text)
    {
        var d = new BadgerDialog(title, text, "НЕЛЬЗЯ!");
        Place(d, owner);
        d.AddButton("Понятно", true, (Brush)Application.Current.FindResource("Rust"), d.Close);
        d.ShowDialog();
    }

    public static bool Confirm(Window? owner, string title, string text, string yes, string no)
    {
        var d = new ConfirmDialog(title, text, yes, no);
        Place(d, owner);
        d.ShowDialog();
        return d.Yes;
    }

    private static void Place(Window d, Window? owner)
    {
        if (owner is { IsVisible: true }) d.Owner = owner;
        else d.WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }
}

public sealed class ConfirmDialog : BadgerDialog
{
    public bool Yes { get; private set; }

    public ConfirmDialog(string title, string text, string yes, string no) : base(title, text, "ТОЧНО?")
    {
        AddButton(no, false, null, Close);
        AddButton(yes, true, R("Red"), () => { Yes = true; Close(); });
    }
}

/// <summary>"The program is already open" question.</summary>
public sealed class RunningDialog : BadgerDialog
{
    public enum Result { Later, CutNow, Restart }
    public Result Choice { get; private set; } = Result.Later;

    public RunningDialog(AppDto app) : base(
        "Программа уже открыта",
        $"«{app.Name}» сейчас работает. Новые соединения барсук уже не пускает, а старые ещё живы. Оборвать их сразу или перезапустить программу?" +
        (app.HelperCount > 0 ? $"\n\nПод запрет попали и помощники: {app.HelperCount}." : ""),
        "СТОП!")
    {
        AddButton("Потом", false, null, Close);
        AddButton("Перезапустить программу", false, null, () => { Choice = Result.Restart; Close(); });
        AddButton("Оборвать сейчас", true, R("Red"), () => { Choice = Result.CutNow; Close(); });
        Width = 640;
    }
}
