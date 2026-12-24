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
/// РЇРґСЂРѕ FrameRAM: РЅР°Р±Р»СЋРґРµРЅРёРµ Р·Р° РїР°РјСЏС‚СЊСЋ, РѕРїСЂРµРґРµР»РµРЅРёРµ РёРіСЂС‹, СЂР°Р·РіСЂСѓР·РєР° С„РѕРЅРѕРІС‹С… РїСЂРѕС†РµСЃСЃРѕРІ
/// Рё РѕС‡РёСЃС‚РєР° СЃРїРёСЃРєР° РѕР¶РёРґР°РЅРёСЏ. Р’СЃРµ РѕРїРµСЂР°С†РёРё СЃ РїСЂРѕС†РµСЃСЃР°РјРё СЃРµСЂРёР°Р»РёР·РѕРІР°РЅС‹ С‡РµСЂРµР· СЃРµРјР°С„РѕСЂ.
/// </summary>
public sealed class MemoryEngine
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, string> _friendlyNameCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, (string Exe, DateTime AtUtc, long WorkingSetBytes)> _lastTrimByPid = new();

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

    /// <summary>РўРѕР»СЊРєРѕ С‡С‚РµРЅРёРµ: СЃРЅРёРјРѕРє РїР°РјСЏС‚Рё, РїСЂРѕС†РµСЃСЃРѕРІ Рё Р°РєС‚РёРІРЅРѕР№ РёРіСЂС‹ Р±РµР· РєР°РєРѕР№-Р»РёР±Рѕ СЂР°Р·РіСЂСѓР·РєРё.</summary>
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

    // ------------------------------------------------------------------ periodic evaluation

    private EngineReport EvaluateCore(EngineOptions opt, CancellationToken ct)
    {
        var now = DateTime.Now;
        var memory = SystemInfoService.GetMemorySnapshot();
        var raw = SystemInfoService.EnumerateProcesses();
        var exeMap = ProcessClassifier.BuildExecutableMap(opt);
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
            logs.Add(new LogEntry { Time = now, Kind = LogKind.Game, Message = $"РРіСЂР° В«{endedGameName}В» Р·Р°РєСЂС‹С‚Р°. РРіСЂРѕРІРѕР№ Р±СѓСЃС‚ Р·Р°РІРµСЂС€С‘РЅ." });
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
                    ? $"РћР±РЅР°СЂСѓР¶РµРЅР° РёРіСЂР°: {active.Name}. Р—Р°РїСѓСЃРєР°СЋ РёРіСЂРѕРІРѕР№ Р±СѓСЃС‚вЂ¦"
                    : $"РћР±РЅР°СЂСѓР¶РµРЅР° РёРіСЂР°: {active.Name}. РђРІС‚РѕРјР°С‚РёС‡РµСЃРєРёР№ Р±СѓСЃС‚ РІС‹РєР»СЋС‡РµРЅ."
            });
        }

        _activeGame = active;
        var infos = ProcessClassifier.BuildProcessInfos(raw, opt, exeMap, active, foregroundPid, selfPid, ancestors);

        OptimizationResult? optimization = null;
        bool boostStarted = false;

        if (newGameStarted && active != null && opt.AutopilotEnabled && opt.AutoGameBoost)
        {
            boostStarted = true;
            optimization = RunBulk(infos, opt, memory, OptimizationTrigger.GameBoost, "РРіСЂРѕРІРѕР№ Р±СѓСЃС‚", active,
                opt.GameBackgroundMinMb * (long)(1024 * 1024), ct);
            _lastAutoOptimizeAt = now;
            AppendBulkLogs(logs, optimization, "РРіСЂРѕРІРѕР№ Р±СѓСЃС‚");
        }

        if (opt.AutopilotEnabled && !boostStarted)
        {
            double thresholdGb = active != null ? Math.Max(opt.ThresholdGb, 1.5) : opt.ThresholdGb;
            bool lowMemory = memory.AvailableBytes < thresholdGb * ByteFormatter.GiB;
            _lowMemoryStreak = lowMemory ? Math.Min(_lowMemoryStreak + 1, 10) : 0;
            bool due = now - _lastAutoOptimizeAt >= TimeSpan.FromSeconds(Math.Max(opt.CheckIntervalSeconds, 3));

            // Р“РёСЃС‚РµСЂРµР·РёСЃ/anti-flap: РґРµР№СЃС‚РІСѓРµРј С‚РѕР»СЊРєРѕ РїРѕСЃР»Рµ 2 РїРѕРґСЂСЏРґ РїСЂРѕРІРµСЂРѕРє РЅРёР¶Рµ РїРѕСЂРѕРіР°.
            if (lowMemory && due && _lowMemoryStreak >= 2)
            {
                long minBytes = (active != null ? opt.GameBackgroundMinMb : opt.BackgroundMinMb) * (long)(1024 * 1024);
                var targets = infos.Where(p => p.CanTrim && p.WorkingSetBytes >= minBytes).ToList();
                if (targets.Count > 0 || opt.PurgeStandby)
                {
                    string label = active != null ? "РРіСЂРѕРІРѕР№ Р°РІС‚РѕРїРёР»РѕС‚" : "РђРІС‚РѕРїРёР»РѕС‚";
                    var result = RunBulk(infos, opt, memory, OptimizationTrigger.Autopilot, label, active, minBytes, ct);
                    bool didSomething = result.ProcessesTrimmed > 0 || result.StandbyPurged || result.StandbyPurgeAttempted;
                    if (didSomething)
                    {
                        _lastAutoOptimizeAt = now;
                        _lowMemoryStreak = 0; // РґР°С‘Рј СЃРёСЃС‚РµРјРµ РІСЂРµРјСЏ СЃС‚Р°Р±РёР»РёР·РёСЂРѕРІР°С‚СЊСЃСЏ
                        optimization = result;
                        AppendBulkLogs(logs, result, label);
                    }
                    // Р•СЃР»Рё РѕСЃРІРѕР±РѕРґРёС‚СЊ РЅРµС‡РµРіРѕ (РІСЃРµ РІ cooldown/РЅРµ РІС‹СЂРѕСЃР»Рё) Рё standby РЅРµ С‡РёСЃС‚РёР»Рё вЂ” РЅРµ С€СѓРјРёРј РІ Р¶СѓСЂРЅР°Р»Рµ.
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
        var exeMap = ProcessClassifier.BuildExecutableMap(opt);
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
        var exeMap = ProcessClassifier.BuildExecutableMap(opt);
        int foregroundPid = SystemInfoService.GetForegroundProcessId();
        int selfPid = Environment.ProcessId;
        var ancestors = SystemInfoService.GetAncestorPids(selfPid);

        var active = DetectActiveGame(raw, exeMap, foregroundPid);
        _activeGame = active;
        var infos = ProcessClassifier.BuildProcessInfos(raw, opt, exeMap, active, foregroundPid, selfPid, ancestors);

        var logs = new List<LogEntry>();

        // Р­РєСЃРїРµСЂРёРјРµРЅС‚Р°Р»СЊРЅС‹Р№ Rust backend (opt-in): RAMTUNE_RUST_BACKEND=1.
        // РџРѕ СѓРјРѕР»С‡Р°РЅРёСЋ РёСЃРїРѕР»СЊР·СѓРµС‚СЃСЏ РїСЂРѕРІРµСЂРµРЅРЅС‹Р№ C#-РґРІРёР¶РѕРє (СѓС‡РёС‚С‹РІР°РµС‚ РёСЃРєР»СЋС‡РµРЅРёСЏ/РёРіСЂС‹/РЅР°СЃС‚СЂРѕР№РєРё).
        OptimizationResult? result = null;
        bool useRust = string.Equals(Environment.GetEnvironmentVariable("RAMTUNE_RUST_BACKEND"), "1", StringComparison.Ordinal);
        if (useRust)
        {
            var rust = RustBackendClient.OptimizeAsync(ct).GetAwaiter().GetResult();
            if (rust != null)
            {
                var after = SystemInfoService.GetMemorySnapshot();
                result = new OptimizationResult
                {
                    Trigger = OptimizationTrigger.Manual,
                    Label = "Р Р°Р·РіСЂСѓР·РєР° РїР°РјСЏС‚Рё",
                    ProcessesTrimmed = rust.trimmed,
                    WorkingSetFreedBytes = (long)rust.freedBytes,
                    AvailableDeltaBytes = after.AvailableBytes - memory.AvailableBytes,
                    StandbyPurgeAttempted = opt.PurgeStandby,
                    StandbyPurged = rust.standbyPurged,
                    StandbyScope = rust.standbyPurged ? StandbyPurgeScope.Full : StandbyPurgeScope.None,
                    Time = DateTime.Now
                };
                AppendBulkLogs(logs, result, "Р Р°Р·РіСЂСѓР·РєР° РїР°РјСЏС‚Рё");
                logs.Add(new LogEntry { Kind = LogKind.Info, Message = "Р”РІРёР¶РѕРє: Rust backend (СЌРєСЃРїРµСЂРёРјРµРЅС‚Р°Р»СЊРЅРѕ)" });
            }
        }

        if (result == null)
        {
            result = RunBulk(infos, opt, memory, OptimizationTrigger.Manual, "Р Р°Р·РіСЂСѓР·РєР° РїР°РјСЏС‚Рё", active,
                32L * 1024 * 1024, ct);
            AppendBulkLogs(logs, result, "Р Р°Р·РіСЂСѓР·РєР° РїР°РјСЏС‚Рё");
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
        var exeMap = ProcessClassifier.BuildExecutableMap(opt);
        int foregroundPid = SystemInfoService.GetForegroundProcessId();
        int selfPid = Environment.ProcessId;
        var ancestors = SystemInfoService.GetAncestorPids(selfPid);

        var active = DetectActiveGame(raw, exeMap, foregroundPid);
        _activeGame = active;
        var infos = ProcessClassifier.BuildProcessInfos(raw, opt, exeMap, active, foregroundPid, selfPid, ancestors);

        var logs = new List<LogEntry>();
        string label = active != null ? $"РРіСЂРѕРІРѕР№ Р±СѓСЃС‚ РґР»СЏ В«{active.Name}В»" : "РРіСЂРѕРІРѕР№ Р±СѓСЃС‚";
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
        var exeMap = ProcessClassifier.BuildExecutableMap(opt);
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
            logs.Add(new LogEntry { Time = now, Kind = LogKind.Info, Message = $"В«{expectedName}В» СѓР¶Рµ Р·Р°РІРµСЂС€С‘РЅ" });
        }
        else
        {
            targetName = info.Name;
            if (!info.CanTrim)
            {
                logs.Add(new LogEntry { Time = now, Kind = LogKind.Info, Message = $"В«{info.Name}В» РЅРµ СЂР°Р·РіСЂСѓР¶РµРЅ: {info.ProtectionReason.ToLowerInvariant()}" });
            }
            else
            {
                var outcome = SystemInfoService.TrimProcess(info.Pid, info.ExeName);
                if (outcome.Success) RememberTrim(info.Pid, info.ExeName, DateTime.UtcNow, info.WorkingSetBytes);
                if (outcome.Success && outcome.FreedBytes > 0)
                {
                    trimmed = 1;
                    freed = outcome.FreedBytes;
                    logs.Add(new LogEntry { Time = now, Kind = LogKind.Success, Message = $"В«{info.Name}В»: СЂР°Р±РѕС‡РёР№ РЅР°Р±РѕСЂ СѓРјРµРЅСЊС€РµРЅ РЅР° {ByteFormatter.Format(freed)}" });
                }
                else if (outcome.Success)
                {
                    logs.Add(new LogEntry { Time = now, Kind = LogKind.Info, Message = $"В«{info.Name}В» СѓР¶Рµ СЂР°Р·РіСЂСѓР¶РµРЅ" });
                }
                else
                {
                    logs.Add(new LogEntry { Time = now, Kind = LogKind.Warning, Message = $"РќРµ СѓРґР°Р»РѕСЃСЊ СЂР°Р·РіСЂСѓР·РёС‚СЊ В«{info.Name}В»: {outcome.Error}" });
                }
            }
        }

        var after = SystemInfoService.GetMemorySnapshot();
        var result = new OptimizationResult
        {
            Trigger = OptimizationTrigger.SingleProcess,
            Label = "РўРѕС‡РµС‡РЅР°СЏ СЂР°Р·РіСЂСѓР·РєР°",
            TargetName = targetName,
            ProcessesTrimmed = trimmed,
            WorkingSetFreedBytes = freed,
            AvailableDeltaBytes = after.AvailableBytes - memory.AvailableBytes,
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

        // Р•СЃР»Рё РёРіСЂР° СѓР¶Рµ Р±С‹Р»Р° Р°РєС‚РёРІРЅР° Рё РµС‘ РїСЂРѕС†РµСЃСЃ РµС‰С‘ Р¶РёРІ, РЅРµ С‚РµСЂСЏРµРј РµС‘ РёР·-Р·Р° РјРёРіР°РЅРёСЏ РѕРєРЅР°/РїСЂР°РІ.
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
            // РСЃРїРѕР»СЊР·СѓРµРј РёРјСЏ РїСЂРѕС†РµСЃСЃР°.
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
        int autoCooldownSeconds = Math.Max(60, opt.CheckIntervalSeconds * 3);

        foreach (var p in infos.Where(p => p.CanTrim && p.WorkingSetBytes >= minWorkingSetBytes)
                     .OrderByDescending(p => p.WorkingSetBytes))
        {
            if (ct.IsCancellationRequested) break;

            // РђРІС‚РѕРїРёР»РѕС‚ РЅРµ РґС‘СЂРіР°РµС‚ РѕРґРёРЅ Рё С‚РѕС‚ Р¶Рµ РїСЂРѕС†РµСЃСЃ СЃР»РёС€РєРѕРј С‡Р°СЃС‚Рѕ.
            // РџРѕСЃР»Рµ cooldown РїРѕРІС‚РѕСЂРЅР°СЏ СЂР°Р·РіСЂСѓР·РєР° РёРјРµРµС‚ СЃРјС‹СЃР» С‚РѕР»СЊРєРѕ РµСЃР»Рё СЂР°Р±РѕС‡РёР№ РЅР°Р±РѕСЂ Р·Р°РјРµС‚РЅРѕ РІС‹СЂРѕСЃ РѕР±СЂР°С‚РЅРѕ.
            if (autoTrigger && _lastTrimByPid.TryGetValue(p.Pid, out var last) &&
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
            var outcome = SystemInfoService.TrimProcess(p.Pid, p.ExeName);
            if (outcome.Success && outcome.FreedBytes > 0)
            {
                trimmed++;
                freed += outcome.FreedBytes;
                long afterWs = Math.Max(0, beforeWs - outcome.FreedBytes);
                RememberTrim(p.Pid, p.ExeName, nowUtc, afterWs);
            }
            else if (outcome.Success)
            {
                // РџСЂРѕС†РµСЃСЃ РѕС‚РІРµС‚РёР» РЅР° trim, РЅРѕ РёР·РјРµСЂРёРјРѕРіРѕ СЃРЅРёР¶РµРЅРёСЏ WS РЅРµ РїРѕР»СѓС‡РёР»Рё.
                RememberTrim(p.Pid, p.ExeName, nowUtc, beforeWs);
            }
        }

        if (ct.IsCancellationRequested)
        {
            var cancelledAfter = SystemInfoService.GetMemorySnapshot();
            return new OptimizationResult
            {
                Trigger = trigger,
                Label = label,
                TargetName = active?.Name,
                ProcessesTrimmed = trimmed,
                WorkingSetFreedBytes = freed,
                AvailableDeltaBytes = cancelledAfter.AvailableBytes - before.AvailableBytes,
                StandbyPurgeAttempted = false,
                StandbyPurged = false,
                StandbyPurgeStatus = 0,
                StandbyScope = StandbyPurgeScope.None,
                Time = DateTime.Now
            };
        }

        bool purgeAttempted = opt.PurgeStandby;
        int purgeStatus = 0;
        bool purged = false;
        var purgeScope = StandbyPurgeScope.None;
        if (purgeAttempted)
        {
            if (autoTrigger)
            {
                double thresholdGb = active != null ? Math.Max(opt.ThresholdGb, 1.5) : opt.ThresholdGb;
                var current = SystemInfoService.GetMemorySnapshot();
                bool critical = current.AvailableBytes < thresholdGb * 0.75 * ByteFormatter.GiB;
                bool lowCooldownPassed = (nowUtc - _lastStandbyPurgeAt).TotalSeconds >= Math.Max(90, opt.CheckIntervalSeconds * 4);
                bool fullCooldownPassed = (nowUtc - _lastStandbyPurgeAt).TotalSeconds >= Math.Max(300, opt.CheckIntervalSeconds * 10);

                // РџРµСЂРёРѕРґРёС‡РµСЃРєРёР№ Р°РІС‚РѕРїРёР»РѕС‚ РѕС‡РёС‰Р°РµС‚ С‚РѕР»СЊРєРѕ low-priority standby Рё РЅРµ С‡Р°С‰Рµ, С‡РµРј СЂР°Р· РІ 90СЃ/4 РёРЅС‚РµСЂРІР°Р»Р°.
                // Р­С‚Рѕ СЃРЅРёР¶Р°РµС‚ churn РєСЌС€Р°: standby вЂ” СЌС‚Рѕ РїРµСЂРµРїРѕРґР»РµР¶Р°С‰Р°СЏ, РЅРѕ РїРѕС‚РµРЅС†РёР°Р»СЊРЅРѕ РїРѕР»РµР·РЅР°СЏ РїР°РјСЏС‚СЊ.
                if (lowCooldownPassed)
                {
                    int lowStatus = SystemInfoService.PurgeLowPriorityStandbyList();
                    if (lowStatus == 0)
                    {
                        purged = true;
                        purgeStatus = 0;
                        purgeScope = StandbyPurgeScope.LowPriority;
                        _lastStandbyPurgeAt = nowUtc;
                    }
                    else
                    {
                        purgeStatus = lowStatus;
                    }
                }
                else
                {
                    purgeAttempted = false;
                }

                current = SystemInfoService.GetMemorySnapshot();
                critical = current.AvailableBytes < thresholdGb * 0.75 * ByteFormatter.GiB;
                if (critical && fullCooldownPassed)
                {
                    int fullStatus = SystemInfoService.PurgeStandbyList();
                    if (fullStatus == 0)
                    {
                        purged = true;
                        purgeStatus = 0;
                        purgeScope = StandbyPurgeScope.Full;
                        _lastStandbyPurgeAt = nowUtc;
                        purgeAttempted = true;
                    }
                    else if (!purged)
                    {
                        purgeStatus = fullStatus;
                        purgeAttempted = true;
                    }
                }
            }
            else
            {
                // Р СѓС‡РЅС‹Рµ/РёРіСЂРѕРІС‹Рµ РґРµР№СЃС‚РІРёСЏ: РїРѕР»РЅС‹Р№ purge С‚РѕР»СЊРєРѕ РїСЂРё СЂРµР°Р»СЊРЅРѕР№ РЅРµС…РІР°С‚РєРµ РїР°РјСЏС‚Рё.
                double thresholdGb = active != null ? Math.Max(opt.ThresholdGb, 1.5) : opt.ThresholdGb;
                var current = SystemInfoService.GetMemorySnapshot();
                bool critical = current.AvailableBytes < thresholdGb * 0.75 * ByteFormatter.GiB;
                bool cooldownPassed = (nowUtc - _lastStandbyPurgeAt).TotalSeconds >= Math.Max(120, opt.CheckIntervalSeconds * 6);
                if (critical && cooldownPassed)
                {
                    purgeStatus = SystemInfoService.PurgeStandbyList();
                    purged = purgeStatus == 0;
                    purgeScope = StandbyPurgeScope.Full;
                    if (purged) _lastStandbyPurgeAt = nowUtc;
                }
                else
                {
                    // РњСЏРіРєРёР№ СЂРµР¶РёРј: С‚РѕР»СЊРєРѕ low-priority standby.
                    int lowStatus = SystemInfoService.PurgeLowPriorityStandbyList();
                    purged = lowStatus == 0;
                    purgeStatus = lowStatus;
                    purgeScope = StandbyPurgeScope.LowPriority;
                    if (purged) _lastStandbyPurgeAt = nowUtc;
                    purgeAttempted = true;
                }
            }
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
            StandbyPurgeAttempted = purgeAttempted,
            StandbyPurged = purged,
            StandbyPurgeStatus = purgeStatus,
            StandbyScope = purgeScope,
            Time = DateTime.Now
        };
    }

    private void RememberTrim(int pid, string exeName, DateTime utc, long workingSetBytes)
    {
        _lastTrimByPid[pid] = (exeName, utc, workingSetBytes);
        if (_lastTrimByPid.Count <= 1024) return;
        foreach (var key in _lastTrimByPid.Where(kv => (utc - kv.Value.AtUtc).TotalMinutes > 10).Select(kv => kv.Key).ToList())
            _lastTrimByPid.Remove(key);
    }

    private static void AppendBulkLogs(List<LogEntry> logs, OptimizationResult result, string label)
    {
        string processes = $"{result.ProcessesTrimmed} {ByteFormatter.Plural(result.ProcessesTrimmed, "РїСЂРѕС†РµСЃСЃ", "РїСЂРѕС†РµСЃСЃР°", "РїСЂРѕС†РµСЃСЃРѕРІ")}";
        string cacheSuffix = result.StandbyScope switch
        {
            StandbyPurgeScope.Full when result.StandbyPurged => " Рё РѕС‡РёС‰РµРЅ СЃРёСЃС‚РµРјРЅС‹Р№ РєСЌС€",
            StandbyPurgeScope.LowPriority when result.StandbyPurged => " Рё РѕС‡РёС‰РµРЅ low-priority standby-РєСЌС€",
            _ => string.Empty
        };

        string delta = result.AvailableDeltaBytes == 0
            ? string.Empty
            : $" (РґРѕСЃС‚СѓРїРЅРѕ {(result.AvailableDeltaBytes > 0 ? "+" : "")}{ByteFormatter.Format(result.AvailableDeltaBytes)})";

        if (result.ProcessesTrimmed > 0 || result.StandbyPurged)
        {
            logs.Add(new LogEntry
            {
                Time = result.Time,
                Kind = result.Trigger == OptimizationTrigger.Autopilot ? LogKind.Auto : LogKind.Success,
                Message = result.ProcessesTrimmed > 0
                    ? $"{label}: СЂР°Р·РіСЂСѓР¶РµРЅРѕ {processes}, СЂР°Р±РѕС‡РёРµ РЅР°Р±РѕСЂС‹ в€’{ByteFormatter.Format(result.WorkingSetFreedBytes)}{cacheSuffix}{delta}"
                    : $"{label}: РѕС‡РёС‰РµРЅ СЃРёСЃС‚РµРјРЅС‹Р№ РєСЌС€{delta}"
            });
        }
        else
        {
            logs.Add(new LogEntry
            {
                Time = result.Time,
                Kind = LogKind.Info,
                Message = $"{label}: С„РѕРЅРѕРІС‹Рµ РїСЂРѕС†РµСЃСЃС‹ СѓР¶Рµ РІ РЅРѕСЂРјРµ{cacheSuffix}{delta}"
            });
        }

        if (result.StandbyPurgeAttempted && !result.StandbyPurged)
        {
            string what = result.StandbyScope == StandbyPurgeScope.LowPriority
                ? "low-priority standby-РєСЌС€"
                : "СЃРёСЃС‚РµРјРЅС‹Р№ РєСЌС€";
            logs.Add(new LogEntry
            {
                Time = result.Time,
                Kind = LogKind.Warning,
                Message = $"РќРµ СѓРґР°Р»РѕСЃСЊ РѕС‡РёСЃС‚РёС‚СЊ {what} (РєРѕРґ 0x{result.StandbyPurgeStatus:X8})"
            });
        }
    }
}
