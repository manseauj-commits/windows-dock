using System.Text;

namespace WindowsDock.Interop;

internal sealed record AppWindow(IntPtr Hwnd, string Title, string? ExePath);

/// <summary>Enumerates the top-level windows that would appear in Alt+Tab, topmost first.</summary>
internal static class WindowTracker
{
    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
    };

    public static List<AppWindow> Snapshot()
    {
        var result = new List<AppWindow>();
        var paths = new Dictionary<uint, string?>();
        var self = (uint)Environment.ProcessId;

        Native.EnumWindows((hwnd, _) =>
        {
            if (IsAppWindow(hwnd, self, out var pid))
            {
                if (!paths.TryGetValue(pid, out var path))
                    paths[pid] = path = GetProcessPath(pid);
                result.Add(new AppWindow(hwnd, GetTitle(hwnd), path));
            }
            return true;
        }, IntPtr.Zero);

        return result;
    }

    private static bool IsAppWindow(IntPtr hwnd, uint self, out uint pid)
    {
        pid = 0;
        if (!Native.IsWindowVisible(hwnd)) return false;

        long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
        bool forcedApp = (ex & Native.WS_EX_APPWINDOW) != 0;
        if (!forcedApp && ((ex & Native.WS_EX_TOOLWINDOW) != 0 || Native.GetWindow(hwnd, Native.GW_OWNER) != IntPtr.Zero))
            return false;

        // Cloaked windows live on other virtual desktops or are suspended UWP frames.
        if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;

        if (Native.GetWindowTextLength(hwnd) == 0) return false;

        var cls = new StringBuilder(256);
        Native.GetClassName(hwnd, cls, cls.Capacity);
        if (IgnoredClasses.Contains(cls.ToString())) return false;

        Native.GetWindowThreadProcessId(hwnd, out pid);
        return pid != self;
    }

    private static string GetTitle(IntPtr hwnd)
    {
        int len = Native.GetWindowTextLength(hwnd);
        var sb = new StringBuilder(len + 1);
        Native.GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string? GetProcessPath(uint pid)
    {
        var handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return Native.QueryFullProcessImageName(handle, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { Native.CloseHandle(handle); }
    }
}
