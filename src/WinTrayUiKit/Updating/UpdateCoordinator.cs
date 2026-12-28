namespace WinTrayUiKit.Updating;

/// <summary>
/// Manages background update scheduling (delayed first check, 24h throttle), skipped versions,
/// concurrency deduplication, fullscreen-aware update notifications, silent auto-install,
/// and download/install state transitions.
/// </summary>
public sealed class UpdateCoordinator : IDisposable
{
    private static readonly TimeSpan DefaultDeferredPollInterval = TimeSpan.FromMinutes(2);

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
    private readonly Func<bool> _getAutoInstallEnabled;
    private readonly Func<string?> _getLastNotifiedVersion;
    private readonly Action<string?> _setLastNotifiedVersion;
    private readonly Func<string?> _getPendingUpdatedNoticeVersion;
    private readonly Action<string?> _setPendingUpdatedNoticeVersion;
    private readonly Func<bool> _isFullscreenOrBusy;
    private readonly Func<bool> _canSilentInstallNow;
    private readonly TimeSpan _deferredActionPollInterval;

    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private readonly HashSet<SemanticVersion> _failedSilentVersions = new();
    private readonly object _stateLock = new();

    private CancellationTokenSource? _schedulerCts;
    private Task? _schedulerTask;
    private UpdateStateSnapshot _state;
    private bool _availableUpdateNeedsSilentProcessing;
    private bool _hasImmediateDeferredAction;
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

