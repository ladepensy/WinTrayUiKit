namespace WinTrayUiKit;

public readonly record struct FlyoutBounds(double Left, double Top);

public readonly record struct PopupPlacementOffset(double X, double Y);

/// <summary>
/// Pure math helper for bottom-right tray flyout positioning and clamping across DPI scales.
/// </summary>
public static class FlyoutPlacementCalculator
{
    public const double DefaultMarginRight = 8;
    public const double DefaultMarginBottom = 4;
    public const double DefaultDetailPopupOuterMargin = 10;
    public const double DefaultDetailPopupGap = 8;

    public static FlyoutBounds CalculateBounds(
        double workLeft,
        double workTop,
        double workRight,
        double workBottom,
        double windowWidth,
        double windowHeight,
        double marginRight = DefaultMarginRight,
        double marginBottom = DefaultMarginBottom)
    {
        double safeWidth = Math.Max(0, windowWidth);
        double safeHeight = Math.Max(0, windowHeight);

        double maxLeft = Math.Max(workLeft, workRight - safeWidth);
        double maxTop = Math.Max(workTop, workBottom - safeHeight);

        double left = Math.Clamp(workRight - safeWidth - marginRight, workLeft, maxLeft);
        double top = Math.Clamp(workBottom - safeHeight - marginBottom, workTop, maxTop);
        return new FlyoutBounds(left, top);
    }

    public static FlyoutBounds CalculateBoundsFromPixels(
        int pixelLeft,
        int pixelTop,
        int pixelRight,
        int pixelBottom,
        double scaleFromDeviceX,
        double scaleFromDeviceY,
        double windowWidth,
        double windowHeight,
        double marginRight = DefaultMarginRight,
        double marginBottom = DefaultMarginBottom)
    {
        double sx = scaleFromDeviceX > 0 && double.IsFinite(scaleFromDeviceX) ? scaleFromDeviceX : 1.0;
        double sy = scaleFromDeviceY > 0 && double.IsFinite(scaleFromDeviceY) ? scaleFromDeviceY : 1.0;

        return CalculateBounds(
            pixelLeft * sx,
            pixelTop * sy,
            pixelRight * sx,
            pixelBottom * sy,
            windowWidth,
            windowHeight,
            marginRight,
            marginBottom);
    }

    public static double ClampMaxHeight(
        double workHeightDip,
        double preferredMaxHeight = 660,
        double minHeight = 200,
        double verticalMargin = 16)
    {
        if (!double.IsFinite(workHeightDip) || workHeightDip <= 0)
            return preferredMaxHeight;

        double available = Math.Max(minHeight, workHeightDip - verticalMargin);
        return Math.Min(preferredMaxHeight, available);
    }

    /// <summary>
    /// Computes WPF CustomPopupPlacement offsets (in physical pixels, relative to the visible target border):
    /// primary directly above the target (left-aligned with a visible gap),
    /// fallback directly to the left of the target (bottom-aligned with a visible gap).
    /// </summary>
    public static (PopupPlacementOffset Primary, PopupPlacementOffset Fallback) CalculateDetailPopupPlacements(
        double popupWidth,
        double popupHeight,
        double targetWidth,
        double targetHeight,
        double outerMargin = DefaultDetailPopupOuterMargin,
        double gap = DefaultDetailPopupGap)
    {
        double pw = double.IsFinite(popupWidth) && popupWidth > 0 ? popupWidth : 0;
        double ph = double.IsFinite(popupHeight) && popupHeight > 0 ? popupHeight : 0;
        double tw = double.IsFinite(targetWidth) && targetWidth > 0 ? targetWidth : 0;
        double th = double.IsFinite(targetHeight) && targetHeight > 0 ? targetHeight : 0;
        double margin = double.IsFinite(outerMargin) && outerMargin >= 0 ? outerMargin : 0;
        double spacing = double.IsFinite(gap) && gap >= 0 ? gap : 0;
        _ = tw;

        var primary = new PopupPlacementOffset(
            X: -margin,
            Y: -ph + margin - spacing);

        var fallback = new PopupPlacementOffset(
            X: -pw + margin - spacing,
            Y: th - ph + margin);

        return (primary, fallback);
    }

    /// <summary>
    /// Computes WPF CustomPopupPlacement offset (in physical pixels, relative to cursor origin)
    /// for a tray context menu so it opens near the cursor and stays inside the monitor work area.
    /// Prefers opening upward (ideal for bottom taskbar) and to the right, flipping when constrained.
    /// </summary>
    public static PopupPlacementOffset CalculateContextMenuOffset(
        double cursorX,
        double cursorY,
        double popupWidth,
        double popupHeight,
        double workLeft,
        double workTop,
        double workRight,
        double workBottom,
        double shadowMargin = 0)
    {
        double pw = double.IsFinite(popupWidth) && popupWidth > 0 ? popupWidth : 0;
        double ph = double.IsFinite(popupHeight) && popupHeight > 0 ? popupHeight : 0;
        double margin = double.IsFinite(shadowMargin) && shadowMargin >= 0 ? shadowMargin : 0;

        // Visible card bounds within the popup (which includes optional drop-shadow margin).
        double x = (cursorX + pw - margin <= workRight)
            ? -margin
            : -pw + margin;

        double y = (cursorY - ph + margin >= workTop)
            ? -ph + margin
            : -margin;

        double minX = (workLeft - cursorX) - margin;
        double maxX = (workRight - cursorX) - pw + margin;
        x = minX <= maxX ? Math.Clamp(x, minX, maxX) : minX;

        double minY = (workTop - cursorY) - margin;
        double maxY = (workBottom - cursorY) - ph + margin;
        y = minY <= maxY ? Math.Clamp(y, minY, maxY) : minY;

        return new PopupPlacementOffset(x, y);
    }
}
