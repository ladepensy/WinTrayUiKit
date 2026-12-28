using WinTrayUiKit.Updating;

namespace WinTrayUiKit.Tests;

public class Sha256SumsParserTests
{
    private const string HashA = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string HashB = "FEDCBA9876543210FEDCBA9876543210FEDCBA9876543210FEDCBA9876543210";

    [Fact]
    public void Parse_HandlesBomCrLfSpacesBinaryMarkerAndCaseInsensitivity()
    {
        var content =
            $"\uFEFF{HashA}  MyApp-v1.0.0-win-x64-standalone.zip\r\n" +
            $"# comment line\n" +
            $"\n" +
            $"{HashB} *./MyApp-v1.0.0-win-x64-framework-dependent.zip\n" +
            $"not-a-valid-line\r\n" +
            $"zzzz{HashA[4..]}  bad-hex.zip\n";

        var map = Sha256SumsParser.Parse(content);
        Assert.Equal(2, map.Count);

        Assert.True(Sha256SumsParser.TryGetExpectedHash(content, "myapp-v1.0.0-win-x64-standalone.zip", out var actualA));
        Assert.Equal(HashA, actualA);

        Assert.True(Sha256SumsParser.TryGetExpectedHash(content, "MyApp-v1.0.0-win-x64-framework-dependent.zip", out var actualB));
        Assert.Equal(HashB.ToLowerInvariant(), actualB);

        Assert.False(Sha256SumsParser.TryGetExpectedHash(content, "missing.zip", out _));
    }

    [Fact]
    public void Parse_SingleSpaceAndTabSupported()
    {
        var content = $"{HashA} app-one.zip\n{HashB}\tapp-two.zip";
        var map = Sha256SumsParser.Parse(content);
        Assert.Equal(HashA, map["app-one.zip"]);
        Assert.Equal(HashB.ToLowerInvariant(), map["app-two.zip"]);
    }
}
