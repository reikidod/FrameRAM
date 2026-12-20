using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using RamTune.ViewModels;

namespace RamTune.Views;

public partial class TrayPopupWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly Action _showMain;
    private readonly Action _exitApplication;
    private bool _closing;

    public TrayPopupWindow(MainViewModel viewModel, Action showMain, Action exitApplication)
    {
        _viewModel = viewModel;
        _showMain = showMain;
        _exitApplication = exitApplication;

        InitializeComponent();
        DataContext = viewModel;
    }

    public void ShowAtCursor(System.Drawing.Point cursorPosition)
    {
        // Calculate available space in DIPs for the monitor where the tray icon lives.
        // A bounded ScrollViewer keeps every action accessible on short or narrow screens.
        var screen = System.Windows.Forms.Screen.FromPoint(cursorPosition);
        var work = screen.WorkingArea;
        var dpi = GetMonitorDpi(cursorPosition);
        double scale = dpi / 96.0;

        double availableWidthDip = Math.Max(240, work.Width / scale - 20);
        double availableHeightDip = Math.Max(220, work.Height / scale - 24);
        Width = Math.Min(352, availableWidthDip);
        MinWidth = Math.Min(260, Width);
        MaxWidth = availableWidthDip;
        MaxHeight = availableHeightDip;
        ContentScrollViewer.MaxHeight = Math.Max(160, availableHeightDip - 54);

        Show();
        UpdateLayout();
        Activate();

        int width = (int)Math.Ceiling(ActualWidth * scale);
        int height = (int)Math.Ceiling(ActualHeight * scale);

        int left = cursorPosition.X - width + 12;
        int top = cursorPosition.Y - height - 10;

        left = Math.Clamp(left, work.Left + 8, Math.Max(work.Left + 8, work.Right - width - 8));
        if (top < work.Top + 8)
            top = cursorPosition.Y + 10;
        top = Math.Clamp(top, work.Top + 8, Math.Max(work.Top + 8, work.Bottom - height - 8));

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            SetWindowPos(hwnd, new IntPtr(-1), left, top, 0, 0, SwpNoSize | SwpShowWindow);
        Activate();
    }

    private static uint GetMonitorDpi(System.Drawing.Point point)
    {
        try
        {
            var monitor = MonitorFromPoint(new NativePoint { X = point.X, Y = point.Y }, 2);
            if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, 0, out uint dpiX, out _) == 0)
                return dpiX;
        }
        catch { }
        return 96;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        RootCard.Opacity = 0;
        RootCard.RenderTransform = new TranslateTransform(0, 7);
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(125))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var slide = new DoubleAnimation(7, 0, TimeSpan.FromMilliseconds(155))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        RootCard.BeginAnimation(OpacityProperty, fade);
        ((TranslateTransform)RootCard.RenderTransform).BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void Window_Deactivated(object? sender, EventArgs e) => CloseFlyout();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseFlyout();
            e.Handled = true;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseFlyout();

    private void OpenMain_Click(object sender, RoutedEventArgs e)
    {
        CloseFlyout();
        _showMain();
    }

    private void ExtremeMode_Click(object sender, RoutedEventArgs e)
    {
        CloseFlyout();
        _viewModel.ToggleExtremeModeCommand.Execute(null);
    }

    private void Boost_Click(object sender, RoutedEventArgs e)
    {
        CloseFlyout();
        _viewModel.BoostNowCommand.Execute(null);
    }

    private void Optimize_Click(object sender, RoutedEventArgs e)
    {
        CloseFlyout();
        _viewModel.OptimizeNowCommand.Execute(null);
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        CloseFlyout();
        _viewModel.NavigateCommand.Execute(AppPage.Settings);
        _showMain();
    }

    private void Updates_Click(object sender, RoutedEventArgs e)
    {
        CloseFlyout();
        _showMain();
        _viewModel.CheckUpdatesCommand.Execute(null);
    }

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        CloseFlyout();
        _exitApplication();
    }

    private void CloseFlyout()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }

    private const uint SwpNoSize = 0x0001;
    private const uint SwpShowWindow = 0x0040;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);
}
