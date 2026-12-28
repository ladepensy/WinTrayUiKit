using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security;
using System.Security.Cryptography;

namespace WinTrayUiKit.Updating;

/// <summary>
/// Downloads, SHA-256 verifies, safely extracts, and atomically applies application updates
/// without generating or executing any .bat/.cmd/.ps1 scripts.
/// </summary>
public sealed class UpdateInstaller : IDisposable
{
    private const int CopyBufferSize = 81920;

    private readonly HttpClient _httpClient;
    private readonly bool _disposeClient;
    private readonly Func<string, bool> _canWriteCheck;
    private readonly string? _currentProcessPathOverride;
    private readonly Func<string, int, string, bool>? _launchNewProcessWithArgs;

    public UpdateInstaller(
        HttpMessageHandler? handler = null,
        bool disposeHandler = false,
        Func<string, bool>? canWriteCheck = null,
        string? currentProcessPathOverride = null,
        Func<string, int, string, bool>? launchNewProcessWithArgs = null)
    {
        _httpClient = handler is not null ? new HttpClient(handler, disposeHandler) : new HttpClient();
        _disposeClient = true;
        _canWriteCheck = canWriteCheck ?? CanWriteToDirectory;
        _currentProcessPathOverride = currentProcessPathOverride;
        _launchNewProcessWithArgs = launchNewProcessWithArgs;
    }

    public UpdateInstaller(
        HttpClient httpClient,
        bool disposeClient = false,
        Func<string, bool>? canWriteCheck = null,
        string? currentProcessPathOverride = null,
        Func<string, int, string, bool>? launchNewProcessWithArgs = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
        _disposeClient = disposeClient;
        _canWriteCheck = canWriteCheck ?? CanWriteToDirectory;
        _currentProcessPathOverride = currentProcessPathOverride;
        _launchNewProcessWithArgs = launchNewProcessWithArgs;
    }

