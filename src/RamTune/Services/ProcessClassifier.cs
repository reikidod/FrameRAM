using RamTune.Models;

namespace RamTune.Services;

public sealed class GameCandidate
{
    public RawProcess Process { get; init; } = null!;
    public string? KnownName { get; init; }
    public string Source { get; init; } = "catalog";
}

public static class ProcessClassifier
{
    private const long MinHeuristicGameWorkingSet = 64L * 1024 * 1024;
    public const long MinSingleTrimBytes = 24L * 1024 * 1024;

    private static readonly HashSet<string> CriticalNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "memory compression", "secure system",
        "smss", "csrss", "wininit", "services", "lsass", "winlogon", "fontdrvhost", "dwm",
        "svchost", "sihost", "taskhostw", "ctfmon", "explorer", "spoolsv", "audiodg", "conhost",
        "dllhost", "msmpeng", "nissrv", "securityhealthservice", "securityhealthsystray",
        "searchindexer", "searchhost", "searchapp", "startmenuexperiencehost", "shellexperiencehost",
        "textinputhost", "applicationframehost", "runtimebroker", "smartscreen", "widgets",
        "widgetservice", "lockapp", "wudfhost", "msiexec", "taskmgr", "logonui",
        "wlanext", "daserver", "wscbroker", "securityhealthagent", "mpdefendercoreservice"
    };

    private static readonly string[] GamePathMarkers =
    {
        @"\steamapps\common\",
        @"\epic games\",
        @"\gog games\",
        @"\gog galaxy\games\",
        @"\riot games\",
        @"\xboxgames\",
        @"\ubisoft game launcher\games\",
        @"\ea games\",
        @"\games\"
    };

    private static readonly string[] ExcludedPathMarkers =
    {
        @"\steamworks shared\", @"\engine\", @"\redist\", @"\_commonredist\", @"\support\",
        @"\installers\", @"\easyanticheat\", @"\battleye\", @"\directx\", @"\dotnet\", @"\vcredist\"
    };

    private static readonly HashSet<string> LauncherAndHelperNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam", "steamwebhelper", "steamservice", "gameoverlayui", "steamerrorreporter", "steamerrorreporter64",
        "epicgameslauncher", "epicwebhelper", "riotclient", "riotclientservices", "riotclientux", "riotclientcrashhandler",
        "galaxyservice", "galaxyserviceshell", "galaxyclient", "origin", "eadesktop", "eabackgroundservice",
        "battle.net", "battle.net launcher", "ubisoftconnect", "upc", "ubisoftgamelauncher", "ubisoftgamelauncher64",
        "launcher", "launcher_x64", "gamelauncher", "crashhandler", "crashhandler64", "crashreportclient",
        "crashreportclienteditor", "unitycrashhandler32", "unitycrashhandler64", "unrealcefsubprocess",
        "easyanticheat", "easyanticheat_eos_setup", "easyanticheat_setup", "start_protected_game",
        "beservice", "beclient_x64", "bsvc"
    };

    private static readonly string[] HelperNameMarkers =
    {
        "crash", "helper", "launcher", "redist", "setup", "install", "unins", "service", "subprocess",
        "reporter", "errorreport", "dxsetup", "vcredist", "oalinst", "webhelper", "overlay", "anticheat",
        "battleye", "easyanticheat", "activation", "editor", "dedicated", "server", "benchmark"
    };

    public static string NormalizeName(string name)
    {
        var n = name.Trim().ToLowerInvariant();
        if (n.EndsWith(".exe", StringComparison.Ordinal)) n = n[..^4];
        return n;
    }

    public static Dictionary<string, GameDefinition> BuildExecutableMap(EngineOptions opt)
    {
        var map = new Dictionary<string, GameDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in opt.BuiltInGames)
        {
            if (!string.IsNullOrWhiteSpace(g.Executable)) map[g.Executable] = g;
        }
        foreach (var g in opt.InstalledGames)
        {
            if (!string.IsNullOrWhiteSpace(g.Executable)) map[g.Executable] = g;
        }
        foreach (var g in opt.CustomGames)
        {
            if (!string.IsNullOrWhiteSpace(g.Executable)) map[g.Executable] = g;
        }
        return map;
    }

    private static readonly string WindowsDirectory =
        Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";

    public static bool IsUnderWindowsDirectory(string? path)
    {
        return !string.IsNullOrEmpty(path) &&
               path.StartsWith(WindowsDirectory, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsHelperOrLauncher(string exeName)
    {
        var norm = NormalizeName(exeName);
        if (LauncherAndHelperNames.Contains(norm)) return true;
        foreach (var marker in HelperNameMarkers)
        {
            if (norm.Contains(marker, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public static bool TryDetectGame(RawProcess p, Dictionary<string, GameDefinition> exeMap, out GameCandidate candidate)
    {
        candidate = null!;

        if (exeMap.TryGetValue(p.ExeName, out var def))
        {
            candidate = new GameCandidate
            {
                Process = p,
                KnownName = def.Name,
                Source = def.IsBuiltIn ? "catalog" : (string.IsNullOrWhiteSpace(def.Source) ? "custom" : def.Source)
            };
            return true;
        }

        if (!p.HasWindow || p.Path == null || p.WorkingSetBytes < MinHeuristicGameWorkingSet)
            return false;
        if (IsHelperOrLauncher(p.ExeName)) return false;
        if (IsUnderWindowsDirectory(p.Path)) return false;

        var lower = p.Path.ToLowerInvariant();
        if (ExcludedPathMarkers.Any(m => lower.Contains(m, StringComparison.Ordinal))) return false;
        if (!GamePathMarkers.Any(m => lower.Contains(m, StringComparison.Ordinal))) return false;

        candidate = new GameCandidate { Process = p, KnownName = null, Source = "detected" };
        return true;
    }

    public static IReadOnlyList<ProcessInfo> BuildProcessInfos(
        IReadOnlyList<RawProcess> raw,
        EngineOptions opt,
        Dictionary<string, GameDefinition> exeMap,
        ActiveGameInfo? activeGame,
        int foregroundPid,
        int selfPid,
        HashSet<int> ancestors)
    {
        var excluded = BuildExcludedSet(opt.ExcludedProcesses);
        var gamePids = new HashSet<int>();
        foreach (var p in raw)
        {
            if (TryDetectGame(p, exeMap, out _)) gamePids.Add(p.Pid);
        }
        if (activeGame != null) gamePids.Add(activeGame.Pid);

        var result = new List<ProcessInfo>(raw.Count);
        foreach (var p in raw)
        {
            var norm = NormalizeName(p.Name);
            bool isExcluded = excluded.Contains(norm);
            bool self = p.Pid == selfPid;
            bool isRamTune = self || norm.Equals("frameram", StringComparison.OrdinalIgnoreCase) || norm.Equals("ramtune", StringComparison.OrdinalIgnoreCase);
            bool ancestor = ancestors.Contains(p.Pid);
            bool critical = CriticalNames.Contains(norm);
            bool unknownPath = string.IsNullOrWhiteSpace(p.Path);
            bool windowsPath = IsUnderWindowsDirectory(p.Path);

            ProcessCategory category;
            // Не разгружаем процесс, если не удалось проверить его путь: это безопаснее,
            // чем считать неизвестный процесс обычным фоновым приложением.
            if (isRamTune || ancestor || critical || windowsPath || unknownPath)
                category = ProcessCategory.System;
            else if (gamePids.Contains(p.Pid))
                category = ProcessCategory.Game;
            else if (p.Pid == foregroundPid)
                category = ProcessCategory.Foreground;
            else
                category = ProcessCategory.Background;

            bool canTrim;
            string reason;
            switch (category)
            {
                case ProcessCategory.System:
                    reason = isRamTune ? "Процесс FrameRAM" :
                             ancestor ? "Связан с FrameRAM" :
                             unknownPath ? "Не удалось проверить расположение процесса" :
                             "Системный процесс Windows";
                    canTrim = false;
                    break;
                case ProcessCategory.Game:
                    reason = "Игра под защитой";
                    canTrim = false;
                    break;
                case ProcessCategory.Foreground:
                    reason = "Активное окно";
                    canTrim = false;
                    break;
                default:
                    if (isExcluded)
                    {
                        reason = "В списке исключений";
                        canTrim = false;
                    }
                    else if (p.WorkingSetBytes < MinSingleTrimBytes)
                    {
                        reason = "Почти не занимает память";
                        canTrim = false;
                    }
                    else
                    {
                        // Не открываем каждый процесс с правами SET_QUOTA на каждом цикле.
                        // Доступ проверяется непосредственно перед реальной операцией TrimProcess.
                        reason = string.Empty;
                        canTrim = true;
                    }
                    break;
            }

            result.Add(new ProcessInfo
            {
                Pid = p.Pid,
                Name = p.Name,
                ExeName = p.ExeName,
                Path = p.Path,
                WorkingSetBytes = p.WorkingSetBytes,
                PrivateBytes = p.PrivateBytes,
                StartTimeUtcTicks = p.StartTimeUtcTicks,
                HasWindow = p.HasWindow,
                Category = category,
                CanTrim = canTrim,
                IsExcluded = isExcluded,
                ProtectionReason = reason
            });
        }

        return result;
    }

    public static HashSet<string> BuildExcludedSet(IEnumerable<string> excluded)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in excluded)
        {
            if (string.IsNullOrWhiteSpace(item)) continue;
            var normalized = NormalizeName(item);
            if (normalized.Length > 0) set.Add(normalized);
        }
        return set;
    }
}
