using System.Net;
using System.Text;
using WinTrayUiKit.Updating;

namespace WinTrayUiKit.Tests;

public class UpdateCoordinatorTests
{
    private const string ReleaseJson = """
        {
          "tag_name": "v2.0.0",
          "name": "Release 2.0.0",
          "body": "Major update",
          "draft": false,
          "prerelease": false,
          "html_url": "https://github.com/ladepensy/DemoApp/releases/tag/v2.0.0",
          "assets": [
            {
              "name": "DemoApp-v2.0.0-win-x64-standalone.zip",
              "browser_download_url": "https://github.com/ladepensy/DemoApp/releases/download/v2.0.0/DemoApp-v2.0.0-win-x64-standalone.zip",
              "size": 1024
            },
            {
              "name": "SHA256SUMS.txt",
              "browser_download_url": "https://github.com/ladepensy/DemoApp/releases/download/v2.0.0/SHA256SUMS.txt",
              "size": 100
            }
          ]
        }
        """;

    private static UpdateOptions CreateOptions() => new()
    {
        Owner = "ladepensy",
        Repo = "DemoApp",
        AppDisplayName = "Demo App",
        ExecutableName = "DemoApp.exe",
        CurrentVersion = new SemanticVersion(1, 0, 0),
        Flavor = DistributionFlavor.Standalone,
        Architecture = "win-x64",
        CheckInterval = TimeSpan.FromHours(24)
    };

    [Fact]
    public async Task CheckNowAsync_SilentRespectsSkippedVersion_ManualBypassesSkippedVersion()
    {
        string? skipped = "2.0.0";
        DateTimeOffset? lastCheck = null;
        var states = new List<UpdateStatus>();

        using var handler = new GitHubUpdateClientTests.StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(ReleaseJson, Encoding.UTF8, "application/json")
        });
        using var client = new GitHubUpdateClient(handler);
        using var coordinator = new UpdateCoordinator(
            CreateOptions(),
            () => true,
            () => skipped,
            v => skipped = v,
            () => lastCheck,
            t => lastCheck = t,
            client: client);

        coordinator.StateChanged += (_, s) => states.Add(s.Status);

        var silentResult = await coordinator.CheckNowAsync(manual: false);
        Assert.True(silentResult.IsUpToDate);
        Assert.Null(coordinator.State.AvailableUpdate);
        Assert.NotNull(lastCheck);

        var manualResult = await coordinator.CheckNowAsync(manual: true);
        Assert.True(manualResult.IsUpdateAvailable);
        Assert.NotNull(coordinator.State.AvailableUpdate);
        Assert.Equal(new SemanticVersion(2, 0, 0), coordinator.State.AvailableUpdate!.Version);
        Assert.Contains(UpdateStatus.Checking, states);
        Assert.Contains(UpdateStatus.UpdateAvailable, states);
    }

    [Fact]
    public async Task CheckNowAsync_SilentRespects24HourThrottle()
    {
        int requestCount = 0;
        var now = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset? lastCheck = now.AddHours(-2);

        using var handler = new GitHubUpdateClientTests.StubHttpMessageHandler(_ =>
        {
            requestCount++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ReleaseJson, Encoding.UTF8, "application/json")
            };
        });
        using var client = new GitHubUpdateClient(handler);
        using var coordinator = new UpdateCoordinator(
            CreateOptions(),
            () => true,
            () => null,
            _ => { },
            () => lastCheck,
            t => lastCheck = t,
            client: client,
            utcNowProvider: () => now);

        await coordinator.CheckNowAsync(manual: false);
        Assert.Equal(0, requestCount);

        // Manual check ignores throttle.
        var manual = await coordinator.CheckNowAsync(manual: true);
        Assert.Equal(1, requestCount);
        Assert.True(manual.IsUpdateAvailable);
    }

    [Fact]
    public async Task SkipVersion_PersistsAndClearsAvailableUpdate()
    {
        string? skipped = null;
        DateTimeOffset? lastCheck = null;

        using var handler = new GitHubUpdateClientTests.StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(ReleaseJson, Encoding.UTF8, "application/json")
        });
        using var client = new GitHubUpdateClient(handler);
        using var coordinator = new UpdateCoordinator(
            CreateOptions(),
            () => true,
            () => skipped,
            v => skipped = v,
            () => lastCheck,
            t => lastCheck = t,
            client: client);

        var result = await coordinator.CheckNowAsync(manual: true);
        Assert.True(result.IsUpdateAvailable);

        coordinator.SkipVersion(new SemanticVersion(2, 0, 0));
        Assert.Equal("2.0.0", skipped);
        Assert.Null(coordinator.State.AvailableUpdate);
        Assert.Equal(UpdateStatus.UpToDate, coordinator.State.Status);
    }
}
