using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RamTune.Services;
using RamTune.ViewModels;
using RamTune.UI;

namespace RamTune.Views;

public partial class MainWindow : Window
{
    private readonly TrayIconService? _tray;
    private bool _exitRequested;
    private bool _trayHintShown;
    private bool _hasInitialReveal;
    private DispatcherTimer? _toastTimer;

    public MainViewModel ViewModel { get; }

    public MainWindow(MainViewModel viewModel, bool enableTray = true)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Opacity = 0;
        DataContext = viewModel;

        viewModel.PageChangeRequested += OnPageChangeRequested;
        viewModel.ToastRequested += ShowToast;
        viewModel.TrayBalloonRequested += OnTrayBalloon;
        viewModel.ExtremeModeConfigurationRequested += OnExtremeModeConfigurationRequested;

        Loaded += OnLoaded;
        StateChanged += OnWindowStateChanged;
        if (enableTray)
            _tray = new TrayIconService(this, viewModel);
    }

    /// <summary>Сохраняет текущее содержимое окна в PNG (используется в диагностическом режиме).</summary>
    public void RenderToPng(string path)
    {
        RootBorder.UpdateLayout();
        int width = Math.Max(1, (int)Math.Ceiling(RootBorder.ActualWidth));
        int height = Math.Max(1, (int)Math.Ceiling(RootBorder.ActualHeight));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(RootBorder);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateNavSelection(ViewModel.CurrentPage);
        if (IsVisible && !_hasInitialReveal) RevealMainWindow();
    }

    private void RevealMainWindow()
    {
        _hasInitialReveal = true;
        Motion.RevealWindow(this, RootBorder, durationMilliseconds: 235, offsetY: 7, startScale: 0.99);
        FrameworkElement activePage = ViewModel.CurrentPage switch
        {
            AppPage.Games => GamesPage,
            AppPage.Processes => ProcessesPage,
            AppPage.Settings => SettingsPage,
            _ => OverviewPage
        };
        Motion.RevealElement(activePage, durationMilliseconds: 205, offsetY: 6, startScale: 0.995);
    }

    private void OnPageChangeRequested(AppPage page)
    {
        OverviewPage.Visibility = page == AppPage.Overview ? Visibility.Visible : Visibility.Collapsed;
        GamesPage.Visibility = page == AppPage.Games ? Visibility.Visible : Visibility.Collapsed;
        ProcessesPage.Visibility = page == AppPage.Processes ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == AppPage.Settings ? Visibility.Visible : Visibility.Collapsed;

        var active = page switch
        {
            AppPage.Overview => (FrameworkElement)OverviewPage,
            AppPage.Games => GamesPage,
            AppPage.Processes => ProcessesPage,
            _ => SettingsPage
        };
        Motion.RevealElement(active, durationMilliseconds: 220, offsetY: 9, startScale: 0.992);
        UpdateNavSelection(page);
    }

    private void UpdateNavSelection(AppPage page)
    {
        NavOverview.IsChecked = page == AppPage.Overview;
        NavGames.IsChecked = page == AppPage.Games;
        NavProcesses.IsChecked = page == AppPage.Processes;
        NavSettings.IsChecked = page == AppPage.Settings;
    }

    private async void OnExtremeModeConfigurationRequested()
    {
        if (!IsVisible) ShowAndActivate();

        var dialog = new ExtremeModeWindow(
            ViewModel.GetExtremeModeProcessCandidates(),
            ViewModel.ExtremeModeKeepProcessNames,
            ViewModel.ExtremeModeCloseExplorerWindows)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
            await ViewModel.StartExtremeModeAsync(dialog.KeepProcessNames, dialog.CloseExplorerWindows);
    }

    // ------------------------------------------------------------------ window chrome

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        bool maximized = WindowState == WindowState.Maximized;
        RootBorder.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);
        RootBorder.Padding = maximized ? new Thickness(7) : new Thickness(0);
        RootBorder.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(12);
        SidebarBorder.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(11, 0, 0, 11);
        MaximizeIcon.Data = (Geometry)FindResource(maximized ? "WindowRestore" : "WindowMaximize");
        MaximizeIcon.ToolTip = maximized ? "Восстановить" : "Развернуть";
    }

    public void ShowAndActivate()
    {
        bool wasHidden = !IsVisible;
        bool hadRevealedBeforeShow = _hasInitialReveal;
        ViewModel.SetBackgroundMode(false);
        if (wasHidden) Show();
        if (wasHidden && (hadRevealedBeforeShow || !_hasInitialReveal)) RevealMainWindow();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void HideToTray(bool showHint)
    {
        ViewModel.SetBackgroundMode(true);
        Hide();
        if (showHint && !_trayHintShown && ViewModel.TrayNotificationsEnabled)
        {
            _trayHintShown = true;
            _tray?.ShowBalloon("RAMTune свёрнут в трей и продолжает следить за памятью.");
        }
    }

    /// <summary>Запуск сразу в трей (автозагрузка): окно не мелькает на экране и не появляется на панели задач.</summary>
    public void StartHiddenInTray()
    {
        ShowInTaskbar = false;
        WindowState = WindowState.Minimized;
        Show();
        Hide();
        ViewModel.SetBackgroundMode(true);
        WindowState = WindowState.Normal;
        ShowInTaskbar = true;
    }

    public void ExitApplication()
    {
        _exitRequested = true;
        Close();
    }

    /// <summary>Завершение сеанса Windows: не мешаем системе закрыть приложение, даже если включён трей.</summary>
    public void PrepareForExit() => _exitRequested = true;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exitRequested && ViewModel.MinimizeToTrayEnabled)
        {
            e.Cancel = true;
            HideToTray(showHint: true);
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _toastTimer?.Stop();
        _tray?.Dispose();
        ViewModel.PageChangeRequested -= OnPageChangeRequested;
        ViewModel.ToastRequested -= ShowToast;
        ViewModel.TrayBalloonRequested -= OnTrayBalloon;
        ViewModel.ExtremeModeConfigurationRequested -= OnExtremeModeConfigurationRequested;
        ViewModel.Dispose();
        base.OnClosed(e);
        Application.Current.Shutdown();
    }

    // ------------------------------------------------------------------ tray & toast

    private void OnTrayBalloon(string message) => _tray?.ShowBalloon(message);

    private void ShowToast(string message, bool success)
    {
        ToastText.Text = message;
        ToastBorder.Visibility = Visibility.Visible;
        if (success)
        {
            ToastIcon.Data = (Geometry)FindResource("IconCheck");
            ToastIcon.Fill = (Brush)FindResource("MintBrush");
            ToastIconBg.Background = new SolidColorBrush(Color.FromRgb(0x12, 0x33, 0x30));
            ToastBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x4F, 0x78));
        }
        else
        {
            ToastIcon.Data = (Geometry)FindResource("IconShield");
            ToastIcon.Fill = (Brush)FindResource("AmberBrush");
            ToastIconBg.Background = new SolidColorBrush(Color.FromRgb(0x3D, 0x30, 0x17));
            ToastBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0x5C, 0x48, 0x28));
        }

        ToastBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        _toastTimer?.Stop();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.6) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer?.Stop();
            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(260));
            fadeOut.Completed += (_, _) =>
            {
                if (ToastBorder.Opacity < 0.05) ToastBorder.Visibility = Visibility.Collapsed;
            };
            ToastBorder.BeginAnimation(OpacityProperty, fadeOut);
        };
        _toastTimer.Start();
    }
}
