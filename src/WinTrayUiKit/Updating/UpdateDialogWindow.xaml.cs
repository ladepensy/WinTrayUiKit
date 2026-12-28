using System.Diagnostics;
using System.Windows;

namespace WinTrayUiKit.Updating;

/// <summary>
/// Win11 Slate themed software update dialog using WinTrayUiKit DynamicResource tokens.
/// Supports checking, displaying release notes, skipping versions, downloading with SHA-256
/// verification, cancellation, read-only directory warnings, and error states.
/// </summary>
public partial class UpdateDialogWindow : Window
{
    private readonly UpdateCoordinator _coordinator;
    private readonly UpdateDialogStrings _strings;
    private readonly bool _checkOnOpen;

    private CancellationTokenSource? _activeCts;
    private UpdateReleaseInfo? _currentRelease;
    private string? _releasePageUrl;
    private bool _isDownloading;
    private bool _isChecking;
    private bool _isClosingAfterSuccess;

    public UpdateDialogWindow(
        UpdateCoordinator coordinator,
        UpdateDialogStrings? strings = null,
        bool checkOnOpen = true)
    {
        ArgumentNullException.ThrowIfNull(coordinator);

        _coordinator = coordinator;
        _strings = strings ?? new UpdateDialogStrings();
        _checkOnOpen = checkOnOpen;

        InitializeComponent();
        ThemeManager.AttachWindowTheme(this);

        Title = _strings.WindowTitle;
        CurrentVersionLabelText.Text = _strings.CurrentVersionLabel;
        NewVersionLabelText.Text = _strings.NewVersionLabel;
        FlavorLabelText.Text = _strings.FlavorLabel;
        PublishedLabelText.Text = _strings.PublishedLabel;
        ReleaseNotesLabelText.Text = _strings.ReleaseNotesLabel;
        SkipButton.Content = _strings.SkipVersionButton;
        OpenReleasePageButton.Content = _strings.OpenReleasePageButton;

        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        var state = _coordinator.State;
        if (state.AvailableUpdate is { } available)
        {
            ShowUpdateAvailable(available);
            return;
        }

        if (_checkOnOpen)
            await RunCheckAsync();
        else
            ShowUpToDate(state.CurrentVersion);
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_activeCts is not null && !_isClosingAfterSuccess)
        {
            try { _activeCts.Cancel(); } catch { }
        }
    }

    private async Task RunCheckAsync()
    {
        if (_isChecking || _isDownloading)
            return;

        _isChecking = true;
        _currentRelease = null;
        _releasePageUrl = GitHubUpdateClient.BuildReleasesPageUrl(_coordinator.Options);

        TitleText.Text = _strings.WindowTitle;
        SubtitleText.Text = _strings.CheckingMessage;

        MetadataCard.Visibility = Visibility.Collapsed;
        NotesSection.Visibility = Visibility.Collapsed;
        BannerBorder.Visibility = Visibility.Collapsed;
        ProgressSection.Visibility = Visibility.Visible;
        ProgressStatusText.Text = _strings.CheckingMessage;
        ProgressPercentText.Text = string.Empty;
        DownloadProgressBar.IsIndeterminate = true;

        SkipButton.Visibility = Visibility.Collapsed;
        OpenReleasePageButton.Visibility = Visibility.Collapsed;
        PrimaryButton.Visibility = Visibility.Collapsed;
        SecondaryButton.Content = _strings.CloseButton;
        SecondaryButton.IsEnabled = true;

        try
        {
            _activeCts?.Dispose();
            _activeCts = new CancellationTokenSource();
            var result = await _coordinator.CheckNowAsync(manual: true, _activeCts.Token);

            if (!IsLoaded)
                return;

            _releasePageUrl = result.ReleasePageUrl ?? _releasePageUrl;

            if (result.IsUpdateAvailable && result.Update is { } update)
            {
                ShowUpdateAvailable(update);
            }
            else if (result.IsUpToDate)
            {
                ShowUpToDate(result.CurrentVersion);
            }
            else
            {
                ShowCheckError(result);
            }
        }
        catch (OperationCanceledException)
        {
            // Window closing or cancelled.
        }
        catch (Exception ex)
        {
            if (IsLoaded)
                ShowErrorBanner(_strings.ErrorTitle, ex.Message, allowRetry: true);
        }
        finally
        {
            _isChecking = false;
            _activeCts?.Dispose();
            _activeCts = null;
        }
    }

    private void ShowUpdateAvailable(UpdateReleaseInfo release)
    {
        _currentRelease = release;
        _releasePageUrl = release.ReleasePageUrl;

        TitleText.Text = string.Format(_strings.UpdateAvailableTitleFormat, release.Version.ToTagString());
        SubtitleText.Text = _coordinator.Options.AppDisplayName;

        CurrentVersionValueText.Text = _coordinator.CurrentVersion.ToTagString();
        NewVersionValueText.Text = release.Version.ToTagString();
        FlavorValueText.Text = release.Flavor == DistributionFlavor.Standalone
            ? _strings.FlavorStandalone
            : _strings.FlavorFrameworkDependent;
        PublishedValueText.Text = release.PublishedAt is { } dt
            ? dt.ToLocalTime().ToString("yyyy-MM-dd")
            : "—";

        ReleaseNotesBox.Text = string.IsNullOrWhiteSpace(release.ReleaseNotes)
            ? _strings.NoReleaseNotes
            : release.ReleaseNotes.Trim();

        MetadataCard.Visibility = Visibility.Visible;
        NotesSection.Visibility = Visibility.Visible;
        ProgressSection.Visibility = Visibility.Collapsed;
        BannerBorder.Visibility = Visibility.Collapsed;

        SkipButton.Visibility = Visibility.Visible;
        SkipButton.IsEnabled = true;
        OpenReleasePageButton.Visibility = Visibility.Visible;

        SecondaryButton.Content = _strings.LaterButton;
        SecondaryButton.IsEnabled = true;

        PrimaryButton.Content = _strings.InstallButton;
        PrimaryButton.Visibility = Visibility.Visible;
        PrimaryButton.IsEnabled = true;
    }

    private void ShowUpToDate(SemanticVersion currentVersion)
    {
        _currentRelease = null;

        TitleText.Text = _strings.UpToDateTitle;
        SubtitleText.Text = string.Format(
            _strings.UpToDateMessageFormat,
            _coordinator.Options.AppDisplayName,
            currentVersion.ToTagString());

        MetadataCard.Visibility = Visibility.Collapsed;
        NotesSection.Visibility = Visibility.Collapsed;
        ProgressSection.Visibility = Visibility.Collapsed;
        BannerBorder.Visibility = Visibility.Collapsed;

        SkipButton.Visibility = Visibility.Collapsed;
        OpenReleasePageButton.Visibility = string.IsNullOrWhiteSpace(_releasePageUrl)
            ? Visibility.Collapsed
            : Visibility.Visible;

        PrimaryButton.Visibility = Visibility.Collapsed;
        SecondaryButton.Content = _strings.CloseButton;
        SecondaryButton.IsEnabled = true;
    }

    private void ShowCheckError(UpdateCheckResult result)
    {
        var detail = result.Outcome switch
        {
            UpdateCheckOutcome.RateLimited => result.Message ?? _strings.RateLimitedMessage,
            UpdateCheckOutcome.NotFound => _strings.NotFoundMessage,
            _ => result.Message ?? _strings.ErrorTitle
        };

        ShowErrorBanner(_strings.ErrorTitle, detail, allowRetry: true);
    }

    private void ShowErrorBanner(string title, string message, bool allowRetry, bool isWarning = false)
    {
        TitleText.Text = title;
        SubtitleText.Text = _coordinator.Options.AppDisplayName;

        ProgressSection.Visibility = Visibility.Collapsed;
        BannerBorder.Visibility = Visibility.Visible;
        BannerText.Text = message;
        BannerText.SetResourceReference(
            System.Windows.Controls.TextBlock.ForegroundProperty,
            isWarning ? "StatusWarnBrush" : "StatusDangerBrush");

        if (_currentRelease is null)
        {
            MetadataCard.Visibility = Visibility.Collapsed;
            NotesSection.Visibility = Visibility.Collapsed;
            SkipButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            SkipButton.Visibility = Visibility.Visible;
            SkipButton.IsEnabled = true;
        }

        OpenReleasePageButton.Visibility = string.IsNullOrWhiteSpace(_releasePageUrl)
            ? Visibility.Collapsed
            : Visibility.Visible;

        SecondaryButton.Content = _strings.CloseButton;
        SecondaryButton.IsEnabled = true;

        if (allowRetry)
        {
            PrimaryButton.Content = _currentRelease is not null ? _strings.InstallButton : _strings.RetryButton;
            PrimaryButton.Visibility = Visibility.Visible;
            PrimaryButton.IsEnabled = true;
        }
        else
        {
            PrimaryButton.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowProgress(UpdateDownloadProgress progress)
    {
        ProgressSection.Visibility = Visibility.Visible;
        BannerBorder.Visibility = Visibility.Collapsed;

        ProgressStatusText.Text = progress.Stage switch
        {
            UpdateDownloadStage.Downloading => _strings.StageDownloading,
            UpdateDownloadStage.Verifying => _strings.StageVerifying,
            UpdateDownloadStage.Extracting => _strings.StageExtracting,
            UpdateDownloadStage.Applying => _strings.StageApplying,
            _ => _strings.StageDownloading
        };

        if (progress.Stage == UpdateDownloadStage.Downloading && progress.Percentage is { } pct)
        {
            DownloadProgressBar.IsIndeterminate = false;
            DownloadProgressBar.Value = pct;
            ProgressPercentText.Text = $"{pct:0}%";
        }
        else
        {
            DownloadProgressBar.IsIndeterminate = true;
            ProgressPercentText.Text = progress.Stage == UpdateDownloadStage.Downloading && progress.BytesReceived > 0
                ? FormatBytes(progress.BytesReceived)
                : string.Empty;
        }
    }

    private async void OnPrimaryClick(object sender, RoutedEventArgs e)
    {
        if (_currentRelease is null)
        {
            await RunCheckAsync();
            return;
        }

        await StartDownloadAndInstallAsync(_currentRelease);
    }

    private async Task StartDownloadAndInstallAsync(UpdateReleaseInfo release)
    {
        if (_isDownloading || _isChecking)
            return;

        _isDownloading = true;
        SkipButton.IsEnabled = false;
        PrimaryButton.IsEnabled = false;
        SecondaryButton.Content = _strings.CancelButton;
        SecondaryButton.IsEnabled = true;

        ShowProgress(new UpdateDownloadProgress(UpdateDownloadStage.Downloading, 0, release.AssetSizeBytes > 0 ? release.AssetSizeBytes : null));

        var progress = new Progress<UpdateDownloadProgress>(p =>
        {
            if (Dispatcher.CheckAccess())
                ShowProgress(p);
            else
                Dispatcher.BeginInvoke(() => ShowProgress(p));
        });

        try
        {
            _activeCts?.Dispose();
            _activeCts = new CancellationTokenSource();

            var result = await _coordinator.DownloadAndInstallAsync(release, progress, _activeCts.Token);

            if (!IsLoaded)
                return;

            if (result.Succeeded)
            {
                _isClosingAfterSuccess = true;
                ProgressStatusText.Text = _strings.InstallSuccessRestarting;
                ProgressPercentText.Text = "100%";
                DownloadProgressBar.IsIndeterminate = false;
                DownloadProgressBar.Value = 100;
                SecondaryButton.IsEnabled = false;
                Close();
                return;
            }

            if (result.RequiresElevation)
            {
                _releasePageUrl = result.ReleasePageUrl ?? _releasePageUrl;
                ShowErrorBanner(_strings.NoWritePermissionTitle, _strings.NoWritePermissionMessage, allowRetry: false, isWarning: true);
                return;
            }

            if (result.IsDevelopmentHost)
            {
                _releasePageUrl = result.ReleasePageUrl ?? _releasePageUrl;
                ShowErrorBanner(_strings.WindowTitle, _strings.DevHostMessage, allowRetry: false, isWarning: true);
                return;
            }

            ShowErrorBanner(_strings.WindowTitle, result.Message ?? _strings.ErrorTitle, allowRetry: true);
        }
        catch (OperationCanceledException)
        {
            if (IsLoaded)
                ShowErrorBanner(_strings.WindowTitle, _strings.CancelledMessage, allowRetry: true, isWarning: true);
        }
        catch (Exception ex)
        {
            if (IsLoaded)
                ShowErrorBanner(_strings.WindowTitle, ex.Message, allowRetry: true);
        }
        finally
        {
            _isDownloading = false;
            _activeCts?.Dispose();
            _activeCts = null;
        }
    }

    private void OnSecondaryClick(object sender, RoutedEventArgs e)
    {
        if (_isDownloading || _isChecking)
        {
            try { _activeCts?.Cancel(); } catch { }
            return;
        }

        Close();
    }

    private void OnSkipClick(object sender, RoutedEventArgs e)
    {
        if (_currentRelease is { } release)
            _coordinator.SkipVersion(release.Version);

        Close();
    }

    private void OnOpenReleasePageClick(object sender, RoutedEventArgs e)
    {
        if (!GitHubUpdateClient.IsHttpsUrl(_releasePageUrl))
            return;

        try
        {
            Process.Start(new ProcessStartInfo(_releasePageUrl!)
            {
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore shell open failure.
        }
    }

    private static string FormatBytes(long bytes)
    {
        const double kb = 1024.0;
        const double mb = kb * 1024.0;
        return bytes >= mb
            ? $"{bytes / mb:0.0} MB"
            : $"{bytes / kb:0} KB";
    }
}
