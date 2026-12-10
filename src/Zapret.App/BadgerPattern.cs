using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Zapret.App;

/// <summary>
/// The background of many semi-transparent badger heads and hearts (as in the mockups).
/// Positions are deterministic, so the pattern doesn't jump when the window repaints.
/// </summary>
public sealed class BadgerPattern : Canvas
{
    public static readonly DependencyProperty DensityProperty =
        DependencyProperty.Register(nameof(Density), typeof(double), typeof(BadgerPattern),
            new FrameworkPropertyMetadata(1.0, (d, _) => ((BadgerPattern)d).Rebuild()));

    public double Density
    {
        get => (double)GetValue(DensityProperty);
        set => SetValue(DensityProperty, value);
    }

    private Size _builtFor;

    public BadgerPattern()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        Opacity = 0.22;
        SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width > _builtFor.Width + 60 || e.NewSize.Height > _builtFor.Height + 60 || Children.Count == 0)
                Rebuild();
        };
    }

    private void Rebuild()
    {
        Children.Clear();
        var w = Math.Max(ActualWidth, 900) + 120;
        var h = Math.Max(ActualHeight, 640) + 120;
        _builtFor = new Size(w - 120, h - 120);
        var head = (ImageSource)Application.Current.FindResource("BadgerHead");
        var heart = (Geometry)Application.Current.FindResource("HeartGeometry");
        var heartFill = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x9E));
        var ink = new SolidColorBrush(Color.FromRgb(0x3B, 0x2F, 0x2A));
        heartFill.Freeze();
        ink.Freeze();

        double stepX = 115 / Math.Max(0.4, Density), stepY = 110 / Math.Max(0.4, Density);
        int cols = (int)(w / stepX) + 1, rows = (int)(h / stepY) + 1;
        int i = 0;
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++, i++)
            {
                double size = 50 + (i * 29) % 26;
                var img = new Image
                {
                    Source = head,
                    Width = size,
                    Height = size,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = new RotateTransform(((i * 47) % 50) - 25),
                };
                SetLeft(img, c * stepX + (r % 2 == 1 ? stepX / 2 : 0) - 20 + (i * 37) % 23);
                SetTop(img, r * stepY - 10 + (i * 53) % 19);
                Children.Add(img);

                if (i % 2 == 0)
                {
                    var p = new Path
                    {
                        Data = heart,
                        Fill = heartFill,
                        Stroke = ink,
                        StrokeThickness = 1.5,
                        Width = 16,
                        Height = 16,
                        Stretch = Stretch.Uniform,
                    };
                    SetLeft(p, c * stepX + (r % 2 == 1 ? 0 : stepX / 2) + 30);
                    SetTop(p, r * stepY + 70);
                    Children.Add(p);
                }
            }
        }
    }
}
