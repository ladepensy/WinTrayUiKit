using System.Reflection;
using System.Runtime.InteropServices;

namespace WinTrayUiKit.Updating;

/// <summary>
/// Helpers for reading application version, architecture tag, and distribution flavor
/// (standalone vs framework-dependent) from assembly metadata and runtime layout.
/// </summary>
public static class AppUpdateMetadata
{
    public const string DistributionFlavorMetadataKey = "DistributionFlavor";

    public static SemanticVersion GetCurrentVersion(Assembly? assembly = null)
    {
        var target = assembly ?? Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();

        var infoVersion = target.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (SemanticVersion.TryParse(infoVersion, out var parsedInfo))
            return parsedInfo;

        var asmVersion = target.GetName().Version;
        if (asmVersion is not null)
        {
            return new SemanticVersion(
                Math.Max(0, asmVersion.Major),
                Math.Max(0, asmVersion.Minor),
                Math.Max(0, asmVersion.Build));
        }

        return new SemanticVersion(0, 0, 0);
    }

    public static DistributionFlavor GetDistributionFlavor(Assembly? assembly = null)
    {
        var target = assembly ?? Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();

        var metadataValue = target
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => string.Equals(a.Key, DistributionFlavorMetadataKey, StringComparison.OrdinalIgnoreCase))
            ?.Value;

        string? runtimeDir = null;
        try
        {
            runtimeDir = RuntimeEnvironment.GetRuntimeDirectory();
        }
        catch
        {
            // Ignore and let fallback handle it.
        }

        bool isSingleFile = string.IsNullOrEmpty(target.Location);
        return ResolveDistributionFlavor(metadataValue, runtimeDir, isSingleFile);
    }

    /// <summary>
    /// Pure helper for determining distribution flavor from optional assembly metadata
    /// and runtime directory heuristics.
    /// </summary>
    public static DistributionFlavor ResolveDistributionFlavor(
        string? metadataValue,
        string? runtimeDirectory,
        bool isSingleFile)
    {
        if (!string.IsNullOrWhiteSpace(metadataValue))
        {
            var normalized = metadataValue.Trim().ToLowerInvariant();
            if (normalized is "standalone" or "self-contained" or "selfcontained")
                return DistributionFlavor.Standalone;
            if (normalized is "framework-dependent" or "frameworkdependent" or "fdd")
                return DistributionFlavor.FrameworkDependent;
        }

        if (!string.IsNullOrWhiteSpace(runtimeDirectory))
        {
            var normalizedPath = runtimeDirectory.Replace('/', '\\');
            if (normalizedPath.Contains(@"\shared\Microsoft.NETCore.App", StringComparison.OrdinalIgnoreCase) ||
                normalizedPath.StartsWith(@"shared\Microsoft.NETCore.App", StringComparison.OrdinalIgnoreCase))
            {
                return DistributionFlavor.FrameworkDependent;
            }
        }

        if (isSingleFile)
            return DistributionFlavor.Standalone;

        return DistributionFlavor.FrameworkDependent;
    }

    public static string GetArchitectureTag() => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.X64 => "win-x64",
        Architecture.Arm64 => "win-arm64",
        Architecture.X86 => "win-x86",
        _ => "win-x64"
    };
}
