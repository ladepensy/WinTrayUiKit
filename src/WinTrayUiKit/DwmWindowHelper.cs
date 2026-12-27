using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace WinTrayUiKit;

/// <summary>
/// Helpers for reading Windows theme registry flags and applying DWM dark titlebar
/// and Windows 11 rounded corners to WPF windows or raw HWNDs.
/// </summary>
public static class DwmWindowHelper
{
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public const int DwmwaUseImmersiveDarkMode = 20;
    public const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    public const int DwmwaWindowCornerPreference = 33;
    public const int DwmwcpRound = 2;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static bool ReadSystemAppsLightTheme() =>
        ReadDwordFlag("AppsUseLightTheme") ?? false;

    public static bool ReadSystemTaskbarLightTheme() =>
        ReadDwordFlag("SystemUsesLightTheme")
        ?? ReadDwordFlag("AppsUseLightTheme")
        ?? false;

    public static void ApplyWindowTheme(Window window, bool isLightTheme, bool roundedCorners = true)
    {
        ArgumentNullException.ThrowIfNull(window);
        var hwnd = new WindowInteropHelper(window).Handle;
        ApplyHandleTheme(hwnd, isLightTheme, roundedCorners);
    }

    public static void ApplyHandleTheme(IntPtr hwnd, bool isLightTheme, bool roundedCorners = true)
    {
        try
        {
            if (hwnd == IntPtr.Zero)
                return;

            int useDark = isLightTheme ? 0 : 1;
            int hr = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));
            if (hr != 0)
                DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, ref useDark, sizeof(int));

            if (roundedCorners)
            {
                int pref = DwmwcpRound;
                DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref pref, sizeof(int));
            }
        }
        catch
        {
            // Ignore on older Windows builds that lack DWM attribute support.
        }
    }

    private static bool? ReadDwordFlag(string valueName)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, writable: false);
            if (key?.GetValue(valueName) is int intVal)
                return intVal != 0;
        }
        catch
        {
            // Ignore registry access failures and let caller fall back.
        }

        return null;
    }
}