    /// <summary>
    /// Raised at most once per version when automatic silent install is disabled, a non-skipped
    /// update is available, and the user is not currently in fullscreen/busy/DND mode.
    /// </summary>
    public event EventHandler<UpdateReleaseInfo>? UpdateNotificationRequested;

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
        Func<Task>? prepareExitAndReleaseMutex = null,
        Func<bool>? getAutoInstallEnabled = null,
        Func<string?>? getLastNotifiedVersion = null,
        Action<string?>? setLastNotifiedVersion = null,
        Func<string?>? getPendingUpdatedNoticeVersion = null,
        Action<string?>? setPendingUpdatedNoticeVersion = null,
        Func<bool>? isFullscreenOrBusy = null,
        Func<bool>? canSilentInstallNow = null,
        TimeSpan? deferredActionPollInterval = null)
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
        _getAutoInstallEnabled = getAutoInstallEnabled ?? (() => false);
        _getLastNotifiedVersion = getLastNotifiedVersion ?? (() => null);
        _setLastNotifiedVersion = setLastNotifiedVersion ?? (_ => { });
        _getPendingUpdatedNoticeVersion = getPendingUpdatedNoticeVersion ?? (() => null);
        _setPendingUpdatedNoticeVersion = setPendingUpdatedNoticeVersion ?? (_ => { });
        _isFullscreenOrBusy = isFullscreenOrBusy ?? FullscreenStateChecker.IsFullscreenOrBusy;
        _canSilentInstallNow = canSilentInstallNow ?? (() => true);
        _deferredActionPollInterval = deferredActionPollInterval is { } poll && poll > TimeSpan.Zero
            ? poll
            : DefaultDeferredPollInterval;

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

    /// <summary>
    /// Records the '--updated-to &lt;ver&gt;' startup argument if present, or clears any stale
    /// persisted marker pointing to a version newer than the currently running version.
    /// </summary>
    public void RecordPendingUpdatedNoticeFromStartupArgs(string[]? args)
    {
        if (SingleInstanceHandoff.TryParseUpdatedToVersion(args, out var rawUpdatedVersion) &&
            SemanticVersion.TryParse(rawUpdatedVersion, out var updatedVersion))
        {
            SetPendingUpdatedNoticeVersionSafe(updatedVersion <= CurrentVersion ? updatedVersion.ToString() : null);
            return;
        }

        var existing = GetPendingUpdatedNoticeVersionSafe();
        if (!string.IsNullOrWhiteSpace(existing))
        {
            if (!SemanticVersion.TryParse(existing, out var pendingVersion) || pendingVersion > CurrentVersion)
                SetPendingUpdatedNoticeVersionSafe(null);
        }
    }

    /// <summary>
    /// Atomically reads and clears the pending silent-update completion marker so the user
    /// sees the "updated to vX.Y.Z" notice exactly once on their next tray icon click.
    /// Returns a formatted version tag (e.g. "v1.2.3"), or null if none is pending.
    /// </summary>
    public string? ConsumePendingUpdatedNotice()
    {
        string? raw;
        lock (_stateLock)
        {
            raw = GetPendingUpdatedNoticeVersionSafe();
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            SetPendingUpdatedNoticeVersionSafe(null);
        }

        return SemanticVersion.TryParse(raw, out var version)
            ? version.ToTagString()
            : null;
    }

    /// <summary>
    /// Wakes the background scheduler immediately when the user enables automatic silent updates
    /// while a discovered update is already waiting in memory.
    /// </summary>
    public void NotifyAutoInstallSettingChanged()
    {
        bool shouldWake;
        lock (_stateLock)
        {
            shouldWake = !_disposed && GetAutoInstallEnabledSafe() && _state.AvailableUpdate is not null;
            if (shouldWake)
            {
                _availableUpdateNeedsSilentProcessing = true;
                _hasImmediateDeferredAction = true;
            }
        }

        if (shouldWake)
            SignalWake();
    }

    private async Task RunSchedulerLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            var initialDelay = _options.StartupDelay > TimeSpan.Zero ? _options.StartupDelay : TimeSpan.Zero;
            if (initialDelay > TimeSpan.Zero)
                await WaitForWakeOrDelayAsync(initialDelay, cancellationToken).ConfigureAwait(false);

            while (!cancellationToken.IsCancellationRequested)
            {
                bool immediate;
                lock (_stateLock)
                {
                    immediate = _hasImmediateDeferredAction;
                    _hasImmediateDeferredAction = false;
                }

                if (immediate)
                    await TryProcessPendingUpdateAsync(cancellationToken).ConfigureAwait(false);

                TimeSpan nextWait;
                if (GetAutoCheckEnabledSafe())
                {
                    var remaining = GetRemainingThrottleDelay();
                    if (remaining <= TimeSpan.Zero)
                    {
                        await CheckNowAsync(manual: false, cancellationToken).ConfigureAwait(false);
                        nextWait = _options.CheckInterval > TimeSpan.Zero ? _options.CheckInterval : TimeSpan.FromHours(24);
                    }
                    else
                    {
                        if (!immediate && HasPendingDeferredAction())
                            await TryProcessPendingUpdateAsync(cancellationToken).ConfigureAwait(false);

                        nextWait = remaining;
                    }
                }
                else
                {
                    if (!immediate && HasPendingDeferredAction())
                        await TryProcessPendingUpdateAsync(cancellationToken).ConfigureAwait(false);

                    nextWait = _options.CheckInterval > TimeSpan.Zero ? _options.CheckInterval : TimeSpan.FromHours(24);
                }

                if (HasPendingDeferredAction() && _deferredActionPollInterval < nextWait)
                    nextWait = _deferredActionPollInterval;

                if (nextWait > TimeSpan.Zero)
                    await WaitForWakeOrDelayAsync(nextWait, cancellationToken).ConfigureAwait(false);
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

        UpdateReleaseInfo? silentDiscoveredUpdate = null;
        UpdateCheckResult finalResult;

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
                    lock (_stateLock)
                        _availableUpdateNeedsSilentProcessing = false;
                    SetState(new UpdateStateSnapshot(
                        UpdateStatus.UpToDate,
                        CurrentVersion,
                        Flavor,
                        AvailableUpdate: null,
                        LastCheckResult: skippedResult));
                    return skippedResult;
                }

                lock (_stateLock)
                    _availableUpdateNeedsSilentProcessing = !manual;

                SetState(new UpdateStateSnapshot(
                    UpdateStatus.UpdateAvailable,
                    CurrentVersion,
                    Flavor,
                    AvailableUpdate: update,
                    LastCheckResult: result));

                if (!manual)
                    silentDiscoveredUpdate = update;

                finalResult = result;
            }
            else if (result.Outcome == UpdateCheckOutcome.UpToDate)
            {
                lock (_stateLock)
                    _availableUpdateNeedsSilentProcessing = false;

                SetState(new UpdateStateSnapshot(
                    UpdateStatus.UpToDate,
                    CurrentVersion,
                    Flavor,
                    AvailableUpdate: null,
                    LastCheckResult: result));
                return result;
            }
            else
            {
                lock (_stateLock)
                    _availableUpdateNeedsSilentProcessing = false;

                SetState(new UpdateStateSnapshot(
                    UpdateStatus.Error,
                    CurrentVersion,
                    Flavor,
                    AvailableUpdate: null,
                    LastCheckResult: result,
                    ErrorMessage: result.Message));
                return result;
            }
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

        if (silentDiscoveredUpdate is not null)
            await TryProcessSilentUpdateAsync(silentDiscoveredUpdate, cancellationToken).ConfigureAwait(false);

        return finalResult;
    }

    public void SkipVersion(SemanticVersion version)
    {
        try { _setSkippedVersion(version.ToString()); } catch { }

        bool clearState;
        lock (_stateLock)
        {
            clearState = _state.AvailableUpdate is { } available && available.Version == version;
            if (clearState)
                _availableUpdateNeedsSilentProcessing = false;
        }

        if (clearState)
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

    public Task<UpdateInstallResult> DownloadAndInstallAsync(
        UpdateReleaseInfo release,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return DownloadAndInstallInternalAsync(
            release,
            progress,
            silentUpdatedToVersion: null,
            cancellationToken);
    }

    private async Task<UpdateInstallResult> DownloadAndInstallInternalAsync(
        UpdateReleaseInfo release,
        IProgress<UpdateDownloadProgress>? progress,
        string? silentUpdatedToVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(release);

        bool isSilent = !string.IsNullOrWhiteSpace(silentUpdatedToVersion);

        if (!await _operationGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return new UpdateInstallResult(
                Succeeded: false,
                Message: "Another update operation is already in progress.",
                ReleasePageUrl: release.ReleasePageUrl);
        }

        bool pendingMarkerPersisted = false;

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
                if (isSilent && p.Stage == UpdateDownloadStage.Applying && !pendingMarkerPersisted)
                {
                    pendingMarkerPersisted = true;
                    SetPendingUpdatedNoticeVersionSafe(silentUpdatedToVersion);
                }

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
                cancellationToken,
                silentUpdatedToVersion: silentUpdatedToVersion).ConfigureAwait(false);

            if (!result.Succeeded)
            {
                if (isSilent)
                {
                    if (pendingMarkerPersisted)
                        SetPendingUpdatedNoticeVersionSafe(null);

                    lock (_stateLock)
                    {
                        _failedSilentVersions.Add(release.Version);
                        _availableUpdateNeedsSilentProcessing = false;
                    }
                }

                SetState(new UpdateStateSnapshot(
                    UpdateStatus.UpdateAvailable,
                    CurrentVersion,
                    Flavor,
                    AvailableUpdate: release,
                    LastCheckResult: State.LastCheckResult,
                    ErrorMessage: result.Message));
            }
            else if (isSilent)
            {
                lock (_stateLock)
                    _availableUpdateNeedsSilentProcessing = false;
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            if (isSilent && pendingMarkerPersisted)
                SetPendingUpdatedNoticeVersionSafe(null);

            SetState(new UpdateStateSnapshot(
                UpdateStatus.UpdateAvailable,
                CurrentVersion,
                Flavor,
                AvailableUpdate: release,
                LastCheckResult: State.LastCheckResult));
            throw;
        }
        catch (Exception ex)
        {
            if (isSilent)
            {
                if (pendingMarkerPersisted)
                    SetPendingUpdatedNoticeVersionSafe(null);

                lock (_stateLock)
                {
                    _failedSilentVersions.Add(release.Version);
                    _availableUpdateNeedsSilentProcessing = false;
                }
            }

            SetState(new UpdateStateSnapshot(
                UpdateStatus.UpdateAvailable,
                CurrentVersion,
                Flavor,
                AvailableUpdate: release,
                LastCheckResult: State.LastCheckResult,
                ErrorMessage: ex.Message));

            return new UpdateInstallResult(
                Succeeded: false,
                Message: ex.Message,
                ReleasePageUrl: release.ReleasePageUrl);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private Task TryProcessPendingUpdateAsync(CancellationToken cancellationToken)
    {
        UpdateReleaseInfo? update;
        lock (_stateLock)
        {
            if (!_availableUpdateNeedsSilentProcessing)
                return Task.CompletedTask;
            update = _state.AvailableUpdate;
        }

        if (update is null)
            return Task.CompletedTask;

        return TryProcessSilentUpdateAsync(update, cancellationToken);
    }

    private async Task TryProcessSilentUpdateAsync(UpdateReleaseInfo update, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || _disposed)
            return;

        if (IsVersionSkipped(update.Version))
        {
            lock (_stateLock)
                _availableUpdateNeedsSilentProcessing = false;
            return;
        }

        // Branch A: automatic silent installation enabled.
        if (GetAutoInstallEnabledSafe())
        {
            lock (_stateLock)
            {
                if (_failedSilentVersions.Contains(update.Version))
                {
                    _availableUpdateNeedsSilentProcessing = false;
                    return;
                }
            }

            if (IsFullscreenOrBusySafe() || !CanSilentInstallNowSafe())
                return;

            await DownloadAndInstallInternalAsync(
                update,
                progress: null,
                silentUpdatedToVersion: update.Version.ToString(),
                cancellationToken).ConfigureAwait(false);
            return;
        }

        // Branch B: Plan B non-fullscreen system notification (at most once per version).
        bool shouldNotify = false;
        lock (_stateLock)
        {
            if (_state.AvailableUpdate is null || _state.AvailableUpdate.Version != update.Version)
            {
                _availableUpdateNeedsSilentProcessing = false;
                return;
            }

            if (IsSameVersion(GetLastNotifiedVersionSafe(), update.Version))
            {
                _availableUpdateNeedsSilentProcessing = false;
                return;
            }

            if (IsFullscreenOrBusySafe())
                return;

            SetLastNotifiedVersionSafe(update.Version.ToString());
            _availableUpdateNeedsSilentProcessing = false;
            shouldNotify = true;
        }

        if (shouldNotify)
        {
            try
            {
                UpdateNotificationRequested?.Invoke(this, update);
            }
            catch
            {
                // Never crash background loop from notification handlers.
            }
        }
    }

    private bool HasPendingDeferredAction()
    {
        UpdateReleaseInfo? available;
        bool needsProcessing;
        bool failedSilent;
        lock (_stateLock)
        {
            needsProcessing = _availableUpdateNeedsSilentProcessing;
            available = _state.AvailableUpdate;
            failedSilent = available is not null && _failedSilentVersions.Contains(available.Version);
        }

        if (!needsProcessing || available is null)
            return false;

        if (IsVersionSkipped(available.Version))
            return false;

        if (GetAutoInstallEnabledSafe())
            return !failedSilent;

        return !IsSameVersion(GetLastNotifiedVersionSafe(), available.Version);
    }

    private async Task WaitForWakeOrDelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await _wakeSignal.WaitAsync(delay, cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // Disposing during shutdown.
        }
    }

    private void SignalWake()
    {
        if (_disposed)
            return;

        try
        {
            _wakeSignal.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already signaled.
        }
        catch (ObjectDisposedException)
        {
            // Already disposed.
        }
    }

    private bool IsVersionSkipped(SemanticVersion version)
    {
        string? raw;
        try { raw = _getSkippedVersion(); } catch { return false; }
        return IsSameVersion(raw, version);
    }

    private static bool IsSameVersion(string? raw, SemanticVersion target) =>
        SemanticVersion.TryParse(raw, out var parsed) && parsed == target;

    private bool GetAutoCheckEnabledSafe()
    {
        try { return _getAutoCheckEnabled(); } catch { return false; }
    }

    private bool GetAutoInstallEnabledSafe()
    {
        try { return _getAutoInstallEnabled(); } catch { return false; }
    }

    private string? GetLastNotifiedVersionSafe()
    {
        try { return _getLastNotifiedVersion(); } catch { return null; }
    }

    private void SetLastNotifiedVersionSafe(string? version)
    {
        try { _setLastNotifiedVersion(version); } catch { }
    }

    private string? GetPendingUpdatedNoticeVersionSafe()
    {
        try { return _getPendingUpdatedNoticeVersion(); } catch { return null; }
    }

    private void SetPendingUpdatedNoticeVersionSafe(string? version)
    {
        try { _setPendingUpdatedNoticeVersion(version); } catch { }
    }

    private bool IsFullscreenOrBusySafe()
    {
        try { return _isFullscreenOrBusy(); } catch { return false; }
    }

    private bool CanSilentInstallNowSafe()
    {
        try { return _canSilentInstallNow(); } catch { return false; }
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
        _wakeSignal.Dispose();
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
