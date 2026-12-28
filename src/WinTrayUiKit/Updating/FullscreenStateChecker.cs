using System.Runtime.InteropServices;
using System.Text;

namespace WinTrayUiKit.Updating;

/// <summary>
/// Detects whether the user is currently in a fullscreen application, exclusive D3D game,
/// presentation mode, or Windows quiet time / DND state using pure Win32 P/Invoke (zero external dependencies).
/// </summary>
public static class FullscreenStateChecker
{
    public const int QunsBusy = 2;
    public const int QunsRunningD3dFullScreen = 3;
    public const int QunsPresentationMode = 4;
    public const int QunsQuietTime = 6;

    public const int DefaultCoverageTolerancePx = 2;

    private const uint MonitorDefaultToNearest = 2;
    private const uint DwmwaExtendedFrameBounds = 9;

    private static readonly HashSet<string> ExcludedShellWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
        "XamlExplorerHostIslandWindow",
        "Shell_InputSwitchTopLevelWindow"
    };

    public readonly record struct ScreenRect(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Right - Left;
        public int Height => Bottom - Top;
        public bool IsEmpty => Right <= Left || Bottom <= Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly ScreenRect ToScreenRect() => new(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeMonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int pquns);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref NativeMonitorInfo lpmi);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(
        IntPtr hWnd,
        uint dwAttribute,
        out NativeRect pvAttribute,
        int cbAttribute);

    public static bool IsBusyNotificationState(int notificationState) =>
        notificationState is QunsBusy or QunsRunningD3dFullScreen or QunsPresentationMode or QunsQuietTime;

    public static bool IsExcludedShellWindowClass(string? className) =>
        !string.IsNullOrWhiteSpace(className) && ExcludedShellWindowClasses.Contains(className);

    public static bool RectCoversMonitor(
        ScreenRect windowRect,
        ScreenRect monitorRect,
        int tolerancePx = DefaultCoverageTolerancePx)
    {
        if (windowRect.IsEmpty || monitorRect.IsEmpty)
            return false;

        int tol = Math.Max(0, tolerancePx);
        return windowRect.Left <= monitorRect.Left + tol
            && windowRect.Top <= monitorRect.Top + tol
            && windowRect.Right >= monitorRect.Right - tol
            && windowRect.Bottom >= monitorRect.Bottom - tol;
    }

    /// <summary>
    /// Pure evaluation function for offline unit testing of Level 1 (notification state)
    /// and Level 2 (borderless fullscreen monitor coverage) rules.
    /// </summary>
    public static bool EvaluateFullscreen(
        int? notificationState,
        string? foregroundClassName = null,
        uint? foregroundProcessId = null,
        uint? currentProcessId = null,
        ScreenRect? windowRect = null,
        ScreenRect? monitorRect = null,
        int tolerancePx = DefaultCoverageTolerancePx)
    {
        // Level 1: Windows user notification state (busy, exclusive D3D fullscreen, presentation, quiet time).
        if (notificationState is { } state && IsBusyNotificationState(state))
            return true;

        // Level 2: Borderless fullscreen fallback.
        if (foregroundProcessId is { } fgPid &&
            currentProcessId is { } selfPid &&
            fgPid != 0 &&
            fgPid == selfPid)
        {
            return false;
        }

        if (IsExcludedShellWindowClass(foregroundClassName))
            return false;

        if (windowRect is not { } win || monitorRect is not { } mon)
            return false;

        return RectCoversMonitor(win, mon, tolerancePx);
    }

    /// <summary>
    /// Returns true if the system is currently in a fullscreen game, busy/presentation mode,
    /// quiet time / DND, or has a borderless fullscreen foreground window from another process.
    /// Never throws.
    /// </summary>
    public static bool IsFullscreenOrBusy()
    {
        try
        {
            int? state = null;
            if (SHQueryUserNotificationState(out int rawState) == 0)
            {
                state = rawState;
                if (IsBusyNotificationState(rawState))
                    return true;
            }

            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || IsIconic(fg))
                return false;

            GetWindowThreadProcessId(fg, out uint fgPid);
            uint selfPid = (uint)Environment.ProcessId;
            if (fgPid != 0 && fgPid == selfPid)
                return false;

            var classBuilder = new StringBuilder(128);
            int classLen = GetClassNameW(fg, classBuilder, classBuilder.Capacity);
            string className = classLen > 0 ? classBuilder.ToString(0, classLen) : string.Empty;
            if (IsExcludedShellWindowClass(className))
                return false;

            if (!TryGetWindowBounds(fg, out var windowRect))
                return false;

            IntPtr monitor = MonitorFromWindow(fg, MonitorDefaultToNearest);
            if (monitor == IntPtr.Zero)
                return false;

            var monitorInfo = new NativeMonitorInfo { Size = Marshal.SizeOf<NativeMonitorInfo>() };
            if (!GetMonitorInfoW(monitor, ref monitorInfo))
                return false;

            return EvaluateFullscreen(
                notificationState: state,
                foregroundClassName: className,
                foregroundProcessId: fgPid,
                currentProcessId: selfPid,
                windowRect: windowRect,
                monitorRect: monitorInfo.Monitor.ToScreenRect());
        }
        catch
        {
            return false;
        }
    }

    private static bool TryGetWindowBounds(IntPtr hWnd, out ScreenRect rect)
    {
        int hr = DwmGetWindowAttribute(
            hWnd,
            DwmwaExtendedFrameBounds,
            out NativeRect dwmRect,
            Marshal.SizeOf<NativeRect>());

        if (hr == 0)
        {
            rect = dwmRect.ToScreenRect();
            if (!rect.IsEmpty)
                return true;
        }

        if (GetWindowRect(hWnd, out NativeRect winRect))
        {
            rect = winRect.ToScreenRect();
            return !rect.IsEmpty;
        }

        rect = default;
        return false;
    }
}
