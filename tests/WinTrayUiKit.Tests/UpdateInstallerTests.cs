using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using WinTrayUiKit.Updating;

namespace WinTrayUiKit.Tests;

public class UpdateInstallerTests : IDisposable
{
    private readonly string _tempRoot;

    public UpdateInstallerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"WinTrayUiKit-Tests-{Guid.NewGuid():N}");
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

    [Fact]
    public void ReplaceFilesAtomically_ReplacesExeAndCreatesOldBackup()
    {
        var installDir = Path.Combine(_tempRoot, "install");
        var extractDir = Path.Combine(_tempRoot, "extract");
        Directory.CreateDirectory(installDir);
        Directory.CreateDirectory(extractDir);

        var currentExe = Path.Combine(installDir, "DemoApp.exe");
        File.WriteAllText(currentExe, "OLD-BINARY-V1");
        File.WriteAllText(Path.Combine(extractDir, "DemoApp.exe"), "NEW-BINARY-V2");

        bool launched = false;
        int launchedPid = -1;
        var result = UpdateInstaller.ReplaceFilesAtomically(
            installDir,
            currentExe,
            extractDir,
            "DemoApp.exe",
            currentPid: 4242,
            releasePageUrl: "https://example.com/release",
            launchNewProcess: (exe, pid) =>
            {
                launched = string.Equals(exe, currentExe, StringComparison.OrdinalIgnoreCase);
                launchedPid = pid;
                return true;
            });

        Assert.True(result.Succeeded);
        Assert.True(launched);
        Assert.Equal(4242, launchedPid);
        Assert.Equal("NEW-BINARY-V2", File.ReadAllText(currentExe));
        Assert.NotNull(result.BackupPath);
        Assert.Equal("OLD-BINARY-V1", File.ReadAllText(result.BackupPath!));
    }

    [Fact]
    public void ReplaceFilesAtomically_RollsBackOnSwapException()
    {
        var installDir = Path.Combine(_tempRoot, "install-rollback");
        var extractDir = Path.Combine(_tempRoot, "extract-rollback");
        Directory.CreateDirectory(installDir);
        Directory.CreateDirectory(extractDir);

        var currentExe = Path.Combine(installDir, "DemoApp.exe");
        File.WriteAllText(currentExe, "ORIGINAL-V1");
        File.WriteAllText(Path.Combine(extractDir, "DemoApp.exe"), "BROKEN-V2");

        var result = UpdateInstaller.ReplaceFilesAtomically(
            installDir,
            currentExe,
            extractDir,
            "DemoApp.exe",
            currentPid: 1001,
            beforeSwapNewFileHook: _ => throw new IOException("Simulated swap failure"));

        Assert.False(result.Succeeded);
        Assert.Equal("ORIGINAL-V1", File.ReadAllText(currentExe));
        Assert.False(File.Exists(currentExe + ".new"));
        Assert.False(File.Exists(currentExe + ".old"));
    }

    [Fact]
    public void ReplaceFilesAtomically_RollsBackWhenProcessStartFails()
    {
        var installDir = Path.Combine(_tempRoot, "install-launch-fail");
        var extractDir = Path.Combine(_tempRoot, "extract-launch-fail");
        Directory.CreateDirectory(installDir);
        Directory.CreateDirectory(extractDir);

        var currentExe = Path.Combine(installDir, "DemoApp.exe");
        File.WriteAllText(currentExe, "ORIGINAL-V1");
        File.WriteAllText(Path.Combine(extractDir, "DemoApp.exe"), "NEW-V2");

        var result = UpdateInstaller.ReplaceFilesAtomically(
            installDir,
            currentExe,
            extractDir,
            "DemoApp.exe",
            currentPid: 1002,
            launchNewProcess: (_, _) => false);

        Assert.False(result.Succeeded);
        Assert.Equal("ORIGINAL-V1", File.ReadAllText(currentExe));
        Assert.False(File.Exists(currentExe + ".new"));
    }

    [Fact]
    public void ExtractAndValidateZip_RejectsZipSlipTraversal()
    {
        var zipPath = Path.Combine(_tempRoot, "evil.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("../escape.txt");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("pwned");
        }

        var extractDir = Path.Combine(_tempRoot, "safe-extract");
        Assert.Throws<InvalidDataException>(() =>
            UpdateInstaller.ExtractAndValidateZip(zipPath, extractDir, "DemoApp.exe"));
    }

    [Fact]
    public async Task DownloadAndInstallAsync_VerifiesSha256AndInstalls()
    {
        var installDir = Path.Combine(_tempRoot, "e2e-install");
        Directory.CreateDirectory(installDir);
        var currentExe = Path.Combine(installDir, "DemoApp.exe");
        File.WriteAllText(currentExe, "OLD-APP");

        var zipBytes = CreateZipBytes("DemoApp.exe", "NEW-APP-1.2.0");
        var sha = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
        var sumsText = $"{sha}  DemoApp-v1.2.0-win-x64-standalone.zip\n";

        using var handler = new GitHubUpdateClientTests.StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sumsText, Encoding.UTF8, "text/plain")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(zipBytes)
            };
        });

        using var installer = new UpdateInstaller(handler);
        var release = CreateRelease();
        bool exitCalled = false;

        var result = await installer.DownloadAndInstallAsync(
            release,
            "DemoApp",
            "DemoApp.exe",
            prepareExitAndReleaseMutex: () =>
            {
                exitCalled = true;
                return Task.CompletedTask;
            },
            currentProcessPathOverride: currentExe,
            launchNewProcess: (_, _) => true);

        Assert.True(result.Succeeded);
        Assert.True(exitCalled);
        Assert.Equal("NEW-APP-1.2.0", File.ReadAllText(currentExe));
    }

    [Fact]
    public async Task DownloadAndInstallAsync_RejectsTamperedArchive()
    {
        var installDir = Path.Combine(_tempRoot, "e2e-tamper");
        Directory.CreateDirectory(installDir);
        var currentExe = Path.Combine(installDir, "DemoApp.exe");
        File.WriteAllText(currentExe, "ORIGINAL-APP");

        var zipBytes = CreateZipBytes("DemoApp.exe", "TAMPERED-APP");
        var wrongHash = new string('a', 64);
        var sumsText = $"{wrongHash}  DemoApp-v1.2.0-win-x64-standalone.zip\n";

        using var handler = new GitHubUpdateClientTests.StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sumsText, Encoding.UTF8, "text/plain")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(zipBytes)
            };
        });

        using var installer = new UpdateInstaller(handler);
        var result = await installer.DownloadAndInstallAsync(
            CreateRelease(),
            "DemoApp",
            "DemoApp.exe",
            currentProcessPathOverride: currentExe,
            launchNewProcess: (_, _) => true);

        Assert.False(result.Succeeded);
        Assert.Contains("SHA-256", result.Message);
        Assert.Equal("ORIGINAL-APP", File.ReadAllText(currentExe));
    }

    [Fact]
    public async Task DownloadAndInstallAsync_ReturnsRequiresElevation_WhenDirReadOnly()
    {
        var installDir = Path.Combine(_tempRoot, "readonly-dir");
        Directory.CreateDirectory(installDir);
        var currentExe = Path.Combine(installDir, "DemoApp.exe");
        File.WriteAllText(currentExe, "APP");

        using var installer = new UpdateInstaller(canWriteCheck: _ => false);
        var result = await installer.DownloadAndInstallAsync(
            CreateRelease(),
            "DemoApp",
            "DemoApp.exe",
            currentProcessPathOverride: currentExe);

        Assert.False(result.Succeeded);
        Assert.True(result.RequiresElevation);
        Assert.Equal("https://github.com/ladepensy/DemoApp/releases/tag/v1.2.0", result.ReleasePageUrl);
    }

    [Fact]
    public async Task DownloadAndInstallAsync_RefusesDevelopmentHost()
    {
        using var installer = new UpdateInstaller();
        var result = await installer.DownloadAndInstallAsync(
            CreateRelease(),
            "DemoApp",
            "DemoApp.exe",
            currentProcessPathOverride: @"C:\Program Files\dotnet\dotnet.exe");

        Assert.False(result.Succeeded);
        Assert.True(result.IsDevelopmentHost);
    }

    private static UpdateReleaseInfo CreateRelease() => new(
        Version: new SemanticVersion(1, 2, 0),
        TagName: "v1.2.0",
        Title: "Release 1.2.0",
        ReleaseNotes: "Notes",
        PublishedAt: DateTimeOffset.UtcNow,
        ReleasePageUrl: "https://github.com/ladepensy/DemoApp/releases/tag/v1.2.0",
        AssetName: "DemoApp-v1.2.0-win-x64-standalone.zip",
        AssetDownloadUrl: "https://github.com/ladepensy/DemoApp/releases/download/v1.2.0/DemoApp-v1.2.0-win-x64-standalone.zip",
        AssetSizeBytes: 100,
        ChecksumsAssetName: "SHA256SUMS.txt",
        ChecksumsDownloadUrl: "https://github.com/ladepensy/DemoApp/releases/download/v1.2.0/SHA256SUMS.txt",
        Flavor: DistributionFlavor.Standalone,
        Architecture: "win-x64");

    private static byte[] CreateZipBytes(string entryName, string content)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry(entryName);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }
        return ms.ToArray();
    }
}
