using System.ComponentModel;
using System.Drawing;
using System.Windows;
using System.Windows.Forms;
using RamTune.ViewModels;
using RamTune.Views;

namespace RamTune.Services;

/// <summary>Compact dark FrameRAM menu with live game-session state and one-click restore.</summary>
public sealed class TrayIconService : IDisposable
{
    private readonly MainWindow _window;
    private readonly MainViewModel _viewModel;
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _extremeModeItem;
    private readonly ToolStripMenuItem _autopilotItem;
    private readonly Icon _icon;
    private bool _disposed;

    public TrayIconService(MainWindow window, MainViewModel viewModel)
    {
        _window = window;
        _viewModel = viewModel;
        _icon = LoadAppIcon();

        _menu = new ContextMenuStrip
        {
            Renderer = new ToolStripProfessionalRenderer(new DarkColorTable()),
            BackColor = Color.FromArgb(14, 22, 34),
            ForeColor = Color.FromArgb(238, 244, 252),
            ShowImageMargin = false,
            ShowCheckMargin = true,
            Font = new Font("Segoe UI", 9.5f),
            Padding = new Padding(7),
            DropShadowEnabled = true,
            AutoSize = true
        };

        var header = new ToolStripLabel("FRAMERAM")
        {
            ForeColor = Color.FromArgb(126, 150, 179),
            Font = new Font("Segoe UI Semibold", 8.5f),
            Margin = new Padding(8, 5, 8, 1),
            Padding = new Padding(1)
        };
        _statusItem = CreateItem("Обычный режим", null);
        _statusItem.Enabled = false;
        _statusItem.ForeColor = Color.FromArgb(143, 192, 255);
        _statusItem.Font = new Font("Segoe UI Semibold", 9.5f);

        var openItem = CreateItem("Открыть FrameRAM", (_, _) => _window.ShowAndActivate());
        openItem.Font = new Font("Segoe UI Semibold", 9.5f);
        _extremeModeItem = CreateItem("Экстремальный режим", (_, _) => _viewModel.ToggleExtremeModeCommand.Execute(null));
        var boostItem = CreateItem("Игровой буст", (_, _) => _viewModel.BoostNowCommand.Execute(null));
        var optimizeItem = CreateItem("Освободить память", (_, _) => _viewModel.OptimizeNowCommand.Execute(null));
        _autopilotItem = CreateItem("Автооптимизация", (_, _) => _viewModel.AutopilotEnabled = !_viewModel.AutopilotEnabled);
        var settingsItem = CreateItem("Настройки", (_, _) =>
        {
            _viewModel.NavigateCommand.Execute(AppPage.Settings);
            _window.ShowAndActivate();
        });
        var updatesItem = CreateItem("Проверить обновления", (_, _) =>
        {
            _window.ShowAndActivate();
            _viewModel.CheckUpdatesCommand.Execute(null);
        });
        var exitItem = CreateItem("Выход", (_, _) => _window.ExitApplication());
        exitItem.ForeColor = Color.FromArgb(242, 171, 171);

        _menu.Items.Add(header);
        _menu.Items.Add(_statusItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(openItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_extremeModeItem);
        _menu.Items.Add(boostItem);
        _menu.Items.Add(optimizeItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_autopilotItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(settingsItem);
        _menu.Items.Add(updatesItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _menu.Opening += (_, _) => UpdateMenuState();

        _notifyIcon = new NotifyIcon
        {
            Icon = _icon,
            Text = "FrameRAM — память под контролем",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => _window.ShowAndActivate();
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) _window.ShowAndActivate();
        };

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        UpdateMenuState();
    }

    private ToolStripMenuItem CreateItem(string text, EventHandler? handler)
    {
        var item = new ToolStripMenuItem(text)
        {
            ForeColor = Color.FromArgb(235, 241, 249),
            Padding = new Padding(9, 6, 9, 6),
            Margin = new Padding(2, 1, 2, 1)
        };
        if (handler is not null) item.Click += handler;
        return item;
    }

    private void UpdateMenuState()
    {
        if (_disposed) return;
        bool extreme = _viewModel.IsExtremeModeActive;
        _statusItem.Text = extreme ? "ЭКСТРЕМАЛЬНЫЙ РЕЖИМ АКТИВЕН" : "ОБЫЧНЫЙ РЕЖИМ";
        _statusItem.ForeColor = extreme
            ? Color.FromArgb(245, 185, 95)
            : Color.FromArgb(143, 192, 255);
        _extremeModeItem.Text = extreme ? "Вернуть закрытые приложения" : "Экстремальный режим";
        _extremeModeItem.Checked = extreme;
        _extremeModeItem.Enabled = !string.Equals(_viewModel.ExtremeModeButtonText, "Подготовка…", StringComparison.Ordinal);
        _autopilotItem.Checked = _viewModel.AutopilotEnabled;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.AutopilotEnabled)
            or nameof(MainViewModel.IsExtremeModeActive)
            or nameof(MainViewModel.ExtremeModeButtonText))
        {
            _ = _window.Dispatcher.BeginInvoke(new Action(UpdateMenuState));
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
            // The shell can disable tray notifications.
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
        try { _notifyIcon.Visible = false; } catch { }
        _notifyIcon.Dispose();
        _menu.Dispose();
        _icon.Dispose();
    }

    private sealed class DarkColorTable : ProfessionalColorTable
    {
        private static readonly Color Bg = Color.FromArgb(13, 19, 29);
        private static readonly Color Border = Color.FromArgb(53, 72, 98);
        private static readonly Color Hover = Color.FromArgb(28, 45, 67);
        private static readonly Color Pressed = Color.FromArgb(35, 61, 90);

        public override Color ToolStripDropDownBackground => Bg;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => Border;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color MenuItemPressedGradientBegin => Pressed;
        public override Color MenuItemPressedGradientEnd => Pressed;
        public override Color MenuItemPressedGradientMiddle => Pressed;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Bg;
        public override Color CheckBackground => Color.FromArgb(25, 60, 95);
        public override Color CheckSelectedBackground => Color.FromArgb(34, 75, 112);
        public override Color CheckPressedBackground => Color.FromArgb(34, 75, 112);
    }
}
