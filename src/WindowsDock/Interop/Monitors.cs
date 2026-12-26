using System.Runtime.InteropServices;

namespace WindowsDock.Interop;

/// <summary>A display, with its bounds and work area in physical pixels.</summary>
internal sealed record MonitorInfo(string DeviceName, int Number, Native.RECT Bounds, Native.RECT Work, bool IsPrimary, double Scale)
{
    public string Label => $"Display {Number}: {Bounds.Width} × {Bounds.Height}{(IsPrimary ? " (main)" : "")}";
    public override string ToString() => Label;
}

internal static class Monitors
{
    /// <summary>All displays, numbered left to right (then top to bottom).</summary>
    public static List<MonitorInfo> All()
    {
        var list = new List<MonitorInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr _, ref Native.RECT _, IntPtr _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(hMonitor, ref info))
            {
                double scale = GetDpiForMonitor(hMonitor, 0, out uint dpiX, out _) == 0 ? dpiX / 96.0 : 1;
                list.Add(new MonitorInfo(info.szDevice, 0, info.rcMonitor, info.rcWork, (info.dwFlags & 1) != 0, scale));
            }
            return true;
        }, IntPtr.Zero);

        return list
            .OrderBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top)
            .Select((m, i) => m with { Number = i + 1 })
            .ToList();
    }

    /// <summary>The display with this device name, or the main display if it is not connected.</summary>
    public static MonitorInfo Find(string? deviceName)
    {
        var all = All();
        return all.FirstOrDefault(m => string.Equals(m.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(m => m.IsPrimary)
               ?? all[0];
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref Native.RECT rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public Native.RECT rcMonitor;
        public Native.RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }
}
