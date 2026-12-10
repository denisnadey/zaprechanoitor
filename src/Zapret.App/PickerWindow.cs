using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Zapret.App;

/// <summary>"Choose a program": search box, tiles of open and installed programs, manual file pick.</summary>
public sealed class PickerWindow : Window
{
    public (string Path, string? Name)? Selected { get; private set; }

    private readonly TextBox _search = new();
    private readonly WrapPanel _runningPanel = new();
    private readonly WrapPanel _installedPanel = new();
    private readonly TextBlock _runningHeader;
    private readonly TextBlock _installedHeader;
    private List<CatalogEntry> _running = new();
    private List<CatalogEntry> _installed = new();

    private static Brush R(string key) => (Brush)Application.Current.FindResource(key);
    private static FontFamily Hand => (FontFamily)Application.Current.FindResource("HandFont");

    public PickerWindow()
    {
        Title = "Кого запрещаем?";
        Width = 820;
        Height = 620;
        MinWidth = 600;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = R("Paper");
        Foreground = R("Ink");
        FontFamily = (FontFamily)Application.Current.FindResource("BodyFont");
        UseLayoutRounding = true;

        var root = new Grid();
        root.Children.Add(new BadgerPattern { Opacity = 0.14 });
        var layout = new Grid { Margin = new Thickness(26, 16, 26, 18) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        layout.Children.Add(new TextBlock { Text = "Кого запрещаем?", FontFamily = Hand, FontWeight = FontWeights.Bold, FontSize = 42 });

        // search box with placeholder
        var searchGrid = new Grid { Margin = new Thickness(0, 8, 0, 10) };
        var placeholder = new TextBlock
        {
            Text = "Начни писать название…",
            Foreground = R("InkSoft"),
            FontSize = 17,
            Margin = new Thickness(18, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Opacity = 0.7,
        };
        _search.FontSize = 17;
        _search.FontWeight = FontWeights.SemiBold;
        _search.Padding = new Thickness(14, 8, 14, 8);
        _search.Background = Brushes.Transparent;
        _search.BorderThickness = new Thickness(0);
        _search.MinHeight = 46;
        _search.VerticalContentAlignment = VerticalAlignment.Center;
        _search.TextChanged += (_, _) =>
        {
            placeholder.Visibility = string.IsNullOrEmpty(_search.Text) ? Visibility.Visible : Visibility.Collapsed;
            Fill();
        };
        System.Windows.Automation.AutomationProperties.SetName(_search, "Поиск программы");
        searchGrid.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(18, 14, 20, 16),
            BorderBrush = R("Ink"),
            BorderThickness = new Thickness(2.5),
            Background = R("PaperLight"),
            Child = _search,
        });
        searchGrid.Children.Add(placeholder);
        Grid.SetRow(searchGrid, 1);
        layout.Children.Add(searchGrid);

        var lists = new StackPanel();
        _runningHeader = Header("Открыты сейчас");
        _installedHeader = Header("Все установленные");
        lists.Children.Add(_runningHeader);
        lists.Children.Add(_runningPanel);
        lists.Children.Add(_installedHeader);
        lists.Children.Add(_installedPanel);
        lists.Children.Add(new TextBlock { Text = "Барсук ищет программы…", Name = "Loading", Margin = new Thickness(0, 10, 0, 0), FontWeight = FontWeights.Bold, Foreground = R("InkSoft") });
        var scroll = new ScrollViewer { Content = lists, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        Grid.SetRow(scroll, 2);
        layout.Children.Add(scroll);

        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var manual = new Button { Content = "Выбрать файл вручную…", Style = (Style)Application.Current.FindResource("PaperButton") };
        manual.Click += (_, _) => PickFile();
        var cancel = new Button { Content = "Отмена", Style = (Style)Application.Current.FindResource("PaperButton"), Margin = new Thickness(10, 0, 0, 0) };
        cancel.Click += (_, _) => Close();
        bottom.Children.Add(manual);
        bottom.Children.Add(cancel);
        Grid.SetRow(bottom, 3);
        layout.Children.Add(bottom);

        root.Children.Add(layout);
        Content = new Border { BorderBrush = R("Ink"), BorderThickness = new Thickness(2), Child = root };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Loaded += async (_, _) =>
        {
            _search.Focus();
            if (_running.Count == 0 && _installed.Count == 0) await LoadAsync();
        };
    }

    /// <summary>Used by the screenshot renderer.</summary>
    public void SetDemoData(List<CatalogEntry> running, List<CatalogEntry> installed)
    {
        _running = running;
        _installed = installed;
        Fill();
    }

    private async Task LoadAsync()
    {
        var (running, installed) = await Task.Run(() => (ProgramCatalog.Running(), ProgramCatalog.Installed()));
        _running = running;
        _installed = installed.Where(i => running.All(r => !string.Equals(r.Path, i.Path, StringComparison.OrdinalIgnoreCase))).ToList();
        Fill();
    }

    private static TextBlock Header(string text) => new()
    {
        Text = text,
        FontFamily = Hand,
        FontWeight = FontWeights.Bold,
        FontSize = 28,
        Margin = new Thickness(0, 6, 0, 4),
    };

    private void Fill()
    {
        var q = _search.Text.Trim();
        bool Match(CatalogEntry e) => q.Length == 0 || e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                      System.IO.Path.GetFileName(e.Path).Contains(q, StringComparison.OrdinalIgnoreCase);
        FillPanel(_runningPanel, _running.Where(Match));
        FillPanel(_installedPanel, _installed.Where(Match));
        _runningHeader.Visibility = _runningPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _installedHeader.Visibility = _installedPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var child in ((StackPanel)_runningPanel.Parent).Children.OfType<TextBlock>())
            if (child.Name == "Loading")
                child.Text = _running.Count + _installed.Count == 0 ? "Барсук ищет программы…"
                    : _runningPanel.Children.Count + _installedPanel.Children.Count == 0 ? "Ничего не нашлось. Попробуй другое слово или выбери файл вручную." : "";
    }

