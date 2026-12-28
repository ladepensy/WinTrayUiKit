using WinTrayUiKit.Updating;

namespace WinTrayUiKit.Tests;

public class SemanticVersionTests
{
    [Theory]
    [InlineData("v1.2.3", 1, 2, 3, null, null)]
    [InlineData("V2.0.10", 2, 0, 10, null, null)]
    [InlineData("1.2.3", 1, 2, 3, null, null)]
    [InlineData("1.2.3.0", 1, 2, 3, null, null)]
    [InlineData("1.2", 1, 2, 0, null, null)]
    [InlineData("1.2.3+abc123def", 1, 2, 3, null, "abc123def")]
    [InlineData("v1.2.3-beta.1+build.42", 1, 2, 3, "beta.1", "build.42")]
    public void TryParse_ValidVersions_Succeeds(
        string input, int major, int minor, int patch, string? pre, string? build)
    {
        Assert.True(SemanticVersion.TryParse(input, out var version));
        Assert.Equal(major, version.Major);
        Assert.Equal(minor, version.Minor);
        Assert.Equal(patch, version.Patch);
        Assert.Equal(pre, version.PreRelease);
        Assert.Equal(build, version.BuildMetadata);
        Assert.Equal(pre is not null, version.IsPreRelease);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("v")]
    [InlineData("1")]
    [InlineData("1.2.3.4.5")]
    [InlineData("1.2.3-")]
    [InlineData("abc.def.ghi")]
    public void TryParse_InvalidVersions_ReturnsFalse(string? input)
    {
        Assert.False(SemanticVersion.TryParse(input, out _));
    }

    [Fact]
    public void CompareTo_FollowsNumericAndSemVerRules()
    {
        Assert.True(SemanticVersion.Parse("0.1.2") < SemanticVersion.Parse("0.1.10"));
        Assert.True(SemanticVersion.Parse("1.0.0") > SemanticVersion.Parse("0.9.9"));
        Assert.True(SemanticVersion.Parse("1.2.3") > SemanticVersion.Parse("1.2.3-beta.1"));
        Assert.True(SemanticVersion.Parse("1.2.3-beta.2") < SemanticVersion.Parse("1.2.3-beta.10"));
        Assert.True(SemanticVersion.Parse("1.2.3-alpha") < SemanticVersion.Parse("1.2.3-beta"));
        Assert.True(SemanticVersion.Parse("1.2.3-1") < SemanticVersion.Parse("1.2.3-alpha"));
        Assert.Equal(SemanticVersion.Parse("v1.2.3+sha1"), SemanticVersion.Parse("1.2.3.0+sha2"));
    }
}
