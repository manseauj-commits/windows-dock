using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using WindowsDock.Interop;
using Path = System.IO.Path;

namespace WindowsDock;

public partial class MainWindow : Window
{
    private const double Gap = 6;              // space between icons, along the dock
    private const double Pad = 8;              // space between the bar's ends and the first/last icon
    private const double SeparatorWidth = 13;  // 1px line + margins, along the dock
    private const double MagnifyRange = 3.0;   // how many icon widths the magnification reaches
    private const double EdgeMargin = 6;       // gap between the bar and the screen edge
    private const double LabelSpace = 44;      // room for the label above/below a horizontal dock
    private const double SideLabelSpace = 240; // room for the label beside a vertical dock
    private const double TriggerThickness = 3; // auto-hide reveal strip
    private const double DragThreshold = 6;
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "WindowsDock";

    private static readonly Brush HoverCatcher = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
    private static readonly Brush GearBrush = new SolidColorBrush(Color.FromArgb(0xA0, 255, 255, 255));

    private DockConfig _config = DockConfig.Load();
    private readonly Dictionary<string, DockItem> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _hideTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly TranslateTransform _slide = new();
    private readonly Border _gear;
    private readonly TextBlock _gearGlyph;
    private SettingsWindow? _settings;
    private string _structure = "";
    private Native.RECT _lastRect;
    private bool _hovering;
    private bool _animating;
    private bool _shown = true;
    private bool _menuOpen;
    private double _mouseAlong;
    private TimeSpan _lastFrame;

    // press / drag state
    private DockItemView? _pressView;
    private Point _pressPoint;
    private bool _dragging;
    private bool _removeMode;

    public MainWindow()
    {
        InitializeComponent();

        (_gear, _gearGlyph) = BuildGear();
        DockArea.RenderTransform = _slide;

        SourceInitialized += (_, _) => MakeToolWindow();
        Loaded += (_, _) => ApplySettings();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(() => PositionWindow(force: true));

        _poll.Tick += (_, _) => { PositionWindow(); Refresh(); };
        _poll.Start();
        _hideTimer.Tick += (_, _) => { _hideTimer.Stop(); TryHide(); };
        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(() => PositionWindow(force: true));

        DockArea.MouseMove += OnDockMouseMove;
        DockArea.MouseLeave += (_, _) => { if (_pressView is null) SetHover(false); };
        DockArea.MouseLeftButtonUp += (_, e) =>
        {
            if (_pressView is null) return;
            OnPressRelease(e.GetPosition(Root));
            e.Handled = true;
        };
        DockArea.LostMouseCapture += (_, _) => OnPressLost();
        DockArea.AllowDrop = true;
        DockArea.DragOver += OnDragOver;
        DockArea.Drop += OnDrop;
        DockArea.SizeChanged += (_, _) => SizeTrigger();
        Bar.MouseRightButtonUp += (_, e) => { OpenMenu(BuildDockMenu(), Bar); e.Handled = true; };

        Trigger.MouseEnter += (_, _) => SetShown(true);
        Trigger.DragEnter += (_, _) => SetShown(true);
        Trigger.MouseLeave += (_, _) => ScheduleHide();
    }

    internal DockConfig Config => _config;

    /// <summary>Re-read every setting: layout, placement, items and auto-hide.</summary>
    internal void ApplySettings()
    {
        _structure = "";
        Refresh();
        ApplyLayout();
        if (_config.AutoHide) ScheduleHide();
        else SetShown(true);
    }

    // ---------------------------------------------------------------- window setup

