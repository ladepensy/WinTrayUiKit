using WinTrayUiKit;

namespace WinTrayUiKit.Tests;

public class FlyoutPlacementCalculatorTests
{
    [Fact]
    public void CalculateBounds_AnchorsBottomRightInsideWorkArea()
    {
        var bounds = FlyoutPlacementCalculator.CalculateBounds(
            workLeft: 0,
            workTop: 0,
            workRight: 1920,
            workBottom: 1032,
            windowWidth: 388,
            windowHeight: 580);

        Assert.Equal(1920 - 388 - 8, bounds.Left, 2);
        Assert.Equal(1032 - 580 - 4, bounds.Top, 2);
        Assert.True(bounds.Top + 580 <= 1032);
    }

    [Theory]
    [InlineData(1920, 1032, 1.25, 388, 600)]
    [InlineData(2560, 1392, 1.50, 388, 620)]
    [InlineData(1920, 1032, 1.50, 388, 660)]
    public void CalculateBoundsFromPixels_HandlesHighDpiScaling(
        int pxRight,
        int pxBottom,
        double dpiScale,
        double winW,
        double winH)
    {
        double fromDevice = 1.0 / dpiScale;
        double workRightDip = pxRight * fromDevice;
        double workBottomDip = pxBottom * fromDevice;

        var bounds = FlyoutPlacementCalculator.CalculateBoundsFromPixels(
            pixelLeft: 0,
            pixelTop: 0,
            pixelRight: pxRight,
            pixelBottom: pxBottom,
            scaleFromDeviceX: fromDevice,
            scaleFromDeviceY: fromDevice,
            windowWidth: winW,
            windowHeight: winH);

        Assert.True(bounds.Left >= 0);
        Assert.True(bounds.Top >= 0);
        Assert.True(bounds.Left + winW <= workRightDip + 0.01);
        Assert.True(bounds.Top + winH <= workBottomDip + 0.01);
    }

    [Fact]
    public void CalculateBounds_ClampsOversizedWindows()
    {
        var oversized = FlyoutPlacementCalculator.CalculateBounds(0, 40, 350, 500, 388, 660);
        Assert.Equal(0, oversized.Left, 2);
        Assert.Equal(40, oversized.Top, 2);
    }

    [Fact]
    public void ClampMaxHeight_RespectsSmallWorkAreas()
    {
        Assert.Equal(660, FlyoutPlacementCalculator.ClampMaxHeight(1032));
        Assert.Equal(660, FlyoutPlacementCalculator.ClampMaxHeight(688));
        Assert.Equal(524, FlyoutPlacementCalculator.ClampMaxHeight(540));
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    public void CalculateDetailPopupPlacements_ReturnsAbovePrimaryAndLeftFallback(double dpiScale)
    {
        double outerMarginPx = 10 * dpiScale;
        double gapPx = 8 * dpiScale;
        double targetW = 426 * dpiScale;
        double targetH = 380 * dpiScale;
        double popupW = 446 * dpiScale;
        double popupH = 220 * dpiScale;

        var (primary, fallback) = FlyoutPlacementCalculator.CalculateDetailPopupPlacements(
            popupWidth: popupW,
            popupHeight: popupH,
            targetWidth: targetW,
            targetHeight: targetH,
            outerMargin: outerMarginPx,
            gap: gapPx);

        Assert.Equal(-outerMarginPx, primary.X, 4);
        Assert.Equal(-popupH + outerMarginPx - gapPx, primary.Y, 4);
        Assert.Equal(-popupW + outerMarginPx - gapPx, fallback.X, 4);
        Assert.Equal(targetH - popupH + outerMarginPx, fallback.Y, 4);
    }

    [Fact]
    public void CalculateContextMenuOffset_ClampsInsideWorkAreaAcrossTaskbarPositions()
    {
        var bottomRight = FlyoutPlacementCalculator.CalculateContextMenuOffset(
            cursorX: 1900, cursorY: 1055,
            popupWidth: 200, popupHeight: 240,
            workLeft: 0, workTop: 0, workRight: 1920, workBottom: 1032,
            shadowMargin: 8);
        Assert.Equal(-192, bottomRight.X);
        Assert.Equal(-255, bottomRight.Y);

        var topRight = FlyoutPlacementCalculator.CalculateContextMenuOffset(
            cursorX: 1850, cursorY: 20,
            popupWidth: 200, popupHeight: 240,
            workLeft: 0, workTop: 48, workRight: 1920, workBottom: 1080,
            shadowMargin: 8);
        Assert.Equal(20, topRight.Y);

        var secondary = FlyoutPlacementCalculator.CalculateContextMenuOffset(
            cursorX: -1900, cursorY: 1050,
            popupWidth: 180, popupHeight: 220,
            workLeft: -1920, workTop: 0, workRight: 0, workBottom: 1032,
            shadowMargin: 8);
        Assert.Equal(-8, secondary.X);
        Assert.Equal(1032, 1050 + secondary.Y + 220 - 8);
    }
}