    public static bool IsDevelopmentHost(string? processPath)
    {
        if (string.IsNullOrWhiteSpace(processPath))
            return true;

        var fileName = Path.GetFileName(processPath);
        return string.Equals(fileName, "dotnet.exe", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(fileName, "dotnet", StringComparison.OrdinalIgnoreCase);
    }

    public static bool CanWriteToDirectory(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
            return false;

        var probePath = Path.Combine(directoryPath, $".update-write-test-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.WriteByte(0);
                stream.Flush();
            }

            File.Delete(probePath);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
        {
            TryDeleteFile(probePath);
            return false;
        }
    }

    public async Task<UpdateInstallResult> DownloadAndInstallAsync(
        UpdateReleaseInfo release,
        string repoName,
        string executableName,
        TimeSpan? downloadTimeout = null,
        Func<Task>? prepareExitAndReleaseMutex = null,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default,
        string? currentProcessPathOverride = null,
        Func<string, int, bool>? launchNewProcess = null,
        string? silentUpdatedToVersion = null)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentException.ThrowIfNullOrWhiteSpace(executableName);

        var currentExe = currentProcessPathOverride ?? _currentProcessPathOverride ?? Environment.ProcessPath;
        if (IsDevelopmentHost(currentExe))
        {
            return new UpdateInstallResult(
                Succeeded: false,
                IsDevelopmentHost: true,
                Message: "In-place update is disabled when running via 'dotnet run'. Please download the release manually.",
                ReleasePageUrl: release.ReleasePageUrl);
        }

        var installDir = Path.GetDirectoryName(currentExe!);
        if (string.IsNullOrWhiteSpace(installDir) || !_canWriteCheck(installDir))
        {
            return new UpdateInstallResult(
                Succeeded: false,
                RequiresElevation: true,
                Message: "No write permission in the installation directory. Please download the update from the release page.",
                ReleasePageUrl: release.ReleasePageUrl);
        }

        if (!GitHubUpdateClient.IsHttpsUrl(release.AssetDownloadUrl) ||
            !GitHubUpdateClient.IsHttpsUrl(release.ChecksumsDownloadUrl))
        {
            return new UpdateInstallResult(
                Succeeded: false,
                Message: "Refusing non-HTTPS download URL.",
                ReleasePageUrl: release.ReleasePageUrl);
        }

        var safeRepo = SanitizePathSegment(repoName, "App");
        var safeVersion = SanitizePathSegment(release.Version.ToString(), "update");
        var stagingDir = Path.Combine(
            Path.GetTempPath(),
            "WinTrayUiKit-Updates",
            $"{safeRepo}-{safeVersion}-{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(stagingDir);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (downloadTimeout is { } timeout && timeout > TimeSpan.Zero)
                timeoutCts.CancelAfter(timeout);

            var checksumsPath = Path.Combine(stagingDir, GitHubUpdateClient.ChecksumsFileName);
            var zipPath = Path.Combine(stagingDir, SanitizeFileName(release.AssetName, "update.zip"));
            var extractDir = Path.Combine(stagingDir, "extracted");

            progress?.Report(new UpdateDownloadProgress(UpdateDownloadStage.Downloading, 0, release.AssetSizeBytes > 0 ? release.AssetSizeBytes : null));

            await DownloadFileAsync(new Uri(release.ChecksumsDownloadUrl), checksumsPath, null, UpdateDownloadStage.Downloading, timeoutCts.Token)
                .ConfigureAwait(false);

            await DownloadFileAsync(new Uri(release.AssetDownloadUrl), zipPath, progress, UpdateDownloadStage.Downloading, timeoutCts.Token)
                .ConfigureAwait(false);

            progress?.Report(new UpdateDownloadProgress(UpdateDownloadStage.Verifying, 0, null));

            var checksumsContent = await File.ReadAllTextAsync(checksumsPath, timeoutCts.Token).ConfigureAwait(false);
            if (!Sha256SumsParser.TryGetExpectedHash(checksumsContent, release.AssetName, out var expectedHash))
            {
                return new UpdateInstallResult(
                    Succeeded: false,
                    Message: $"Checksum entry for '{release.AssetName}' was not found in {GitHubUpdateClient.ChecksumsFileName}.",
                    ReleasePageUrl: release.ReleasePageUrl);
            }

            var actualHash = await ComputeSha256HexAsync(zipPath, timeoutCts.Token).ConfigureAwait(false);
            if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
            {
                return new UpdateInstallResult(
                    Succeeded: false,
                    Message: "SHA-256 verification failed. The downloaded archive may be corrupted or tampered with.",
                    ReleasePageUrl: release.ReleasePageUrl);
            }

            timeoutCts.Token.ThrowIfCancellationRequested();
            progress?.Report(new UpdateDownloadProgress(UpdateDownloadStage.Extracting, 0, null));

            string extractedRoot;
            try
            {
                extractedRoot = ExtractAndValidateZip(zipPath, extractDir, executableName);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                return new UpdateInstallResult(
                    Succeeded: false,
                    Message: $"Failed to extract update archive: {ex.Message}",
                    ReleasePageUrl: release.ReleasePageUrl);
            }

            timeoutCts.Token.ThrowIfCancellationRequested();
            progress?.Report(new UpdateDownloadProgress(UpdateDownloadStage.Applying, 0, null));

            var replaceResult = ReplaceFilesAtomically(
                installDir,
                currentExe!,
                extractedRoot,
                executableName,
                Environment.ProcessId,
                release.ReleasePageUrl,
                launchNewProcess,
                beforeSwapNewFileHook: null,
                silentUpdatedToVersion: silentUpdatedToVersion,
                launchNewProcessWithArgs: _launchNewProcessWithArgs);

            if (replaceResult.Succeeded && prepareExitAndReleaseMutex is not null)
                await prepareExitAndReleaseMutex().ConfigureAwait(false);

            return replaceResult;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new UpdateInstallResult(
                Succeeded: false,
                Message: "Update download timed out.",
                ReleasePageUrl: release.ReleasePageUrl);
        }
        catch (HttpRequestException ex)
        {
            return new UpdateInstallResult(
                Succeeded: false,
                Message: $"Failed to download update: {ex.Message}",
                ReleasePageUrl: release.ReleasePageUrl);
        }
        catch (Exception ex)
        {
            return new UpdateInstallResult(
                Succeeded: false,
                Message: $"Update failed: {ex.Message}",
                ReleasePageUrl: release.ReleasePageUrl);
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }
    }

