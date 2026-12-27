using WinTrayUiKit;

namespace WinTrayUiKit.Tests;

public class ThemePolicyTests
{
    [Theory]
    [InlineData(ThemeMode.System, true, true)]
    [InlineData(ThemeMode.System, false, false)]
    [InlineData(ThemeMode.Light, true, true)]
    [InlineData(ThemeMode.Light, false, true)]
    [InlineData(ThemeMode.Dark, true, false)]
    [InlineData(ThemeMode.Dark, false, false)]
    [InlineData((ThemeMode)42, true, true)]
    [InlineData((ThemeMode)42, false, false)]
    public void ResolveIsLightTheme_MapsModesCorrectly(
        ThemeMode mode,
        bool systemAppsLight,
        bool expectedLight)
    {
        Assert.Equal(expectedLight, ThemePolicy.ResolveIsLightTheme(mode, systemAppsLight));
    }

    [Fact]
    public void TracksEffectiveAndTaskbarThemeTransitions()
    {
        bool systemAppLight = false;
        bool systemTaskbarLight = false;
        var policy = new ThemePolicy();

        var initial = policy.ApplyMode(ThemeMode.System, () => systemAppLight, () => systemTaskbarLight);
        Assert.True(initial.EffectiveThemeChanged);
        Assert.False(initial.TaskbarThemeChanged);
        Assert.False(initial.EffectiveIsLight);
        Assert.False(initial.TaskbarIsLight);

        var sameEffective = policy.ApplyMode(ThemeMode.Dark, () => systemAppLight, () => systemTaskbarLight);
        Assert.False(sameEffective.EffectiveThemeChanged);
        Assert.False(sameEffective.EffectiveIsLight);
        Assert.Equal(ThemeMode.Dark, policy.ConfiguredMode);

        var toLight = policy.ApplyMode(ThemeMode.Light, () => systemAppLight, () => systemTaskbarLight);
        Assert.True(toLight.EffectiveThemeChanged);
        Assert.True(toLight.EffectiveIsLight);
        Assert.False(toLight.TaskbarIsLight);

        systemAppLight = true;
        var ignoredSysApp = policy.RefreshSystemThemes(systemAppLight, systemTaskbarLight);
        Assert.False(ignoredSysApp.EffectiveThemeChanged);
        Assert.True(ignoredSysApp.EffectiveIsLight);
        Assert.False(ignoredSysApp.TaskbarThemeChanged);

        systemTaskbarLight = true;
        var taskbarChanged = policy.RefreshSystemThemes(systemAppLight, systemTaskbarLight);
        Assert.False(taskbarChanged.EffectiveThemeChanged);
        Assert.True(taskbarChanged.TaskbarThemeChanged);
        Assert.True(taskbarChanged.TaskbarIsLight);

        var backToSystem = policy.ApplyMode(ThemeMode.System, () => systemAppLight, () => systemTaskbarLight);
        Assert.False(backToSystem.EffectiveThemeChanged);
        Assert.True(backToSystem.EffectiveIsLight);

        var sysBothDark = policy.RefreshSystemThemes(systemAppIsLight: false, systemTaskbarIsLight: false);
        Assert.True(sysBothDark.EffectiveThemeChanged);
        Assert.True(sysBothDark.TaskbarThemeChanged);
        Assert.False(sysBothDark.EffectiveIsLight);
        Assert.False(sysBothDark.TaskbarIsLight);
    }

    [Fact]
    public void NormalizeMode_DefaultsUnknownValuesToSystem()
    {
        Assert.Equal(ThemeMode.System, ThemePolicy.NormalizeMode((ThemeMode)999));
        Assert.Equal(ThemeMode.Light, ThemePolicy.NormalizeMode(ThemeMode.Light));
        Assert.Equal(ThemeMode.Dark, ThemePolicy.NormalizeMode(ThemeMode.Dark));
    }
}
