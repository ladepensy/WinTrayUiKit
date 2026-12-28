namespace WinTrayUiKit.Updating;

/// <summary>
/// Manages background update scheduling (delayed first check, 24h throttle), skipped versions,
/// concurrency deduplication, and download/install state transitions.
/// Silent checks never pop up UI or steal foreground focus.
/// </summary>
public sealed class UpdateCoordinator : IDisposable
{
    private readonly UpdateOptions _options;
    private readonly GitHubUpdateClient _client;
    private readonly UpdateInstaller _installer;
    private readonly bool _disposeDependencies;
    private readonly Func<bool> _getAutoCheckEnabled;
    private readonly Func<string?> _getSkippedVersion;
    private readonly Action<string?> _setSkippedVersion;
    private readonly Func<DateTimeOffset?> _getLastCheckUtc;
    private readonly Action<DateTimeOffset> _setLastCheckUtc;
    private readonly Func<DateTimeOffset> _utcNowProvider;
    private readonly Func<Task>? _prepareExitAndReleaseMutex;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly object _stateLock = new();

    private CancellationTokenSource? _schedulerCts;
    private Task? _schedulerTask;
    private UpdateStateSnapshot _state;
    private bool _disposed;

    public UpdateOptions Options => _options;
    public SemanticVersion CurrentVersion { get; }
    public DistributionFlavor Flavor { get; }

    public UpdateStateSnapshot State
    {
        get
        {
            lock (_stateLock)
                return _state;
        }
    }

    public event EventHandler<UpdateStateSnapshot>? StateChanged;