    public static async Task<string> ComputeSha256HexAsync(string filePath, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, useAsync: true);
        var hashBytes = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    /// <summary>
    /// Extracts a zip archive while rejecting Zip-Slip path traversal attempts, and returns
    /// the directory containing the expected executable.
    /// </summary>
    public static string ExtractAndValidateZip(string zipPath, string extractDir, string expectedExecutableName)
    {
        Directory.CreateDirectory(extractDir);
        var fullExtractDir = EnsureTrailingSeparator(Path.GetFullPath(extractDir));

        string? matchedExePath = null;

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.FullName))
                continue;

            var normalizedEntry = entry.FullName.Replace('/', Path.DirectorySeparatorChar)
                                                .Replace('\\', Path.DirectorySeparatorChar);

            var destPath = Path.GetFullPath(Path.Combine(fullExtractDir, normalizedEntry));
            if (!destPath.StartsWith(fullExtractDir, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Archive entry '{entry.FullName}' escapes extraction directory (Zip-Slip detected).");

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(destPath);
                continue;
            }

            var parentDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
                Directory.CreateDirectory(parentDir);

            entry.ExtractToFile(destPath, overwrite: true);

            if (string.Equals(Path.GetFileName(destPath), expectedExecutableName, StringComparison.OrdinalIgnoreCase))
            {
                if (matchedExePath is null || destPath.Length < matchedExePath.Length)
                    matchedExePath = destPath;
            }
        }

        if (matchedExePath is null)
            throw new InvalidDataException($"Expected executable '{expectedExecutableName}' was not found in the update archive.");

        return Path.GetDirectoryName(matchedExePath)!;
    }

    /// <summary>
    /// Performs same-volume staged replacement ('.new' -> '.old' -> swap) with full rollback
    /// if any file move or process launch fails.
    /// </summary>
    public static UpdateInstallResult ReplaceFilesAtomically(
        string installDir,
        string currentExePath,
        string extractedRootDir,
        string targetExecutableName,
        int currentPid,
        string? releasePageUrl = null,
        Func<string, int, bool>? launchNewProcess = null,
        Action<string>? beforeSwapNewFileHook = null,
        string? silentUpdatedToVersion = null,
        Func<string, int, string, bool>? launchNewProcessWithArgs = null)
    {
        var fullExtractRoot = EnsureTrailingSeparator(Path.GetFullPath(extractedRootDir));
        var filesToInstall = Directory.EnumerateFiles(extractedRootDir, "*", SearchOption.AllDirectories)
            .OrderBy(f => string.Equals(Path.GetFileName(f), targetExecutableName, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ToList();

        if (filesToInstall.Count == 0)
        {
            return new UpdateInstallResult(
                Succeeded: false,
                Message: "Update archive contained no files to install.",
                ReleasePageUrl: releasePageUrl);
        }

        var stagedFiles = new List<(string DestPath, string StagedNewPath, string? BackupOldPath, bool Existed)>();
        var movedToBackup = new List<(string DestPath, string BackupOldPath)>();
        var movedNewIntoPlace = new List<(string DestPath, string? BackupOldPath, bool Existed)>();
        string? primaryBackupPath = null;

        try
        {
            // Phase 1: copy all extracted files onto the target volume as '<dest>.new'.
            foreach (var sourceFile in filesToInstall)
            {
                var relPath = Path.GetFullPath(sourceFile)[fullExtractRoot.Length..];
                var destPath = string.Equals(Path.GetFileName(sourceFile), targetExecutableName, StringComparison.OrdinalIgnoreCase) &&
                               string.IsNullOrEmpty(Path.GetDirectoryName(relPath))
                    ? currentExePath
                    : Path.Combine(installDir, relPath);

                var destDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrWhiteSpace(destDir))
                    Directory.CreateDirectory(destDir);

                var stagedNew = destPath + ".new";
                File.Copy(sourceFile, stagedNew, overwrite: true);

                bool existed = File.Exists(destPath);
                string? backupOld = existed ? ReserveBackupPath(destPath, currentPid) : null;
                stagedFiles.Add((destPath, stagedNew, backupOld, existed));

                if (string.Equals(destPath, currentExePath, StringComparison.OrdinalIgnoreCase))
                    primaryBackupPath = backupOld;
            }

            // Phase 2: atomically rename existing files to '.old', then move '.new' into place.
            foreach (var item in stagedFiles)
            {
                if (item.Existed && item.BackupOldPath is not null)
                {
                    File.Move(item.DestPath, item.BackupOldPath);
                    movedToBackup.Add((item.DestPath, item.BackupOldPath));
                }

                beforeSwapNewFileHook?.Invoke(item.DestPath);

                File.Move(item.StagedNewPath, item.DestPath);
                movedNewIntoPlace.Add((item.DestPath, item.BackupOldPath, item.Existed));
            }

            // Phase 3: launch the newly installed executable with '--wait-pid <oldPid>' (and optional '--updated-to <ver>').
            var restartArgs = SingleInstanceHandoff.BuildRestartArguments(currentPid, silentUpdatedToVersion);
            bool started;
            if (launchNewProcessWithArgs is not null)
            {
                started = launchNewProcessWithArgs(currentExePath, currentPid, restartArgs);
            }
            else if (launchNewProcess is not null)
            {
                started = launchNewProcess(currentExePath, currentPid);
            }
            else
            {
                var startInfo = new ProcessStartInfo(currentExePath, restartArgs)
                {
                    WorkingDirectory = installDir,
                    UseShellExecute = false
                };
                using var proc = Process.Start(startInfo);
                started = proc is not null;
            }

            if (!started)
            {
                Rollback(movedNewIntoPlace, movedToBackup, stagedFiles);
                return new UpdateInstallResult(
                    Succeeded: false,
                    Message: "Failed to start the updated application. The previous version has been restored.",
                    ReleasePageUrl: releasePageUrl);
            }

            return new UpdateInstallResult(
                Succeeded: true,
                ReleasePageUrl: releasePageUrl,
                BackupPath: primaryBackupPath);
        }
        catch (Exception ex)
        {
            Rollback(movedNewIntoPlace, movedToBackup, stagedFiles);
            return new UpdateInstallResult(
                Succeeded: false,
                Message: $"Failed to apply update (previous version restored): {ex.Message}",
                ReleasePageUrl: releasePageUrl);
        }
    }

    private static string ReserveBackupPath(string destPath, int currentPid)
    {
        var preferred = destPath + ".old";
        if (File.Exists(preferred))
        {
            try
            {
                File.SetAttributes(preferred, FileAttributes.Normal);
                File.Delete(preferred);
                return preferred;
            }
            catch
            {
                // Locked by an older exiting instance; use PID-scoped fallback.
            }
        }
        else
        {
            return preferred;
        }

        var pidBackup = $"{destPath}.old.{currentPid}";
        if (!File.Exists(pidBackup))
            return pidBackup;

        return $"{destPath}.old.{currentPid}.{Guid.NewGuid():N}";
    }

    private static void Rollback(
        List<(string DestPath, string? BackupOldPath, bool Existed)> movedNewIntoPlace,
        List<(string DestPath, string BackupOldPath)> movedToBackup,
        List<(string DestPath, string StagedNewPath, string? BackupOldPath, bool Existed)> stagedFiles)
    {
        // First move newly placed files back out of the way.
        var restored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = movedNewIntoPlace.Count - 1; i >= 0; i--)
        {
            var item = movedNewIntoPlace[i];
            try
            {
                if (File.Exists(item.DestPath))
                {
                    if (item.Existed)
                    {
                        var failedPath = $"{item.DestPath}.failed.{Guid.NewGuid():N}";
                        File.Move(item.DestPath, failedPath);
                        TryDeleteFile(failedPath);
                    }
                    else
                    {
                        File.Delete(item.DestPath);
                    }
                }
            }
            catch
            {
                // Best effort during rollback.
            }

            if (item.Existed && item.BackupOldPath is not null)
            {
                try
                {
                    if (File.Exists(item.BackupOldPath) && !File.Exists(item.DestPath))
                    {
                        File.Move(item.BackupOldPath, item.DestPath);
                        restored.Add(item.DestPath);
                    }
                }
                catch
                {
                    // Best effort during rollback.
                }
            }
        }

        // Restore any backups that were moved out before a subsequent step failed.
        for (int i = movedToBackup.Count - 1; i >= 0; i--)
        {
            var item = movedToBackup[i];
            if (restored.Contains(item.DestPath))
                continue;

            try
            {
                if (File.Exists(item.BackupOldPath) && !File.Exists(item.DestPath))
                    File.Move(item.BackupOldPath, item.DestPath);
            }
            catch
            {
                // Best effort during rollback.
            }
        }

        // Clean up any leftover staged '.new' files.
        foreach (var item in stagedFiles)
            TryDeleteFile(item.StagedNewPath);
    }

    private async Task DownloadFileAsync(
        Uri uri,
        string destinationPath,
        IProgress<UpdateDownloadProgress>? progress,
        UpdateDownloadStage stage,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("WinTrayUiKit-Updater/1.1");

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        long? totalBytes = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var target = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true);

        var buffer = new byte[CopyBufferSize];
        long totalRead = 0;
        long lastReported = -1;

        while (true)
        {
            int read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;

            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            totalRead += read;

            if (progress is not null && (totalRead - lastReported >= 32768 || (totalBytes.HasValue && totalRead >= totalBytes.Value)))
            {
                lastReported = totalRead;
                progress.Report(new UpdateDownloadProgress(stage, totalRead, totalBytes));
            }
        }

        progress?.Report(new UpdateDownloadProgress(stage, totalRead, totalBytes ?? totalRead));
    }

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;

    private static string SanitizePathSegment(string value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(value.Select(c => invalid.Contains(c) || c is '/' or '\\' ? '_' : c).ToArray()).Trim();
        return cleaned.Length > 0 ? cleaned : fallback;
    }

    private static string SanitizeFileName(string value, string fallback)
    {
        var leaf = Path.GetFileName(value);
        return SanitizePathSegment(leaf, fallback);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignore cleanup failure.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Ignore cleanup failure.
        }
    }

    public void Dispose()
    {
        if (_disposeClient)
            _httpClient.Dispose();
    }
}
