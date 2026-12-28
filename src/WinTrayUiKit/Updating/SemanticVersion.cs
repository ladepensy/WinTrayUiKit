using System.Globalization;

namespace WinTrayUiKit.Updating;

/// <summary>
/// Lightweight semantic version value type supporting leading 'v', optional 4th revision part,
/// prerelease tags, and '+buildMetadata' stripping.
/// </summary>
public readonly struct SemanticVersion : IComparable<SemanticVersion>, IEquatable<SemanticVersion>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public string? PreRelease { get; }
    public string? BuildMetadata { get; }

    public bool IsPreRelease => !string.IsNullOrEmpty(PreRelease);

    public SemanticVersion(int major, int minor, int patch, string? preRelease = null, string? buildMetadata = null)
    {
        if (major < 0) throw new ArgumentOutOfRangeException(nameof(major));
        if (minor < 0) throw new ArgumentOutOfRangeException(nameof(minor));
        if (patch < 0) throw new ArgumentOutOfRangeException(nameof(patch));

        Major = major;
        Minor = minor;
        Patch = patch;
        PreRelease = string.IsNullOrWhiteSpace(preRelease) ? null : preRelease.Trim();
        BuildMetadata = string.IsNullOrWhiteSpace(buildMetadata) ? null : buildMetadata.Trim();
    }

    public static SemanticVersion Parse(string value)
    {
        if (!TryParse(value, out var version))
            throw new FormatException($"Invalid semantic version: '{value}'.");
        return version;
    }

    public static bool TryParse(string? value, out SemanticVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var span = value.AsSpan().Trim();
        if (span.Length > 0 && (span[0] == 'v' || span[0] == 'V'))
            span = span[1..];

        if (span.IsEmpty)
            return false;

        string? buildMetadata = null;
        int plusIndex = span.IndexOf('+');
        if (plusIndex >= 0)
        {
            buildMetadata = span[(plusIndex + 1)..].ToString();
            span = span[..plusIndex];
        }

        string? preRelease = null;
        int dashIndex = span.IndexOf('-');
        if (dashIndex >= 0)
        {
            var preSpan = span[(dashIndex + 1)..];
            if (preSpan.IsEmpty)
                return false;
            preRelease = preSpan.ToString();
            span = span[..dashIndex];
        }

        var coreText = span.ToString();
        var parts = coreText.Split('.');
        if (parts.Length < 2 || parts.Length > 4)
            return false;

        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int major) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minor))
        {
            return false;
        }

        int patch = 0;
        if (parts.Length >= 3 && !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out patch))
            return false;

        if (parts.Length == 4 && !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out _))
            return false;

        version = new SemanticVersion(major, minor, patch, preRelease, buildMetadata);
        return true;
    }

    public int CompareTo(SemanticVersion other)
    {
        int cmp = Major.CompareTo(other.Major);
        if (cmp != 0) return cmp;

        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0) return cmp;

        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0) return cmp;

        bool thisPre = IsPreRelease;
        bool otherPre = other.IsPreRelease;

        if (!thisPre && !otherPre) return 0;
        if (!thisPre) return 1;
        if (!otherPre) return -1;

        return ComparePreRelease(PreRelease!, other.PreRelease!);
    }

    private static int ComparePreRelease(string left, string right)
    {
        var leftParts = left.Split('.');
        var rightParts = right.Split('.');
        int minLen = Math.Min(leftParts.Length, rightParts.Length);

        for (int i = 0; i < minLen; i++)
        {
            var lp = leftParts[i];
            var rp = rightParts[i];
            if (string.Equals(lp, rp, StringComparison.Ordinal))
                continue;

            bool lIsNum = int.TryParse(lp, NumberStyles.None, CultureInfo.InvariantCulture, out int lNum);
            bool rIsNum = int.TryParse(rp, NumberStyles.None, CultureInfo.InvariantCulture, out int rNum);

            if (lIsNum && rIsNum)
                return lNum.CompareTo(rNum);
            if (lIsNum)
                return -1;
            if (rIsNum)
                return 1;

            return string.Compare(lp, rp, StringComparison.OrdinalIgnoreCase);
        }

        return leftParts.Length.CompareTo(rightParts.Length);
    }

    public bool Equals(SemanticVersion other) => CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is SemanticVersion other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(Major, Minor, Patch, PreRelease?.ToLowerInvariant());

    public override string ToString() =>
        IsPreRelease
            ? $"{Major}.{Minor}.{Patch}-{PreRelease}"
            : $"{Major}.{Minor}.{Patch}";

    public string ToTagString() => $"v{ToString()}";

    public static bool operator ==(SemanticVersion left, SemanticVersion right) => left.Equals(right);
    public static bool operator !=(SemanticVersion left, SemanticVersion right) => !left.Equals(right);
    public static bool operator <(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) < 0;
    public static bool operator <=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) <= 0;
    public static bool operator >(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) > 0;
    public static bool operator >=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) >= 0;
}