    public UpdateCoordinator(
        UpdateOptions options,
        Func<bool> getAutoCheckEnabled,
        Func<string?> getSkippedVersion,
        Action<string?> setSkippedVersion,
        Func<DateTimeOffset?> getLastCheckUtc,
        Action<DateTimeOffset> setLastCheckUtc,
        GitHubUpdateClient? client = null,
        UpdateInstaller? installer = null,
        Func<DateTimeOffset>? utcNowProvider = null,
        Func<Task>? prepareExitAndReleaseMutex = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(getAutoCheckEnabled);
        ArgumentNullException.ThrowIfNull(getSkippedVersion);
        ArgumentNullException.ThrowIfNull(setSkippedVersion);
        ArgumentNullException.ThrowIfNull(getLastCheckUtc);
        ArgumentNullException.ThrowIfNull(setLastCheckUtc);

        _options = options;
        _getAutoCheckEnabled = getAutoCheckEnabled;
        _getSkippedVersion = getSkippedVersion;
        _setSkippedVersion = setSkippedVersion;
        _getLastCheckUtc = getLastCheckUtc;
        _setLastCheckUtc = setLastCheckUtc;
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
        _prepareExitAndReleaseMutex = prepareExitAndReleaseMutex;

        if (client is null && installer is null)
        {
            _client = new GitHubUpdateClient();
            _installer = new UpdateInstaller();
            _disposeDependencies = true;
        }
        else
        {
            _client = client ?? new GitHubUpdateClient();
            _installer = installer ?? new UpdateInstaller();
            _disposeDependencies = client is null || installer is null;
        }

        CurrentVersion = options.ResolveCurrentVersion();
        Flavor = options.ResolveFlavor();
        _state = new UpdateStateSnapshot(UpdateStatus.Idle, CurrentVersion, Flavor);
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_stateLock)
        {
            if (_schedulerCts is not null)
                return;

            _schedulerCts = new CancellationTokenSource();
            var token = _schedulerCts.Token;
            _schedulerTask = Task.Run(() => RunSchedulerLoopAsync(token), token);
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        lock (_stateLock)
        {
            cts = _schedulerCts;
            _schedulerCts = null;
            _schedulerTask = null;
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
    }

    private async Task RunSchedulerLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            var initialDelay = _options.StartupDelay > TimeSpan.Zero ? _options.StartupDelay : TimeSpan.Zero;
            if (initialDelay > TimeSpan.Zero)
                await Task.Delay(initialDelay, cancellationToken).ConfigureAwait(false);

            while (!cancellationToken.IsCancellationRequested)
            {
                if (_getAutoCheckEnabled())
                {
                    var remaining = GetRemainingThrottleDelay();
                    if (remaining > TimeSpan.Zero)
                    {
                        await Task.Delay(remaining, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    await CheckNowAsync(manual: false, cancellationToken).ConfigureAwait(false);
                }

                var interval = _options.CheckInterval > TimeSpan.Zero ? _options.CheckInterval : TimeSpan.FromHours(24);
                await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch
        {
            // Never crash background thread.
        }
    }

    internal TimeSpan GetRemainingThrottleDelay()
    {
        var lastCheck = _getLastCheckUtc();
        if (lastCheck is null)
            return TimeSpan.Zero;

        var interval = _options.CheckInterval > TimeSpan.Zero ? _options.CheckInterval : TimeSpan.FromHours(24);
        var elapsed = _utcNowProvider() - lastCheck.Value;
        if (elapsed < TimeSpan.Zero || elapsed >= interval)
            return TimeSpan.Zero;

        return interval - elapsed;
    }

    public async Task<UpdateCheckResult> CheckNowAsync(bool manual = true, CancellationToken cancellationToken = default)
    {
        if (!await _operationGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            var current = State;
            return current.LastCheckResult ?? new UpdateCheckResult(
                UpdateCheckOutcome.UpToDate,
                CurrentVersion,
                Message: "An update operation is already in progress.");
        }

        try
        {
            if (!manual)
            {
                var remaining = GetRemainingThrottleDelay();
                if (remaining > TimeSpan.Zero)
                {
                    return State.LastCheckResult ?? new UpdateCheckResult(
                        UpdateCheckOutcome.UpToDate,
                        CurrentVersion,
                        Message: "Check skipped due to interval throttle.");
                }
            }

            var prevAvailable = State.AvailableUpdate;
            SetState(new UpdateStateSnapshot(
                UpdateStatus.Checking,
                CurrentVersion,
                Flavor,
                AvailableUpdate: manual ? null : prevAvailable));

            var result = await _client.CheckForUpdateAsync(_options, cancellationToken).ConfigureAwait(false);
            RecordLastCheckUtc();

            if (result.IsUpdateAvailable && result.Update is { } update)
            {
                if (!manual && IsVersionSkipped(update.Version))
                {
                    var skippedResult = result with
                    {
                        Outcome = UpdateCheckOutcome.UpToDate,
                        Update = null,
                        Message = $"Version {update.Version.ToTagString()} is skipped."
                    };
                    SetState(new UpdateStateSnapshot(
                        UpdateStatus.UpToDate,
                        CurrentVersion,
                        Flavor,
                        AvailableUpdate: null,
                        LastCheckResult: skippedResult));
                    return skippedResult;
                }

                SetState(new UpdateStateSnapshot(
                    UpdateStatus.UpdateAvailable,
                    CurrentVersion,
                    Flavor,
                    AvailableUpdate: update,
                    LastCheckResult: result));
                return result;
            }

            if (result.Outcome == UpdateCheckOutcome.UpToDate)
            {
                SetState(new UpdateStateSnapshot(
                    UpdateStatus.UpToDate,
                    CurrentVersion,
                    Flavor,
                    AvailableUpdate: null,
                    LastCheckResult: result));
                return result;
            }

            SetState(new UpdateStateSnapshot(
                UpdateStatus.Error,
                CurrentVersion,
                Flavor,
                AvailableUpdate: null,
                LastCheckResult: result,
                ErrorMessage: result.Message));
            return result;
        }
        catch (OperationCanceledException)
        {
            var restore = State.AvailableUpdate;
            SetState(new UpdateStateSnapshot(
                restore is not null ? UpdateStatus.UpdateAvailable : UpdateStatus.Idle,
                CurrentVersion,
                Flavor,
                AvailableUpdate: restore));
            throw;
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public void SkipVersion(SemanticVersion version)
    {
        try { _setSkippedVersion(version.ToString()); } catch { }

        var available = State.AvailableUpdate;
        if (available is not null && available.Version == version)
        {
            SetState(new UpdateStateSnapshot(
                UpdateStatus.UpToDate,
                CurrentVersion,
                Flavor,
                AvailableUpdate: null,
                LastCheckResult: State.LastCheckResult));
        }
    }

    public void ClearSkippedVersion()
    {
        try { _setSkippedVersion(null); } catch { }
    }

    public async Task<UpdateInstallResult> DownloadAndInstallAsync(
        UpdateReleaseInfo release,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);

        if (!await _operationGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return new UpdateInstallResult(
                Succeeded: false,
                Message: "Another update operation is already in progress.",
                ReleasePageUrl: release.ReleasePageUrl);
        }

        try
        {
            SetState(new UpdateStateSnapshot(
                UpdateStatus.Downloading,
                CurrentVersion,
                Flavor,
                AvailableUpdate: release,
                LastCheckResult: State.LastCheckResult,
                Progress: new UpdateDownloadProgress(UpdateDownloadStage.Downloading, 0, release.AssetSizeBytes > 0 ? release.AssetSizeBytes : null)));

            var wrappedProgress = new InlineProgress<UpdateDownloadProgress>(p =>
            {
                var status = p.Stage == UpdateDownloadStage.Applying ? UpdateStatus.Applying : UpdateStatus.Downloading;
                SetState(new UpdateStateSnapshot(
                    status,
                    CurrentVersion,
                    Flavor,
                    AvailableUpdate: release,
                    LastCheckResult: State.LastCheckResult,
                    Progress: p));
                progress?.Report(p);
            });

            var result = await _installer.DownloadAndInstallAsync(
                release,
                _options.Repo,
                _options.ExecutableName,
                _options.DownloadTimeout,
                _prepareExitAndReleaseMutex,
                wrappedProgress,
                cancellationToken).ConfigureAwait(false);

            if (!result.Succeeded)
            {
                SetState(new UpdateStateSnapshot(
                    UpdateStatus.UpdateAvailable,
                    CurrentVersion,
                    Flavor,
                    AvailableUpdate: release,
                    LastCheckResult: State.LastCheckResult,
                    ErrorMessage: result.Message));
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            SetState(new UpdateStateSnapshot(
                UpdateStatus.UpdateAvailable,
                CurrentVersion,
                Flavor,
                AvailableUpdate: release,
                LastCheckResult: State.LastCheckResult));
            throw;
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private bool IsVersionSkipped(SemanticVersion version)
    {
        string? raw;
        try { raw = _getSkippedVersion(); } catch { return false; }
        return SemanticVersion.TryParse(raw, out var skipped) && skipped == version;
    }

    private void RecordLastCheckUtc()
    {
        try { _setLastCheckUtc(_utcNowProvider()); } catch { }
    }

    private void SetState(UpdateStateSnapshot snapshot)
    {
        lock (_stateLock)
            _state = snapshot;

        StateChanged?.Invoke(this, snapshot);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
        _operationGate.Dispose();
        if (_disposeDependencies)
        {
            _client.Dispose();
            _installer.Dispose();
        }
    }

    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
