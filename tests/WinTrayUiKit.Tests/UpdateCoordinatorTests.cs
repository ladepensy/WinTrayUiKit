using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using WinTrayUiKit.Updating;

namespace WinTrayUiKit.Tests;

public class UpdateCoordinatorTests : IDisposable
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

    private readonly string _tempRoot;

    public UpdateCoordinatorTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"WinTrayUiKit-Coord-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch { }
    }

    private static UpdateOptions CreateOptions(
        SemanticVersion? currentVersion = null,
        TimeSpan? startupDelay = null) => new()
    {
        Owner = "ladepensy",
        Repo = "DemoApp",
        AppDisplayName = "Demo App",
        ExecutableName = "DemoApp.exe",
        CurrentVersion = currentVersion ?? new SemanticVersion(1, 0, 0),
        Flavor = DistributionFlavor.Standalone,
        Architecture = "win-x64",
        StartupDelay = startupDelay ?? TimeSpan.Zero,
        CheckInterval = TimeSpan.FromHours(24)
    };

    private static byte[] CreateZipBytes(string entryName, string content)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry(entryName);
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write(content);
        }
        return ms.ToArray();
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (condition())
                return true;
            await Task.Delay(20);
        }
        return condition();
    }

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
            client: client,
            isFullscreenOrBusy: () => false);

        coordinator.StateChanged += (_, s) => states.Add(s.Status);

        int notifiedCount = 0;
        coordinator.UpdateNotificationRequested += (_, _) => notifiedCount++;

        var silentResult = await coordinator.CheckNowAsync(manual: false);
        Assert.True(silentResult.IsUpToDate);
        Assert.Null(coordinator.State.AvailableUpdate);
        Assert.NotNull(lastCheck);
        Assert.Equal(0, notifiedCount);

        var manualResult = await coordinator.CheckNowAsync(manual: true);
        Assert.True(manualResult.IsUpdateAvailable);
        Assert.NotNull(coordinator.State.AvailableUpdate);
        Assert.Equal(new SemanticVersion(2, 0, 0), coordinator.State.AvailableUpdate!.Version);
        Assert.Contains(UpdateStatus.Checking, states);
        Assert.Contains(UpdateStatus.UpdateAvailable, states);
        Assert.Equal(0, notifiedCount);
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
            utcNowProvider: () => now,
            isFullscreenOrBusy: () => false);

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
            client: client,
            isFullscreenOrBusy: () => false);

        var result = await coordinator.CheckNowAsync(manual: true);
        Assert.True(result.IsUpdateAvailable);

        coordinator.SkipVersion(new SemanticVersion(2, 0, 0));
        Assert.Equal("2.0.0", skipped);
        Assert.Null(coordinator.State.AvailableUpdate);
        Assert.Equal(UpdateStatus.UpToDate, coordinator.State.Status);
    }

    [Fact]
    public async Task PlanBNotification_FiresOncePerVersion_WhenNotFullscreen()
    {
        string? lastNotified = null;
        DateTimeOffset? lastCheck = null;
        var notifiedVersions = new List<SemanticVersion>();

        using var handler = new GitHubUpdateClientTests.StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(ReleaseJson, Encoding.UTF8, "application/json")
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
            getAutoInstallEnabled: () => false,
            getLastNotifiedVersion: () => lastNotified,
            setLastNotifiedVersion: v => lastNotified = v,
            isFullscreenOrBusy: () => false);

        coordinator.UpdateNotificationRequested += (_, rel) => notifiedVersions.Add(rel.Version);

        await coordinator.CheckNowAsync(manual: false);
        Assert.Single(notifiedVersions);
        Assert.Equal(new SemanticVersion(2, 0, 0), notifiedVersions[0]);
        Assert.Equal("2.0.0", lastNotified);

        // Reset throttle and re-check the same version -> must not notify again.
        lastCheck = null;
        await coordinator.CheckNowAsync(manual: false);
        Assert.Single(notifiedVersions);
    }

    [Fact]
    public async Task PlanBNotification_DefersWhileFullscreen_ThenFiresOnceAfterExit()
    {
        bool fullscreen = true;
        int requestCount = 0;
        string? lastNotified = null;
        DateTimeOffset? lastCheck = null;
        var notifiedVersions = new List<SemanticVersion>();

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
            CreateOptions(startupDelay: TimeSpan.FromMilliseconds(10)),
            () => true,
            () => null,
            _ => { },
            () => lastCheck,
            t => lastCheck = t,
            client: client,
            getAutoInstallEnabled: () => false,
            getLastNotifiedVersion: () => lastNotified,
            setLastNotifiedVersion: v => lastNotified = v,
            isFullscreenOrBusy: () => fullscreen,
            deferredActionPollInterval: TimeSpan.FromMilliseconds(40));

        coordinator.UpdateNotificationRequested += (_, rel) => notifiedVersions.Add(rel.Version);

        coordinator.Start();
        Assert.True(await WaitUntilAsync(() => requestCount == 1));
        await Task.Delay(120);
        Assert.Empty(notifiedVersions);
        Assert.Null(lastNotified);

        // Exit fullscreen -> deferred poll should fire notification once WITHOUT calling GitHub API again.
        fullscreen = false;
        Assert.True(await WaitUntilAsync(() => notifiedVersions.Count == 1));
        await Task.Delay(120);

        Assert.Equal(1, requestCount);
        Assert.Single(notifiedVersions);
        Assert.Equal("2.0.0", lastNotified);
    }

    [Fact]
    public async Task AutoSilentInstall_DownloadsVerifiesInstallsAndPassesUpdatedToArg_WithoutNotification()
    {
        var installDir = Path.Combine(_tempRoot, "silent-ok");
        Directory.CreateDirectory(installDir);
        var currentExe = Path.Combine(installDir, "DemoApp.exe");
        File.WriteAllText(currentExe, "OLD-V1");

        var zipBytes = CreateZipBytes("DemoApp.exe", "NEW-V2");
        var sha = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
        var sumsText = $"{sha}  DemoApp-v2.0.0-win-x64-standalone.zip\n";

        string? launchedArgs = null;
        string? pendingNotice = null;
        string? lastNotified = null;
        DateTimeOffset? lastCheck = null;
        int notifiedCount = 0;

        using var handler = new GitHubUpdateClientTests.StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sumsText, Encoding.UTF8, "text/plain") };
            if (url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReleaseJson, Encoding.UTF8, "application/json") };
        });

        using var client = new GitHubUpdateClient(handler);
        using var installer = new UpdateInstaller(
            handler,
            disposeHandler: false,
            canWriteCheck: _ => true,
            currentProcessPathOverride: currentExe,
            launchNewProcessWithArgs: (_, _, args) =>
            {
                launchedArgs = args;
                // Confirm pending notice was already persisted BEFORE the new process is launched.
                Assert.Equal("2.0.0", pendingNotice);
                return true;
            });

        using var coordinator = new UpdateCoordinator(
            CreateOptions(),
            () => true,
            () => null,
            _ => { },
            () => lastCheck,
            t => lastCheck = t,
            client: client,
            installer: installer,
            getAutoInstallEnabled: () => true,
            getLastNotifiedVersion: () => lastNotified,
            setLastNotifiedVersion: v => lastNotified = v,
            getPendingUpdatedNoticeVersion: () => pendingNotice,
            setPendingUpdatedNoticeVersion: v => pendingNotice = v,
            isFullscreenOrBusy: () => false,
            canSilentInstallNow: () => true);

        coordinator.UpdateNotificationRequested += (_, _) => notifiedCount++;

        await coordinator.CheckNowAsync(manual: false);

        Assert.Equal(0, notifiedCount);
        Assert.Null(lastNotified);
        Assert.Equal("NEW-V2", File.ReadAllText(currentExe));
        Assert.Equal("2.0.0", pendingNotice);
        Assert.NotNull(launchedArgs);
        Assert.Contains("--updated-to 2.0.0", launchedArgs);
        Assert.True(SingleInstanceHandoff.TryParseUpdatedToVersion(launchedArgs!.Split(' '), out var parsedVer));
        Assert.Equal("2.0.0", parsedVer);
    }

    [Fact]
    public async Task AutoSilentInstall_DefersWhenFullscreenOrBusy_ThenInstallsWhenIdle()
    {
        var installDir = Path.Combine(_tempRoot, "silent-defer");
        Directory.CreateDirectory(installDir);
        var currentExe = Path.Combine(installDir, "DemoApp.exe");
        File.WriteAllText(currentExe, "OLD-V1");

        var zipBytes = CreateZipBytes("DemoApp.exe", "NEW-V2");
        var sha = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
        var sumsText = $"{sha}  DemoApp-v2.0.0-win-x64-standalone.zip\n";

        bool fullscreen = true;
        bool canInstall = false;
        int launchCount = 0;
        int apiRequests = 0;
        string? pendingNotice = null;
        DateTimeOffset? lastCheck = null;

        using var handler = new GitHubUpdateClientTests.StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sumsText, Encoding.UTF8, "text/plain") };
            if (url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
            apiRequests++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReleaseJson, Encoding.UTF8, "application/json") };
        });

        using var client = new GitHubUpdateClient(handler);
        using var installer = new UpdateInstaller(
            handler,
            disposeHandler: false,
            canWriteCheck: _ => true,
            currentProcessPathOverride: currentExe,
            launchNewProcessWithArgs: (_, _, _) =>
            {
                launchCount++;
                return true;
            });

        using var coordinator = new UpdateCoordinator(
            CreateOptions(startupDelay: TimeSpan.FromMilliseconds(10)),
            () => true,
            () => null,
            _ => { },
            () => lastCheck,
            t => lastCheck = t,
            client: client,
            installer: installer,
            getAutoInstallEnabled: () => true,
            getPendingUpdatedNoticeVersion: () => pendingNotice,
            setPendingUpdatedNoticeVersion: v => pendingNotice = v,
            isFullscreenOrBusy: () => fullscreen,
            canSilentInstallNow: () => canInstall,
            deferredActionPollInterval: TimeSpan.FromMilliseconds(40));

        coordinator.Start();
        Assert.True(await WaitUntilAsync(() => apiRequests == 1));
        await Task.Delay(120);
        Assert.Equal(0, launchCount);
        Assert.Null(pendingNotice);

        // Leave fullscreen, still blocked by settings window open.
        fullscreen = false;
        await Task.Delay(120);
        Assert.Equal(0, launchCount);

        // Settings closed -> installs automatically without re-hitting GitHub API.
        canInstall = true;
        Assert.True(await WaitUntilAsync(() => launchCount == 1));
        Assert.Equal(1, apiRequests);
        Assert.Equal("2.0.0", pendingNotice);
    }

    [Fact]
    public async Task AutoSilentInstall_FailureRollsBackPendingNoticeAndPreventsRetryLoop()
    {
        var installDir = Path.Combine(_tempRoot, "silent-fail");
        Directory.CreateDirectory(installDir);
        var currentExe = Path.Combine(installDir, "DemoApp.exe");
        File.WriteAllText(currentExe, "OLD-V1");

        var zipBytes = CreateZipBytes("DemoApp.exe", "NEW-V2");
        var sha = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
        var sumsText = $"{sha}  DemoApp-v2.0.0-win-x64-standalone.zip\n";

        int launchAttempts = 0;
        string? pendingNotice = null;
        DateTimeOffset? lastCheck = null;

        using var handler = new GitHubUpdateClientTests.StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sumsText, Encoding.UTF8, "text/plain") };
            if (url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReleaseJson, Encoding.UTF8, "application/json") };
        });

        using var client = new GitHubUpdateClient(handler);
        using var installer = new UpdateInstaller(
            handler,
            disposeHandler: false,
            canWriteCheck: _ => true,
            currentProcessPathOverride: currentExe,
            launchNewProcessWithArgs: (_, _, _) =>
            {
                launchAttempts++;
                return false; // Simulate launch failure -> rollback!
            });

        using var coordinator = new UpdateCoordinator(
            CreateOptions(),
            () => true,
            () => null,
            _ => { },
            () => lastCheck,
            t => lastCheck = t,
            client: client,
            installer: installer,
            getAutoInstallEnabled: () => true,
            getPendingUpdatedNoticeVersion: () => pendingNotice,
            setPendingUpdatedNoticeVersion: v => pendingNotice = v,
            isFullscreenOrBusy: () => false,
            canSilentInstallNow: () => true);

        await coordinator.CheckNowAsync(manual: false);

        Assert.Equal(1, launchAttempts);
        Assert.Null(pendingNotice);
        Assert.Equal("OLD-V1", File.ReadAllText(currentExe));
        Assert.Equal(UpdateStatus.UpdateAvailable, coordinator.State.Status);

        // Second silent check in same session must not retry the failed version.
        lastCheck = null;
        await coordinator.CheckNowAsync(manual: false);
        Assert.Equal(1, launchAttempts);
    }

    [Fact]
    public async Task NotifyAutoInstallSettingChanged_WakesSchedulerForExistingUpdate()
    {
        var installDir = Path.Combine(_tempRoot, "silent-wake");
        Directory.CreateDirectory(installDir);
        var currentExe = Path.Combine(installDir, "DemoApp.exe");
        File.WriteAllText(currentExe, "OLD-V1");

        var zipBytes = CreateZipBytes("DemoApp.exe", "NEW-V2");
        var sha = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
        var sumsText = $"{sha}  DemoApp-v2.0.0-win-x64-standalone.zip\n";

        bool autoInstall = false;
        int launchCount = 0;
        string? pendingNotice = null;
        DateTimeOffset? lastCheck = null;

        using var handler = new GitHubUpdateClientTests.StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sumsText, Encoding.UTF8, "text/plain") };
            if (url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReleaseJson, Encoding.UTF8, "application/json") };
        });

        using var client = new GitHubUpdateClient(handler);
        using var installer = new UpdateInstaller(
            handler,
            disposeHandler: false,
            canWriteCheck: _ => true,
            currentProcessPathOverride: currentExe,
            launchNewProcessWithArgs: (_, _, _) =>
            {
                launchCount++;
                return true;
            });

        using var coordinator = new UpdateCoordinator(
            CreateOptions(startupDelay: TimeSpan.FromMilliseconds(10)),
            () => true,
            () => null,
            _ => { },
            () => lastCheck,
            t => lastCheck = t,
            client: client,
            installer: installer,
            getAutoInstallEnabled: () => autoInstall,
            getPendingUpdatedNoticeVersion: () => pendingNotice,
            setPendingUpdatedNoticeVersion: v => pendingNotice = v,
            isFullscreenOrBusy: () => false,
            canSilentInstallNow: () => true,
            deferredActionPollInterval: TimeSpan.FromMinutes(10));

        await coordinator.CheckNowAsync(manual: true);
        Assert.NotNull(coordinator.State.AvailableUpdate);
        Assert.Equal(0, launchCount);

        coordinator.Start();
        autoInstall = true;
        coordinator.NotifyAutoInstallSettingChanged();

        Assert.True(await WaitUntilAsync(() => launchCount == 1));
        Assert.Equal("2.0.0", pendingNotice);
    }

    [Fact]
    public async Task PendingUpdatedNotice_RecordConsumeAndManualInstallIsolation()
    {
        var installDir = Path.Combine(_tempRoot, "manual-no-notice");
        Directory.CreateDirectory(installDir);
        var currentExe = Path.Combine(installDir, "DemoApp.exe");
        File.WriteAllText(currentExe, "OLD-V1");

        var zipBytes = CreateZipBytes("DemoApp.exe", "NEW-V2");
        var sha = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
        var sumsText = $"{sha}  DemoApp-v2.0.0-win-x64-standalone.zip\n";

        string? pendingNotice = null;
        string? launchedArgs = null;

        using var handler = new GitHubUpdateClientTests.StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sumsText, Encoding.UTF8, "text/plain") };
            if (url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReleaseJson, Encoding.UTF8, "application/json") };
        });

        using var client = new GitHubUpdateClient(handler);
        using var installer = new UpdateInstaller(
            handler,
            disposeHandler: false,
            canWriteCheck: _ => true,
            currentProcessPathOverride: currentExe,
            launchNewProcessWithArgs: (_, _, args) =>
            {
                launchedArgs = args;
                return true;
            });

        using var coordinator = new UpdateCoordinator(
            CreateOptions(currentVersion: new SemanticVersion(1, 2, 3)),
            () => true,
            () => null,
            _ => { },
            () => null,
            _ => { },
            client: client,
            installer: installer,
            getPendingUpdatedNoticeVersion: () => pendingNotice,
            setPendingUpdatedNoticeVersion: v => pendingNotice = v);

        // One-time startup arg consumption.
        coordinator.RecordPendingUpdatedNoticeFromStartupArgs(["--updated-to", "1.2.3"]);
        Assert.Equal("1.2.3", pendingNotice);
        Assert.Equal("v1.2.3", coordinator.ConsumePendingUpdatedNotice());
        Assert.Null(pendingNotice);
        Assert.Null(coordinator.ConsumePendingUpdatedNotice());

        // Stale marker newer than current version is cleared.
        pendingNotice = "9.9.9";
        coordinator.RecordPendingUpdatedNoticeFromStartupArgs([]);
        Assert.Null(pendingNotice);

        // Manual update does NOT pass --updated-to or write PendingUpdatedNoticeVersion.
        var check = await coordinator.CheckNowAsync(manual: true);
        Assert.True(check.IsUpdateAvailable);
        var install = await coordinator.DownloadAndInstallAsync(check.Update!);
        Assert.True(install.Succeeded);
        Assert.Null(pendingNotice);
        Assert.NotNull(launchedArgs);
        Assert.DoesNotContain("--updated-to", launchedArgs);
    }
}