    /// <summary>Hide from Alt+Tab and never take focus away from the app being used.</summary>
    private void MakeToolWindow()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
        ex |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
        Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));
    }

    private double BarThickness => _config.IconSize + DockItemView.DotArea + 8;

    /// <summary>Arrange the bar, icons and reveal strip for the configured screen edge.</summary>
    private void ApplyLayout()
    {
        var edge = _config.Position;
        bool h = _config.IsHorizontal;

        Items.Orientation = h ? Orientation.Horizontal : Orientation.Vertical;
        (DockArea.HorizontalAlignment, DockArea.VerticalAlignment) = Anchor(edge, centered: true);
        DockArea.Margin = EdgeThickness(edge, EdgeMargin);

        (Bar.HorizontalAlignment, Bar.VerticalAlignment) = Anchor(edge, centered: false);
        Bar.Width = h ? double.NaN : BarThickness;
        Bar.Height = h ? BarThickness : double.NaN;

        (Items.HorizontalAlignment, Items.VerticalAlignment) = Anchor(edge, centered: true);
        Items.Margin = h
            ? new Thickness(Pad, edge == DockEdge.Top ? 2 : 0, Pad, edge == DockEdge.Bottom ? 2 : 0)
            : new Thickness(edge == DockEdge.Left ? 2 : 0, Pad, edge == DockEdge.Right ? 2 : 0, Pad);

        (Trigger.HorizontalAlignment, Trigger.VerticalAlignment) = Anchor(edge, centered: true);
        Trigger.Visibility = _config.AutoHide ? Visibility.Visible : Visibility.Collapsed;
        SizeTrigger();

        foreach (var child in Items.Children) StyleChild((UIElement)child);
        Label.Visibility = Visibility.Collapsed;

        PositionWindow(force: true);
        SetShown(_shown || !_config.AutoHide, animate: false);
    }

    /// <summary>Alignment that pins an element to the dock's screen edge.</summary>
    private static (HorizontalAlignment, VerticalAlignment) Anchor(DockEdge edge, bool centered) => edge switch
    {
        DockEdge.Top => (centered ? HorizontalAlignment.Center : HorizontalAlignment.Stretch, VerticalAlignment.Top),
        DockEdge.Left => (HorizontalAlignment.Left, centered ? VerticalAlignment.Center : VerticalAlignment.Stretch),
        DockEdge.Right => (HorizontalAlignment.Right, centered ? VerticalAlignment.Center : VerticalAlignment.Stretch),
        _ => (centered ? HorizontalAlignment.Center : HorizontalAlignment.Stretch, VerticalAlignment.Bottom),
    };

    private static Thickness EdgeThickness(DockEdge edge, double value) => edge switch
    {
        DockEdge.Top => new Thickness(0, value, 0, 0),
        DockEdge.Left => new Thickness(value, 0, 0, 0),
        DockEdge.Right => new Thickness(0, 0, value, 0),
        _ => new Thickness(0, 0, 0, value),
    };

    private void SizeTrigger()
    {
        bool h = _config.IsHorizontal;
        Trigger.Width = h ? Math.Max(DockArea.ActualWidth, 100) : TriggerThickness;
        Trigger.Height = h ? TriggerThickness : Math.Max(DockArea.ActualHeight, 100);
    }

    /// <summary>
    /// Place the window along the chosen edge of the chosen display's work area, thick enough
    /// for magnified icons and their label. Uses physical pixels so mixed-DPI setups work.
    /// </summary>
    private void PositionWindow(bool force = false)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        var monitor = Monitors.Find(_config.Display);
        var wa = monitor.Work;
        double across = _config.IconSize * _config.EffectiveMagnification + DockItemView.DotArea + 8 + EdgeMargin;
        across += _config.IsHorizontal ? LabelSpace : SideLabelSpace;
        int t = (int)Math.Ceiling(across * monitor.Scale);

        var rect = _config.Position switch
        {
            DockEdge.Top => new Native.RECT(wa.Left, wa.Top, wa.Right, wa.Top + t),
            DockEdge.Left => new Native.RECT(wa.Left, wa.Top, wa.Left + t, wa.Bottom),
            DockEdge.Right => new Native.RECT(wa.Right - t, wa.Top, wa.Right, wa.Bottom),
            _ => new Native.RECT(wa.Left, wa.Bottom - t, wa.Right, wa.Bottom),
        };
        if (!force && rect == _lastRect) return;
        _lastRect = rect;
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, rect.Left, rect.Top, rect.Width, rect.Height, Native.SWP_NOACTIVATE);
    }

    // ---------------------------------------------------------------- items

    /// <summary>Sync the dock with the config and the windows currently open.</summary>
    private void Refresh()
    {
        if (_dragging) return; // don't rebuild under the user's drag

        List<AppWindow> windows;
        try { windows = WindowTracker.Snapshot(); }
        catch { windows = new(); }

        var groups = windows
            .Where(w => w.ExePath is not null)
            .GroupBy(w => Path.GetFileName(w.ExePath!), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var pinned = new List<DockItem>();
        foreach (var app in _config.Pinned)
        {
            var item = GetOrCreate("pin:" + app.Path, () =>
                new DockItem("pin:" + app.Path, app.Name, app.Path, MatchKeyFor(app), app.Exe ?? app.Path, pinned: true)
                {
                    Source = app,
                });
            item.Windows = item.MatchKey is not null && groups.Remove(item.MatchKey, out var ws) ? ws : new();
            pinned.Add(item);
        }

        var running = new List<DockItem>();
        if (_config.ShowRunningApps)
        {
            foreach (var (exeName, ws) in groups)
            {
                if (IgnoredProcesses.Contains(exeName)) continue;
                string exePath = ws[0].ExePath!;
                var item = GetOrCreate("run:" + exeName, () =>
                    new DockItem("run:" + exeName, PinnedApp.DescribeExe(exePath), exePath, exeName, exePath, pinned: false));
                item.Windows = ws;
                running.Add(item);
            }
            running.Sort((a, b) => a.Seq.CompareTo(b.Seq));
        }

        DockItem? bin = null;
        if (_config.ShowRecycleBin)
            bin = GetOrCreate("bin", () => new DockItem("bin", "Recycle Bin", "shell:RecycleBinFolder", null,
                ShellIcons.RecycleBin, pinned: false, DockItemKind.RecycleBin));

        var all = pinned.Concat(running).Append(bin).OfType<DockItem>().ToList();

        // Forget items that are gone (closed apps, unpinned entries).
        var keep = all.Select(i => i.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var key in _items.Keys.Where(k => !keep.Contains(k)).ToList()) _items.Remove(key);

        string structure = string.Join("|", pinned.Select(i => i.Key)) + "#" +
                           string.Join("|", running.Select(i => i.Key)) + "#" + bin?.Key;
        if (structure != _structure)
        {
            _structure = structure;
            Rebuild(pinned, running, bin);
        }

        foreach (var item in all) item.View?.UpdateState();
    }

    private static readonly HashSet<string> IgnoredProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        // UWP host and shell surfaces: they do not map cleanly to one app.
        "ApplicationFrameHost.exe", "TextInputHost.exe", "ShellExperienceHost.exe",
        "StartMenuExperienceHost.exe", "SearchHost.exe", "LockApp.exe",
    };

    private static string? MatchKeyFor(PinnedApp app)
    {
        if (app.Exe is not null) return Path.GetFileName(app.Exe);
        return app.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetFileName(app.Path) : null;
    }

    private DockItem GetOrCreate(string key, Func<DockItem> create)
    {
        if (!_items.TryGetValue(key, out var item)) _items[key] = item = create();
        return item;
    }

    private void Rebuild(List<DockItem> pinned, List<DockItem> running, DockItem? bin)
    {
        Items.Children.Clear();
        foreach (var item in pinned) Items.Children.Add(ViewFor(item));
        if (running.Count > 0)
        {
            Items.Children.Add(NewSeparator());
            foreach (var item in running) Items.Children.Add(ViewFor(item));
        }
        if (bin is not null)
        {
            Items.Children.Add(NewSeparator());
            Items.Children.Add(ViewFor(bin));
        }
        Items.Children.Add(_gear);
        StyleChild(_gear);
        if (_hovering) UpdateTargets();
        StartAnimation();
    }

    private DockItemView ViewFor(DockItem item)
    {
        if (item.View is not null) return item.View;

        var view = new DockItemView(item);
        view.ApplySize(_config.IconSize, Gap, _config.Position);
        view.MouseLeftButtonDown += (_, e) =>
        {
            // Capture on DockArea, not the view: the view gets moved within Items while
            // dragging, and leaving the visual tree would drop its capture.
            _pressView = view;
            _pressPoint = e.GetPosition(Root);
            DockArea.CaptureMouse();
            e.Handled = true;
        };
        view.MouseUp += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle) { OnItemClick(item, newInstance: true); e.Handled = true; }
        };
        view.MouseRightButtonUp += (_, e) => { OpenMenu(BuildItemMenu(item), view); e.Handled = true; };
        item.View = view;
        return view;
    }

    private Rectangle NewSeparator()
    {
        var sep = new Rectangle { Fill = new SolidColorBrush(Color.FromArgb(0x60, 255, 255, 255)) };
        StyleChild(sep);
        return sep;
    }

    private double GearSize => Math.Max(16, Math.Round(_config.IconSize * 0.4));

    private (Border, TextBlock) BuildGear()
    {
        var glyph = new TextBlock
        {
            Text = "\uE713",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            Foreground = GearBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var gear = new Border { Background = Brushes.Transparent, Child = glyph, Cursor = Cursors.Hand };
        gear.MouseEnter += (_, _) => glyph.Foreground = Brushes.White;
        gear.MouseLeave += (_, _) => glyph.Foreground = GearBrush;
        gear.MouseLeftButtonDown += (_, e) => e.Handled = true;
        gear.MouseLeftButtonUp += (_, e) => { OpenSettings(); e.Handled = true; };
        gear.MouseRightButtonUp += (_, e) => { OpenMenu(BuildDockMenu(), gear); e.Handled = true; };
        return (gear, glyph);
    }

    /// <summary>Size and align a dock child (icon, separator or gear) for the current edge.</summary>
    private void StyleChild(UIElement child)
    {
        var edge = _config.Position;
        bool h = _config.IsHorizontal;
        switch (child)
        {
            case DockItemView view:
                view.ApplySize(_config.IconSize, Gap, edge);
                break;

            case Rectangle sep:
            {
                double len = _config.IconSize * 0.7;
                CenterInBar(sep, len, (SeparatorWidth - 1) / 2);
                sep.Width = h ? 1 : len;
                sep.Height = h ? len : 1;
                break;
            }

            case Border gear when gear == _gear:
            {
                double size = GearSize;
                CenterInBar(gear, size, 4);
                gear.Width = gear.Height = size;
                _gearGlyph.FontSize = size * 0.8;
                break;
            }
        }
    }

    /// <summary>Centre an element of the given cross size in the bar, with margins along the dock.</summary>
    private void CenterInBar(FrameworkElement el, double crossSize, double along)
    {
        var edge = _config.Position;
        double off = (BarThickness - crossSize) / 2 - 2; // Items already sits 2px off the edge
        (el.HorizontalAlignment, el.VerticalAlignment) = Anchor(edge, centered: true);
        el.Margin = edge switch
        {
            DockEdge.Top => new Thickness(along, off, along, 0),
            DockEdge.Left => new Thickness(off, along, 0, along),
            DockEdge.Right => new Thickness(0, along, off, along),
            _ => new Thickness(along, 0, along, off),
        };
    }

    /// <summary>Resting (unmagnified) length of a child along the dock.</summary>
    private double BaseAlong(UIElement child) => child switch
    {
        DockItemView => _config.IconSize + Gap,
        Rectangle => SeparatorWidth,
        _ => GearSize + 8,
    };

    private double Along(Point p) => _config.IsHorizontal ? p.X : p.Y;

    private double CenterAlong(FrameworkElement el) =>
        Along(el.TranslatePoint(new Point(el.ActualWidth / 2, el.ActualHeight / 2), Root));

    private double SizeAlong(FrameworkElement el) => _config.IsHorizontal ? el.ActualWidth : el.ActualHeight;

    private double DistanceFromEdge(Point p) => _config.Position switch
    {
        DockEdge.Top => p.Y,
        DockEdge.Left => p.X,
        DockEdge.Right => Root.ActualWidth - p.X,
        _ => Root.ActualHeight - p.Y,
    };

    // ---------------------------------------------------------------- auto-hide

    private void ScheduleHide()
    {
        if (!_config.AutoHide) return;
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void TryHide()
    {
        if (!_config.AutoHide || _hovering || _pressView is not null || _menuOpen) return;
        if (_settings is not null || DockArea.IsMouseOver || Trigger.IsMouseOver) return;
        SetShown(false);
    }

    /// <summary>Slide the dock in from, or out past, its screen edge.</summary>
    private void SetShown(bool shown, bool animate = true)
    {
        if (shown) _hideTimer.Stop();
        if (shown == _shown && animate) return;
        _shown = shown;
        if (!shown) Label.Visibility = Visibility.Collapsed;

        double off = shown ? 0 : BarThickness + EdgeMargin + 24; // 24: clear the drop shadow
        var (x, y) = _config.Position switch
        {
            DockEdge.Top => (0.0, -off),
            DockEdge.Left => (-off, 0.0),
            DockEdge.Right => (off, 0.0),
            _ => (0.0, off),
        };
        Slide(TranslateTransform.XProperty, x, animate);
        Slide(TranslateTransform.YProperty, y, animate);
    }

    private void Slide(DependencyProperty property, double to, bool animate)
    {
        if (!animate)
        {
            _slide.BeginAnimation(property, null);
            _slide.SetValue(property, to);
            return;
        }
        _slide.BeginAnimation(property, new DoubleAnimation(to, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
    }

    // ---------------------------------------------------------------- drag to reorder

    private void OnPressMove(Point p)
    {
        var view = _pressView!;
        if (view.Item.Kind == DockItemKind.RecycleBin) return;
        if (!_dragging && (Math.Abs(p.X - _pressPoint.X) > DragThreshold || Math.Abs(p.Y - _pressPoint.Y) > DragThreshold))
            _dragging = true;
        if (_dragging) DragTo(view, p);
    }

    private void OnPressRelease(Point p)
    {
        var view = _pressView!;
        bool dragged = _dragging;
        bool remove = _removeMode;
        _pressView = null;
        _dragging = _removeMode = false;
        DockArea.ReleaseMouseCapture();
        view.Opacity = 1;

        if (dragged) FinishDrag(view, p, remove);
        else OnItemClick(view.Item, newInstance: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        if (!DockArea.IsMouseOver) SetHover(false);
    }

    /// <summary>Capture taken away mid-press (e.g. Alt+Tab): put everything back.</summary>
    private void OnPressLost()
    {
        if (_pressView is null) return;
        bool dragged = _dragging;
        _pressView.Opacity = 1;
        _pressView = null;
        _dragging = _removeMode = false;
        if (dragged) { _structure = ""; Refresh(); }
        ScheduleHide();
    }

    private List<DockItemView> PinnedViews() =>
        Items.Children.OfType<DockItemView>().Where(v => v.Item.IsPinned).ToList();

    private void DragTo(DockItemView view, Point p)
    {
        _removeMode = view.Item.IsPinned && DistanceFromEdge(p) > EdgeMargin + BarThickness + _config.IconSize;
        view.Opacity = _removeMode ? 0.3 : 0.6;

        if (!_removeMode && view.Item.IsPinned)
        {
            // Pinned icons occupy the first slots of Items; slide the dragged one into place live.
            double along = Along(p);
            int target = PinnedViews().Where(v => v != view).Count(v => CenterAlong(v) < along);
            if (Items.Children.IndexOf(view) != target)
            {
                Items.Children.Remove(view);
                Items.Children.Insert(target, view);
            }
        }
        UpdateLabel();
    }

    private void FinishDrag(DockItemView view, Point p, bool remove)
    {
        var item = view.Item;

        if (item.IsPinned)
        {
            if (remove)
            {
                Unpin(item);
                return;
            }
            _config.Pinned = PinnedViews().Select(v => v.Item.Source!).ToList();
            _config.Save();
            Refresh();
            return;
        }

        // A running app dropped into (or just past) the pinned area gets pinned at that spot.
        if (item.Kind != DockItemKind.App) return;
        var pinned = PinnedViews();
        double along = Along(p);
        double limit = pinned.Count == 0
            ? double.MaxValue
            : CenterAlong(pinned[^1]) + SizeAlong(pinned[^1]);
        if (along > limit) return;

        int index = pinned.Count(v => CenterAlong(v) < along);
        _config.Pinned.Insert(index, new PinnedApp { Name = item.Name, Path = item.LaunchPath });
        _config.Save();
        Refresh();
    }

    // ---------------------------------------------------------------- magnification

    private void OnDockMouseMove(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(Root);
        _mouseAlong = Along(p);
        if (_pressView is not null) OnPressMove(p);
        if (!_hovering) SetHover(true);
        UpdateTargets();
        StartAnimation();
    }

    private void SetHover(bool hovering)
    {
        _hovering = hovering;
        // While magnified, catch the mouse over the whole dock area so moving between
        // enlarged icons does not "fall through" the transparent gaps and flicker.
        DockArea.Background = hovering ? HoverCatcher : null;
        if (hovering) _hideTimer.Stop();
        else
        {
            foreach (var view in Items.Children.OfType<DockItemView>()) view.TargetScale = 1;
            Label.Visibility = Visibility.Collapsed;
            ScheduleHide();
        }
        StartAnimation();
    }

    /// <summary>
    /// Scale each icon by its distance to the cursor, measured against the resting
    /// (unmagnified) layout so the result does not feed back on itself.
    /// </summary>
    private void UpdateTargets()
    {
        double b = _config.IconSize;
        double mag = _config.EffectiveMagnification;
        double range = b * MagnifyRange;
        double length = _config.IsHorizontal ? Root.ActualWidth : Root.ActualHeight;
        double resting = Pad * 2 + Items.Children.Cast<UIElement>().Sum(BaseAlong);
        double x = (length - resting) / 2 + Pad;

        foreach (UIElement child in Items.Children)
        {
            double w = BaseAlong(child);
            if (child is DockItemView view)
            {
                double d = Math.Abs(_mouseAlong - (x + w / 2));
                view.TargetScale = d < range ? 1 + (mag - 1) * (Math.Cos(Math.PI * d / range) + 1) / 2 : 1;
            }
            x += w;
        }
    }

    private void StartAnimation()
    {
        if (_animating) return;
        _animating = true;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        double dt = _lastFrame == TimeSpan.Zero ? 1 / 60.0 : (now - _lastFrame).TotalSeconds;
        if (dt <= 0) return; // Rendering can fire more than once per frame
        _lastFrame = now;

        double k = 1 - Math.Exp(-dt * 22);
        bool moving = false;
        foreach (var view in Items.Children.OfType<DockItemView>())
        {
            double diff = view.TargetScale - view.Scale;
            if (Math.Abs(diff) > 0.002) { view.Scale += diff * k; moving = true; }
            else view.Scale = view.TargetScale;
            view.ApplySize(_config.IconSize, Gap, _config.Position);
        }

        UpdateLabel();

        if (!moving)
        {
            CompositionTarget.Rendering -= OnFrame;
            _animating = false;
        }
    }

    private void UpdateLabel()
    {
        FrameworkElement? hovered = _dragging ? _pressView
            : _hovering && _shown ? Items.Children.OfType<FrameworkElement>()
                .FirstOrDefault(c => c.IsMouseOver && (c is DockItemView || c == _gear))
            : null;
        if (hovered is null)
        {
            Label.Visibility = Visibility.Collapsed;
            return;
        }

        LabelText.Text = hovered switch
        {
            DockItemView v when _dragging && _removeMode => "Remove from Dock",
            DockItemView v => v.Item.Name,
            _ => "Dock Settings",
        };
        Label.Visibility = Visibility.Visible;
        Label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = Label.DesiredSize;
        var pos = hovered.TranslatePoint(new Point(0, 0), Overlay);
        double w = hovered.ActualWidth, h = hovered.ActualHeight;
        var (x, y) = _config.Position switch
        {
            DockEdge.Top => (pos.X + w / 2 - size.Width / 2, pos.Y + h + 8),
            DockEdge.Left => (pos.X + w + 8, pos.Y + h / 2 - size.Height / 2),
            DockEdge.Right => (pos.X - size.Width - 8, pos.Y + h / 2 - size.Height / 2),
            _ => (pos.X + w / 2 - size.Width / 2, pos.Y - size.Height - 8),
        };
        Canvas.SetLeft(Label, Math.Round(x));
        Canvas.SetTop(Label, Math.Round(y));
    }

    // ---------------------------------------------------------------- actions

    private void OnItemClick(DockItem item, bool newInstance)
    {
        if (item.Kind == DockItemKind.RecycleBin)
        {
            Launch("explorer.exe", "shell:RecycleBinFolder");
            return;
        }

        if (item.IsRunning && !newInstance)
        {
            ActivateApp(item);
            return;
        }

        string target = item.Source?.LaunchTarget ?? item.LaunchPath;
        if (Launch(target)) item.View?.Bounce(_config.IconSize);
        else MessageBox.Show($"Windows couldn't open {item.Name}.\n\n{target}\n\nIf it was moved or uninstalled, remove it from the dock and pin it again.",
            "Windows Dock", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    /// <summary>Bring the app forward; if it is already in front, minimize it (like the taskbar).</summary>
    private static void ActivateApp(DockItem item)
    {
        var foreground = Native.GetForegroundWindow();
        var windows = item.Windows;

        if (windows.Any(w => w.Hwnd == foreground))
        {
            foreach (var w in windows) Native.ShowWindow(w.Hwnd, Native.SW_MINIMIZE);
            return;
        }

        var visible = windows.Where(w => !Native.IsIconic(w.Hwnd)).ToList();
        if (visible.Count == 0)
        {
            Focus(windows[0].Hwnd);
            return;
        }

        // Raise back-to-front so the most recently used window ends up on top.
        for (int i = visible.Count - 1; i >= 0; i--) Native.SetForegroundWindow(visible[i].Hwnd);
    }

    private static void Focus(IntPtr hwnd)
    {
        if (Native.IsIconic(hwnd)) Native.ShowWindow(hwnd, Native.SW_RESTORE);
        Native.SetForegroundWindow(hwnd);
    }

    /// <summary>Open something through the shell. False means it failed; a cancelled UAC prompt does not count.</summary>
    internal static bool Launch(string path, string? arguments = null)
    {
        try
        {
            var psi = new ProcessStartInfo(path) { UseShellExecute = true };
            if (arguments is not null) psi.Arguments = arguments;
            if (File.Exists(path) && Path.GetDirectoryName(path) is { Length: > 0 } dir) psi.WorkingDirectory = dir;
            Process.Start(psi);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED
        {
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return false; // e.g. target missing
        }
    }

    private void Pin(DockItem item)
    {
        _config.Pinned.Add(new PinnedApp { Name = item.Name, Path = item.LaunchPath });
        _config.Save();
        Refresh();
    }

    private void Unpin(DockItem item)
    {
        _config.Pinned.RemoveAll(p => string.Equals(p.Path, item.LaunchPath, StringComparison.OrdinalIgnoreCase));
        _config.Save();
        item.Source?.DeleteKeptShortcut();
        Refresh();
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        foreach (var file in files)
        {
            if (_config.Pinned.Any(p => string.Equals(p.Path, file, StringComparison.OrdinalIgnoreCase))) continue;
            var app = PinnedApp.FromFile(file);
            // Shortcuts are stored as copies, so also recognise one that is already pinned by name and program.
            if (app.Exe is not null && _config.Pinned.Any(p => p.Name == app.Name &&
                    string.Equals(p.Exe, app.Exe, StringComparison.OrdinalIgnoreCase)))
            {
                app.DeleteKeptShortcut();
                continue;
            }
            _config.Pinned.Add(app);
        }
        _config.Save();
        Refresh();
        e.Handled = true;
    }

    // ---------------------------------------------------------------- settings and menus

    private void OpenSettings()
    {
        SetHover(false);
        if (_settings is not null)
        {
            _settings.Activate();
            return;
        }
        _settings = new SettingsWindow(this);
        _settings.Closed += (_, _) => { _settings = null; ScheduleHide(); };
        _settings.Show();
        _settings.Activate();
    }

    private void OpenMenu(ContextMenu menu, UIElement target)
    {
        SetHover(false);
        _menuOpen = true;
        menu.Closed += (_, _) => { _menuOpen = false; ScheduleHide(); };
        menu.PlacementTarget = target;
        menu.Placement = _config.Position switch
        {
            DockEdge.Top => PlacementMode.Bottom,
            DockEdge.Left => PlacementMode.Right,
            DockEdge.Right => PlacementMode.Left,
            _ => PlacementMode.Top,
        };
        menu.IsOpen = true;
    }

    private ContextMenu BuildItemMenu(DockItem item)
    {
        var menu = new ContextMenu();

        if (item.Kind == DockItemKind.RecycleBin)
        {
            Add(menu, "Open", () => OnItemClick(item, false));
            Add(menu, "Empty Recycle Bin", () => Native.SHEmptyRecycleBin(IntPtr.Zero, null, 0));
            return menu;
        }

        foreach (var w in item.Windows.Take(12))
        {
            var hwnd = w.Hwnd;
            Add(menu, Truncate(w.Title, 60), () => Focus(hwnd));
        }
        if (item.IsRunning) menu.Items.Add(new Separator());

        Add(menu, item.IsRunning ? "New Window" : "Open", () => OnItemClick(item, newInstance: true));
        if (item.IsPinned) Add(menu, "Remove from Dock", () => Unpin(item));
        else Add(menu, "Keep in Dock", () => Pin(item));
        string target = item.Source?.LaunchTarget ?? item.LaunchPath;
        if (File.Exists(target))
            Add(menu, "Show in File Explorer", () => Launch("explorer.exe", $"/select,\"{target}\""));

        if (item.IsRunning)
        {
            menu.Items.Add(new Separator());
            Add(menu, "Quit", () =>
            {
                foreach (var w in item.Windows) Native.PostMessage(w.Hwnd, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            });
        }
        return menu;
    }

    private ContextMenu BuildDockMenu()
    {
        var menu = new ContextMenu();
        Add(menu, "Dock Settings…", OpenSettings);
        Add(menu, "Reload Settings", ReloadConfig);
        menu.Items.Add(new Separator());
        Add(menu, "Quit Windows Dock", Close);
        return menu;
    }

    internal void ReloadConfig()
    {
        _config = DockConfig.Load();
        foreach (var item in _items.Values) item.View = null;
        _items.Clear();
        ApplySettings();
    }

    private static void Add(ContextMenu menu, string header, Action action)
    {
        var mi = new MenuItem { Header = header.Replace("_", "__") };
        mi.Click += (_, _) => action();
        menu.Items.Add(mi);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    internal static bool StartsAtLogin()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) is not null;
    }

    internal static void SetStartsAtLogin(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(RunValue, $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue(RunValue, throwOnMissingValue: false);
    }
}
