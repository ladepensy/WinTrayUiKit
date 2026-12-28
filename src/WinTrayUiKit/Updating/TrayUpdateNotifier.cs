using System.Windows.Forms;
using System.Windows.Threading;

namespace WinTrayUiKit.Updating;

/// <summary>
/// Wraps a WinForms <see cref="NotifyIcon"/> to display native Windows Toast/Balloon update
/// notifications with thread-safe click callbacks. Compatible with non-WinRT Windows TFMs.
/// </summary>
public sealed class TrayUpdateNotifier : IDisposable
{
    private const int DefaultTimeoutMs = 7000;

    private readonly NotifyIcon _notifyIcon;
    private readonly Dispatcher? _dispatcher;
    private readonly object _callbackLock = new();
    private Action? _activeClickAction;
    private bool _disposed;

    public TrayUpdateNotifier(NotifyIcon notifyIcon, Dispatcher? dispatcher = null)
    {
        ArgumentNullException.ThrowIfNull(notifyIcon);
        _notifyIcon = notifyIcon;
        _dispatcher = dispatcher ?? System.Windows.Application.Current?.Dispatcher;
        _notifyIcon.BalloonTipClicked += OnBalloonTipClicked;
    }

    public void ShowUpdateAvailableNotification(
        string title,
        string body,
        Action onClick,
        int timeoutMs = DefaultTimeoutMs)
    {
        ArgumentNullException.ThrowIfNull(onClick);
        ShowNotification(title, body, onClick, timeoutMs);
    }

    public void ShowUpdatedToLatestNotification(
        string title,
        string body,
        Action? onClick = null,
        int timeoutMs = DefaultTimeoutMs)
    {
        ShowNotification(title, body, onClick, timeoutMs);
    }

    public void ClearActiveClickCallback()
    {
        lock (_callbackLock)
            _activeClickAction = null;
    }

    private void ShowNotification(string title, string body, Action? onClick, int timeoutMs)
    {
        if (_disposed)
            return;

        lock (_callbackLock)
            _activeClickAction = onClick;

        InvokeOnUiThread(() =>
        {
            if (_disposed)
                return;

            try
            {
                _notifyIcon.ShowBalloonTip(
                    Math.Max(1000, timeoutMs),
                    title ?? string.Empty,
                    body ?? string.Empty,
                    ToolTipIcon.Info);
            }
            catch
            {
                // Guard against disposed NotifyIcon handle or shutdown races.
            }
        });
    }

    private void OnBalloonTipClicked(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        Action? action;
        lock (_callbackLock)
        {
            action = _activeClickAction;
            _activeClickAction = null;
        }

        if (action is null)
            return;

        InvokeOnUiThread(() =>
        {
            try
            {
                action();
            }
            catch
            {
                // Never crash from a notification callback.
            }
        });
    }

    private void InvokeOnUiThread(Action action)
    {
        if (_dispatcher is null)
        {
            action();
            return;
        }

        try
        {
            if (_dispatcher.CheckAccess())
                action();
            else if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
                _dispatcher.BeginInvoke(action);
        }
        catch
        {
            // Ignore dispatcher shutdown races.
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        lock (_callbackLock)
            _activeClickAction = null;

        try
        {
            _notifyIcon.BalloonTipClicked -= OnBalloonTipClicked;
        }
        catch
        {
            // Ignore teardown errors.
        }
    }
}
