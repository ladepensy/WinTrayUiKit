using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace WinTrayUiKit.Updating;

/// <summary>
/// Zero-dependency GitHub Releases API client for checking updates and matching
/// distribution-flavor-specific zip archives plus SHA256SUMS.txt.
/// </summary>
public sealed class GitHubUpdateClient : IDisposable
{
    public const string ChecksumsFileName = "SHA256SUMS.txt";
    private const string GitHubApiVersion = "2022-11-28";

    private readonly HttpClient _httpClient;
    private readonly bool _disposeClient;

    public GitHubUpdateClient(HttpMessageHandler? handler = null, bool disposeHandler = false)
    {
        if (handler is not null)
        {
            _httpClient = new HttpClient(handler, disposeHandler);
            _disposeClient = true;
        }
        else
        {
            _httpClient = new HttpClient();
            _disposeClient = true;
        }
    }

    public GitHubUpdateClient(HttpClient httpClient, bool disposeClient = false)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
        _disposeClient = disposeClient;
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(
        UpdateOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var currentVersion = options.ResolveCurrentVersion();
        var flavor = options.ResolveFlavor();
        var arch = options.ResolveArchitecture();
        var defaultReleasePage = BuildReleasesPageUrl(options);

        if (string.IsNullOrWhiteSpace(options.Owner) || string.IsNullOrWhiteSpace(options.Repo))
        {
            return new UpdateCheckResult(
                UpdateCheckOutcome.Error,
                currentVersion,
                Message: "Update repository owner or name is not configured.",
                ReleasePageUrl: defaultReleasePage);
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (options.RequestTimeout > TimeSpan.Zero)
                timeoutCts.CancelAfter(options.RequestTimeout);

            var requestUri = BuildApiUri(options);
            using var request = CreateRequest(requestUri, options, currentVersion);
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            int statusCode = (int)response.StatusCode;

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(
                    UpdateCheckOutcome.NotFound,
                    currentVersion,
                    Message: "No published release was found (or the repository is currently private).",
                    HttpStatusCode: statusCode,
                    ReleasePageUrl: defaultReleasePage);
            }

            if (IsRateLimited(response))
            {
                var retryAfter = ParseRetryAfter(response);
                var msg = retryAfter is { } wait
                    ? $"GitHub API rate limit reached. Try again in {Math.Ceiling(wait.TotalMinutes)} minute(s)."
                    : "GitHub API rate limit reached. Please try again later.";
                return new UpdateCheckResult(
                    UpdateCheckOutcome.RateLimited,
                    currentVersion,
                    Message: msg,
                    RetryAfter: retryAfter,
                    HttpStatusCode: statusCode,
                    ReleasePageUrl: defaultReleasePage);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    UpdateCheckOutcome.Error,
                    currentVersion,
                    Message: $"GitHub API returned HTTP {statusCode} ({response.ReasonPhrase}).",
                    HttpStatusCode: statusCode,
                    ReleasePageUrl: defaultReleasePage);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeoutCts.Token).ConfigureAwait(false);

            var releaseElement = SelectReleaseElement(doc.RootElement, options.IncludePrereleases);
            if (releaseElement is null)
            {
                return new UpdateCheckResult(
                    UpdateCheckOutcome.UpToDate,
                    currentVersion,
                    Message: "No eligible release found.",
                    HttpStatusCode: statusCode,
                    ReleasePageUrl: defaultReleasePage);
            }

