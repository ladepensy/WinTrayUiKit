using System.Net;
using System.Text;
using WinTrayUiKit.Updating;

namespace WinTrayUiKit.Tests;

public class GitHubUpdateClientTests
{
    private const string SampleReleaseJson = """
        {
          "tag_name": "v1.2.0",
          "name": "Release 1.2.0",
          "body": "Bug fixes and improvements.",
          "draft": false,
          "prerelease": false,
          "published_at": "2026-12-01T10:00:00Z",
          "html_url": "https://github.com/ladepensy/DemoApp/releases/tag/v1.2.0",
          "assets": [
            {
              "name": "DemoApp-v1.2.0-win-x64-standalone.zip",
              "browser_download_url": "https://github.com/ladepensy/DemoApp/releases/download/v1.2.0/DemoApp-v1.2.0-win-x64-standalone.zip",
              "size": 123456
            },
            {
              "name": "DemoApp-v1.2.0-win-x64-framework-dependent.zip",
              "browser_download_url": "https://github.com/ladepensy/DemoApp/releases/download/v1.2.0/DemoApp-v1.2.0-win-x64-framework-dependent.zip",
              "size": 65432
            },
            {
              "name": "SHA256SUMS.txt",
              "browser_download_url": "https://github.com/ladepensy/DemoApp/releases/download/v1.2.0/SHA256SUMS.txt",
              "size": 256
            }
          ]
        }
        """;

    private static UpdateOptions CreateOptions(DistributionFlavor flavor, string currentVersion = "1.0.0") => new()
    {
        Owner = "ladepensy",
        Repo = "DemoApp",
        AppDisplayName = "Demo App",
        ExecutableName = "DemoApp.exe",
        CurrentVersion = SemanticVersion.Parse(currentVersion),
        Flavor = flavor,
        Architecture = "win-x64"
    };

    [Theory]
    [InlineData(DistributionFlavor.Standalone, "DemoApp-v1.2.0-win-x64-standalone.zip")]
    [InlineData(DistributionFlavor.FrameworkDependent, "DemoApp-v1.2.0-win-x64-framework-dependent.zip")]
    public async Task CheckForUpdateAsync_SelectsMatchingFlavorAsset(DistributionFlavor flavor, string expectedAsset)
    {
        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(SampleReleaseJson, Encoding.UTF8, "application/json")
        });
        using var client = new GitHubUpdateClient(handler);

        var result = await client.CheckForUpdateAsync(CreateOptions(flavor));

        Assert.True(result.IsUpdateAvailable);
        Assert.NotNull(result.Update);
        Assert.Equal(new SemanticVersion(1, 2, 0), result.Update!.Version);
        Assert.Equal(expectedAsset, result.Update.AssetName);
        Assert.Equal("SHA256SUMS.txt", result.Update.ChecksumsAssetName);
        Assert.Equal("Bug fixes and improvements.", result.Update.ReleaseNotes);
    }

    [Fact]
    public async Task CheckForUpdateAsync_ReturnsUpToDate_WhenCurrentMatchesOrExceeds()
    {
        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(SampleReleaseJson, Encoding.UTF8, "application/json")
        });
        using var client = new GitHubUpdateClient(handler);

        var result = await client.CheckForUpdateAsync(CreateOptions(DistributionFlavor.Standalone, "1.2.0"));
        Assert.True(result.IsUpToDate);
        Assert.Null(result.Update);
    }

    [Fact]
    public async Task CheckForUpdateAsync_ReturnsNotFound_On404()
    {
        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var client = new GitHubUpdateClient(handler);

        var result = await client.CheckForUpdateAsync(CreateOptions(DistributionFlavor.Standalone));
        Assert.Equal(UpdateCheckOutcome.NotFound, result.Outcome);
        Assert.Equal(404, result.HttpStatusCode);
    }

    [Fact]
    public async Task CheckForUpdateAsync_ReturnsRateLimited_On403WithRemainingZero()
    {
        using var handler = new StubHttpMessageHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.Forbidden);
            resp.Headers.TryAddWithoutValidation("X-RateLimit-Remaining", "0");
            resp.Headers.TryAddWithoutValidation("X-RateLimit-Reset", DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds().ToString());
            return resp;
        });
        using var client = new GitHubUpdateClient(handler);

        var result = await client.CheckForUpdateAsync(CreateOptions(DistributionFlavor.Standalone));
        Assert.Equal(UpdateCheckOutcome.RateLimited, result.Outcome);
        Assert.NotNull(result.RetryAfter);
    }

    [Fact]
    public async Task CheckForUpdateAsync_ReturnsError_OnNetworkException()
    {
        using var handler = new StubHttpMessageHandler(_ => throw new HttpRequestException("DNS failure"));
        using var client = new GitHubUpdateClient(handler);

        var result = await client.CheckForUpdateAsync(CreateOptions(DistributionFlavor.Standalone));
        Assert.Equal(UpdateCheckOutcome.Error, result.Outcome);
        Assert.Contains("DNS failure", result.Message);
    }

    [Fact]
    public async Task CheckForUpdateAsync_RejectsNonHttpsAssetUrl()
    {
        var insecureJson = SampleReleaseJson.Replace(
            "https://github.com/ladepensy/DemoApp/releases/download/v1.2.0/DemoApp-v1.2.0-win-x64-standalone.zip",
            "http://github.com/ladepensy/DemoApp/releases/download/v1.2.0/DemoApp-v1.2.0-win-x64-standalone.zip");

        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(insecureJson, Encoding.UTF8, "application/json")
        });
        using var client = new GitHubUpdateClient(handler);

        var result = await client.CheckForUpdateAsync(CreateOptions(DistributionFlavor.Standalone));
        Assert.Equal(UpdateCheckOutcome.Error, result.Outcome);
        Assert.Contains("HTTPS", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CheckForUpdateAsync_SendsExpectedGitHubHeaders()
    {
        HttpRequestMessage? captured = null;
        using var handler = new StubHttpMessageHandler(req =>
        {
            captured = req;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(SampleReleaseJson, Encoding.UTF8, "application/json")
            };
        });
        using var client = new GitHubUpdateClient(handler);

        await client.CheckForUpdateAsync(CreateOptions(DistributionFlavor.Standalone));
        Assert.NotNull(captured);
        Assert.Equal("/repos/ladepensy/DemoApp/releases/latest", captured!.RequestUri!.AbsolutePath);
        Assert.Contains(captured.Headers.Accept, h => h.MediaType == "application/vnd.github+json");
        Assert.True(captured.Headers.Contains("X-GitHub-Api-Version"));
        Assert.Contains("DemoApp/1.0.0", captured.Headers.UserAgent.ToString());
    }

    internal sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
