using System.IO;
using System.Text.RegularExpressions;

namespace WinTrayUiKit.Updating;

/// <summary>
/// Parses standard sha256sum / Get-FileHash manifest files (SHA256SUMS.txt).
/// Compatible with UTF-8 BOM, CRLF/LF, single/double spaces, tabs, and binary '*filename' markers.
/// </summary>
public static partial class Sha256SumsParser
{
    private static readonly Regex LineRegex = CreateLineRegex();

    [GeneratedRegex(@"^(?<hash>[0-9a-fA-F]{64})[ \t]+\*?(?<file>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex CreateLineRegex();

    public static IReadOnlyDictionary<string, string> Parse(string? content)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(content))
            return result;

        // Strip UTF-8 BOM if present.
        if (content[0] == '\uFEFF')
            content = content[1..];

        var lines = content.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;

            var match = LineRegex.Match(line);
            if (!match.Success)
                continue;

            var hash = match.Groups["hash"].Value.ToLowerInvariant();
            var file = match.Groups["file"].Value.Trim();
            if (file.StartsWith("./", StringComparison.Ordinal) || file.StartsWith(".\\", StringComparison.Ordinal))
                file = file[2..];

            if (file.Length > 0)
                result[file] = hash;
        }

        return result;
    }

    public static bool TryGetExpectedHash(string? content, string fileName, out string hash)
    {
        hash = string.Empty;
        if (string.IsNullOrWhiteSpace(fileName))
            return false;

        var map = Parse(content);
        if (map.TryGetValue(fileName, out var exact))
        {
            hash = exact;
            return true;
        }

        var leafName = Path.GetFileName(fileName);
        foreach (var kvp in map)
        {
            if (string.Equals(Path.GetFileName(kvp.Key), leafName, StringComparison.OrdinalIgnoreCase))
            {
                hash = kvp.Value;
                return true;
            }
        }

        return false;
    }
}
