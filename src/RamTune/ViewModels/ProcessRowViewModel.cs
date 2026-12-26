using System.Windows;
using System.Windows.Media;
using RamTune.Models;
using RamTune.Services;
using RamTune.UI;

namespace RamTune.ViewModels;

public sealed class ProcessRowViewModel : ObservableObject
{
    private static readonly Brush ExcludedCategoryBackground = UiPalette.Semi(UiPalette.Amber.Color, 0x24);

    private long _workingSetBytes;
    private string _memoryText = string.Empty;
    private double _sharePercent;
    private ProcessCategory _category;
    private bool _canTrim;
    private string _categoryText = string.Empty;
    private Brush _categoryBg = UiPalette.BackgroundBg;
    private Brush _categoryFg = UiPalette.BackgroundFg;
    private string _actionLabel = string.Empty;
    private string _tooltipText = string.Empty;
    private string _pathDisplay = string.Empty;
    private bool _isProtected;
    private readonly string? _iconPath;
    private ImageSource? _icon;
    private int _iconLoadStarted;

    public int Pid { get; }
    public long StartTimeUtcTicks { get; private set; }
    public string Name { get; }
    public string ExeName { get; }
    public string Initial { get; }
    public ImageSource? Icon
    {
        get
        {
            if (_icon is null && System.Threading.Interlocked.Exchange(ref _iconLoadStarted, 1) == 0)
                _ = LoadIconAsync();
            return _icon;
        }
    }

    private async System.Threading.Tasks.Task LoadIconAsync()
    {
        ImageSource? loaded;
        try
        {
            loaded = await System.Threading.Tasks.Task.Run(() => IconLoader.Get(_iconPath, ExeName))
                .ConfigureAwait(false);
        }
        catch
        {
            return;
        }

        try
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.HasShutdownStarted) return;
            _ = dispatcher.BeginInvoke(new Action(() =>
            {
                _icon = loaded;
                OnPropertyChanged(nameof(Icon));
            }));
        }
        catch
        {
            // The row can be discarded while its icon is loading during shutdown.
        }
    }
    public bool IsProtected
    {
        get => _isProtected;
        private set
        {
            if (!SetProperty(ref _isProtected, value)) return;
            OnPropertyChanged(nameof(ProtectionLabel));
            OnPropertyChanged(nameof(ProtectionTooltip));
        }
    }
    public string ProtectionLabel => IsProtected ? "Защищён" : "Защитить";
    public string ProtectionTooltip => !CanToggleProtection
        ? "Системный процесс уже защищён автоматически."
        : IsProtected
            ? "FrameRAM не будет закрывать или разгружать это приложение."
            : "Добавить приложение в постоянный список защиты.";
    public void SetProtectionState(bool value) => IsProtected = value;

    public ProcessRowViewModel(ProcessInfo info)
    {
        Pid = info.Pid;
        StartTimeUtcTicks = info.StartTimeUtcTicks;
        Name = info.Name;
        ExeName = info.ExeName;
        Initial = string.IsNullOrEmpty(info.Name) ? "?" : info.Name[..1].ToUpperInvariant();
        _iconPath = info.Path;
        Update(info, info.WorkingSetBytes);
    }

    public long WorkingSetBytes
    {
        get => _workingSetBytes;
        private set
        {
            if (SetProperty(ref _workingSetBytes, value))
                OnPropertyChanged(nameof(ActionLabel));
        }
    }

    public string MemoryText { get => _memoryText; private set => SetProperty(ref _memoryText, value); }
    public double SharePercent { get => _sharePercent; private set => SetProperty(ref _sharePercent, value); }
    public ProcessCategory Category
    {
        get => _category;
        private set
        {
            if (!SetProperty(ref _category, value)) return;
            OnPropertyChanged(nameof(CanToggleProtection));
            OnPropertyChanged(nameof(CanTerminate));
            OnPropertyChanged(nameof(TerminationTooltip));
            OnPropertyChanged(nameof(ProtectionTooltip));
        }
    }
    public bool CanToggleProtection => Category != ProcessCategory.System;
    public bool CanTrim { get => _canTrim; private set => SetProperty(ref _canTrim, value); }
    public bool CanTerminate => ProcessSafetyPolicy.CanTerminate(Category, Pid, ExeName, PathDisplay, StartTimeUtcTicks);
    public string TerminationTooltip => CanTerminate
        ? "Завершить процесс. Несохранённые данные приложения могут быть потеряны."
        : Category == ProcessCategory.System
            ? "Системные процессы Windows и компоненты безопасности защищены от завершения."
            : "Нельзя безопасно проверить идентификатор запуска процесса.";
    public string CategoryText { get => _categoryText; private set => SetProperty(ref _categoryText, value); }
    public Brush CategoryBg { get => _categoryBg; private set => SetProperty(ref _categoryBg, value); }
    public Brush CategoryFg { get => _categoryFg; private set => SetProperty(ref _categoryFg, value); }
    public string ActionLabel { get => _actionLabel; private set => SetProperty(ref _actionLabel, value); }
    public string TooltipText { get => _tooltipText; private set => SetProperty(ref _tooltipText, value); }
    public string PathDisplay
    {
        get => _pathDisplay;
        private set
        {
            if (!SetProperty(ref _pathDisplay, value)) return;
            OnPropertyChanged(nameof(CanTerminate));
            OnPropertyChanged(nameof(TerminationTooltip));
        }
    }

    public void Update(ProcessInfo info, long maxWorkingSetBytes)
    {
        StartTimeUtcTicks = info.StartTimeUtcTicks;
        OnPropertyChanged(nameof(StartTimeUtcTicks));
        OnPropertyChanged(nameof(CanTerminate));
        OnPropertyChanged(nameof(TerminationTooltip));
        WorkingSetBytes = info.WorkingSetBytes;
        MemoryText = FormatMemory(info.WorkingSetBytes);
        SharePercent = maxWorkingSetBytes > 0 ? Math.Clamp(info.WorkingSetBytes * 100.0 / maxWorkingSetBytes, 1.5, 100) : 0;
        Category = info.Category;
        CanTrim = info.CanTrim;
        CategoryText = info.Category switch
        {
            ProcessCategory.System => "Система",
            ProcessCategory.Game => "Игра",
            ProcessCategory.Foreground => "Активно",
            _ => info.IsExcluded ? "Исключение" : "Фоновая"
        };
        switch (info.Category)
        {
            case ProcessCategory.System:
                CategoryBg = UiPalette.SystemBg; CategoryFg = UiPalette.SystemFg; break;
            case ProcessCategory.Game:
                CategoryBg = UiPalette.GameBg; CategoryFg = UiPalette.GameFg; break;
            case ProcessCategory.Foreground:
                CategoryBg = UiPalette.ForegroundBg; CategoryFg = UiPalette.ForegroundFg; break;
            default:
                if (info.IsExcluded) { CategoryBg = ExcludedCategoryBackground; CategoryFg = UiPalette.Amber; }
                else { CategoryBg = UiPalette.BackgroundBg; CategoryFg = UiPalette.BackgroundFg; }
                break;
        }
        TooltipText = string.IsNullOrEmpty(info.ProtectionReason) ? (info.Path ?? info.ExeName) : info.ProtectionReason;
        ActionLabel = info.CanTrim
            ? "Разгрузить"
            : info.ProtectionReason == "Почти не занимает память" ? "Не нужен" : "Защищён";
        PathDisplay = string.IsNullOrEmpty(info.Path) ? info.ExeName : info.Path;
    }

    private static string FormatMemory(long bytes)
    {
        double mb = bytes / ByteFormatter.MiB;
        if (mb >= 1024) return $"{(mb / 1024).ToString("0.00", CultureInfo.CurrentCulture)} ГБ";
        return $"{mb.ToString("0", CultureInfo.CurrentCulture)} МБ";
    }
}

