using System.ComponentModel;
using System.Drawing;
using System.Windows;
using System.Windows.Forms;
using RamTune.ViewModels;
using RamTune.Views;

namespace RamTune.Services;

/// <summary>Значок в системном трее с тёмным контекстным меню.</summary>
public sealed class TrayIconService : IDisposable
{
    private readonly MainWindow _window;
    private readonly MainViewModel _viewModel;
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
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
            BackColor = Color.FromArgb(0x0E, 0x16, 0x24),
            ForeColor = Color.FromArgb(0xEE, 0xF4, 0xFC),
            ShowImageMargin = false,
            ShowCheckMargin = true,
            Font = new Font("Segoe UI", 9.5f),
            Padding = new Padding(4)
        };

        var openItem = CreateItem("Открыть FrameRAM", (_, _) => _window.ShowAndActivate());
        openItem.Font = new Font(_menu.Font, System.Drawing.FontStyle.Bold);
        var optimizeItem = CreateItem("Освободить память", (_, _) => _viewModel.OptimizeNowCommand.Execute(null));
        var boostItem = CreateItem("Игровой буст", (_, _) => _viewModel.BoostNowCommand.Execute(null));
        _autopilotItem = CreateItem("Автопилот", (_, _) => _viewModel.AutopilotEnabled = !_viewModel.AutopilotEnabled);
        var exitItem = CreateItem("Выход", (_, _) => _window.ExitApplication());

        _menu.Items.Add(openItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(optimizeItem);
        _menu.Items.Add(boostItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_autopilotItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);
        _menu.Opening += (_, _) => _autopilotItem.Checked = _viewModel.AutopilotEnabled;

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
    }

    private ToolStripMenuItem CreateItem(string text, EventHandler handler)
    {
        var item = new ToolStripMenuItem(text)
        {
            ForeColor = Color.FromArgb(0xEE, 0xF4, 0xFC),
            Padding = new Padding(4, 4, 4, 4)
        };
        item.Click += handler;
        return item;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.AutopilotEnabled))
        {
            _ = _window.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_disposed) _autopilotItem.Checked = _viewModel.AutopilotEnabled;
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
            // Уведомления в трее могли быть отключены системой.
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
            // fallback ниже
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
        private static readonly Color Bg = Color.FromArgb(0x0E, 0x16, 0x24);
        private static readonly Color Border = Color.FromArgb(0x24, 0x3A, 0x58);
        private static readonly Color Hover = Color.FromArgb(0x17, 0x2A, 0x42);

        public override Color ToolStripDropDownBackground => Bg;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Bg;
        public override Color CheckBackground => Color.FromArgb(0x22, 0x45, 0x70);
        public override Color CheckSelectedBackground => Color.FromArgb(0x22, 0x45, 0x70);
        public override Color CheckPressedBackground => Color.FromArgb(0x22, 0x45, 0x70);
    }
}
