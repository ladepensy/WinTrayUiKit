using System.IO.Packaging;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace WinTrayUiKit;

/// <summary>
/// Centralized runtime theme manager that hot-swaps DarkTheme/LightTheme resource
/// dictionaries, listens for Windows personalization changes, and updates DWM chrome.
/// </summary>
public static class ThemeManager
{
    public static readonly Uri DarkThemeUri;
    public static readonly Uri LightThemeUri;
    public static readonly Uri ControlsUri;
    public static readonly Uri ContextMenuStylesUri;

    static ThemeManager()
    {
        // Ensure the WPF "pack://" URI scheme is registered even before Application is created (e.g. in unit tests).
        if (!UriParser.IsKnownScheme(PackUriHelper.UriSchemePack))
            _ = PackUriHelper.UriSchemePack;

        DarkThemeUri = new Uri("pack://application:,,,/WinTrayUiKit;component/Themes/DarkTheme.xaml", UriKind.Absolute);
        LightThemeUri = new Uri("pack://application:,,,/WinTrayUiKit;component/Themes/LightTheme.xaml", UriKind.Absolute);
        ControlsUri = new Uri("pack://application:,,,/WinTrayUiKit;component/Themes/Controls.xaml", UriKind.Absolute);
        ContextMenuStylesUri = new Uri("pack://application:,,,/WinTrayUiKit;component/Themes/ContextMenuStyles.xaml", UriKind.Absolute);
    }

    private static readonly object SubscriptionLock = new();
    private static readonly ThemePolicy Policy = new();
    private static bool _subscribed;

    public static event EventHandler? ThemeChanged;
    public static event EventHandler? TaskbarThemeChanged;

    public static ThemeMode ConfiguredMode => Policy.ConfiguredMode;

    public static bool ResolveIsLightTheme(ThemeMode mode, bool systemAppsUseLightTheme) =>
        ThemePolicy.ResolveIsLightTheme(mode, systemAppsUseLightTheme);

    public static bool IsSystemLightTheme()
    {
        EnsureSubscribed();
        return Policy.GetSystemAppIsLight(DwmWindowHelper.ReadSystemAppsLightTheme);
    }

    public static bool IsSystemTaskbarLightTheme()
    {
        EnsureSubscribed();
        return Policy.GetSystemTaskbarIsLight(
            DwmWindowHelper.ReadSystemAppsLightTheme,
            DwmWindowHelper.ReadSystemTaskbarLightTheme);
    }

    public static bool IsEffectiveLightTheme()
    {
        EnsureSubscribed();
        return Policy.GetEffectiveIsLight(DwmWindowHelper.ReadSystemAppsLightTheme);
    }

    public static void RefreshCache()
    {
        bool appIsLight = DwmWindowHelper.ReadSystemAppsLightTheme();
        bool taskbarIsLight = DwmWindowHelper.ReadSystemTaskbarLightTheme();
        Policy.RefreshSystemThemes(appIsLight, taskbarIsLight);
    }

    public static void ApplySystemTheme() => ApplyTheme(ConfiguredMode);

    public static void SetThemeMode(ThemeMode mode) => ApplyTheme(mode);

    public static void ApplyTheme(ThemeMode mode)
    {
        EnsureSubscribed();
        var update = Policy.ApplyMode(
            mode,
            DwmWindowHelper.ReadSystemAppsLightTheme,
            DwmWindowHelper.ReadSystemTaskbarLightTheme);

        ApplyResourceDictionary(update.EffectiveIsLight);

        if (update.EffectiveThemeChanged)
            RaiseThemeChanged();
        if (update.TaskbarThemeChanged)
            RaiseTaskbarThemeChanged();
    }

