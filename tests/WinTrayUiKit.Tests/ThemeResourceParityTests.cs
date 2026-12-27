using System.Text.RegularExpressions;
using System.Xml.Linq;
using WinTrayUiKit;

namespace WinTrayUiKit.Tests;

public class ThemeResourceParityTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static string GetThemesDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "WinTrayUiKit", "Themes");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate src/WinTrayUiKit/Themes relative to test output.");
    }

    private static HashSet<string> ReadBrushKeys(string xamlPath)
    {
        var doc = XDocument.Load(xamlPath);
        return doc.Root!
            .Elements()
            .Select(e => e.Attribute(XamlNs + "Key")?.Value)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k!)
            .ToHashSet(StringComparer.Ordinal);
    }

    [Fact]
    public void DarkAndLightThemes_HaveExactResourceKeyParity()
    {
        var themesDir = GetThemesDirectory();
        var darkKeys = ReadBrushKeys(Path.Combine(themesDir, "DarkTheme.xaml"));
        var lightKeys = ReadBrushKeys(Path.Combine(themesDir, "LightTheme.xaml"));

        Assert.NotEmpty(darkKeys);
        Assert.All(darkKeys, key => Assert.EndsWith("Brush", key, StringComparison.Ordinal));
        Assert.All(lightKeys, key => Assert.EndsWith("Brush", key, StringComparison.Ordinal));

        var onlyInDark = darkKeys.Except(lightKeys).OrderBy(k => k).ToList();
        var onlyInLight = lightKeys.Except(darkKeys).OrderBy(k => k).ToList();

        Assert.True(onlyInDark.Count == 0, $"Keys only in DarkTheme.xaml: {string.Join(", ", onlyInDark)}");
        Assert.True(onlyInLight.Count == 0, $"Keys only in LightTheme.xaml: {string.Join(", ", onlyInLight)}");
    }

    [Theory]
    [InlineData("Controls.xaml")]
    [InlineData("ContextMenuStyles.xaml")]
    public void StyleDictionaries_ReferenceOnlyDefinedThemeKeys(string fileName)
    {
        var themesDir = GetThemesDirectory();
        var darkKeys = ReadBrushKeys(Path.Combine(themesDir, "DarkTheme.xaml"));
        var content = File.ReadAllText(Path.Combine(themesDir, fileName));

        var referencedKeys = Regex.Matches(content, @"\{DynamicResource\s+([A-Za-z0-9_]+)\}")
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(referencedKeys);

        var missing = referencedKeys.Except(darkKeys).OrderBy(k => k).ToList();
        Assert.True(missing.Count == 0, $"{fileName} references undefined theme keys: {string.Join(", ", missing)}");
    }

    [Fact]
    public void ThemeUris_UseExpectedPackUriFormat()
    {
        Assert.Equal("pack://application:,,,/WinTrayUiKit;component/Themes/DarkTheme.xaml", ThemeManager.DarkThemeUri.OriginalString);
        Assert.Equal("pack://application:,,,/WinTrayUiKit;component/Themes/LightTheme.xaml", ThemeManager.LightThemeUri.OriginalString);
        Assert.Equal("pack://application:,,,/WinTrayUiKit;component/Themes/Controls.xaml", ThemeManager.ControlsUri.OriginalString);
        Assert.Equal("pack://application:,,,/WinTrayUiKit;component/Themes/ContextMenuStyles.xaml", ThemeManager.ContextMenuStylesUri.OriginalString);
    }

    [Fact]
    public void ControlsAndContextMenuStyles_CompileValidXml()
    {
        var themesDir = GetThemesDirectory();
        Assert.NotNull(XDocument.Load(Path.Combine(themesDir, "Controls.xaml")).Root);
        Assert.NotNull(XDocument.Load(Path.Combine(themesDir, "ContextMenuStyles.xaml")).Root);
    }
}
