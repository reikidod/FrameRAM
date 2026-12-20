using System.ComponentModel;
using System.Drawing;
using System.Windows;
using System.Windows.Forms;
using RamTune.ViewModels;
using RamTune.Views;

namespace RamTune.Services;

/// <summary>System tray icon hosting a custom WPF flyout instead of a native context menu.</summary>
public sealed class TrayIconService : IDisposable
{
    private readonly MainWindow _window;
    private readonly MainViewModel _viewModel;
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _icon;
    private TrayPopupWindow? _popup;
    private bool _disposed;

    public TrayIconService(MainWindow window, MainViewModel viewModel)
    {
        _window = window;
        _viewModel = viewModel;
        _icon = LoadAppIcon();

        _notifyIcon = new NotifyIcon
        {
            Icon = _icon,
            Text = "FrameRAM — память под контролем",
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => _window.ShowAndActivate();
        _notifyIcon.MouseClick += OnNotifyIconMouseClick;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnNotifyIconMouseClick(object? sender, System.Windows.Forms.MouseEventArgs e)
    {
        if (_disposed) return;

        if (e.Button == MouseButtons.Left)
        {
            _window.Dispatcher.BeginInvoke(new Action(_window.ShowAndActivate));
            return;
        }

        if (e.Button == MouseButtons.Right)
        {
            var cursor = System.Windows.Forms.Cursor.Position;
            _window.Dispatcher.BeginInvoke(new Action(() => ShowPopup(cursor)));
        }
    }

    private void ShowPopup(System.Drawing.Point cursor)
    {
        if (_disposed) return;

        try
        {
            if (_popup is { IsVisible: true })
            {
                _popup.Close();
                _popup = null;
            }

            var popup = new TrayPopupWindow(_viewModel, _window.ShowAndActivate, _window.ExitApplication);
            popup.Closed += (_, _) =>
            {
                if (ReferenceEquals(_popup, popup))
                    _popup = null;
            };
            _popup = popup;
            popup.ShowAtCursor(cursor);
        }
        catch (Exception ex)
        {
            _popup = null;
            ShowBalloon("Не удалось открыть меню трея: " + ex.Message);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.AutopilotEnabled)
            or nameof(MainViewModel.IsExtremeModeActive)
            or nameof(MainViewModel.ExtremeModeButtonText))
        {
            _ = _window.Dispatcher.BeginInvoke(new Action(() =>
            {
                // The WPF popup binds directly to the view model; no manual control updates are needed.
            }));
        }
    }

    public void ShowBalloon(string message)
    {
        if (_disposed) return;
        try
        {
            if (message.Length > 250) message = message[..247] + "…";
            _notifyIcon.ShowBalloonTip(2800, "FrameRAM", message, ToolTipIcon.Info);
        }
        catch
        {
            // Tray notifications can be disabled by Windows.
        }
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            var resource = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (resource?.Stream != null)
            {
                using var stream = resource.Stream;
                using var temp = new Icon(stream, System.Windows.Forms.SystemInformation.SmallIconSize);
                return (Icon)temp.Clone();
            }
        }
        catch
        {
            // fallback below
        }
        return (Icon)SystemIcons.Application.Clone();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        try { _popup?.Close(); } catch { }
        _popup = null;
        try { _notifyIcon.Visible = false; } catch { }
        _notifyIcon.MouseClick -= OnNotifyIconMouseClick;
        _notifyIcon.Dispose();
        _icon.Dispose();
    }
}
