using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace WinTrayUiKit.Updating;

/// <summary>
/// Coordinates smooth single-instance Mutex handoff and cleanup of leftover '.old' / '.new'
/// files across in-place updater restarts.
/// </summary>
public static class SingleInstanceHandoff
{
    public const string WaitPidArgument = "--wait-pid";
    public const string UpdatedToArgument = "--updated-to";

    public static string BuildRestartArguments(int oldPid, string? silentUpdatedToVersion = null)
    {
        var baseArgs = $"{WaitPidArgument} {oldPid}";
        if (string.IsNullOrWhiteSpace(silentUpdatedToVersion))
            return baseArgs;

        return $"{baseArgs} {UpdatedToArgument} {silentUpdatedToVersion.Trim()}";
    }

    public static bool TryParseWaitPid(string[]? args, out int oldPid)
    {
        oldPid = 0;
        if (args is null || args.Length == 0)
            return false;

        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.IsNullOrWhiteSpace(arg))
                continue;

            if (string.Equals(arg, WaitPidArgument, StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length && int.TryParse(args[i + 1], out int parsed) && parsed > 0)
                {
                    oldPid = parsed;
                    return true;
                }
                return false;
            }

            if (arg.StartsWith(WaitPidArgument + "=", StringComparison.OrdinalIgnoreCase))
            {
                var raw = arg[(WaitPidArgument.Length + 1)..];
                if (int.TryParse(raw, out int parsed) && parsed > 0)
                {
                    oldPid = parsed;
                    return true;
                }
                return false;
            }
        }

        return false;
    }

    public static bool TryParseUpdatedToVersion(string[]? args, out string? version)
    {
        version = null;
        if (args is null || args.Length == 0)
            return false;

        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.IsNullOrWhiteSpace(arg))
                continue;

            if (string.Equals(arg, UpdatedToArgument, StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length && SemanticVersion.TryParse(args[i + 1], out var parsed))
                {
                    version = parsed.ToString();
                    return true;
                }
                return false;
            }

            if (arg.StartsWith(UpdatedToArgument + "=", StringComparison.OrdinalIgnoreCase))
            {
                var raw = arg[(UpdatedToArgument.Length + 1)..];
                if (SemanticVersion.TryParse(raw, out var parsed))
                {
                    version = parsed.ToString();
                    return true;
                }
                return false;
            }
        }

        return false;
    }

    /// <summary>
    /// Waits for a restarting predecessor process (if '--wait-pid' is supplied) and
    /// best-effort cleans up leftover '*.old' / '*.old.*' / '*.new' files next to the executable.
    /// </summary>
    public static void PrepareOnStartup(
        string[]? args,
        int waitTimeoutMs = 15000,
        string? executablePath = null)
    {
        bool hadWaitPid = TryParseWaitPid(args, out int oldPid);
        if (hadWaitPid && oldPid != Environment.ProcessId)
            WaitForProcessExit(oldPid, waitTimeoutMs);

        var targetExe = executablePath ?? Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(targetExe))
        {
            int attempts = hadWaitPid ? 5 : 2;
            int delayMs = hadWaitPid ? 150 : 50;
            CleanupOldArtifacts(targetExe, attempts, delayMs);
        }
    }

    public static void WaitForProcessExit(int pid, int timeoutMs = 15000)
    {
        if (pid <= 0 || pid == Environment.ProcessId)
            return;

        try
        {
            using var process = Process.GetProcessById(pid);
            if (!process.HasExited)
                process.WaitForExit(Math.Max(0, timeoutMs));
        }
        catch (ArgumentException)
        {
            // Process already exited.
        }
        catch (InvalidOperationException)
        {
            // Process already exited or unavailable.
        }
        catch (Win32Exception)
        {
            // Insufficient permissions or exited.
        }
    }

    public static void CleanupOldArtifacts(string executablePath, int maxAttempts = 5, int retryDelayMs = 150)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            return;

        var dir = Path.GetDirectoryName(executablePath);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return;

        var exeName = Path.GetFileName(executablePath);
        for (int attempt = 0; attempt < Math.Max(1, maxAttempts); attempt++)
        {
            bool anyRemaining = false;
            try
            {
                var candidates = EnumerateCleanupCandidates(dir, exeName).ToList();
                foreach (var file in candidates)
                {
                    try
                    {
                        if (File.Exists(file))
                        {
                            File.SetAttributes(file, FileAttributes.Normal);
                            File.Delete(file);
                        }
                    }
                    catch
                    {
                        anyRemaining = true;
                    }
                }
            }
            catch
            {
                return;
            }

            if (!anyRemaining)
                return;

            if (attempt + 1 < maxAttempts && retryDelayMs > 0)
                Thread.Sleep(retryDelayMs);
        }
    }

    private static IEnumerable<string> EnumerateCleanupCandidates(string directory, string exeName)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.EnumerateFiles(directory))
        {
            var name = Path.GetFileName(file);
            if (IsUpdateArtifactFileName(name, exeName) && seen.Add(file))
                yield return file;
        }
    }

    internal static bool IsUpdateArtifactFileName(string fileName, string exeName)
    {
        if (string.Equals(fileName, exeName + ".old", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(fileName, exeName + ".new", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith(exeName + ".old.", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith(exeName + ".failed.", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Also cover companion executables / files replaced alongside the main exe.
        if (fileName.EndsWith(".exe.old", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith(".exe.new", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains(".exe.old.", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains(".exe.failed.", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Acquires a named single-instance Mutex. When '--wait-pid' is present, retries briefly
    /// until the exiting predecessor releases the Mutex.
    /// </summary>
    public static bool AcquireMutex(
        string mutexName,
        string[]? args,
        out Mutex? mutex,
        int handoffRetryMs = 5000)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mutexName);

        bool isHandoff = TryParseWaitPid(args, out _);
        var deadline = Environment.TickCount64 + Math.Max(0, handoffRetryMs);

        while (true)
        {
            Mutex? candidate = null;
            bool acquired = false;
            try
            {
                candidate = new Mutex(initiallyOwned: true, mutexName, out bool createdNew);
                if (createdNew)
                {
                    acquired = true;
                }
                else
                {
                    try
                    {
                        acquired = candidate.WaitOne(0, exitContext: false);
                    }
                    catch (AbandonedMutexException)
                    {
                        acquired = true;
                    }
                }
            }
            catch
            {
                candidate?.Dispose();
                mutex = null;
                return false;
            }

            if (acquired)
            {
                mutex = candidate;
                return true;
            }

            candidate.Dispose();

            if (!isHandoff || Environment.TickCount64 >= deadline)
            {
                mutex = null;
                return false;
            }

            Thread.Sleep(100);
        }
    }
}