    private void FillPanel(WrapPanel panel, IEnumerable<CatalogEntry> items)
    {
        panel.Children.Clear();
        int i = 0;
        foreach (var e in items.Take(200))
        {
            var tile = MakeTile(e, i++);
            panel.Children.Add(tile);
        }
    }

    private Button MakeTile(CatalogEntry e, int index)
    {
        var icon = Icons.For(e.Path);
        var stack = new StackPanel { Width = 118 };
        var iconBox = new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(14, 10, 14, 10),
            BorderBrush = R("Ink"),
            BorderThickness = new Thickness(2.5),
            Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xFD, 0xF8)),
            Child = icon is null
                ? new TextBlock { Text = e.Name[..1].ToUpperInvariant(), FontFamily = Hand, FontWeight = FontWeights.Bold, FontSize = 28, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                : new Image { Source = icon, Width = 32, Height = 32 },
        };
        stack.Children.Add(iconBox);
        stack.Children.Add(new TextBlock
        {
            Text = e.Name,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 38,
            TextAlignment = TextAlignment.Center,
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 6, 0, 0),
        });
        var face = new Border
        {
            Background = R("PaperLight"),
            BorderBrush = R("Ink"),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(16, 12, 18, 14),
            Padding = new Thickness(6, 10, 6, 8),
            Child = stack,
        };
        var btn = new Button
        {
            Content = face,
            Margin = new Thickness(0, 0, 12, 12),
            Cursor = Cursors.Hand,
            ToolTip = e.Path,
            Template = TileTemplate(),
            RenderTransform = new RotateTransform(index % 3 == 0 ? -1 : index % 3 == 1 ? 0.8 : -0.4),
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        System.Windows.Automation.AutomationProperties.SetName(btn, "Запретить интернет: " + e.Name);
        btn.Click += (_, _) =>
        {
            Selected = (e.Path, e.Name);
            DialogResult = true;
        };
        return btn;
    }

    private static ControlTemplate TileTemplate()
    {
        var t = new ControlTemplate(typeof(Button));
        var grid = new FrameworkElementFactory(typeof(Grid));
        var shadow = new FrameworkElementFactory(typeof(Border));
        shadow.SetValue(Border.BackgroundProperty, R("Ink"));
        shadow.SetValue(Border.CornerRadiusProperty, new CornerRadius(16, 12, 18, 14));
        shadow.SetValue(MarginProperty, new Thickness(3, 3, -3, -3));
        grid.AppendChild(shadow);
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        grid.AppendChild(cp);
        t.VisualTree = grid;
        return t;
    }

    private void PickFile()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Какую программу запретить?",
            Filter = "Программы и ярлыки (*.exe;*.lnk)|*.exe;*.lnk",
            DereferenceLinks = false,
        };
        if (dlg.ShowDialog(this) == true)
        {
            Selected = (dlg.FileName, null);
            DialogResult = true;
        }
    }
}
