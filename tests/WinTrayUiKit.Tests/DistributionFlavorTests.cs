using WinTrayUiKit.Updating;

namespace WinTrayUiKit.Tests;

public class DistributionFlavorTests
{
    [Theory]
    [InlineData("standalone", @"C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.0", false, DistributionFlavor.Standalone)]
    [InlineData("STANDALONE", null, false, DistributionFlavor.Standalone)]
    [InlineData("framework-dependent", @"C:\Apps\MyApp", true, DistributionFlavor.FrameworkDependent)]
    [InlineData("Framework-Dependent", null, true, DistributionFlavor.FrameworkDependent)]
    [InlineData(null, @"C:\Program Files\dotnet\shared\Microsoft.NETCore.App\8.0.10", true, DistributionFlavor.FrameworkDependent)]
    [InlineData("", "/usr/share/dotnet/shared/Microsoft.NETCore.App/10.0.0", true, DistributionFlavor.FrameworkDependent)]
    [InlineData(null, @"C:\Users\me\AppData\Local\Temp\.net\MyApp\abc", true, DistributionFlavor.Standalone)]
    [InlineData(null, @"D:\Apps\MyApp", false, DistributionFlavor.FrameworkDependent)]
    public void ResolveDistributionFlavor_PrioritizesMetadataAndFallsBackCorrectly(
        string? metadata, string? runtimeDir, bool isSingleFile, DistributionFlavor expected)
    {
        var actual = AppUpdateMetadata.ResolveDistributionFlavor(metadata, runtimeDir, isSingleFile);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void GetArchitectureTag_ReturnsExpectedWindowsTag()
    {
        var tag = AppUpdateMetadata.GetArchitectureTag();
        Assert.Contains(tag, new[] { "win-x64", "win-arm64", "win-x86" });
    }

    [Fact]
    public void GetCurrentVersion_ReturnsValidVersion()
    {
        var version = AppUpdateMetadata.GetCurrentVersion(typeof(DistributionFlavorTests).Assembly);
        Assert.True(version.Major >= 0);
    }
}