    public static void AttachWindowTheme(Window window, bool roundedCorners = true)
    {
        ArgumentNullException.ThrowIfNull(window);

        void OnSourceInitialized(object? s, EventArgs e) => ApplyWindowTheme(window, roundedCorners);
        void OnThemeChanged(object? s, EventArgs e)
        {
            if (window.Dispatcher.CheckAccess())
                ApplyWindowTheme(window, roundedCorners);
            else
                window.Dispatcher.BeginInvoke(() => ApplyWindowTheme(window, roundedCorners));
        }
        void OnClosed(object? s, EventArgs e)
        {
            window.SourceInitialized -= OnSourceInitialized;
            ThemeChanged -= OnThemeChanged;
            window.Closed -= OnClosed;
        }

        window.SourceInitialized += OnSourceInitialized;
        ThemeChanged += OnThemeChanged;
        window.Closed += OnClosed;

        if (new WindowInteropHelper(window).Handle != IntPtr.Zero)
            ApplyWindowTheme(window, roundedCorners);
    }

    public static void ApplyWindowTheme(Window window, bool roundedCorners = true)
    {
        ArgumentNullException.ThrowIfNull(window);
        DwmWindowHelper.ApplyWindowTheme(window, IsEffectiveLightTheme(), roundedCorners);
    }

    public static void Unsubscribe()
    {
        lock (SubscriptionLock)
        {
            if (!_subscribed)
                return;
            _subscribed = false;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        }
    }

    private static void EnsureSubscribed()
    {
        lock (SubscriptionLock)
        {
            if (_subscribed)
                return;
            _subscribed = true;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle))
            return;

        bool appIsLight = DwmWindowHelper.ReadSystemAppsLightTheme();
        bool taskbarIsLight = DwmWindowHelper.ReadSystemTaskbarLightTheme();
        var update = Policy.RefreshSystemThemes(appIsLight, taskbarIsLight);

        if (update.EffectiveThemeChanged)
        {
            ApplyResourceDictionary(update.EffectiveIsLight);
            RaiseThemeChanged();
        }

        if (update.TaskbarThemeChanged)
            RaiseTaskbarThemeChanged();
    }

    private static void ApplyResourceDictionary(bool isLight)
    {
        var app = Application.Current;
        if (app is null)
            return;

        void Swap()
        {
            var targetUri = isLight ? LightThemeUri : DarkThemeUri;
            var dict = new ResourceDictionary { Source = targetUri };

            var merged = app.Resources.MergedDictionaries;
            int replaceIndex = -1;
            for (int i = merged.Count - 1; i >= 0; i--)
            {
                var src = merged[i].Source?.OriginalString ?? string.Empty;
                if (IsPaletteThemeDictionary(src))
                {
                    if (replaceIndex < 0)
                    {
                        replaceIndex = i;
                        merged[i] = dict;
                    }
                    else
                    {
                        merged.RemoveAt(i);
                    }
                }
            }

            if (replaceIndex < 0)
                merged.Insert(0, dict);
        }

        if (app.Dispatcher.CheckAccess())
            Swap();
        else
            app.Dispatcher.BeginInvoke(Swap);
    }

    private static bool IsPaletteThemeDictionary(string source) =>
        source.Contains("Themes/LightTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
        source.Contains("Themes/DarkTheme.xaml", StringComparison.OrdinalIgnoreCase);

    private static void RaiseThemeChanged()
    {
        var handlers = ThemeChanged;
        if (handlers is null)
            return;

        var app = Application.Current;
        if (app is null || app.Dispatcher.CheckAccess())
            handlers(null, EventArgs.Empty);
        else
            app.Dispatcher.BeginInvoke(() => handlers(null, EventArgs.Empty));
    }

    private static void RaiseTaskbarThemeChanged()
    {
        var handlers = TaskbarThemeChanged;
        if (handlers is null)
            return;

        var app = Application.Current;
        if (app is null || app.Dispatcher.CheckAccess())
            handlers(null, EventArgs.Empty);
        else
            app.Dispatcher.BeginInvoke(() => handlers(null, EventArgs.Empty));
    }
}
