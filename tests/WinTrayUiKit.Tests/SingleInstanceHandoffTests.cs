using System.Diagnostics;
using WinTrayUiKit.Updating;

namespace WinTrayUiKit.Tests;

public class SingleInstanceHandoffTests : IDisposable
{
    private readonly string _tempRoot;

    public SingleInstanceHandoffTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"WinTrayUiKit-Handoff-{Guid.NewGuid():N}");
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

    [Theory]
    [InlineData(new[] { "--wait-pid", "1234" }, true, 1234)]
    [InlineData(new[] { "--wait-pid=5678" }, true, 5678)]
    [InlineData(new[] { "--minimized", "--WAIT-PID", "42" }, true, 42)]
    [InlineData(new[] { "--wait-pid", "0" }, false, 0)]
    [InlineData(new[] { "--wait-pid", "abc" }, false, 0)]
    [InlineData(new[] { "--wait-pid" }, false, 0)]
    [InlineData(new string[0], false, 0)]
    public void TryParseWaitPid_ParsesSupportedFormats(string[] args, bool expectedOk, int expectedPid)
    {
        bool ok = SingleInstanceHandoff.TryParseWaitPid(args, out int pid);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedPid, pid);
    }

    [Fact]
    public void BuildRestartArguments_RoundTripsWithTryParse()
    {
        var raw = SingleInstanceHandoff.BuildRestartArguments(9876);
        var parts = raw.Split(' ');
        Assert.True(SingleInstanceHandoff.TryParseWaitPid(parts, out int parsed));
        Assert.Equal(9876, parsed);
        Assert.False(SingleInstanceHandoff.TryParseUpdatedToVersion(parts, out _));
    }

    [Fact]
    public void BuildRestartArguments_WithUpdatedTo_RoundTripsBothFlags()
    {
        var raw = SingleInstanceHandoff.BuildRestartArguments(9876, "1.2.3");
        var parts = raw.Split(' ');
        Assert.True(SingleInstanceHandoff.TryParseWaitPid(parts, out int parsedPid));
        Assert.Equal(9876, parsedPid);
        Assert.True(SingleInstanceHandoff.TryParseUpdatedToVersion(parts, out var version));
        Assert.Equal("1.2.3", version);
    }

    [Theory]
    [InlineData(new[] { "--updated-to", "1.2.3" }, true, "1.2.3")]
    [InlineData(new[] { "--updated-to=2.0.0-beta.1" }, true, "2.0.0-beta.1")]
    [InlineData(new[] { "--wait-pid", "42", "--UPDATED-TO", "v1.4.0" }, true, "1.4.0")]
    [InlineData(new[] { "--updated-to" }, false, null)]
    [InlineData(new[] { "--updated-to=" }, false, null)]
    [InlineData(new[] { "--updated-to", "not-a-version" }, false, null)]
    [InlineData(new[] { "--wait-pid", "42" }, false, null)]
    [InlineData(new string[0], false, null)]
    public void TryParseUpdatedToVersion_ParsesSupportedFormats(string[] args, bool expectedOk, string? expectedVersion)
    {
        bool ok = SingleInstanceHandoff.TryParseUpdatedToVersion(args, out var version);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedVersion, version);
    }

    [Fact]
    public void PrepareOnStartup_WaitsForShortLivedProcessAndCleansArtifacts()
    {
        var exePath = Path.Combine(_tempRoot, "DemoApp.exe");
        var oldFile = exePath + ".old";
        var oldPidFile = exePath + ".old.1234";
        var newFile = exePath + ".new";
        var keepFile = Path.Combine(_tempRoot, "user-config.json");

        File.WriteAllText(exePath, "app");
        File.WriteAllText(oldFile, "old");
        File.WriteAllText(oldPidFile, "old-pid");
        File.WriteAllText(newFile, "new");
        File.WriteAllText(keepFile, "keep");

        using var proc = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 2 127.0.0.1 >nul")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        })!;

        SingleInstanceHandoff.PrepareOnStartup(
            [SingleInstanceHandoff.WaitPidArgument, proc.Id.ToString()],
            waitTimeoutMs: 10000,
            executablePath: exePath);

        Assert.True(proc.HasExited);
        Assert.False(File.Exists(oldFile));
        Assert.False(File.Exists(oldPidFile));
        Assert.False(File.Exists(newFile));
        Assert.True(File.Exists(exePath));
        Assert.True(File.Exists(keepFile));
    }

    [Fact]
    public void AcquireMutex_AcquiresAndReleasesCleanly()
    {
        var mutexName = $@"Local\WinTrayUiKit.Test.{Guid.NewGuid():N}";
        bool acquired = SingleInstanceHandoff.AcquireMutex(mutexName, [], out var mutex);
        Assert.True(acquired);
        Assert.NotNull(mutex);

        try
        {
            // Verify another thread cannot acquire while held.
            bool acquiredByOther = false;
            var t = new Thread(() =>
            {
                acquiredByOther = SingleInstanceHandoff.AcquireMutex(mutexName, [], out var other, handoffRetryMs: 0);
                other?.Dispose();
            });
            t.Start();
            t.Join();
            Assert.False(acquiredByOther);
        }
        finally
        {
            mutex!.ReleaseMutex();
            mutex.Dispose();
        }
    }
}