            return ParseReleaseElement(releaseElement.Value, options, currentVersion, flavor, arch, statusCode, defaultReleasePage);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheckResult(
                UpdateCheckOutcome.Error,
                currentVersion,
                Message: "Update check timed out.",
                ReleasePageUrl: defaultReleasePage);
        }
        catch (HttpRequestException ex)
        {
            return new UpdateCheckResult(
                UpdateCheckOutcome.Error,
                currentVersion,
                Message: $"Network error while checking for updates: {ex.Message}",
                ReleasePageUrl: defaultReleasePage);
        }
        catch (JsonException ex)
        {
            return new UpdateCheckResult(
                UpdateCheckOutcome.Error,
                currentVersion,
                Message: $"Invalid release metadata received: {ex.Message}",
                ReleasePageUrl: defaultReleasePage);
        }
    }

    public static bool IsHttpsUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    internal static string BuildReleasesPageUrl(UpdateOptions options) =>
        $"https://github.com/{options.Owner}/{options.Repo}/releases";

    private static Uri BuildApiUri(UpdateOptions options)
    {
        var baseUri = options.ApiBaseUri.AbsoluteUri.EndsWith('/')
            ? options.ApiBaseUri
            : new Uri(options.ApiBaseUri.AbsoluteUri + "/");

        var relative = options.IncludePrereleases
            ? $"repos/{Uri.EscapeDataString(options.Owner)}/{Uri.EscapeDataString(options.Repo)}/releases?per_page=10"
            : $"repos/{Uri.EscapeDataString(options.Owner)}/{Uri.EscapeDataString(options.Repo)}/releases/latest";

        return new Uri(baseUri, relative);
    }

    private static HttpRequestMessage CreateRequest(Uri uri, UpdateOptions options, SemanticVersion version)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", GitHubApiVersion);
        request.Headers.UserAgent.ParseAdd($"{SanitizeUserAgentToken(options.Repo)}/{version}");
        return request;
    }

    internal static string SanitizeUserAgentToken(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "WinTrayUiKit";
        var chars = value.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.').ToArray();
        return chars.Length > 0 ? new string(chars) : "WinTrayUiKit";
    }

    private static bool IsRateLimited(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            return true;

        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            if (response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) &&
                remaining.Any(v => string.Equals(v.Trim(), "0", StringComparison.Ordinal)))
            {
                return true;
            }

            if (response.Headers.RetryAfter is not null)
                return true;
        }

        return false;
    }

    private static TimeSpan? ParseRetryAfter(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter is { } retryAfter)
        {
            if (retryAfter.Delta is { } delta && delta > TimeSpan.Zero)
                return delta;
            if (retryAfter.Date is { } date)
            {
                var diff = date - DateTimeOffset.UtcNow;
                if (diff > TimeSpan.Zero)
                    return diff;
            }
        }

        if (response.Headers.TryGetValues("X-RateLimit-Reset", out var resetValues) &&
            long.TryParse(resetValues.FirstOrDefault(), out var unixSeconds))
        {
            var diff = DateTimeOffset.FromUnixTimeSeconds(unixSeconds) - DateTimeOffset.UtcNow;
            if (diff > TimeSpan.Zero)
                return diff;
        }

        return null;
    }

    private static JsonElement? SelectReleaseElement(JsonElement root, bool includePrereleases)
    {
        if (root.ValueKind == JsonValueKind.Object)
            return root;

        if (root.ValueKind != JsonValueKind.Array)
            return null;

        JsonElement? bestElement = null;
        SemanticVersion bestVersion = default;

        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            bool isDraft = item.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True;
            if (isDraft)
                continue;

            bool isPre = item.TryGetProperty("prerelease", out var preProp) && preProp.ValueKind == JsonValueKind.True;
            if (isPre && !includePrereleases)
                continue;

            if (!item.TryGetProperty("tag_name", out var tagProp) || tagProp.ValueKind != JsonValueKind.String)
                continue;

            if (!SemanticVersion.TryParse(tagProp.GetString(), out var ver))
                continue;

            if (bestElement is null || ver > bestVersion)
            {
                bestElement = item;
                bestVersion = ver;
            }
        }

        return bestElement;
    }

    private static UpdateCheckResult ParseReleaseElement(
        JsonElement release,
        UpdateOptions options,
        SemanticVersion currentVersion,
        DistributionFlavor flavor,
        string arch,
        int statusCode,
        string defaultReleasePage)
    {
        bool isDraft = release.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True;
        if (isDraft)
        {
            return new UpdateCheckResult(
                UpdateCheckOutcome.UpToDate,
                currentVersion,
                Message: "Latest release is a draft.",
                HttpStatusCode: statusCode,
                ReleasePageUrl: defaultReleasePage);
        }

        bool isPreRelease = release.TryGetProperty("prerelease", out var preProp) && preProp.ValueKind == JsonValueKind.True;
        if (isPreRelease && !options.IncludePrereleases)
        {
            return new UpdateCheckResult(
                UpdateCheckOutcome.UpToDate,
                currentVersion,
                Message: "Latest release is a prerelease and prereleases are disabled.",
                HttpStatusCode: statusCode,
                ReleasePageUrl: defaultReleasePage);
        }

        string tagName = GetStringProperty(release, "tag_name") ?? string.Empty;
        if (!SemanticVersion.TryParse(tagName, out var remoteVersion))
        {
            return new UpdateCheckResult(
                UpdateCheckOutcome.Error,
                currentVersion,
                Message: $"Could not parse release tag '{tagName}' as a semantic version.",
                HttpStatusCode: statusCode,
                ReleasePageUrl: defaultReleasePage);
        }

        string releasePageUrl = GetStringProperty(release, "html_url") ?? defaultReleasePage;
        if (!IsHttpsUrl(releasePageUrl))
            releasePageUrl = defaultReleasePage;

        if (remoteVersion.IsPreRelease && !options.IncludePrereleases)
        {
            return new UpdateCheckResult(
                UpdateCheckOutcome.UpToDate,
                currentVersion,
                Message: "Latest release is a prerelease and prereleases are disabled.",
                HttpStatusCode: statusCode,
                ReleasePageUrl: releasePageUrl);
        }

        if (remoteVersion <= currentVersion)
        {
            return new UpdateCheckResult(
                UpdateCheckOutcome.UpToDate,
                currentVersion,
                HttpStatusCode: statusCode,
                ReleasePageUrl: releasePageUrl);
        }

        if (!release.TryGetProperty("assets", out var assetsProp) || assetsProp.ValueKind != JsonValueKind.Array)
        {
            return new UpdateCheckResult(
                UpdateCheckOutcome.Error,
                currentVersion,
                Message: "Release does not contain any downloadable assets.",
                HttpStatusCode: statusCode,
                ReleasePageUrl: releasePageUrl);
        }

        var assets = new List<(string Name, string Url, long Size)>();
        foreach (var asset in assetsProp.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object)
                continue;
            var name = GetStringProperty(asset, "name");
            var url = GetStringProperty(asset, "browser_download_url");
            long size = asset.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetInt64(out var s) ? s : 0;
            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(url))
                assets.Add((name, url, size));
        }

        var packageAsset = MatchPackageAsset(assets, options.AssetPrefix, tagName, remoteVersion, arch, flavor);
        if (packageAsset is null)
        {
            return new UpdateCheckResult(
                UpdateCheckOutcome.Error,
                currentVersion,
                Message: $"No matching release archive found for {arch}-{flavor.ToAssetTag()}.",
                HttpStatusCode: statusCode,
                ReleasePageUrl: releasePageUrl);
        }

        var checksumAsset = assets.FirstOrDefault(a =>
            string.Equals(a.Name, ChecksumsFileName, StringComparison.OrdinalIgnoreCase));

        if (string.IsNullOrWhiteSpace(checksumAsset.Name))
        {
            return new UpdateCheckResult(
                UpdateCheckOutcome.Error,
                currentVersion,
                Message: $"Release is missing required '{ChecksumsFileName}' integrity manifest.",
                HttpStatusCode: statusCode,
                ReleasePageUrl: releasePageUrl);
        }

        if (!IsHttpsUrl(packageAsset.Value.Url) || !IsHttpsUrl(checksumAsset.Url))
        {
            return new UpdateCheckResult(
                UpdateCheckOutcome.Error,
                currentVersion,
                Message: "Refusing non-HTTPS release asset download URL.",
                HttpStatusCode: statusCode,
                ReleasePageUrl: releasePageUrl);
        }

        DateTimeOffset? publishedAt = null;
        if (release.TryGetProperty("published_at", out var pubProp) &&
            pubProp.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(pubProp.GetString(), out var parsedPub))
        {
            publishedAt = parsedPub;
        }

        string title = GetStringProperty(release, "name") ?? tagName;
        if (string.IsNullOrWhiteSpace(title))
            title = tagName;

        string notes = GetStringProperty(release, "body") ?? string.Empty;

        var info = new UpdateReleaseInfo(
            Version: remoteVersion,
            TagName: tagName,
            Title: title,
            ReleaseNotes: notes,
            PublishedAt: publishedAt,
            ReleasePageUrl: releasePageUrl,
            AssetName: packageAsset.Value.Name,
            AssetDownloadUrl: packageAsset.Value.Url,
            AssetSizeBytes: packageAsset.Value.Size,
            ChecksumsAssetName: checksumAsset.Name,
            ChecksumsDownloadUrl: checksumAsset.Url,
            Flavor: flavor,
            Architecture: arch);

        return new UpdateCheckResult(
            UpdateCheckOutcome.UpdateAvailable,
            currentVersion,
            Update: info,
            HttpStatusCode: statusCode,
            ReleasePageUrl: releasePageUrl);
    }

    internal static (string Name, string Url, long Size)? MatchPackageAsset(
        IReadOnlyList<(string Name, string Url, long Size)> assets,
        string assetPrefix,
        string tagName,
        SemanticVersion version,
        string arch,
        DistributionFlavor flavor)
    {
        var flavorTag = flavor.ToAssetTag();
        if (flavor == DistributionFlavor.Unknown)
            return null;

        var exactWithTag = $"{assetPrefix}-{tagName}-{arch}-{flavorTag}.zip";
        var exactWithVer = $"{assetPrefix}-{version}-{arch}-{flavorTag}.zip";
        var exactWithVVer = $"{assetPrefix}-{version.ToTagString()}-{arch}-{flavorTag}.zip";
        var suffix = $"-{arch}-{flavorTag}.zip";

        foreach (var asset in assets)
        {
            if (string.Equals(asset.Name, exactWithTag, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(asset.Name, exactWithVer, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(asset.Name, exactWithVVer, StringComparison.OrdinalIgnoreCase))
            {
                return asset;
            }
        }

        foreach (var asset in assets)
        {
            if (asset.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return asset;
        }

        return null;
    }

    private static string? GetStringProperty(JsonElement obj, string name)
    {
        if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
            return prop.GetString();
        return null;
    }

    public void Dispose()
    {
        if (_disposeClient)
            _httpClient.Dispose();
    }
}
