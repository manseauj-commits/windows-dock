using System.Windows;
using WindowsDock.Interop;

namespace WindowsDock;

/// <summary>Settings for the dock. Every change applies and saves immediately.</summary>
public partial class SettingsWindow : Window
{
    private static readonly (DockEdge Edge, string Label)[] Positions =
    {
        (DockEdge.Bottom, "Bottom"), (DockEdge.Left, "Left"), (DockEdge.Right, "Right"), (DockEdge.Top, "Top"),
    };

    private readonly MainWindow _dock;
    private List<MonitorInfo> _monitors = new();
    private bool _loading = true;

    public SettingsWindow(MainWindow dock)
    {
        _dock = dock;
        InitializeComponent();
#pragma warning disable WPF0001 // Fluent theme is marked experimental in .NET 9
        ThemeMode = ThemeMode.System;
#pragma warning restore WPF0001
        LoadValues();
        _loading = false;
    }

    private DockConfig Config => _dock.Config;

    private void LoadValues()
    {
        _monitors = Monitors.All();
        var current = Monitors.Find(Config.Display);
        DisplayBox.ItemsSource = _monitors.Select(m => m.Label).ToList();
        DisplayBox.SelectedIndex = Math.Max(0, _monitors.FindIndex(m => m.DeviceName == current.DeviceName));

        PositionBox.ItemsSource = Positions.Select(p => p.Label).ToList();
        PositionBox.SelectedIndex = Array.FindIndex(Positions, p => p.Edge == Config.Position);

        IconSizeSlider.Value = Config.IconSize;
        MagnifyCheck.IsChecked = Config.MagnificationEnabled;
        MagnifySlider.Value = Config.Magnification;
        AutoHideCheck.IsChecked = Config.AutoHide;
        RunningCheck.IsChecked = Config.ShowRunningApps;
        BinCheck.IsChecked = Config.ShowRecycleBin;
        LoginCheck.IsChecked = MainWindow.StartsAtLogin();
        UpdateText();
    }

    private void UpdateText()
    {
        IconSizeText.Text = $"{IconSizeSlider.Value:0}";
        MagnifyText.Text = $"{MagnifySlider.Value:0.0}×";
        MagnifySlider.IsEnabled = MagnifyCheck.IsChecked == true;
    }

    private void OnChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;

        if (DisplayBox.SelectedIndex >= 0 && DisplayBox.SelectedIndex < _monitors.Count)
        {
            var monitor = _monitors[DisplayBox.SelectedIndex];
            // Store null for the main display so the dock follows it if displays are rearranged.
            Config.Display = monitor.IsPrimary ? null : monitor.DeviceName;
        }
        if (PositionBox.SelectedIndex >= 0) Config.Position = Positions[PositionBox.SelectedIndex].Edge;
        Config.IconSize = IconSizeSlider.Value;
        Config.MagnificationEnabled = MagnifyCheck.IsChecked == true;
        Config.Magnification = MagnifySlider.Value;
        Config.AutoHide = AutoHideCheck.IsChecked == true;
        Config.ShowRunningApps = RunningCheck.IsChecked == true;
        Config.ShowRecycleBin = BinCheck.IsChecked == true;

        UpdateText();
        Config.Save();
        _dock.ApplySettings();
    }

    private void OnLoginChanged(object sender, RoutedEventArgs e) =>
        MainWindow.SetStartsAtLogin(LoginCheck.IsChecked == true);

    private void OnEditConfig(object sender, RoutedEventArgs e) =>
        MainWindow.Launch("notepad.exe", $"\"{DockConfig.FilePath}\"");

    private void OnDone(object sender, RoutedEventArgs e) => Close();

    private void OnQuit(object sender, RoutedEventArgs e)
    {
        Close();
        _dock.Close();
    }
}
