namespace WinTrayUiKit.Updating;

/// <summary>
/// Localizable text strings for <see cref="UpdateDialogWindow"/>.
/// Defaults are clean English strings ready for direct use or override by host apps.
/// </summary>
public sealed class UpdateDialogStrings
{
    public string WindowTitle { get; set; } = "Software Update";
    public string CheckingMessage { get; set; } = "Checking for updates...";
    public string UpToDateTitle { get; set; } = "You're up to date";
    public string UpToDateMessageFormat { get; set; } = "{0} {1} is the latest version available.";
    public string UpdateAvailableTitleFormat { get; set; } = "Update available — {0}";
    public string CurrentVersionLabel { get; set; } = "Current version";
    public string NewVersionLabel { get; set; } = "New version";
    public string FlavorLabel { get; set; } = "Package";
    public string FlavorStandalone { get; set; } = "Standalone";
    public string FlavorFrameworkDependent { get; set; } = "Framework-dependent";
    public string PublishedLabel { get; set; } = "Published";
    public string ReleaseNotesLabel { get; set; } = "Release notes";
    public string NoReleaseNotes { get; set; } = "No release notes provided.";
    public string InstallButton { get; set; } = "Update & Restart";
    public string LaterButton { get; set; } = "Later";
    public string SkipVersionButton { get; set; } = "Skip this version";
    public string OpenReleasePageButton { get; set; } = "Open release page";
    public string CancelButton { get; set; } = "Cancel";
    public string CloseButton { get; set; } = "Close";
    public string RetryButton { get; set; } = "Retry";
    public string StageDownloading { get; set; } = "Downloading update...";
    public string StageVerifying { get; set; } = "Verifying SHA-256 checksum...";
    public string StageExtracting { get; set; } = "Extracting update package...";
    public string StageApplying { get; set; } = "Applying update and restarting...";
    public string CancelledMessage { get; set; } = "Update download was cancelled.";
    public string ErrorTitle { get; set; } = "Update check failed";
    public string RateLimitedMessage { get; set; } = "GitHub API rate limit reached. Please try again later.";
    public string NotFoundMessage { get; set; } = "No published release was found (or the repository is private).";
    public string NoWritePermissionTitle { get; set; } = "Write permission required";
    public string NoWritePermissionMessage { get; set; } = "This installation folder is read-only. Please download and install the update manually from the release page.";
    public string DevHostMessage { get; set; } = "In-place update is disabled when running via 'dotnet run'.";
    public string InstallSuccessRestarting { get; set; } = "Update installed. Restarting...";
}
