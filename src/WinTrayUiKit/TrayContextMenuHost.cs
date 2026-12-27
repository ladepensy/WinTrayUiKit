using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using WinForms = System.Windows.Forms;

namespace WinTrayUiKit;

/// <summary>
/// Hosts WPF <see cref="ContextMenu"/> popups triggered from WinForms <see cref="WinForms.NotifyIcon"/>
/// or borderless taskbar strips. Uses a reusable transparent 1x1 topmost owner window positioned at
/// the cursor in physical pixels plus Win32 <c>SetForegroundWindow</c> / <c>WM_NULL</c> so clicking
/// outside, pressing Esc, or switching applications reliably dismisses the menu across multi-monitor
/// and PerMonitorV2 DPI setups.
/// </summary>
public sealed class TrayContextMenuHost : IDisposable
{
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoActivate = 0x0010;
    private const uint WmNull = 0x0000;
    private static readonly IntPtr HwndTopMost = new(-1);

    private Window? _hostWindow;
    private IntPtr _hostHandle;
    private ContextMenu? _activeMenu;
    private WinForms.Screen? _anchorScreen;
    private System.Drawing.Point _anchorCursorPx;
    private bool _disposed;

    /// <summary>
    /// Creates a <see cref="ContextMenu"/> styled with <c>ThemedContextMenuStyle</c> when loaded.
    /// </summary>
    public static ContextMenu CreateThemedContextMenu()
    {
        var menu = new ContextMenu();
        if (Application.Current?.TryFindResource("ThemedContextMenuStyle") is Style style)
            menu.Style = style;
        return menu;
    }

    public void Show(ContextMenu menu)
    {
        ArgumentNullException.ThrowIfNull(menu);
        if (_disposed)
            return;

        CloseActiveMenu();
        EnsureHostWindow();

        if (_hostWindow is null || _hostHandle == IntPtr.Zero)
            return;

        _anchorCursorPx = WinForms.Cursor.Position;
        _anchorScreen = WinForms.Screen.FromPoint(_anchorCursorPx);

        // Position the host HWND at the cursor on the target monitor using physical pixels
        // so WPF tracks PerMonitorV2 DPI of the right display before opening the popup.
        SetWindowPos(
            _hostHandle,
            HwndTopMost,
            _anchorCursorPx.X,
            _anchorCursorPx.Y,
            0,
            0,
            SwpNoSize | SwpNoActivate);

        if (!_hostWindow.IsVisible)
            _hostWindow.Show();

        // Re-assert cursor coordinates after Show() in case WPF adjusted position on first reveal.
        SetWindowPos(
            _hostHandle,
            HwndTopMost,
            _anchorCursorPx.X,
            _anchorCursorPx.Y,
            0,
            0,
            SwpNoSize | SwpNoActivate);

        SetForegroundWindow(_hostHandle);

        menu.PlacementTarget = _hostWindow;
        menu.Placement = PlacementMode.Custom;
        menu.CustomPopupPlacementCallback = PlaceMenuNearCursor;
        menu.StaysOpen = false;
        menu.Closed += OnActiveMenuClosed;
        _activeMenu = menu;

        menu.IsOpen = true;
        menu.Focus();
    }

    public void CloseIfActive(ContextMenu? menu)
    {
        if (menu is null || !ReferenceEquals(_activeMenu, menu))
            return;

        CloseActiveMenu();
    }

    private void CloseActiveMenu()
    {
        var menu = _activeMenu;
        if (menu is null)
            return;

        _activeMenu = null;
        menu.Closed -= OnActiveMenuClosed;
        menu.CustomPopupPlacementCallback = null;
        if (menu.IsOpen)
            menu.IsOpen = false;

        if (_hostHandle != IntPtr.Zero)
            PostMessage(_hostHandle, WmNull, IntPtr.Zero, IntPtr.Zero);
        if (_hostWindow is { IsVisible: true })
            _hostWindow.Hide();
    }

    private void OnActiveMenuClosed(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu || !ReferenceEquals(_activeMenu, menu))
            return;

        _activeMenu = null;
        menu.Closed -= OnActiveMenuClosed;
        menu.CustomPopupPlacementCallback = null;

        if (_hostHandle != IntPtr.Zero)
            PostMessage(_hostHandle, WmNull, IntPtr.Zero, IntPtr.Zero);
        if (_hostWindow is { IsVisible: true })
            _hostWindow.Hide();
    }

    private void OnHostDeactivated(object? sender, EventArgs e)
    {
        if (_activeMenu is { IsOpen: true })
            CloseActiveMenu();
    }

    private CustomPopupPlacement[] PlaceMenuNearCursor(Size popupSize, Size targetSize, Point offset)
    {
        var screen = _anchorScreen ?? WinForms.Screen.FromPoint(_anchorCursorPx);
        var work = screen.WorkingArea;
        double shadowMarginPx = 0;

        if (_hostWindow is not null)
        {
            var dpi = VisualTreeHelper.GetDpi(_hostWindow);
            shadowMarginPx = 8.0 * dpi.DpiScaleX;
        }

        var placement = FlyoutPlacementCalculator.CalculateContextMenuOffset(
            _anchorCursorPx.X,
            _anchorCursorPx.Y,
            popupSize.Width,
            popupSize.Height,
            work.Left,
            work.Top,
            work.Right,
            work.Bottom,
            shadowMarginPx);

        return [new CustomPopupPlacement(new Point(placement.X, placement.Y), PopupPrimaryAxis.None)];
    }

    private void EnsureHostWindow()
    {
        if (_hostWindow is not null)
            return;

        _hostWindow = new Window
        {
            Width = 1,
            Height = 1,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = true,
            Topmost = true,
            ResizeMode = ResizeMode.NoResize
        };
        _hostWindow.Deactivated += OnHostDeactivated;

        var helper = new WindowInteropHelper(_hostWindow);
        _hostHandle = helper.EnsureHandle();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        CloseActiveMenu();

        if (_hostWindow is not null)
        {
            _hostWindow.Deactivated -= OnHostDeactivated;
            try
            {
                _hostWindow.Close();
            }
            catch
            {
            }
            _hostWindow = null;
            _hostHandle = IntPtr.Zero;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
