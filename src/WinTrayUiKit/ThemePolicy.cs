namespace WinTrayUiKit;

public readonly record struct ThemeResolutionUpdate(
    bool EffectiveThemeChanged,
    bool TaskbarThemeChanged,
    bool EffectiveIsLight,
    bool TaskbarIsLight);

/// <summary>
/// Pure (non-WPF) theme resolution and change-tracking policy so tests can verify
/// mode mapping and transition events without registry or dispatcher dependencies.
/// </summary>
public sealed class ThemePolicy
{
    private readonly object _lock = new();
    private ThemeMode _configuredMode = ThemeMode.System;
    private bool _cachedAppIsLight;
    private bool _cachedTaskbarIsLight;
    private bool? _lastEffectiveIsLight;
    private bool? _lastTaskbarIsLight;
    private bool _cacheInitialized;

    public ThemeMode ConfiguredMode
    {
        get
        {
            lock (_lock)
                return _configuredMode;
        }
    }

    public static ThemeMode NormalizeMode(ThemeMode mode) =>
        Enum.IsDefined(mode) ? mode : ThemeMode.System;

    public static bool ResolveIsLightTheme(ThemeMode mode, bool systemAppsUseLightTheme) =>
        NormalizeMode(mode) switch
        {
            ThemeMode.Light => true,
            ThemeMode.Dark => false,
            _ => systemAppsUseLightTheme
        };

    public bool GetEffectiveIsLight(Func<bool> readSystemAppLight)
    {
        lock (_lock)
        {
            EnsureCacheInitializedLocked(readSystemAppLight, readSystemAppLight);
            return ResolveIsLightTheme(_configuredMode, _cachedAppIsLight);
        }
    }

    public bool GetSystemAppIsLight(Func<bool> readSystemAppLight)
    {
        lock (_lock)
        {
            EnsureCacheInitializedLocked(readSystemAppLight, readSystemAppLight);
            return _cachedAppIsLight;
        }
    }

    public bool GetSystemTaskbarIsLight(Func<bool> readSystemAppLight, Func<bool> readSystemTaskbarLight)
    {
        lock (_lock)
        {
            EnsureCacheInitializedLocked(readSystemAppLight, readSystemTaskbarLight);
            return _cachedTaskbarIsLight;
        }
    }

    public ThemeResolutionUpdate ApplyMode(
        ThemeMode mode,
        Func<bool> readSystemAppLight,
        Func<bool> readSystemTaskbarLight)
    {
        lock (_lock)
        {
            _configuredMode = NormalizeMode(mode);
            EnsureCacheInitializedLocked(readSystemAppLight, readSystemTaskbarLight);

            bool effectiveIsLight = ResolveIsLightTheme(_configuredMode, _cachedAppIsLight);
            bool effectiveChanged = !_lastEffectiveIsLight.HasValue || _lastEffectiveIsLight.Value != effectiveIsLight;
            bool taskbarChanged = _lastTaskbarIsLight.HasValue && _lastTaskbarIsLight.Value != _cachedTaskbarIsLight;

            _lastEffectiveIsLight = effectiveIsLight;
            _lastTaskbarIsLight = _cachedTaskbarIsLight;

            return new ThemeResolutionUpdate(effectiveChanged, taskbarChanged, effectiveIsLight, _cachedTaskbarIsLight);
        }
    }

    public ThemeResolutionUpdate RefreshSystemThemes(bool systemAppIsLight, bool systemTaskbarIsLight)
    {
        lock (_lock)
        {
            _cachedAppIsLight = systemAppIsLight;
            _cachedTaskbarIsLight = systemTaskbarIsLight;
            _cacheInitialized = true;

            bool effectiveIsLight = ResolveIsLightTheme(_configuredMode, _cachedAppIsLight);
            bool effectiveChanged = !_lastEffectiveIsLight.HasValue || _lastEffectiveIsLight.Value != effectiveIsLight;
            bool taskbarChanged = !_lastTaskbarIsLight.HasValue || _lastTaskbarIsLight.Value != _cachedTaskbarIsLight;

            _lastEffectiveIsLight = effectiveIsLight;
            _lastTaskbarIsLight = _cachedTaskbarIsLight;

            return new ThemeResolutionUpdate(effectiveChanged, taskbarChanged, effectiveIsLight, _cachedTaskbarIsLight);
        }
    }

    private void EnsureCacheInitializedLocked(Func<bool> readSystemAppLight, Func<bool> readSystemTaskbarLight)
    {
        if (_cacheInitialized)
            return;
        _cachedAppIsLight = readSystemAppLight();
        _cachedTaskbarIsLight = readSystemTaskbarLight();
        _cacheInitialized = true;
    }
}
