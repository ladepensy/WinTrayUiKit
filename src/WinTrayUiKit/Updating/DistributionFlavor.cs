namespace WinTrayUiKit.Updating;

/// <summary>
/// Describes how an application build is packaged and published.
/// </summary>
public enum DistributionFlavor
{
    Unknown = 0,
    Standalone = 1,
    FrameworkDependent = 2
}

public static class DistributionFlavorExtensions
{
    public static string ToAssetTag(this DistributionFlavor flavor) => flavor switch
    {
        DistributionFlavor.Standalone => "standalone",
        DistributionFlavor.FrameworkDependent => "framework-dependent",
        _ => "unknown"
    };
}