public enum GameOrigin
{
    BuiltIn,
    Custom,
    Detected,
    Installed
}

public sealed class GameItemViewModel : ObservableObject
{
    private bool _isRunning;
    private bool _isActive;

    public GameItemViewModel(string name, string executable, GameOrigin origin, string source = "",
        string installPath = "", string executablePath = "")
    {
        Name = name;
        Executable = executable;
        Origin = origin;
        SourceCode = source ?? string.Empty;
        InstallPath = installPath ?? string.Empty;
        ExecutablePath = ResolveExecutablePath(executablePath, installPath, executable);
        Initial = string.IsNullOrEmpty(name) ? "?" : name[..1].ToUpperInvariant();
        Icon = IconLoader.Get(ExecutablePath, executable);
    }

    public string Name { get; }
    public string Executable { get; }
    public GameOrigin Origin { get; }
    public string SourceCode { get; }
    public string InstallPath { get; }
    public string ExecutablePath { get; }
    public string Initial { get; }
    public ImageSource? Icon { get; }
    public bool CanRemove => Origin == GameOrigin.Custom;
    public bool IsInstalled => Origin == GameOrigin.Installed;
    public bool HasInstallPath => !string.IsNullOrWhiteSpace(InstallPath);
    public bool HasIcon => Icon != null;
    public string LocationText => HasInstallPath ? InstallPath : Executable;

    private string BadgeKey => Origin switch
    {
        GameOrigin.Installed => string.IsNullOrWhiteSpace(SourceCode) ? "folder" : SourceCode,
        GameOrigin.Custom => "manual",
        GameOrigin.Detected => "detected",
        _ => "builtin"
    };

    public Brush SourceBadgeBg => UiPalette.SourceBadgeBg(BadgeKey);
    public Brush SourceBadgeFg => UiPalette.SourceBadgeFg(BadgeKey);

    /// <summary>Короткий бейдж источника: Steam, Epic Games, GOG, «Вручную», «Каталог» и т. д.</summary>
    public string SourceBadgeText
    {
        get
        {
            if (Origin == GameOrigin.Installed)
            {
                string label = GameSources.DisplayName(SourceCode);
                return label.Length > 0 ? label : "Найдено";
            }
            return Origin switch
            {
                GameOrigin.Custom => "Вручную",
                GameOrigin.BuiltIn => "Каталог",
                _ => "Обнаружено"
            };
        }
    }

    public string OriginText => SourceBadgeText;

    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            if (SetProperty(ref _isRunning, value)) OnPropertyChanged(nameof(StatusText));
        }
    }

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (SetProperty(ref _isActive, value)) OnPropertyChanged(nameof(StatusText));
        }
    }

    public string StatusText => IsActive ? "Буст активен" : IsRunning ? "Запущена" : "Ожидание";

    private static string ResolveExecutablePath(string? executablePath, string? installPath, string executable)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(executablePath) && File.Exists(executablePath)) return executablePath;
            if (!string.IsNullOrWhiteSpace(installPath) && !string.IsNullOrWhiteSpace(executable))
            {
                string candidate = Path.Combine(installPath, executable);
                if (File.Exists(candidate)) return candidate;
            }
        }
        catch
        {
            // Путь может быть недоступен — иконка не критична.
        }
        return executablePath ?? string.Empty;
    }
}
