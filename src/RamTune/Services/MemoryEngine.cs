using System.Diagnostics;
using RamTune.Models;

namespace RamTune.Services;

public sealed class EngineOptions
{
    public bool AutopilotEnabled { get; init; }
    public double ThresholdGb { get; init; }
    public bool AutoGameBoost { get; init; }
    public bool PurgeStandby { get; init; }
    public int CheckIntervalSeconds { get; init; }
    public int BackgroundMinMb { get; init; }
    public int GameBackgroundMinMb { get; init; }
    public string[] ExcludedProcesses { get; init; } = Array.Empty<string>();
    public GameDefinition[] CustomGames { get; init; } = Array.Empty<GameDefinition>();
    public GameDefinition[] InstalledGames { get; init; } = Array.Empty<GameDefinition>();
    public IReadOnlyList<GameDefinition> BuiltInGames { get; init; } = GameCatalog.BuiltIn;
}

/// <summary>
/// Ядро FrameRAM: наблюдение за памятью, определение игры, разгрузка фоновых процессов
/// и очистка списка ожидания. Все операции с процессами сериализованы через семафор.
/// </summary>
public sealed class MemoryEngine
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, string> _friendlyNameCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, (string Exe, long StartTimeUtcTicks, DateTime AtUtc, long WorkingSetBytes)> _lastTrimByPid = new();
    private EngineOptions? _cachedMapOptions;
    private Dictionary<string, GameDefinition>? _cachedExecutableMap;

    private ActiveGameInfo? _activeGame;
    private DateTime _lastAutoOptimizeAt = DateTime.MinValue;
    private DateTime _lastStandbyPurgeAt = DateTime.MinValue;
    private int _lowMemoryStreak;

    public async Task<EngineReport> EvaluateAsync(EngineOptions opt, CancellationToken ct = default)
        => await WithGateAsync(() => EvaluateCore(opt, ct), ct).ConfigureAwait(false);

    public async Task<EngineReport> OptimizeNowAsync(EngineOptions opt, CancellationToken ct = default)
        => await WithGateAsync(() => OptimizeNowCore(opt, ct), ct).ConfigureAwait(false);

    public async Task<EngineReport> BoostNowAsync(EngineOptions opt, CancellationToken ct = default)
        => await WithGateAsync(() => BoostNowCore(opt, ct), ct).ConfigureAwait(false);

    public async Task<EngineReport> TrimProcessAsync(int pid, string expectedName, EngineOptions opt, CancellationToken ct = default)
        => await WithGateAsync(() => TrimProcessCore(pid, expectedName, opt, ct), ct).ConfigureAwait(false);

    /// <summary>Только чтение: снимок памяти, процессов и активной игры без какой-либо разгрузки.</summary>
    public async Task<EngineReport> PreviewAsync(EngineOptions opt, CancellationToken ct = default)
        => await WithGateAsync(() => PreviewCore(opt), ct).ConfigureAwait(false);

    private async Task<T> WithGateAsync<T>(Func<T> work, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(work, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private Dictionary<string, GameDefinition> GetExecutableMap(EngineOptions options)
    {
        if (ReferenceEquals(_cachedMapOptions, options) && _cachedExecutableMap != null)
            return _cachedExecutableMap;

        _cachedExecutableMap = ProcessClassifier.BuildExecutableMap(options);
        _cachedMapOptions = options;
        return _cachedExecutableMap;
    }

    // ------------------------------------------------------------------ periodic evaluation

    private EngineReport EvaluateCore(EngineOptions opt, CancellationToken ct)
    {
        var now = DateTime.Now;
        var memory = SystemInfoService.GetMemorySnapshot();
        var raw = SystemInfoService.EnumerateProcesses();
        var exeMap = GetExecutableMap(opt);
        int foregroundPid = SystemInfoService.GetForegroundProcessId();
        int selfPid = Environment.ProcessId;
        var ancestors = SystemInfoService.GetAncestorPids(selfPid);

        var active = DetectActiveGame(raw, exeMap, foregroundPid);
        var logs = new List<LogEntry>();
        string? endedGameName = null;
        bool newGameStarted = false;

        if (_activeGame != null && active == null)
        {
            endedGameName = _activeGame.Name;
            logs.Add(new LogEntry { Time = now, Kind = LogKind.Game, Message = $"Игра «{endedGameName}» закрыта. Игровой буст завершён." });
        }
        else if (active != null && (_activeGame == null ||
                 _activeGame.Pid != active.Pid ||
                 !_activeGame.Executable.Equals(active.Executable, StringComparison.OrdinalIgnoreCase)))
        {
            newGameStarted = true;
            bool willBoost = opt.AutopilotEnabled && opt.AutoGameBoost;
            logs.Add(new LogEntry
            {
                Time = now,
                Kind = LogKind.Game,
                Message = willBoost
                    ? $"Обнаружена игра: {active.Name}. Запускаю игровой буст…"
                    : $"Обнаружена игра: {active.Name}. Автоматический буст выключен."
            });
        }

        _activeGame = active;
        var infos = ProcessClassifier.BuildProcessInfos(raw, opt, exeMap, active, foregroundPid, selfPid, ancestors);

        OptimizationResult? optimization = null;
        bool boostStarted = false;

        if (newGameStarted && active != null && opt.AutopilotEnabled && opt.AutoGameBoost)
        {
            boostStarted = true;
            optimization = RunBulk(infos, opt, memory, OptimizationTrigger.GameBoost, "Игровой буст", active,
                opt.GameBackgroundMinMb * (long)(1024 * 1024), ct);
            _lastAutoOptimizeAt = now;
            AppendBulkLogs(logs, optimization, "Игровой буст");
        }

        if (opt.AutopilotEnabled && !boostStarted)
        {
            double thresholdGb = active != null ? Math.Max(opt.ThresholdGb, 1.5) : opt.ThresholdGb;
            bool lowMemory = memory.AvailableBytes < thresholdGb * ByteFormatter.GiB;
            _lowMemoryStreak = lowMemory ? Math.Min(_lowMemoryStreak + 1, 10) : 0;
            bool due = now - _lastAutoOptimizeAt >= TimeSpan.FromSeconds(Math.Max(opt.CheckIntervalSeconds, 3));

            // Гистерезис/anti-flap: действуем только после 2 подряд проверок ниже порога.
            if (lowMemory && due && _lowMemoryStreak >= 2)
            {
                long minBytes = (active != null ? opt.GameBackgroundMinMb : opt.BackgroundMinMb) * (long)(1024 * 1024);
                var targets = infos.Where(p => p.CanTrim && p.WorkingSetBytes >= minBytes).ToList();
                if (targets.Count > 0 || opt.PurgeStandby)
                {
                    string label = active != null ? "Игровой автопилот" : "Автопилот";
                    var result = RunBulk(infos, opt, memory, OptimizationTrigger.Autopilot, label, active, minBytes, ct);
                    _lastAutoOptimizeAt = now;
                    _lowMemoryStreak = 0; // даём системе время стабилизироваться
                    if (result.ProcessesTrimmed > 0 || result.StandbyPurged || result.StandbyPurgeAttempted)
                    {
                        optimization = result;
                        AppendBulkLogs(logs, result, label);
                    }
                    // Если освободить нечего (все в cooldown/не выросли) и standby не чистили — не шумим в журнале.
                }
            }
        }

        long activeMinBytes = (active != null ? opt.GameBackgroundMinMb : opt.BackgroundMinMb) * (long)(1024 * 1024);
        int candidates = infos.Count(p => p.CanTrim && p.WorkingSetBytes >= activeMinBytes);

        return new EngineReport
        {
            Memory = optimization != null ? SystemInfoService.GetMemorySnapshot() : memory,
            Processes = infos,
            ActiveGame = active,
            BackgroundCandidateCount = candidates,
            NewLogs = logs,
            Optimization = optimization,
            EndedGameName = endedGameName
        };
    }

    private EngineReport PreviewCore(EngineOptions opt)
    {
        var memory = SystemInfoService.GetMemorySnapshot();
        var raw = SystemInfoService.EnumerateProcesses();
        var exeMap = GetExecutableMap(opt);
        int foregroundPid = SystemInfoService.GetForegroundProcessId();
        int selfPid = Environment.ProcessId;
        var ancestors = SystemInfoService.GetAncestorPids(selfPid);

        var active = DetectActiveGame(raw, exeMap, foregroundPid);
        _activeGame = active;
        var infos = ProcessClassifier.BuildProcessInfos(raw, opt, exeMap, active, foregroundPid, selfPid, ancestors);

        return new EngineReport
        {
            Memory = memory,
            Processes = infos,
            ActiveGame = active,
            BackgroundCandidateCount = CountCandidates(infos, opt, active)
        };
    }

    // ------------------------------------------------------------------ manual operations

    private EngineReport OptimizeNowCore(EngineOptions opt, CancellationToken ct)
    {
        var now = DateTime.Now;
        var memory = SystemInfoService.GetMemorySnapshot();
        var raw = SystemInfoService.EnumerateProcesses();
        var exeMap = GetExecutableMap(opt);
        int foregroundPid = SystemInfoService.GetForegroundProcessId();
        int selfPid = Environment.ProcessId;
        var ancestors = SystemInfoService.GetAncestorPids(selfPid);

        var active = DetectActiveGame(raw, exeMap, foregroundPid);
        _activeGame = active;
        var infos = ProcessClassifier.BuildProcessInfos(raw, opt, exeMap, active, foregroundPid, selfPid, ancestors);

        var logs = new List<LogEntry>();

        // Экспериментальный Rust backend (opt-in): RAMTUNE_RUST_BACKEND=1.
        // По умолчанию используется проверенный C#-движок (учитывает исключения/игры/настройки).
        OptimizationResult? result = null;
        bool rustRequested = string.Equals(Environment.GetEnvironmentVariable("RAMTUNE_RUST_BACKEND"), "1", StringComparison.Ordinal);
        // Keep the experimental backend off until it accepts the same process-protection policy as C#.
        bool useRust = false;
        if (rustRequested)
            logs.Add(new LogEntry { Kind = LogKind.Info, Message = "Rust backend временно отключён: он не поддерживает единую политику защиты процессов. Используется безопасный C# движок." });
        if (useRust)
        {
            var rust = RustBackendClient.OptimizeAsync(ct).GetAwaiter().GetResult();
            if (rust != null)
            {
                var after = SystemInfoService.GetMemorySnapshot();
                result = new OptimizationResult
                {
                    Trigger = OptimizationTrigger.Manual,
                    Label = "Разгрузка памяти",
                    ProcessesTrimmed = rust.trimmed,
                    WorkingSetFreedBytes = (long)rust.freedBytes,
                    AvailableDeltaBytes = after.AvailableBytes - memory.AvailableBytes,
                    CommitDeltaBytes = after.CommitUsedBytes - memory.CommitUsedBytes,
                    StandbyPurgeAttempted = opt.PurgeStandby,
                    StandbyPurged = rust.standbyPurged,
                    StandbyScope = rust.standbyPurged ? StandbyPurgeScope.Full : StandbyPurgeScope.None,
                    Time = DateTime.Now
                };
                AppendBulkLogs(logs, result, "Разгрузка памяти");
                logs.Add(new LogEntry { Kind = LogKind.Info, Message = "Движок: Rust backend (экспериментально)" });
            }
        }

        if (result == null)
        {
            result = RunBulk(infos, opt, memory, OptimizationTrigger.Manual, "Разгрузка памяти", active,
                32L * 1024 * 1024, ct);
            AppendBulkLogs(logs, result, "Разгрузка памяти");
        }
        _lastAutoOptimizeAt = now;

        return new EngineReport
        {
            Memory = SystemInfoService.GetMemorySnapshot(),
            Processes = infos,
            ActiveGame = active,
            BackgroundCandidateCount = CountCandidates(infos, opt, active),
            NewLogs = logs,
            Optimization = result
        };
    }

    private EngineReport BoostNowCore(EngineOptions opt, CancellationToken ct)
    {
        var now = DateTime.Now;
        var memory = SystemInfoService.GetMemorySnapshot();
        var raw = SystemInfoService.EnumerateProcesses();
        var exeMap = GetExecutableMap(opt);
        int foregroundPid = SystemInfoService.GetForegroundProcessId();
        int selfPid = Environment.ProcessId;
        var ancestors = SystemInfoService.GetAncestorPids(selfPid);

        var active = DetectActiveGame(raw, exeMap, foregroundPid);
        _activeGame = active;
        var infos = ProcessClassifier.BuildProcessInfos(raw, opt, exeMap, active, foregroundPid, selfPid, ancestors);

        var logs = new List<LogEntry>();
        string label = active != null ? $"Игровой буст для «{active.Name}»" : "Игровой буст";
        var result = RunBulk(infos, opt, memory, OptimizationTrigger.ManualBoost, label, active,
            opt.GameBackgroundMinMb * (long)(1024 * 1024), ct);
        AppendBulkLogs(logs, result, label);
        _lastAutoOptimizeAt = now;

        return new EngineReport
        {
            Memory = SystemInfoService.GetMemorySnapshot(),
            Processes = infos,
            ActiveGame = active,
            BackgroundCandidateCount = CountCandidates(infos, opt, active),
            NewLogs = logs,
            Optimization = result
        };
    }

    private EngineReport TrimProcessCore(int pid, string expectedName, EngineOptions opt, CancellationToken ct)
    {
        var now = DateTime.Now;
        var memory = SystemInfoService.GetMemorySnapshot();
        var raw = SystemInfoService.EnumerateProcesses();
        var exeMap = GetExecutableMap(opt);
        int foregroundPid = SystemInfoService.GetForegroundProcessId();
        int selfPid = Environment.ProcessId;
        var ancestors = SystemInfoService.GetAncestorPids(selfPid);

        var active = DetectActiveGame(raw, exeMap, foregroundPid);
        _activeGame = active;
        var infos = ProcessClassifier.BuildProcessInfos(raw, opt, exeMap, active, foregroundPid, selfPid, ancestors);

        var logs = new List<LogEntry>();
        int trimmed = 0;
        long freed = 0;
        string targetName = expectedName;
        var info = infos.FirstOrDefault(p => p.Pid == pid && p.Name.Equals(expectedName, StringComparison.OrdinalIgnoreCase));

        if (info == null)
        {
            logs.Add(new LogEntry { Time = now, Kind = LogKind.Info, Message = $"«{expectedName}» уже завершён" });
        }
        else
        {
            targetName = info.Name;
            if (!info.CanTrim)
            {
                logs.Add(new LogEntry { Time = now, Kind = LogKind.Info, Message = $"«{info.Name}» не разгружен: {info.ProtectionReason.ToLowerInvariant()}" });
            }
            else
            {
                var outcome = SystemInfoService.TrimProcess(info.Pid, info.ExeName, info.Path, info.StartTimeUtcTicks);
                if (outcome.Success) RememberTrim(info.Pid, info.ExeName, info.StartTimeUtcTicks, DateTime.UtcNow, info.WorkingSetBytes);
                if (outcome.Success && outcome.FreedBytes > 0)
                {
                    trimmed = 1;
                    freed = outcome.FreedBytes;
                    logs.Add(new LogEntry { Time = now, Kind = LogKind.Success, Message = $"«{info.Name}»: рабочий набор уменьшен на {ByteFormatter.Format(freed)}" });
                }
                else if (outcome.Success)
                {
                    logs.Add(new LogEntry { Time = now, Kind = LogKind.Info, Message = $"«{info.Name}» уже разгружен" });
                }
                else
                {
                    logs.Add(new LogEntry { Time = now, Kind = LogKind.Warning, Message = $"Не удалось разгрузить «{info.Name}»: {outcome.Error}" });
                }
            }
        }

        var after = SystemInfoService.GetMemorySnapshot();
        var result = new OptimizationResult
        {
            Trigger = OptimizationTrigger.SingleProcess,
            Label = "Точечная разгрузка",
            TargetName = targetName,
            ProcessesTrimmed = trimmed,
            WorkingSetFreedBytes = freed,
            AvailableDeltaBytes = after.AvailableBytes - memory.AvailableBytes,
            CommitDeltaBytes = after.CommitUsedBytes - memory.CommitUsedBytes,
            StandbyPurgeAttempted = false,
            StandbyPurged = false,
            Time = DateTime.Now
        };

        return new EngineReport
        {
            Memory = after,
            Processes = infos,
            ActiveGame = active,
            BackgroundCandidateCount = CountCandidates(infos, opt, active),
            NewLogs = logs,
            Optimization = result
        };
    }

    // ------------------------------------------------------------------ helpers

    private static int CountCandidates(IReadOnlyList<ProcessInfo> infos, EngineOptions opt, ActiveGameInfo? active)
    {
        long minBytes = (active != null ? opt.GameBackgroundMinMb : opt.BackgroundMinMb) * (long)(1024 * 1024);
        return infos.Count(p => p.CanTrim && p.WorkingSetBytes >= minBytes);
    }

    private ActiveGameInfo? DetectActiveGame(IReadOnlyList<RawProcess> raw, Dictionary<string, GameDefinition> exeMap, int foregroundPid)
    {
        var candidates = new Dictionary<int, GameCandidate>();
        foreach (var p in raw)
        {
            if (ProcessClassifier.TryDetectGame(p, exeMap, out var c))
                candidates[p.Pid] = c;
        }

        // Если игра уже была активна и её процесс ещё жив, не теряем её из-за мигания окна/прав.
        if (_activeGame != null)
        {
            var existing = raw.FirstOrDefault(p => p.Pid == _activeGame.Pid &&
                                                   p.ExeName.Equals(_activeGame.Executable, StringComparison.OrdinalIgnoreCase));
            if (existing != null && !candidates.ContainsKey(existing.Pid))
            {
                candidates[existing.Pid] = new GameCandidate
                {
                    Process = existing,
                    KnownName = _activeGame.Name,
                    Source = _activeGame.Source
                };
            }
        }

        if (candidates.Count == 0) return null;

        GameCandidate? chosen;
        if (candidates.TryGetValue(foregroundPid, out var fgCandidate))
        {
            chosen = fgCandidate;
        }
        else if (_activeGame != null && candidates.TryGetValue(_activeGame.Pid, out var previous) &&
                 previous.Process.ExeName.Equals(_activeGame.Executable, StringComparison.OrdinalIgnoreCase))
        {
            chosen = previous;
        }
        else
        {
            chosen = candidates.Values
                .OrderByDescending(c => c.Process.WorkingSetBytes)
                .ThenBy(c => c.Process.Pid)
                .FirstOrDefault();
        }

        if (chosen == null) return null;

        if (_activeGame != null &&
            _activeGame.Pid == chosen.Process.Pid &&
            _activeGame.Executable.Equals(chosen.Process.ExeName, StringComparison.OrdinalIgnoreCase))
        {
            return _activeGame;
        }

        string name = chosen.KnownName ?? GetFriendlyGameName(chosen.Process);
        return new ActiveGameInfo
        {
            Name = name,
            Executable = chosen.Process.ExeName,
            Pid = chosen.Process.Pid,
            Source = chosen.Source
        };
    }

    private string GetFriendlyGameName(RawProcess process)
    {
        string key = process.Path ?? process.Name;
        if (_friendlyNameCache.TryGetValue(key, out var cached)) return cached;

        string name = process.Name;
        try
        {
            if (!string.IsNullOrEmpty(process.Path) && File.Exists(process.Path))
            {
                var info = FileVersionInfo.GetVersionInfo(process.Path);
                var candidate = !string.IsNullOrWhiteSpace(info.FileDescription)
                    ? info.FileDescription
                    : info.ProductName;
                if (!string.IsNullOrWhiteSpace(candidate))
                {
                    candidate = candidate.Trim();
                    if (candidate.Length >= 2 &&
                        !candidate.Contains("Launcher", StringComparison.OrdinalIgnoreCase) &&
                        !candidate.Contains("Crash", StringComparison.OrdinalIgnoreCase))
                        name = candidate.Length > 48 ? candidate[..48] : candidate;
                }
            }
        }
        catch
        {
            // Используем имя процесса.
        }

        _friendlyNameCache[key] = name;
        return name;
    }

    private OptimizationResult RunBulk(
        IReadOnlyList<ProcessInfo> infos,
        EngineOptions opt,
        MemorySnapshot before,
        OptimizationTrigger trigger,
        string label,
        ActiveGameInfo? active,
        long minWorkingSetBytes,
        CancellationToken ct)
    {
        int trimmed = 0;
        long freed = 0;
        var nowUtc = DateTime.UtcNow;
        bool autoTrigger = trigger == OptimizationTrigger.Autopilot;
        bool automaticGameBoost = trigger == OptimizationTrigger.GameBoost;
        bool userRequested = trigger is OptimizationTrigger.Manual or OptimizationTrigger.ManualBoost;
        int autoCooldownSeconds = Math.Max(60, opt.CheckIntervalSeconds * 3);
        double thresholdGb = active != null ? Math.Max(opt.ThresholdGb, 1.5) : opt.ThresholdGb;
        long recoveryTargetBytes = (long)(thresholdGb * 1.05 * ByteFormatter.GiB);
        int maxTrims = autoTrigger ? 2 : automaticGameBoost ? 3 : 5;
        long currentAvailableBytes = before.AvailableBytes;

        foreach (var p in infos.Where(p => p.CanTrim && p.WorkingSetBytes >= minWorkingSetBytes)
                     .OrderByDescending(p => p.WorkingSetBytes))
        {
            if (ct.IsCancellationRequested || trimmed >= maxTrims) break;

            // Автоматическая разгрузка прекращается сразу после восстановления безопасного запаса памяти.
            if ((autoTrigger || automaticGameBoost) && currentAvailableBytes >= recoveryTargetBytes)
                break;

            if (autoTrigger && _lastTrimByPid.TryGetValue(p.Pid, out var last) &&
                last.StartTimeUtcTicks == p.StartTimeUtcTicks &&
                last.Exe.Equals(p.ExeName, StringComparison.OrdinalIgnoreCase))
            {
                double secondsSince = (nowUtc - last.AtUtc).TotalSeconds;
                if (secondsSince < autoCooldownSeconds)
                    continue;

                long grewBackBytes = p.WorkingSetBytes - last.WorkingSetBytes;
                long minGrowBack = Math.Max(64L * 1024 * 1024, last.WorkingSetBytes / 4);
                if (grewBackBytes < minGrowBack)
                    continue;
            }

            long beforeWs = p.WorkingSetBytes;
            var outcome = SystemInfoService.TrimProcess(p.Pid, p.ExeName, p.Path, p.StartTimeUtcTicks);
            if (!outcome.Success) continue;

            trimmed++;
            freed += outcome.FreedBytes;
            long afterWs = Math.Max(0, beforeWs - outcome.FreedBytes);
            RememberTrim(p.Pid, p.ExeName, p.StartTimeUtcTicks, nowUtc, afterWs);

            if (autoTrigger || automaticGameBoost)
                currentAvailableBytes = SystemInfoService.GetMemorySnapshot().AvailableBytes;
        }

        bool purgeAttempted = false;
        int purgeStatus = 0;
        bool purged = false;
        var purgeScope = StandbyPurgeScope.None;

        // Автоматический режим никогда не очищает весь standby list.
        // Автоматический игровой буст также не трогает системный файловый кэш.
        if (opt.PurgeStandby && autoTrigger)
        {
            bool stillCritical = currentAvailableBytes < thresholdGb * 0.75 * ByteFormatter.GiB;
            bool standbyCooldownPassed = (nowUtc - _lastStandbyPurgeAt).TotalSeconds >=
                                         Math.Max(90, opt.CheckIntervalSeconds * 4);

            if (stillCritical && (standbyCooldownPassed || before.AvailableBytes < thresholdGb * 0.5 * ByteFormatter.GiB))
            {
                purgeAttempted = true;
                purgeStatus = SystemInfoService.PurgeLowPriorityStandbyList();
                purged = purgeStatus == 0;
                if (purged)
                {
                    purgeScope = StandbyPurgeScope.LowPriority;
                    _lastStandbyPurgeAt = nowUtc;
                }
            }
        }
        else if (opt.PurgeStandby && userRequested)
        {
            // Полная очистка доступна только по явному действию пользователя.
            purgeAttempted = true;
            purgeStatus = SystemInfoService.PurgeStandbyList();
            purged = purgeStatus == 0;
            purgeScope = StandbyPurgeScope.Full;
            if (purged) _lastStandbyPurgeAt = nowUtc;
        }

        var after = SystemInfoService.GetMemorySnapshot();
        return new OptimizationResult
        {
            Trigger = trigger,
            Label = label,
            TargetName = active?.Name,
            ProcessesTrimmed = trimmed,
            WorkingSetFreedBytes = freed,
            AvailableDeltaBytes = after.AvailableBytes - before.AvailableBytes,
            CommitDeltaBytes = after.CommitUsedBytes - before.CommitUsedBytes,
            StandbyPurgeAttempted = purgeAttempted,
            StandbyPurged = purged,
            StandbyPurgeStatus = purgeStatus,
            StandbyScope = purgeScope,
            Time = DateTime.Now
        };
    }

    private void RememberTrim(int pid, string exeName, long startTimeUtcTicks, DateTime utc, long workingSetBytes)
    {
        _lastTrimByPid[pid] = (exeName, startTimeUtcTicks, utc, workingSetBytes);
        if (_lastTrimByPid.Count <= 1024) return;
        foreach (var key in _lastTrimByPid.Where(kv => (utc - kv.Value.AtUtc).TotalMinutes > 10).Select(kv => kv.Key).ToList())
            _lastTrimByPid.Remove(key);
    }

    private static void AppendBulkLogs(List<LogEntry> logs, OptimizationResult result, string label)
    {
        string processes = $"{result.ProcessesTrimmed} {ByteFormatter.Plural(result.ProcessesTrimmed, "процесс", "процесса", "процессов")}";
        string cacheSuffix = result.StandbyScope switch
        {
            StandbyPurgeScope.Full when result.StandbyPurged => " и очищен системный кэш",
            StandbyPurgeScope.LowPriority when result.StandbyPurged => " и очищен low-priority standby-кэш",
            _ => string.Empty
        };

        string delta = result.AvailableDeltaBytes == 0
            ? string.Empty
            : $" (доступно {(result.AvailableDeltaBytes > 0 ? "+" : "")}{ByteFormatter.Format(result.AvailableDeltaBytes)})";
        string commitDelta = result.CommitDeltaBytes == 0
            ? string.Empty
            : $"; commit {(result.CommitDeltaBytes > 0 ? "+" : "−")}{ByteFormatter.Format(Math.Abs(result.CommitDeltaBytes))}";

        if (result.ProcessesTrimmed > 0 || result.StandbyPurged)
        {
            logs.Add(new LogEntry
            {
                Time = result.Time,
                Kind = result.Trigger == OptimizationTrigger.Autopilot ? LogKind.Auto : LogKind.Success,
                Message = result.ProcessesTrimmed > 0
                    ? $"{label}: разгружено {processes}, рабочие наборы −{ByteFormatter.Format(result.WorkingSetFreedBytes)}{cacheSuffix}{delta}{commitDelta}"
                    : $"{label}: очищен системный кэш{delta}{commitDelta}"
            });
        }
        else
        {
            logs.Add(new LogEntry
            {
                Time = result.Time,
                Kind = LogKind.Info,
                Message = $"{label}: фоновые процессы уже в норме{cacheSuffix}{delta}{commitDelta}"
            });
        }

        if (result.StandbyPurgeAttempted && !result.StandbyPurged)
        {
            string what = result.StandbyScope == StandbyPurgeScope.LowPriority
                ? "low-priority standby-кэш"
                : "системный кэш";
            logs.Add(new LogEntry
            {
                Time = result.Time,
                Kind = LogKind.Warning,
                Message = $"Не удалось очистить {what} (код 0x{result.StandbyPurgeStatus:X8})"
            });
        }
    }
}