namespace WinTrayUiKit.Updating;

public sealed class UpdateOptions
{
    public required string Owner { get; init; }
    public required string Repo { get; init; }
    public required string AppDisplayName { get; init; }
    public required string ExecutableName { get; init; }

    private string? _assetPrefix;
    public string AssetPrefix
    {
        get => string.IsNullOrWhiteSpace(_assetPrefix) ? Repo : _assetPrefix!;
        init => _assetPrefix = value;
    }

    public SemanticVersion? CurrentVersion { get; init; }
    public DistributionFlavor? Flavor { get; init; }
    public string? Architecture { get; init; }
    public bool IncludePrereleases { get; init; }
    public TimeSpan StartupDelay { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan CheckInterval { get; init; } = TimeSpan.FromHours(24);
    public Uri ApiBaseUri { get; init; } = new("https://api.github.com/", UriKind.Absolute);
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan DownloadTimeout { get; init; } = TimeSpan.FromMinutes(10);

    public SemanticVersion ResolveCurrentVersion() =>
        CurrentVersion ?? AppUpdateMetadata.GetCurrentVersion();

    public DistributionFlavor ResolveFlavor()
    {
        if (Flavor is { } explicitFlavor && explicitFlavor != DistributionFlavor.Unknown)
            return explicitFlavor;
        return AppUpdateMetadata.GetDistributionFlavor();
    }

    public string ResolveArchitecture() =>
        string.IsNullOrWhiteSpace(Architecture) ? AppUpdateMetadata.GetArchitectureTag() : Architecture.Trim();
}

public enum UpdateStatus
{
    Idle = 0,
    Checking = 1,
    UpToDate = 2,
    UpdateAvailable = 3,
    Downloading = 4,
    Applying = 5,
    Error = 6
}

public enum UpdateDownloadStage
{
    Downloading = 0,
    Verifying = 1,
    Extracting = 2,
    Applying = 3
}

public sealed record UpdateDownloadProgress(
    UpdateDownloadStage Stage,
    long BytesReceived,
    long? TotalBytes)
{
    public double? Percentage => TotalBytes is > 0
        ? Math.Clamp(BytesReceived * 100.0 / TotalBytes.Value, 0.0, 100.0)
        : null;
}

public sealed record UpdateReleaseInfo(
    SemanticVersion Version,
    string TagName,
    string Title,
    string ReleaseNotes,
    DateTimeOffset? PublishedAt,
    string ReleasePageUrl,
    string AssetName,
    string AssetDownloadUrl,
    long AssetSizeBytes,
    string ChecksumsAssetName,
    string ChecksumsDownloadUrl,
    DistributionFlavor Flavor,
    string Architecture);

public enum UpdateCheckOutcome
{
    UpToDate = 0,
    UpdateAvailable = 1,
    RateLimited = 2,
    NotFound = 3,
    Error = 4
}

public sealed record UpdateCheckResult(
    UpdateCheckOutcome Outcome,
    SemanticVersion CurrentVersion,
    UpdateReleaseInfo? Update = null,
    string? Message = null,
    TimeSpan? RetryAfter = null,
    int? HttpStatusCode = null,
    string? ReleasePageUrl = null)
{
    public bool IsUpdateAvailable => Outcome == UpdateCheckOutcome.UpdateAvailable && Update is not null;
    public bool IsUpToDate => Outcome == UpdateCheckOutcome.UpToDate;
}

public sealed record UpdateInstallResult(
    bool Succeeded,
    bool RequiresElevation = false,
    bool IsDevelopmentHost = false,
    string? Message = null,
    string? ReleasePageUrl = null,
    string? BackupPath = null);

public sealed record UpdateStateSnapshot(
    UpdateStatus Status,
    SemanticVersion CurrentVersion,
    DistributionFlavor Flavor,
    UpdateReleaseInfo? AvailableUpdate = null,
    UpdateCheckResult? LastCheckResult = null,
    string? ErrorMessage = null,
    UpdateDownloadProgress? Progress = null);
