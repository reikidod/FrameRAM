using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using RamTune.Models;
using RamTune.Services;
using RamTune.UI;

namespace RamTune.ViewModels;

public enum AppPage
{
    Overview,
    Games,
    Processes,
    Settings
}

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly SettingsService _settingsService = new();
    private readonly MemoryEngine _engine = new();
    private readonly InstalledGamesScanner _gamesScanner = new();
    private readonly AppSettings _settings;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<int, ProcessRowViewModel> _rowCache = new();
    private readonly bool _previewMode;

    private IReadOnlyList<InstalledGame> _installedGames = Array.Empty<InstalledGame>();
    private DateTime? _lastGameScanAt;
    private bool _isScanningGames;
    private string _gameSearchText = string.Empty;
    private string _gamesFilter = "installed";

    private DispatcherTimer? _pollTimer;
    private MemorySnapshot _snapshot = new();
    private ActiveGameInfo? _activeGame;
    private IReadOnlyList<ProcessInfo> _latestProcesses = Array.Empty<ProcessInfo>();
    private DateTime _lastProcessUiUtc = DateTime.MinValue;
    private DateTime _lastFullEvaluationUtc = DateTime.MinValue;
    private bool _forceFullRefresh = true;
    private EngineOptions? _cachedEngineOptions;
    private bool _engineOptionsDirty = true;
    private bool _evaluationBusy;
    private bool _actionBusy;
    private bool _isBackgroundMode;
    private bool _disposed;
    private bool _initialized;
    private string _activeAction = string.Empty;

    private bool _autopilotEnabled;
    private double _thresholdGb;
    private int _checkIntervalSeconds;
    private bool _autoGameBoostEnabled;
    private bool _purgeStandbyEnabled;
    private bool _minimizeToTrayEnabled;
    private bool _trayNotificationsEnabled;
    private bool _startWithWindows;
    private string _excludedProcessesText = string.Empty;
    private string _processSearchText = string.Empty;
    private string _processFilter = "Все";

    private readonly UpdateService _updateService = new();
    private readonly ExtremeModeService _extremeModeService = new();
    private bool _isExtremeModeBusy;
    private bool _extremeRestorePending;
    private int _extremeModeGamePid;
    private DispatcherTimer? _extremeGameExitTimer;
    private bool _isCheckingUpdate;
    private string _updateStatusText = "Обновления ещё не проверялись.";

    private long _sessionFreedBytes;
    private int _sessionTrimmedProcesses;
    private string _lastActionText = "Последнее действие: пока не выполнялось";

    /// <param name="previewMode">Диагностический режим: не трогает автозапуск и не сохраняет настройки.</param>
    public MainViewModel(bool previewMode = false)
    {
        _previewMode = previewMode;
        _settings = _settingsService.Load();
        _autopilotEnabled = _settings.AutopilotEnabled;
        _thresholdGb = _settings.ThresholdGb;
        _checkIntervalSeconds = _settings.CheckIntervalSeconds;
        _autoGameBoostEnabled = _settings.AutoGameBoost;
        _purgeStandbyEnabled = _settings.PurgeStandby;
        _minimizeToTrayEnabled = _settings.MinimizeToTray;
        _trayNotificationsEnabled = _settings.TrayNotifications;
        _excludedProcessesText = string.Join(", ", _settings.ExcludedProcesses);

        if (previewMode)
        {
            _startWithWindows = _settings.StartWithWindows;
        }
        else
        {
            try
            {
                _startWithWindows = AutoStartService.GetEnabledAndRepair(AutoStartService.ExecutablePath, out _);
            }
            catch
            {
                _startWithWindows = false;
            }
            _settings.StartWithWindows = _startWithWindows;
        }

        // Последний результат автоскана берём из кэша (только актуальные файлы), не дожидаясь нового скана.
        var cachedGames = GamesCacheService.Load(_settingsService.GamesCachePath);
        if (cachedGames != null)
        {
            _lastGameScanAt = cachedGames.ScannedAt;
            _installedGames = cachedGames.Games
                .Where(g => !string.IsNullOrEmpty(g.ExecutablePath) && File.Exists(g.ExecutablePath))
                .ToList();
        }

        _snapshot = SystemInfoService.GetMemorySnapshot();
        RebuildGames();

        NavigateCommand = new RelayCommand(p =>
        {
            if (p is AppPage page) Navigate(page);
            else if (p is string s && Enum.TryParse<AppPage>(s, out var parsed)) Navigate(parsed);
        });
        OptimizeNowCommand = new AsyncRelayCommand(() => RunManualActionAsync("optimize", (opt, ct) => _engine.OptimizeNowAsync(opt, ct)));
        BoostNowCommand = new AsyncRelayCommand(() => RunManualActionAsync("boost", (opt, ct) => _engine.BoostNowAsync(opt, ct)));
        RefreshCommand = new RelayCommand(() => { _forceFullRefresh = true; _ = ForceRefreshAsync(); });
        TrimProcessCommand = new RelayCommand(p => _ = TrimProcessAsync(p as ProcessRowViewModel), p => p is ProcessRowViewModel && !_actionBusy);
        TerminateProcessCommand = new RelayCommand(p => _ = TerminateProcessAsync(p as ProcessRowViewModel), p => p is ProcessRowViewModel row && row.CanTerminate && !_actionBusy && !_disposed);
        ToggleProcessProtectionCommand = new RelayCommand(p => ToggleProcessProtection(p as ProcessRowViewModel), p => p is ProcessRowViewModel && !_disposed);
        AddGameCommand = new RelayCommand(AddGame);
        RemoveGameCommand = new RelayCommand(RemoveGame, p => p is GameItemViewModel { CanRemove: true } && !_actionBusy);
        OpenDataFolderCommand = new RelayCommand(OpenDataFolder);
        ScanGamesCommand = new AsyncRelayCommand(() => ScanGamesAsync(manual: true), () => !_isScanningGames && !_disposed);
        SetGamesFilterCommand = new RelayCommand(p => SetGamesFilter(p as string));
        CheckUpdatesCommand = new AsyncRelayCommand(CheckUpdatesAsync, () => !_isCheckingUpdate && !_disposed);
        ToggleExtremeModeCommand = new RelayCommand(ToggleExtremeMode, () => !_isExtremeModeBusy && !_disposed);

        OptimizeNowCommand.ErrorOccurred += HandleCommandError;
        BoostNowCommand.ErrorOccurred += HandleCommandError;
        ScanGamesCommand.ErrorOccurred += HandleCommandError;
        CheckUpdatesCommand.ErrorOccurred += HandleCommandError;

        AddLog(new LogEntry { Kind = LogKind.Success, Message = "FrameRAM запущен. Автоматическая оптимизация памяти готова." });

    }

    // ------------------------------------------------------------------ events

    public event Action<AppPage>? PageChangeRequested;
    public event Action<string, bool>? ToastRequested;
    public event Action<string>? TrayBalloonRequested;
    public event Action? ExtremeModeConfigurationRequested;

    // ------------------------------------------------------------------ commands

    public AsyncRelayCommand OptimizeNowCommand { get; }
    public AsyncRelayCommand BoostNowCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand NavigateCommand { get; }
    public RelayCommand TrimProcessCommand { get; }
    public RelayCommand TerminateProcessCommand { get; }
    public RelayCommand ToggleProcessProtectionCommand { get; }
    public RelayCommand AddGameCommand { get; }
    public RelayCommand RemoveGameCommand { get; }
    public RelayCommand OpenDataFolderCommand { get; }
    public AsyncRelayCommand CheckUpdatesCommand { get; }
    public AsyncRelayCommand ScanGamesCommand { get; }
    public RelayCommand SetGamesFilterCommand { get; }
    public RelayCommand ToggleExtremeModeCommand { get; }

    // ------------------------------------------------------------------ collections

    public ObservableCollection<GameItemViewModel> Games { get; } = new();
    public ObservableCollection<ProcessRowViewModel> FilteredProcesses { get; } = new();
    public ObservableCollection<LogEntry> RecentLogs { get; } = new();

    // ------------------------------------------------------------------ navigation

    private AppPage _currentPage = AppPage.Overview;
    public AppPage CurrentPage
    {
        get => _currentPage;
        private set
        {
            if (SetProperty(ref _currentPage, value))
                OnPropertyChanged(nameof(CurrentPageTitle));
        }
    }

    public string CurrentPageTitle => CurrentPage switch
    {
        AppPage.Overview => "Обзор памяти",
        AppPage.Games => "Игры",
        AppPage.Processes => "Процессы",
        _ => "Настройки"
    };

    public void Navigate(AppPage page)
    {
        if (CurrentPage == page)
        {
            if (page == AppPage.Processes)
            {
                _forceFullRefresh = true;
                _ = ForceRefreshAsync();
            }
            return;
        }
        var previousPage = CurrentPage;
        CurrentPage = page;
        PageChangeRequested?.Invoke(page);
        if (previousPage == AppPage.Processes && page != AppPage.Processes)
        {
            // Process rows and their image references are only needed while the process page is open.
            FilteredProcesses.Clear();
            _rowCache.Clear();
            IconLoader.ClearCache();
        }
        if (page == AppPage.Processes)
        {
            _lastProcessUiUtc = DateTime.MinValue;
            _forceFullRefresh = true;
            SyncProcessRows(forceRebuild: true);
            _ = ForceRefreshAsync();
        }
        else if (page == AppPage.Games || page == AppPage.Overview)
        {
            _ = ForceRefreshAsync();
        }
    }

    // ------------------------------------------------------------------ memory display

    public double TotalGb => _snapshot.TotalGb;
    public double UsedGb => _snapshot.UsedGb;
    public double AvailableGb => _snapshot.AvailableGb;
    public double CacheGb => _snapshot.CacheGb;
    public double UsedPercent => _snapshot.UsedPercent;
    public double UsedPercentFraction => _snapshot.UsedFraction;
    public int TotalProcessCount => _snapshot.ProcessCount;
    public string CommitText => $"{_snapshot.CommitUsedGb.ToString("0.0", CultureInfo.CurrentCulture)} / {_snapshot.CommitLimitGb.ToString("0.0", CultureInfo.CurrentCulture)} ГБ";
    public string ProcessCountText => _snapshot.ProcessCount > 0 ? _snapshot.ProcessCount.ToString("N0", CultureInfo.CurrentCulture) : "—";

    public MemoryPressureState MemoryState
    {
        get
        {
            if (_snapshot.TotalBytes <= 0) return MemoryPressureState.Optimal;
            double threshold = Math.Max(0.25, ThresholdGb);
            if (_snapshot.AvailableGb < threshold * 0.7 || _snapshot.UsedPercent >= 92) return MemoryPressureState.Low;
            if (_snapshot.AvailableGb < threshold) return MemoryPressureState.Busy;
            return MemoryPressureState.Optimal;
        }
    }

    public string PressureText => MemoryState switch
    {
        MemoryPressureState.Busy => "Под нагрузкой",
        MemoryPressureState.Low => "Мало памяти",
        _ => "Оптимально"
    };

    public Brush GaugeBrush => UiPalette.ForPressure(MemoryState);
    public Brush MemoryBarBrush => UiPalette.ForPressure(MemoryState);

    public Brush PressureForeground => MemoryState switch
    {
        MemoryPressureState.Busy => UiPalette.Amber,
        MemoryPressureState.Low => UiPalette.Danger,
        _ => UiPalette.Mint
    };

    public Brush PressureBackground => MemoryState switch
    {
        MemoryPressureState.Busy => UiPalette.Semi(UiPalette.Amber.Color, 0x26),
        MemoryPressureState.Low => UiPalette.Semi(UiPalette.Danger.Color, 0x2B),
        _ => UiPalette.Semi(UiPalette.Mint.Color, 0x22)
    };

    public string OverviewSubtitle
    {
        get
        {
            string optimizationStatus = AutopilotEnabled ? "автооптимизация включена" : "автооптимизация выключена";
            string game = _activeGame != null
                ? (AutopilotEnabled && AutoGameBoostEnabled ? $" · буст: {_activeGame.Name}" : $" · игра: {_activeGame.Name}")
                : " · игровая оптимизация готова";
            return $"{ByteFormatter.FormatGb(TotalGb)} ОЗУ · {optimizationStatus}{game}";
        }
    }

    private void ApplySnapshot(MemorySnapshot snapshot)
    {
        _snapshot = snapshot;
        OnPropertyChanged(nameof(TotalGb));
        OnPropertyChanged(nameof(UsedGb));
        OnPropertyChanged(nameof(AvailableGb));
        OnPropertyChanged(nameof(CacheGb));
        OnPropertyChanged(nameof(UsedPercent));
        OnPropertyChanged(nameof(UsedPercentFraction));
        OnPropertyChanged(nameof(TotalProcessCount));
        OnPropertyChanged(nameof(CommitText));
        OnPropertyChanged(nameof(ProcessCountText));
        OnPropertyChanged(nameof(MemoryState));
        OnPropertyChanged(nameof(PressureText));
        OnPropertyChanged(nameof(GaugeBrush));
        OnPropertyChanged(nameof(MemoryBarBrush));
        OnPropertyChanged(nameof(PressureForeground));
        OnPropertyChanged(nameof(PressureBackground));
        OnPropertyChanged(nameof(OverviewSubtitle));
    }

    private void RaiseMemoryDependents()
    {
        OnPropertyChanged(nameof(MemoryState));
        OnPropertyChanged(nameof(PressureText));
        OnPropertyChanged(nameof(GaugeBrush));
        OnPropertyChanged(nameof(MemoryBarBrush));
        OnPropertyChanged(nameof(PressureForeground));
        OnPropertyChanged(nameof(PressureBackground));
        OnPropertyChanged(nameof(OverviewSubtitle));
    }

    // ------------------------------------------------------------------ autopilot & settings properties

    public bool AutopilotEnabled
    {
        get => _autopilotEnabled;
        set
        {
            if (!SetProperty(ref _autopilotEnabled, value)) return;
            _settings.AutopilotEnabled = value;
            InvalidateEngineOptions();
            SaveSettings();
            AddLog(new LogEntry
            {
                Kind = value ? LogKind.Success : LogKind.Info,
                Message = value ? "Автоматическая оптимизация включена — FrameRAM следит за доступной памятью." : "Автоматическая оптимизация выключена."
            });
            RaiseSettingsDependents();
        }
    }

    public double ThresholdGb
    {
        get => _thresholdGb;
        set
        {
            double normalized = Math.Clamp(Math.Round(value * 4) / 4, 0.5, 4.0);
            if (!SetProperty(ref _thresholdGb, normalized)) return;
            _settings.ThresholdGb = normalized;
            InvalidateEngineOptions();
            SaveSettings();
            RaiseMemoryDependents();
            RaiseSettingsDependents();
        }
    }

    public int CheckIntervalSeconds
    {
        get => _checkIntervalSeconds;
        set
        {
            int normalized = Math.Clamp(value, 5, 60);
            if (!SetProperty(ref _checkIntervalSeconds, normalized)) return;
            _settings.CheckIntervalSeconds = normalized;
            InvalidateEngineOptions();
            SaveSettings();
            RaiseSettingsDependents();
        }
    }

    public bool AutoGameBoostEnabled
    {
        get => _autoGameBoostEnabled;
        set
        {
            if (!SetProperty(ref _autoGameBoostEnabled, value)) return;
            _settings.AutoGameBoost = value;
            InvalidateEngineOptions();
            SaveSettings();
            RaiseSettingsDependents();
        }
    }

    public bool PurgeStandbyEnabled
    {
        get => _purgeStandbyEnabled;
        set
        {
            if (!SetProperty(ref _purgeStandbyEnabled, value)) return;
            _settings.PurgeStandby = value;
            InvalidateEngineOptions();
            SaveSettings();
            RaiseSettingsDependents();
        }
    }

    public bool MinimizeToTrayEnabled
    {
        get => _minimizeToTrayEnabled;
        set
        {
            if (!SetProperty(ref _minimizeToTrayEnabled, value)) return;
            _settings.MinimizeToTray = value;
            SaveSettings();
        }
    }

    public bool TrayNotificationsEnabled
    {
        get => _trayNotificationsEnabled;
        set
        {
            if (!SetProperty(ref _trayNotificationsEnabled, value)) return;
            _settings.TrayNotifications = value;
            SaveSettings();
        }
    }

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set
        {
            if (value == _startWithWindows) return;
            if (!AutoStartService.SetEnabled(value, out var error))
            {
                RaiseToast("Не удалось изменить автозапуск: " + error, false);
                OnPropertyChanged();
                return;
            }

            _startWithWindows = value;
            _settings.StartWithWindows = value;
            SaveSettings();
            AddLog(new LogEntry
            {
                Kind = LogKind.Info,
                Message = value
                    ? "Автозапуск включён: FrameRAM стартует вместе с Windows свёрнутым в трей."
                    : "Автозапуск выключен."
            });
            if (value) RaiseToast("Автозапуск включён — при входе в Windows FrameRAM будет в трее", true);
            OnPropertyChanged();
        }
    }

    public string ExcludedProcessesText
    {
        get => _excludedProcessesText;
        set
        {
            if (!SetProperty(ref _excludedProcessesText, value ?? string.Empty)) return;
            var parsed = ParseExcluded(_excludedProcessesText);
            _settings.ExcludedProcesses = parsed;
            InvalidateEngineOptions();
            SaveSettings();
            OnPropertyChanged(nameof(ExclusionSummaryText));
        }
    }

    public string ExclusionSummaryText
    {
        get
        {
            int count = _settings.ExcludedProcesses.Count;
            return count == 0 ? "Нет исключений" : $"Исключений: {count}";
        }
    }

    public string ThresholdText => ByteFormatter.FormatGb(ThresholdGb);
    public string IntervalText => $"каждые {CheckIntervalSeconds} сек";
    public string AutopilotStatusText => AutopilotEnabled ? "Активен" : "Выключен";
    public Brush AutopilotStatusBrush => AutopilotEnabled ? UiPalette.Mint : UiPalette.TextMuted;
    public string AutopilotMiniSummary => $"Порог {ByteFormatter.FormatGb(ThresholdGb)} · интервал {CheckIntervalSeconds} сек";
    public string AutoBoostSummaryText => AutoGameBoostEnabled ? "Включён" : "Выключен";
    public string PurgeStandbySummaryText => PurgeStandbyEnabled ? "Включена" : "Выключена";
    public string GameBoostThresholdText => $"не менее {ByteFormatter.FormatGb(Math.Max(ThresholdGb, 1.5))}";


    public bool IsCheckingUpdate
    {
        get => _isCheckingUpdate;
        private set { if (SetProperty(ref _isCheckingUpdate, value)) { OnPropertyChanged(nameof(UpdateButtonText)); System.Windows.Input.CommandManager.InvalidateRequerySuggested(); } }
    }

    public string UpdateStatusText
    {
        get => _updateStatusText;
        private set => SetProperty(ref _updateStatusText, value);
    }

    public string UpdateButtonText => IsCheckingUpdate ? "Проверка..." : "Проверить обновления";
    public string CurrentVersionText => "v" + _updateService.CurrentVersion;
    public string CurrentVersionLabel => "FrameRAM " + CurrentVersionText;
    private void RaiseSettingsDependents()
    {
        OnPropertyChanged(nameof(ThresholdText));
        OnPropertyChanged(nameof(IntervalText));
        OnPropertyChanged(nameof(AutopilotStatusText));
        OnPropertyChanged(nameof(AutopilotStatusBrush));
        OnPropertyChanged(nameof(AutopilotMiniSummary));
        OnPropertyChanged(nameof(AutoBoostSummaryText));
        OnPropertyChanged(nameof(PurgeStandbySummaryText));
        OnPropertyChanged(nameof(GameBoostThresholdText));
        OnPropertyChanged(nameof(OverviewSubtitle));
        OnPropertyChanged(nameof(GameStatusDescription));
        OnPropertyChanged(nameof(GameOverline));
    }

    // ------------------------------------------------------------------ session stats

    public string SessionFreedText => ByteFormatter.Format(_sessionFreedBytes);
    public string SessionSummaryText => _sessionTrimmedProcesses == 0
        ? "Пока без разгрузок"
        : $"Разгружено {_sessionTrimmedProcesses} {ByteFormatter.Plural(_sessionTrimmedProcesses, "процесс", "процесса", "процессов")}";
    public string LastActionText { get => _lastActionText; private set => SetProperty(ref _lastActionText, value); }

    // ------------------------------------------------------------------ game state

    public bool IsGameActive => _activeGame != null;
    public string ActiveGameName => _activeGame?.Name ?? string.Empty;
    public string GameStatusTitle => _activeGame != null ? $"Идёт игра: {_activeGame.Name}" : "Игра не запущена";
    public string GameOverline => _activeGame != null ? "ИГРОВОЙ БУСТ АКТИВЕН" : "ИГРОВОЙ РЕЖИМ ОЖИДАЕТ";

    public string GameStatusDescription
    {
        get
        {
            if (_activeGame != null)
            {
                if (AutopilotEnabled && AutoGameBoostEnabled)
                    return $"«{_activeGame.Name}» запущена: фоновые процессы разгружены, автоматическая оптимизация контролирует доступную память.";
                return $"«{_activeGame.Name}» запущена: игровая оптимизация выключена, процессы не разгружаются. Можно освободить память вручную кнопкой «Освободить сейчас».";
            }
            if (!AutopilotEnabled)
                return "Автоматическая оптимизация выключена и не будет запускаться. Нажмите «Освободить сейчас», чтобы освободить память.";
            if (!AutoGameBoostEnabled)
                return "Оптимизация при запуске игры выключена. Включите её в настройках, чтобы FrameRAM освобождал память при запуске игры.";
                return "Автоматическая оптимизация активна. FrameRAM будет контролировать доступную память и при необходимости разгружать фоновые процессы.";
        }
    }

    public string GamesCountText
    {
        get
        {
            int shown = Games.Count;
            int installed = _installedGames.Count;
            if (_gamesFilter == "all")
                return $"В каталоге {shown} {ByteFormatter.Plural(shown, "игра", "игры", "игр")} · установлено {installed}";
            return $"Установлено {installed} {ByteFormatter.Plural(installed, "игра", "игры", "игр")} · в списке {shown}";
        }
    }

    public bool IsScanningGames => _isScanningGames;
    public string ScanGamesButtonText => _isScanningGames ? "Ищу игры…" : "Найти игры";
    public string InstalledCountText => _installedGames.Count.ToString(CultureInfo.CurrentCulture);
    public bool HasInstalledGames => _installedGames.Count > 0;

    public string ScanStatusText
    {
        get
        {
            if (_isScanningGames) return "Сканирую Steam, Epic, GOG, Riot, Xbox, EA и реестр…";
            if (_lastGameScanAt is { } at)
                return $"Автоскан: {at:dd.MM в HH:mm} · найдено {_installedGames.Count} {ByteFormatter.Plural(_installedGames.Count, "игра", "игры", "игр")}";
            return "Автоскан ещё не выполнялся — нажмите «Найти игры»";
        }
    }

    public string GameSearchText
    {
        get => _gameSearchText;
        set
        {
            if (!SetProperty(ref _gameSearchText, value ?? string.Empty)) return;
            RebuildGames();
        }
    }

    public bool HasNoGames => Games.Count == 0;

    public string GamesEmptyText
    {
        get
        {
            if (_isScanningGames) return "Ищу установленные игры на дисках…";
            if (!string.IsNullOrWhiteSpace(_gameSearchText)) return "По запросу ничего не найдено. Измените название или очистите поиск.";
            if (_gamesFilter == "all") return "Список пуст — добавьте .exe вручную.";
            return "Установленные игры пока не найдены. Нажмите «Найти игры» или добавьте .exe вручную.";
        }
    }

    public string GamesFilterInstalledText => "Установленные";
    public string GamesFilterAllText => "Все игры";

    private void SetGamesFilter(string? filter)
    {
        string normalized = string.Equals(filter, "all", StringComparison.OrdinalIgnoreCase) ? "all" : "installed";
        if (_gamesFilter == normalized) return;
        _gamesFilter = normalized;
        RebuildGames();
    }

    private static int OriginRank(GameOrigin origin) => origin switch
    {
        GameOrigin.Installed => 0,
        GameOrigin.Custom => 1,
        GameOrigin.Detected => 2,
        _ => 3
    };

    private static bool MatchesGameQuery(GameItemViewModel item, string query)
    {
        if (query.Length == 0) return true;
        return item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               item.Executable.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               item.LocationText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               item.SourceBadgeText.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void RebuildGames() => RebuildGames(null, null);

    private void RebuildGames(HashSet<string>? running, ActiveGameInfo? active)
    {
        running ??= new HashSet<string>(_latestProcesses.Select(p => p.ExeName), StringComparer.OrdinalIgnoreCase);
        active ??= _activeGame;
        string activeExe = active?.Executable ?? string.Empty;
        string query = _gameSearchText.Trim();

        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<GameItemViewModel>();

        // 1. Игры, найденные автосканом на этом компьютере.
        foreach (var g in _installedGames)
        {
            if (string.IsNullOrWhiteSpace(g.Executable) || !known.Add(g.Executable)) continue;
            candidates.Add(new GameItemViewModel(g.Name, g.Executable, GameOrigin.Installed, g.Source, g.InstallPath, g.ExecutablePath));
        }

        // 2. Игры, добавленные вручную (не дублируем уже найденные).
        foreach (var g in _settings.CustomGames)
        {
            if (string.IsNullOrWhiteSpace(g.Executable) || !known.Add(g.Executable)) continue;
            candidates.Add(new GameItemViewModel(g.Name, g.Executable, GameOrigin.Custom, GameSources.Manual, g.InstallPath ?? string.Empty));
        }

        // 3. Текущая активная игра, если её нет в списках выше (например, распознана эвристикой).
        if (active != null && !string.IsNullOrWhiteSpace(active.Executable) && known.Add(active.Executable))
            candidates.Add(new GameItemViewModel(active.Name, active.Executable, GameOrigin.Detected, active.Source));

        // 4. Встроенный каталог — только в режиме «Все игры» или для активной игры.
        if (_gamesFilter == "all")
        {
            foreach (var g in GameCatalog.BuiltIn)
            {
                if (string.IsNullOrWhiteSpace(g.Executable) || !known.Add(g.Executable)) continue;
                candidates.Add(new GameItemViewModel(g.Name, g.Executable, GameOrigin.BuiltIn));
            }
        }

        var visible = new List<GameItemViewModel>(candidates.Count);
        foreach (var item in candidates)
        {
            item.IsRunning = running.Contains(item.Executable);
            item.IsActive = activeExe.Length > 0 && item.Executable.Equals(activeExe, StringComparison.OrdinalIgnoreCase);
            if (MatchesGameQuery(item, query)) visible.Add(item);
        }

        var ordered = visible
            .OrderByDescending(g => g.IsActive)
            .ThenByDescending(g => g.IsRunning)
            .ThenBy(g => OriginRank(g.Origin))
            .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        Games.Clear();
        foreach (var item in ordered) Games.Add(item);

        OnPropertyChanged(nameof(GamesCountText));
        OnPropertyChanged(nameof(HasNoGames));
        OnPropertyChanged(nameof(GamesEmptyText));
        OnPropertyChanged(nameof(InstalledCountText));
        OnPropertyChanged(nameof(HasInstalledGames));
    }

    public string TrimRulesText => $"Фоновые процессы от {_settings.BackgroundMinMb} МБ · во время игры от {_settings.GameBackgroundMinMb} МБ";
    public string BackgroundMinMbText => $"от {_settings.BackgroundMinMb} МБ";
    public string GameMinMbText => $"от {_settings.GameBackgroundMinMb} МБ";

    public string OptimizeButtonText => _activeAction == "optimize" ? "Освобождаю…" : "Освободить память";
    public string BoostButtonText => _activeAction == "boost" ? "Бустую…" : "Буст сейчас";
    public bool IsExtremeModeActive => _extremeModeService.IsActive;
    public string ExtremeModeButtonText => _isExtremeModeBusy
        ? "Подготовка…"
        : IsExtremeModeActive ? "Вернуть приложения" : "Экстремальный режим";
    public IReadOnlyList<string> ExtremeModeKeepProcessNames => _settings.ProtectedProcesses;
    public bool ExtremeModeCloseExplorerWindows => _settings.ExtremeModeCloseExplorerWindows;

    public IReadOnlyList<ExtremeModeProcessCandidate> GetExtremeModeProcessCandidates()
        => _extremeModeService.GetProcessCandidates();

    private void ToggleExtremeMode()
    {
        if (_isExtremeModeBusy || _disposed) return;
        if (_extremeModeService.IsActive)
            _ = RestoreExtremeModeAsync("режим выключен вручную");
        else
            ExtremeModeConfigurationRequested?.Invoke();
    }

    public async Task StartExtremeModeAsync(IEnumerable<string> keepProcessNames, bool closeExplorerWindows)
    {
        if (_isExtremeModeBusy || _disposed || _extremeModeService.IsActive) return;

        SetExtremeModeBusy(true);
        _extremeRestorePending = false;
        _extremeModeGamePid = _activeGame?.Pid ?? 0;

        var keep = (keepProcessNames ?? Array.Empty<string>())
            .Select(x => (x ?? string.Empty).Trim())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        _settings.ProtectedProcesses = keep;
        _settings.ExtremeModeKeepProcesses = keep.ToList();
        InvalidateEngineOptions();
        _settings.ExtremeModeCloseExplorerWindows = closeExplorerWindows;
        SaveSettings();
        OnPropertyChanged(nameof(ExtremeModeKeepProcessNames));
        OnPropertyChanged(nameof(ExtremeModeCloseExplorerWindows));

        try
        {
            var result = await _extremeModeService.ActivateAsync(
                keep, closeExplorerWindows, _extremeModeGamePid, _cts.Token);
            OnPropertyChanged(nameof(IsExtremeModeActive));
            OnPropertyChanged(nameof(ExtremeModeButtonText));

            AddLog(new LogEntry
            {
                Kind = LogKind.Game,
                Message = $"Экстремальный режим включён: закрыто приложений — {result.ClosedProcesses}, окон Проводника — {result.ClosedExplorerWindows}; не закрыто — {result.SkippedProcesses}."
            });
            RaiseToast($"Экстремальный режим включён · закрыто приложений: {result.ClosedProcesses}", true);
            NotifyTray($"Экстремальный режим включён. Закрыто приложений: {result.ClosedProcesses}.");

        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AddLog(new LogEntry { Kind = LogKind.Warning, Message = "Не удалось включить экстремальный режим: " + ex.Message });
            RaiseToast("Не удалось включить экстремальный режим: " + ex.Message, false);
            if (_extremeModeService.IsActive)
            {
                try { await _extremeModeService.RestoreAsync(CancellationToken.None); } catch { }
            }
            OnPropertyChanged(nameof(IsExtremeModeActive));
        }
        finally
        {
            SetExtremeModeBusy(false);
        }

        if (_extremeRestorePending && _extremeModeService.IsActive && !_disposed)
            await RestoreExtremeModeAsync("игра завершилась во время подготовки режима");
    }

    public async Task RestoreExtremeModeAsync(string reason = "режим выключен вручную")
    {
        if (!_extremeModeService.IsActive) return;
        if (_isExtremeModeBusy)
        {
            _extremeRestorePending = true;
            return;
        }

        SetExtremeModeBusy(true);
        _extremeRestorePending = false;
        _extremeGameExitTimer?.Stop();
        try
        {
            var result = await _extremeModeService.RestoreAsync(_cts.Token);
            OnPropertyChanged(nameof(IsExtremeModeActive));
            OnPropertyChanged(nameof(ExtremeModeButtonText));

            if (_extremeModeService.IsActive)
            {
                AddLog(new LogEntry
                {
                    Kind = LogKind.Warning,
                    Message = $"Восстановление завершено не полностью ({reason}): осталось восстановить элементов — {result.Failed}."
                });
                RaiseToast("Не все приложения удалось восстановить. Повторите действие через кнопку режима.", false);
            }
            else
            {
                AddLog(new LogEntry
                {
                    Kind = LogKind.Success,
                    Message = $"Приложения восстановлены ({reason}): запущено — {result.RestartedProcesses}, окон Проводника — {result.OpenedExplorerWindows}, уже работало — {result.AlreadyRunning}."
                });
                RaiseToast($"Обычный режим восстановлен · запущено приложений: {result.RestartedProcesses}", true);
                NotifyTray("Экстремальный режим выключен. Приложения восстановлены.");
                _extremeModeGamePid = 0;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AddLog(new LogEntry { Kind = LogKind.Warning, Message = "Ошибка восстановления приложений: " + ex.Message });
            RaiseToast("Ошибка восстановления приложений: " + ex.Message, false);
        }
        finally
        {
            SetExtremeModeBusy(false);
        }
    }

    private void SetExtremeModeBusy(bool value)
    {
        _isExtremeModeBusy = value;
        OnPropertyChanged(nameof(ExtremeModeButtonText));
        CommandManager.InvalidateRequerySuggested();
    }

    private void MonitorExtremeGameSession(ActiveGameInfo? activeGame)
    {
        if (!_extremeModeService.IsActive) return;

        if (_extremeModeGamePid == 0 && activeGame != null)
        {
            _extremeModeGamePid = activeGame.Pid;
            return;
        }
        if (_extremeModeGamePid == 0) return;

        if (activeGame != null && activeGame.Pid == _extremeModeGamePid)
        {
            _extremeGameExitTimer?.Stop();
            return;
        }

        if (_extremeGameExitTimer == null)
        {
            _extremeGameExitTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _extremeGameExitTimer.Tick += (_, _) =>
            {
                _extremeGameExitTimer?.Stop();
                if (!_extremeModeService.IsActive) return;
                if (_activeGame?.Pid == _extremeModeGamePid) return;
                if (_isExtremeModeBusy)
                    _extremeRestorePending = true;
                else
                    _ = RestoreExtremeModeAsync("игра завершена");
            };
        }
        if (!_extremeGameExitTimer.IsEnabled)
            _extremeGameExitTimer.Start();
    }

    private void UpdateGameProperties()
    {
        OnPropertyChanged(nameof(IsGameActive));
        OnPropertyChanged(nameof(ActiveGameName));
        OnPropertyChanged(nameof(GameStatusTitle));
        OnPropertyChanged(nameof(GameStatusDescription));
        OnPropertyChanged(nameof(GameOverline));
        OnPropertyChanged(nameof(OverviewSubtitle));
    }

    private void UpdateGamesState(EngineReport report)
    {
        var oldActive = _activeGame;
        var newActive = report.ActiveGame;
        _activeGame = newActive;
        MonitorExtremeGameSession(newActive);
        bool activeChanged = (oldActive == null) != (newActive == null) ||
                             (oldActive != null && newActive != null &&
                              (oldActive.Pid != newActive.Pid || !oldActive.Executable.Equals(newActive.Executable, StringComparison.OrdinalIgnoreCase)));
        var running = new HashSet<string>(report.Processes.Select(p => p.ExeName), StringComparer.OrdinalIgnoreCase);

        if (activeChanged)
        {
            // Игра запустилась или закрылась: пересобираем список, чтобы активная была сверху,
            // а распознанная эвристикой игра без установки не оставалась после выхода.
            RebuildGames(running, newActive);
            return;
        }

        foreach (var game in Games)
        {
            game.IsRunning = running.Contains(game.Executable);
            game.IsActive = newActive != null && game.Executable.Equals(newActive.Executable, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ------------------------------------------------------------------ process list

    public ObservableCollection<ProcessRowViewModel> Processes => FilteredProcesses;

    public string ProcessSearchText
    {
        get => _processSearchText;
        set
        {
            if (!SetProperty(ref _processSearchText, value ?? string.Empty)) return;
            RebuildFilteredProcesses();
            UpdateProcessesSummary();
        }
    }

    public string ProcessFilter
    {
        get => _processFilter;
        set
        {
            if (!SetProperty(ref _processFilter, value ?? "Все")) return;
            RebuildFilteredProcesses();
            UpdateProcessesSummary();
        }
    }

    public string ProcessesSummaryText
    {
        get
        {
            int total = _latestProcesses.Count;
            int trimmable = _latestProcesses.Count(p => p.CanTrim);
            if (total == 0) return "Процессы загружаются…";
            if (!string.IsNullOrWhiteSpace(_processSearchText) || _processFilter != "Все")
                return $"Показано {FilteredProcesses.Count} из {total} · можно разгрузить: {trimmable}";
            return $"{total} {ByteFormatter.Plural(total, "процесс", "процесса", "процессов")} · можно разгрузить: {trimmable}";
        }
    }

    private void UpdateProcessesSummary() => OnPropertyChanged(nameof(ProcessesSummaryText));

    private bool MatchesFilter(ProcessRowViewModel row)
    {
        bool categoryMatches = _processFilter switch
        {
            "Фоновые" => row.Category == ProcessCategory.Background,
            "Игры" => row.Category == ProcessCategory.Game,
            "Активные" => row.Category == ProcessCategory.Foreground,
            "Системные" => row.Category == ProcessCategory.System,
            "Можно разгрузить" => row.CanTrim,
            "Защищённые" => !row.CanTrim,
            _ => true
        };
        if (!categoryMatches) return false;

        var q = _processSearchText.Trim();
        if (q.Length == 0) return true;
        return row.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               row.ExeName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               row.PathDisplay.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void RebuildFilteredProcesses()
    {
        FilteredProcesses.Clear();
        foreach (var row in _rowCache.Values.Where(MatchesFilter).OrderByDescending(r => r.WorkingSetBytes))
            FilteredProcesses.Add(row);
    }

    private bool IsProcessProtected(string executableName)
    {
        var normalized = ProcessClassifier.NormalizeName(executableName);
        return _settings.ProtectedProcesses.Any(x => ProcessClassifier.NormalizeName(x).Equals(normalized, StringComparison.OrdinalIgnoreCase));
    }

    private void ToggleProcessProtection(ProcessRowViewModel? row)
    {
        if (row is null || _disposed) return;
        var normalized = ProcessClassifier.NormalizeName(row.ExeName);
        var existing = _settings.ProtectedProcesses.FirstOrDefault(x => ProcessClassifier.NormalizeName(x).Equals(normalized, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            _settings.ProtectedProcesses.Add(row.ExeName);
            AddLog(new LogEntry { Kind = LogKind.Success, Message = $"«{row.Name}» добавлен в постоянную защиту." });
        }
        else
        {
            _settings.ProtectedProcesses.Remove(existing);
            AddLog(new LogEntry { Kind = LogKind.Info, Message = $"Защита «{row.Name}» отключена." });
        }
        _settings.ProtectedProcesses = _settings.ProtectedProcesses.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _settings.ExtremeModeKeepProcesses = _settings.ProtectedProcesses.ToList();
        row.SetProtectionState(IsProcessProtected(row.ExeName));
        InvalidateEngineOptions();
        SaveSettings();
        OnPropertyChanged(nameof(ExtremeModeKeepProcessNames));
        RaiseToast(row.IsProtected ? $"{row.Name}: защита включена — FrameRAM не будет закрывать или разгружать приложение" : $"{row.Name}: защита отключена", true);
        _ = ForceRefreshAsync();
    }

    private void SyncProcessRows(bool forceRebuild)
    {
        if (_latestProcesses.Count == 0 && _rowCache.Count == 0)
        {
            UpdateProcessesSummary();
            return;
        }

        var now = DateTime.UtcNow;
        if (!forceRebuild && (now - _lastProcessUiUtc).TotalMilliseconds < 1800)
            return;
        _lastProcessUiUtc = now;

        var byPid = new Dictionary<int, ProcessInfo>(_latestProcesses.Count);
        foreach (var p in _latestProcesses) byPid[p.Pid] = p;
        long maxWs = _latestProcesses.Count > 0 ? _latestProcesses.Max(p => p.WorkingSetBytes) : 1;

        foreach (var kv in _rowCache.ToList())
        {
            if (!byPid.TryGetValue(kv.Key, out var info) || info.Name != kv.Value.Name)
            {
                FilteredProcesses.Remove(kv.Value);
                _rowCache.Remove(kv.Key);
            }
        }

        foreach (var info in _latestProcesses)
        {
            if (_rowCache.TryGetValue(info.Pid, out var row))
            {
                row.Update(info, maxWs);
                row.SetProtectionState(IsProcessProtected(info.ExeName));
            }
            else
            {
                row = new ProcessRowViewModel(info);
                row.SetProtectionState(IsProcessProtected(info.ExeName));
                _rowCache[info.Pid] = row;
                if (!forceRebuild && MatchesFilter(row))
                    FilteredProcesses.Add(row);
            }
        }

        if (forceRebuild)
            RebuildFilteredProcesses();

        UpdateProcessesSummary();
    }

    // ------------------------------------------------------------------ initialization & polling

    public void SetBackgroundMode(bool enabled)
    {
        if (_isBackgroundMode == enabled) return;
        _isBackgroundMode = enabled;
        if (_pollTimer != null)
            _pollTimer.Interval = TimeSpan.FromSeconds(enabled ? 10 : 3);
    }

    public async Task InitializeAsync()
    {
        if (_initialized) return;
        _initialized = true;

        // Если Windows или FrameRAM завершились во время игрового режима, восстановить сохранённый список.
        if (!_previewMode && _extremeModeService.HasPendingSession)
        {
            try
            {
                var recovered = await _extremeModeService.RestoreAsync(_cts.Token);
                AddLog(new LogEntry
                {
                    Kind = LogKind.Info,
                    Message = $"Восстановление незавершённой игровой сессии: приложений — {recovered.RestartedProcesses}, окон Проводника — {recovered.OpenedExplorerWindows}."
                });
                OnPropertyChanged(nameof(IsExtremeModeActive));
            }
            catch (Exception ex)
            {
                AddLog(new LogEntry { Kind = LogKind.Warning, Message = "Не удалось восстановить незавершённую игровую сессию: " + ex.Message });
            }
        }

        // Снимок глобальной памяти дешёвый; полный опрос процессов выполняется отдельно и реже.
        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(_isBackgroundMode ? 10 : 3) };
        _pollTimer.Tick += async (_, _) => await PollAsync();
        _pollTimer.Start();
        await PollAsync();
        // Автоскан установленных игр в фоне: не блокирует окно и не мешает автопилоту.
        _ = ScanGamesAsync(manual: false);
        _ = AutoCheckUpdatesAsync(silent: true);
    }

    /// <summary>Диагностический режим: обновляет экран данными без запуска автопилота и разгрузки.</summary>
    public async Task LoadPreviewAsync()
    {
        // В режиме предпросмотра скан выполняется в памяти и не сохраняет кэш/настройки.
        await ScanGamesAsync(manual: false);
        var report = await _engine.PreviewAsync(BuildOptions(), _cts.Token);
        if (!_disposed) ApplyReport(report);
    }

    private void InvalidateEngineOptions()
    {
        _engineOptionsDirty = true;
        _forceFullRefresh = true;
    }

    private EngineOptions BuildOptions()
    {
        if (!_engineOptionsDirty && _cachedEngineOptions != null)
            return _cachedEngineOptions;

        _cachedEngineOptions = new EngineOptions
        {
            AutopilotEnabled = AutopilotEnabled,
            ThresholdGb = ThresholdGb,
            AutoGameBoost = AutoGameBoostEnabled,
            PurgeStandby = PurgeStandbyEnabled,
            CheckIntervalSeconds = CheckIntervalSeconds,
            BackgroundMinMb = _settings.BackgroundMinMb,
            GameBackgroundMinMb = _settings.GameBackgroundMinMb,
            ExcludedProcesses = _settings.ExcludedProcesses.Concat(_settings.ProtectedProcesses)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            InstalledGames = _installedGames.Select(g => new GameDefinition
            {
                Name = g.Name, Executable = g.Executable, InstallPath = g.InstallPath, Source = g.Source, IsBuiltIn = false
            }).ToArray(),
            CustomGames = _settings.CustomGames.Select(g => new GameDefinition
            {
                Name = g.Name, Executable = g.Executable, IsBuiltIn = false, InstallPath = g.InstallPath, Source = GameSources.Manual
            }).ToArray()
        };
        _engineOptionsDirty = false;
        return _cachedEngineOptions;
    }

    private async Task ScanGamesAsync(bool manual)
    {
        if (_isScanningGames || _disposed) return;
        _isScanningGames = true;
        OnPropertyChanged(nameof(IsScanningGames));
        OnPropertyChanged(nameof(ScanGamesButtonText));
        OnPropertyChanged(nameof(ScanStatusText));
        OnPropertyChanged(nameof(GamesEmptyText));
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var result = await _gamesScanner.ScanAsync(_cts.Token, includeDeepDriveScan: manual);
            if (_disposed) return;
            _installedGames = result.Games;
            _lastGameScanAt = result.ScannedAt;
            InvalidateEngineOptions();
            if (!_previewMode)
                GamesCacheService.Save(_settingsService.GamesCachePath, result);

            RebuildGames();
            OnPropertyChanged(nameof(ScanStatusText));

            if (manual)
            {
                int n = result.Games.Count;
                AddLog(new LogEntry
                {
                    Kind = LogKind.Game,
                    Message = n > 0
                        ? $"Автоскан игр: найдено {n} {ByteFormatter.Plural(n, "игра", "игры", "игр")}."
                        : "Автоскан игр: установленные игры не найдены."
                });
                RaiseToast(n > 0 ? $"Найдено игр: {n} — список обновлён" : "Игры не найдены — добавьте .exe вручную", n > 0);
                _ = ForceRefreshAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // Приложение закрывается.
        }
        catch (ObjectDisposedException)
        {
            // Токен/ресурсы уже освобождены при закрытии окна.
        }
        catch (Exception ex)
        {
            if (manual) HandleCommandError(ex);
        }
        finally
        {
            _isScanningGames = false;
            OnPropertyChanged(nameof(IsScanningGames));
            OnPropertyChanged(nameof(ScanGamesButtonText));
            OnPropertyChanged(nameof(ScanStatusText));
            OnPropertyChanged(nameof(GamesEmptyText));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task PollAsync()
    {
        if (_disposed || _evaluationBusy || _actionBusy) return;
        _evaluationBusy = true;
        try
        {
            var nowUtc = DateTime.UtcNow;
            int fullRefreshSeconds = _isBackgroundMode
                ? (AutopilotEnabled ? Math.Clamp(CheckIntervalSeconds, 10, 60) : 60)
                : CurrentPage == AppPage.Processes ? 5
                : AutopilotEnabled ? Math.Clamp(CheckIntervalSeconds, 5, 60) : 30;
            bool fullRefreshDue = _forceFullRefresh ||
                _lastFullEvaluationUtc == DateTime.MinValue ||
                (nowUtc - _lastFullEvaluationUtc).TotalSeconds >= fullRefreshSeconds;

            if (!fullRefreshDue)
            {
                var lightweightSnapshot = await Task.Run(SystemInfoService.GetMemorySnapshot, _cts.Token);
                if (!_disposed) ApplySnapshot(lightweightSnapshot);
                return;
            }

            _forceFullRefresh = false;
            _lastFullEvaluationUtc = nowUtc;
            var report = await _engine.EvaluateAsync(BuildOptions(), _cts.Token);
            if (_disposed) return;
            ApplyReport(report);
            if (report.Optimization != null) HandleActionResult(report.Optimization, report);

            // Периодический автоскан в фоне (раз в 20 минут), чтобы замечать новые установленные игры.
            if (!_previewMode && !_isScanningGames &&
                (_lastGameScanAt == null || DateTime.Now - _lastGameScanAt.Value > TimeSpan.FromMinutes(20)))
                _ = ScanGamesAsync(manual: false);
        }
        catch (OperationCanceledException)
        {
            // Приложение закрывается.
        }
        catch (ObjectDisposedException)
        {
            // Закрытие приложения.
        }
        catch (Exception ex)
        {
            AddLog(new LogEntry { Kind = LogKind.Warning, Message = "Сбой фоновой проверки: " + ex.Message });
        }
        finally
        {
            _evaluationBusy = false;
        }
    }

    private async Task ForceRefreshAsync()
    {
        try
        {
            await PollAsync();
        }
        catch
        {
            // ignore
        }
    }

    // ------------------------------------------------------------------ manual actions

    private async Task RunManualActionAsync(string actionKind, Func<EngineOptions, CancellationToken, Task<EngineReport>> operation)
    {
        if (_actionBusy || _disposed) return;
        _actionBusy = true;
        _activeAction = actionKind;
        OnPropertyChanged(nameof(OptimizeButtonText));
        OnPropertyChanged(nameof(BoostButtonText));
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var report = await operation(BuildOptions(), _cts.Token);
            if (_disposed) return;
            ApplyReport(report);
            if (report.Optimization != null) HandleActionResult(report.Optimization, report);
        }
        catch (OperationCanceledException)
        {
            // Приложение закрывается.
        }
        catch (Exception ex)
        {
            HandleCommandError(ex);
        }
        finally
        {
            _actionBusy = false;
            _activeAction = string.Empty;
            OnPropertyChanged(nameof(OptimizeButtonText));
            OnPropertyChanged(nameof(BoostButtonText));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task TrimProcessAsync(ProcessRowViewModel? row)
    {
        if (row == null || _actionBusy || _disposed) return;
        _actionBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var report = await _engine.TrimProcessAsync(row.Pid, row.Name, BuildOptions(), _cts.Token);
            if (_disposed) return;
            ApplyReport(report);
            if (report.Optimization != null) HandleActionResult(report.Optimization, report);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            HandleCommandError(ex);
        }
        finally
        {
            _actionBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task TerminateProcessAsync(ProcessRowViewModel? row)
    {
        if (row == null || !row.CanTerminate || _actionBusy || _disposed) return;

        // Сохраняем идентичность выбранного экземпляра до показа диалога:
        // PID может быть переиспользован, пока пользователь подтверждает действие.
        int targetPid = row.Pid;
        string targetExe = row.ExeName;
        string targetName = row.Name;
        string targetPath = row.PathDisplay;
        long expectedStartTime = row.StartTimeUtcTicks;

        // Fail closed: never attempt to terminate Windows security or core OS processes.
        string[] protectedNames =
        {
            "MsMpEng.exe", "NisSrv.exe", "MpDefenderCoreService.exe",
            "SecurityHealthService.exe", "System", "Registry", "smss.exe",
            "csrss.exe", "wininit.exe", "services.exe", "lsass.exe",
            "winlogon.exe", "svchost.exe"
        };
        if (protectedNames.Contains(targetExe, StringComparer.OrdinalIgnoreCase) || targetPid <= 4 ||
            expectedStartTime <= 0 || string.IsNullOrWhiteSpace(targetPath))
        {
            RaiseToast("Этот процесс нельзя безопасно проверить или завершить.", false);
            return;
        }

        var confirmation = await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            System.Windows.MessageBox.Show(
                $"Завершить процесс «{targetName}» (PID {targetPid})? Несохранённые данные могут быть потеряны.",
                "Подтверждение завершения",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning,
                System.Windows.MessageBoxResult.No));
        if (confirmation != System.Windows.MessageBoxResult.Yes || _disposed) return;

        // Если строка обновилась во время диалога, пользователь подтверждал уже другой экземпляр.
        if (row.StartTimeUtcTicks != expectedStartTime)
        {
            RaiseToast("Экземпляр процесса изменился. Обновите список и повторите действие.", false);
            return;
        }

        _actionBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            await Task.Run(() =>
            {
                using var process = Process.GetProcessById(targetPid);
                if (!string.Equals(process.ProcessName + ".exe", targetExe, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("PID уже принадлежит другому процессу. Обновите список.");

                long actualStartTime = process.StartTime.ToUniversalTime().Ticks;
                if (actualStartTime != expectedStartTime)
                    throw new InvalidOperationException("PID был переиспользован другим экземпляром процесса. Действие отменено.");

                string? actualPath = process.MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(actualPath) ||
                    !string.Equals(Path.GetFullPath(actualPath), Path.GetFullPath(targetPath), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Путь к процессу изменился или не может быть проверен. Действие отменено.");

                process.Kill();
                if (!process.WaitForExit(3000))
                    throw new TimeoutException("Windows не подтвердила завершение процесса за 3 секунды.");
            }, _cts.Token);
            AddLog(new LogEntry { Kind = LogKind.Success, Message = $"Процесс «{targetName}» завершён." });
            RaiseToast($"Процесс «{targetName}» завершён.", true);
            _forceFullRefresh = true;
            await ForceRefreshAsync();
        }
        catch (ArgumentException)
        {
            RaiseToast("Процесс уже завершён.", false);
        }
        catch (TimeoutException ex)
        {
            RaiseToast(ex.Message, false);
            _forceFullRefresh = true;
            await ForceRefreshAsync();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            RaiseToast("Windows запретила завершение процесса: " + ex.Message, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && ex is not ObjectDisposedException)
        {
            HandleCommandError(ex);
        }
        finally
        {
            _actionBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private void AddGame(object? parameter)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите исполняемый файл игры",
            Filter = "Исполняемые файлы (*.exe)|*.exe",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog() != true) return;

        string exeName = Path.GetFileName(dialog.FileName);
        if (Games.Any(g => g.Executable.Equals(exeName, StringComparison.OrdinalIgnoreCase)) ||
            _settings.CustomGames.Any(g => g.Executable.Equals(exeName, StringComparison.OrdinalIgnoreCase)) ||
            _installedGames.Any(g => g.Executable.Equals(exeName, StringComparison.OrdinalIgnoreCase)) ||
            GameCatalog.FindByExecutable(exeName) != null)
        {
            RaiseToast("Эта игра уже есть в списке", false);
            return;
        }

        string name = GetFriendlyName(dialog.FileName);
        string installDir = Path.GetDirectoryName(dialog.FileName) ?? string.Empty;
        _settings.CustomGames.Add(new GameDefinition
        {
            Name = name, Executable = exeName, IsBuiltIn = false, Source = GameSources.Manual, InstallPath = installDir
        });
        InvalidateEngineOptions();
        SaveSettings();
        if (!string.IsNullOrEmpty(_gameSearchText))
        {
            _gameSearchText = string.Empty;
            OnPropertyChanged(nameof(GameSearchText));
        }
        RebuildGames();
        AddLog(new LogEntry { Kind = LogKind.Game, Message = $"Добавлена игра: {name} ({exeName})" });
        RaiseToast($"Игра «{name}» добавлена — буст сработает при её запуске", true);
        _ = ForceRefreshAsync();
    }

    private void RemoveGame(object? parameter)
    {
        if (parameter is not GameItemViewModel game || !game.CanRemove) return;
        var stored = _settings.CustomGames.FirstOrDefault(g => g.Executable.Equals(game.Executable, StringComparison.OrdinalIgnoreCase));
        if (stored != null) _settings.CustomGames.Remove(stored);
        InvalidateEngineOptions();
        SaveSettings();
        RebuildGames();
        AddLog(new LogEntry { Kind = LogKind.Info, Message = $"Игра «{game.Name}» удалена из списка" });
        RaiseToast($"Игра «{game.Name}» удалена из списка", true);
        _ = ForceRefreshAsync();
    }

    private async Task CheckUpdatesAsync()
    {
        await AutoCheckUpdatesAsync(silent: false);
    }

    private async Task AutoCheckUpdatesAsync(bool silent)
    {
        if (_disposed || IsCheckingUpdate) return;
        IsCheckingUpdate = true;
        try
        {
            UpdateStatusText = "Проверка обновлений...";
            var result = await _updateService.CheckAsync(_cts.Token);
            UpdateStatusText = result.Message;

            if (!result.UpdateAvailable || string.IsNullOrWhiteSpace(result.DownloadUrl))
            {
                if (!silent)
                    AddLog(new LogEntry { Kind = LogKind.Info, Message = result.Message });
                return;
            }

            string promptTitle = result.RepairRequired ? "Восстановление FrameRAM" : "Доступно обновление FrameRAM";
            string promptBody = result.RepairRequired
                ? $"Контрольная сумма установленного FrameRAM {result.CurrentVersion} отличается от оригинала.\n\nПредлагается скачать чистую копию из GitHub Releases и восстановить приложение.\n\nПродолжить?"
                : $"Доступна новая версия FrameRAM: {result.LatestVersion}.\nТекущая версия: {result.CurrentVersion}.\n\nФайл будет проверен по SHA-256 до установки.\nПриложение перезапустится после подтверждения.\n\nУстановить обновление?";
            var confirmation = await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                System.Windows.MessageBox.Show(
                    promptBody,
                    promptTitle,
                    System.Windows.MessageBoxButton.YesNo,
                    result.RepairRequired ? System.Windows.MessageBoxImage.Warning : System.Windows.MessageBoxImage.Information,
                    System.Windows.MessageBoxResult.No));

            if (confirmation != System.Windows.MessageBoxResult.Yes)
            {
                UpdateStatusText = result.RepairRequired
                    ? "Восстановление отложено пользователем."
                    : $"Обновление до {result.LatestVersion} отложено.";
                AddLog(new LogEntry { Kind = LogKind.Info, Message = UpdateStatusText });
                return;
            }

            AddLog(new LogEntry
            {
                Kind = LogKind.Info,
                Message = result.RepairRequired
                    ? $"Подтверждено восстановление FrameRAM {result.CurrentVersion}. Загрузка оригинального файла..."
                    : $"Подтверждено обновление до FrameRAM {result.LatestVersion}. Загрузка..."
            });
            UpdateStatusText = result.RepairRequired
                ? "Загрузка проверенной копии для восстановления..."
                : $"Загрузка обновления {result.LatestVersion}...";
            var apply = await _updateService.DownloadAndApplyAsync(result, _cts.Token);
            UpdateStatusText = apply.Message;

            if (!apply.Ok)
            {
                if (!silent)
                    AddLog(new LogEntry { Kind = LogKind.Warning, Message = apply.Message });
                return;
            }

            if (!silent)
                AddLog(new LogEntry { Kind = LogKind.Success, Message = apply.Message });

            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                System.Windows.Application.Current.Shutdown();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            UpdateStatusText = "Ошибка обновления: " + ex.Message;
            if (!silent)
                AddLog(new LogEntry { Kind = LogKind.Warning, Message = UpdateStatusText });
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    private void OpenDataFolder()
    {
        try
        {
            Directory.CreateDirectory(_settingsService.DataDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{_settingsService.DataDirectory}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            RaiseToast("Не удалось открыть папку: " + ex.Message, false);
        }
    }

    private static string GetFriendlyName(string exePath)
    {
        string fallback = Path.GetFileNameWithoutExtension(exePath);
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            var candidate = !string.IsNullOrWhiteSpace(info.FileDescription) ? info.FileDescription : info.ProductName;
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                candidate = candidate.Trim();
                if (candidate.Length > 48) candidate = candidate[..48];
                return candidate;
            }
        }
        catch
        {
            // ignore
        }
        return fallback;
    }

    // ------------------------------------------------------------------ report handling

    private void ApplyReport(EngineReport report)
    {
        UpdateGamesState(report);
        ApplySnapshot(report.Memory);

        foreach (var log in report.NewLogs) AddLog(log);

        if (report.Optimization is { } result)
        {
            if (result.ProcessesTrimmed > 0)
            {
                _sessionFreedBytes += result.WorkingSetFreedBytes;
                _sessionTrimmedProcesses += result.ProcessesTrimmed;
                OnPropertyChanged(nameof(SessionFreedText));
                OnPropertyChanged(nameof(SessionSummaryText));
            }
        }

        var mainLog = report.NewLogs.LastOrDefault(l => l.Kind != LogKind.Warning) ?? report.NewLogs.LastOrDefault();
        if (mainLog != null)
            LastActionText = $"{mainLog.Time:HH:mm} · {mainLog.Message}";

        UpdateGameProperties();

        _latestProcesses = report.Processes;
        if (CurrentPage == AppPage.Processes)
            SyncProcessRows(forceRebuild: false);
    }

    private void HandleActionResult(OptimizationResult result, EngineReport report)
    {
        switch (result.Trigger)
        {
            case OptimizationTrigger.Manual:
            {
                string toast = BuildBulkToast(result, null, manual: true);
                RaiseToast(toast, result.ProcessesTrimmed > 0 || result.StandbyPurged);
                NotifyTray(toast);
                break;
            }
            case OptimizationTrigger.ManualBoost:
            {
                string toast = BuildBulkToast(result, report.ActiveGame, manual: false);
                RaiseToast(toast, result.ProcessesTrimmed > 0 || result.StandbyPurged);
                NotifyTray(toast);
                break;
            }
            case OptimizationTrigger.GameBoost:
            {
                string text = BuildBulkToast(result, report.ActiveGame, manual: false);
                NotifyTray(text);
                break;
            }
            case OptimizationTrigger.SingleProcess:
            {
                string text;
                if (result.ProcessesTrimmed > 0)
                    text = $"«{result.TargetName}»: освобождено {ByteFormatter.Format(result.WorkingSetFreedBytes)}";
                else
                    text = report.NewLogs.LastOrDefault()?.Message ?? $"«{result.TargetName}» не разгружен";
                RaiseToast(text, result.ProcessesTrimmed > 0);
                break;
            }
            case OptimizationTrigger.Autopilot:
                break;
        }
    }

    private static string BuildBulkToast(OptimizationResult result, ActiveGameInfo? activeGame, bool manual)
    {
        string cacheSuffix;
        if (result.StandbyPurged) cacheSuffix = " · кэш очищен";
        else if (result.StandbyPurgeAttempted) cacheSuffix = " · кэш не очищен";
        else cacheSuffix = string.Empty;

        string prefix = manual
            ? "Освобождено "
            : activeGame != null
                ? $"Игровой буст для «{activeGame.Name}»: "
                : "Игровой буст: ";

        if (result.ProcessesTrimmed > 0)
        {
            if (manual)
            {
                string procs = $"{result.ProcessesTrimmed} {ByteFormatter.Plural(result.ProcessesTrimmed, "процесс", "процесса", "процессов")}";
                return $"{prefix}{ByteFormatter.Format(result.WorkingSetFreedBytes)} · разгружено {procs}{cacheSuffix}";
            }
            return $"{prefix}освобождено {ByteFormatter.Format(result.WorkingSetFreedBytes)}{cacheSuffix}";
        }

        return result.StandbyPurged
            ? $"{prefix}фон уже разгружен{cacheSuffix}"
            : $"{prefix}фон уже разгружен — память в порядке{cacheSuffix}";
    }

    private void AddLog(LogEntry entry)
    {
        RecentLogs.Insert(0, entry);
        while (RecentLogs.Count > 40) RecentLogs.RemoveAt(RecentLogs.Count - 1);
    }

    private void RaiseToast(string message, bool success) => ToastRequested?.Invoke(message, success);

    private void NotifyTray(string message)
    {
        if (TrayNotificationsEnabled) TrayBalloonRequested?.Invoke(message);
    }

    private void HandleCommandError(Exception ex)
    {
        AddLog(new LogEntry { Kind = LogKind.Warning, Message = "Ошибка операции: " + ex.Message });
        RaiseToast("Не удалось выполнить операцию: " + ex.Message, false);
    }

    // ------------------------------------------------------------------ helpers

    private void SaveSettings()
    {
        if (!_previewMode) _settingsService.Save(_settings);
    }

    private static List<string> ParseExcluded(string text)
    {
        return text.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pollTimer?.Stop();
        _extremeGameExitTimer?.Stop();
        if (!_previewMode)
        {
            try { _extremeModeService.RestoreAsync(CancellationToken.None).GetAwaiter().GetResult(); }
            catch { }
        }
        if (!_previewMode)
        {
            try { _settingsService.Save(_settings); } catch { }
        }
        _cts.Cancel();
        _cts.Dispose();
        GC.SuppressFinalize(this);
    }
}
