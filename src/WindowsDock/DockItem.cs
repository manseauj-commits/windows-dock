using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using WindowsDock.Interop;

namespace WindowsDock;

internal enum DockItemKind { App, RecycleBin }

internal sealed class DockItem
{
    private static int _nextSeq;

    public DockItem(string key, string name, string launchPath, string? matchKey, string iconPath, bool pinned,
        DockItemKind kind = DockItemKind.App)
    {
        Key = key;
        Name = name;
        LaunchPath = launchPath;
        MatchKey = matchKey;
        IsPinned = pinned;
        Kind = kind;
        Seq = ++_nextSeq;
        Icon = ShellIcons.Get(iconPath);
    }

    public string Key { get; }
    public string Name { get; }
    public string LaunchPath { get; }
    /// <summary>Executable file name (e.g. "msedge.exe") used to match running windows.</summary>
    public string? MatchKey { get; }
    public bool IsPinned { get; }
    public DockItemKind Kind { get; }
    /// <summary>Creation order, used to keep running (unpinned) apps in a stable order.</summary>
    public int Seq { get; }
    public ImageSource? Icon { get; }

    /// <summary>The app's windows, topmost first.</summary>
    public List<AppWindow> Windows { get; set; } = new();
    public bool IsRunning => Windows.Count > 0;

    public DockItemView? View { get; set; }

    /// <summary>The config entry this item came from, for pinned items.</summary>
    public PinnedApp? Source { get; init; }
}

/// <summary>One icon in the dock: the image, the running dot and the magnification state.</summary>
internal sealed class DockItemView : Grid
{
    public const double DotArea = 8;

    private readonly Image _image = new()
    {
        Stretch = Stretch.Uniform,
        VerticalAlignment = VerticalAlignment.Top,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    private readonly Ellipse _dot = new()
    {
        Width = 4,
        Height = 4,
        Fill = new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)),
        VerticalAlignment = VerticalAlignment.Bottom,
        HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(0, 0, 0, 1),
    };

    private readonly TranslateTransform _bounce = new();

    public DockItemView(DockItem item)
    {
        Item = item;
        Background = Brushes.Transparent; // hit-testable across the whole cell
        _image.RenderTransform = _bounce;
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        _image.Source = item.Icon;
        Children.Add(_image);
        Children.Add(_dot);
        UpdateState();
    }

    public DockItem Item { get; }
    public double Scale { get; set; } = 1;
    public double TargetScale { get; set; } = 1;

    public void UpdateState() =>
        _dot.Visibility = Item.IsRunning ? Visibility.Visible : Visibility.Hidden;

    private DockEdge? _edge;

    /// <summary>
    /// Size the cell: along the dock it is icon + gap, across it is icon + dot area.
    /// The icon sits away from the screen edge and the running dot toward it.
    /// </summary>
    public void ApplySize(double baseSize, double gap, DockEdge edge)
    {
        double size = baseSize * Scale;
        _image.Width = _image.Height = size;
        bool horizontal = edge is DockEdge.Bottom or DockEdge.Top;
        Width = horizontal ? size + gap : size + DotArea;
        Height = horizontal ? size + DotArea : size + gap;
        if (_edge != edge)
        {
            _edge = edge;
            Align(edge);
        }
    }

    private void Align(DockEdge edge)
    {
        var (cell, image, dot, dotMargin) = edge switch
        {
            DockEdge.Top => ((HorizontalAlignment.Center, VerticalAlignment.Top),
                (HorizontalAlignment.Center, VerticalAlignment.Bottom),
                (HorizontalAlignment.Center, VerticalAlignment.Top), new Thickness(0, 1, 0, 0)),
            DockEdge.Left => ((HorizontalAlignment.Left, VerticalAlignment.Center),
                (HorizontalAlignment.Right, VerticalAlignment.Center),
                (HorizontalAlignment.Left, VerticalAlignment.Center), new Thickness(1, 0, 0, 0)),
            DockEdge.Right => ((HorizontalAlignment.Right, VerticalAlignment.Center),
                (HorizontalAlignment.Left, VerticalAlignment.Center),
                (HorizontalAlignment.Right, VerticalAlignment.Center), new Thickness(0, 0, 1, 0)),
            _ => ((HorizontalAlignment.Center, VerticalAlignment.Bottom),
                (HorizontalAlignment.Center, VerticalAlignment.Top),
                (HorizontalAlignment.Center, VerticalAlignment.Bottom), new Thickness(0, 0, 0, 1)),
        };
        (HorizontalAlignment, VerticalAlignment) = cell;
        (_image.HorizontalAlignment, _image.VerticalAlignment) = image;
        (_dot.HorizontalAlignment, _dot.VerticalAlignment) = dot;
        _dot.Margin = dotMargin;
    }

    /// <summary>Bounce away from the screen edge, as on launch.</summary>
    public void Bounce(double baseSize)
    {
        var (property, sign) = _edge switch
        {
            DockEdge.Top => (TranslateTransform.YProperty, 1),
            DockEdge.Left => (TranslateTransform.XProperty, 1),
            DockEdge.Right => (TranslateTransform.XProperty, -1),
            _ => (TranslateTransform.YProperty, -1),
        };
        var anim = new DoubleAnimation(0, sign * baseSize * 0.45, TimeSpan.FromMilliseconds(280))
        {
            AutoReverse = true,
            RepeatBehavior = new RepeatBehavior(3),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        };
        _bounce.BeginAnimation(property, anim);
    }
}
