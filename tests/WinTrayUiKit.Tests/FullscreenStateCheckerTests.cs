using WinTrayUiKit.Updating;

namespace WinTrayUiKit.Tests;

public class FullscreenStateCheckerTests
{
    private static readonly FullscreenStateChecker.ScreenRect PrimaryMonitor = new(0, 0, 1920, 1080);

    [Theory]
    [InlineData(FullscreenStateChecker.QunsBusy)]
    [InlineData(FullscreenStateChecker.QunsRunningD3dFullScreen)]
    [InlineData(FullscreenStateChecker.QunsPresentationMode)]
    [InlineData(FullscreenStateChecker.QunsQuietTime)]
    public void EvaluateFullscreen_ReturnsTrue_ForBusyNotificationStates(int notificationState)
    {
        bool result = FullscreenStateChecker.EvaluateFullscreen(
            notificationState: notificationState,
            foregroundClassName: "Notepad",
            foregroundProcessId: 200,
            currentProcessId: 100,
            windowRect: new FullscreenStateChecker.ScreenRect(100, 100, 900, 700),
            monitorRect: PrimaryMonitor);

        Assert.True(result);
    }

    [Fact]
    public void EvaluateFullscreen_ReturnsTrue_ForBorderlessFullscreenWithinTolerance()
    {
        bool exact = FullscreenStateChecker.EvaluateFullscreen(
            notificationState: 5, // QUNS_ACCEPTS_NOTIFICATIONS
            foregroundClassName: "BorderlessGameWindow",
            foregroundProcessId: 200,
            currentProcessId: 100,
            windowRect: new FullscreenStateChecker.ScreenRect(0, 0, 1920, 1080),
            monitorRect: PrimaryMonitor);

        bool within2Px = FullscreenStateChecker.EvaluateFullscreen(
            notificationState: 5,
            foregroundClassName: "BorderlessGameWindow",
            foregroundProcessId: 200,
            currentProcessId: 100,
            windowRect: new FullscreenStateChecker.ScreenRect(2, 2, 1918, 1078),
            monitorRect: PrimaryMonitor);

        Assert.True(exact);
        Assert.True(within2Px);
    }

    [Theory]
    [InlineData("Progman")]
    [InlineData("WorkerW")]
    [InlineData("Shell_TrayWnd")]
    [InlineData("Shell_SecondaryTrayWnd")]
    [InlineData("NotifyIconOverflowWindow")]
    [InlineData("TopLevelWindowForOverflowXamlIsland")]
    [InlineData("XamlExplorerHostIslandWindow")]
    [InlineData("Shell_InputSwitchTopLevelWindow")]
    public void EvaluateFullscreen_ExcludesShellWindows(string className)
    {
        bool result = FullscreenStateChecker.EvaluateFullscreen(
            notificationState: 5,
            foregroundClassName: className,
            foregroundProcessId: 200,
            currentProcessId: 100,
            windowRect: PrimaryMonitor,
            monitorRect: PrimaryMonitor);

        Assert.False(result);
    }

    [Fact]
    public void EvaluateFullscreen_ExcludesCurrentProcessWindow()
    {
        bool result = FullscreenStateChecker.EvaluateFullscreen(
            notificationState: 5,
            foregroundClassName: "MyAppMainWindow",
            foregroundProcessId: 100,
            currentProcessId: 100,
            windowRect: PrimaryMonitor,
            monitorRect: PrimaryMonitor);

        Assert.False(result);
    }

    [Fact]
    public void EvaluateFullscreen_ReturnsFalse_ForNormalWindowOrBeyondTolerance()
    {
        bool normal = FullscreenStateChecker.EvaluateFullscreen(
            notificationState: 5,
            foregroundClassName: "Chrome_WidgetWin_1",
            foregroundProcessId: 200,
            currentProcessId: 100,
            windowRect: new FullscreenStateChecker.ScreenRect(100, 100, 1280, 720),
            monitorRect: PrimaryMonitor);

        bool maximizedWithTaskbar = FullscreenStateChecker.EvaluateFullscreen(
            notificationState: 5,
            foregroundClassName: "Chrome_WidgetWin_1",
            foregroundProcessId: 200,
            currentProcessId: 100,
            windowRect: new FullscreenStateChecker.ScreenRect(0, 0, 1920, 1032),
            monitorRect: PrimaryMonitor);

        Assert.False(normal);
        Assert.False(maximizedWithTaskbar);
    }
}
