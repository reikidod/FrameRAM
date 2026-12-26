using System.Windows.Media;
using RamTune.UI;

namespace RamTune.Models;

public enum ProcessCategory
{
    System,
    Game,
    Foreground,
    Background
}

public enum LogKind
{
    Info,
    Auto,
    Game,
    Warning,
    Success
}

public enum MemoryPressureState
{
    Optimal,
    Busy,
    Low
}

public enum OptimizationTrigger
{
    Autopilot,
    GameBoost,
    Manual,
    ManualBoost,
    SingleProcess
}

/// <summary>
/// Какой именно список ожидания (standby) очищается:
/// LowPriority — только страницы низкого приоритета (щадящий режим автопилота),
/// Full — весь список (запуск игры и ручные действия).
/// </summary>
public enum StandbyPurgeScope
{
    None,
    LowPriority,
    Full
}

public sealed class LogEntry
{
    public DateTime Time { get; init; } = DateTime.Now;
    public LogKind Kind { get; init; } = LogKind.Info;
    public string Message { get; init; } = string.Empty;

    public string TimeText => Time.ToString("HH:mm");
    public Brush DotBrush => Kind switch
    {
        LogKind.Success => UiPalette.Mint,
        LogKind.Auto => UiPalette.Accent,
        LogKind.Game => UiPalette.Violet,
        LogKind.Warning => UiPalette.Amber,
        _ => UiPalette.TextMuted
    };
}

public sealed record RawProcess(
    int Pid,
    string Name,
    string ExeName,
    string? Path,
    long WorkingSetBytes,
    long PrivateBytes,
    long StartTimeUtcTicks,
    bool HasWindow);

public sealed class ProcessInfo
{
    public int Pid { get; init; }
    public string Name { get; init; } = string.Empty;
    public string ExeName { get; init; } = string.Empty;
    public string? Path { get; init; }
    public long WorkingSetBytes { get; init; }
    public long PrivateBytes { get; init; }
    public long StartTimeUtcTicks { get; init; }
    public bool HasWindow { get; init; }
    public ProcessCategory Category { get; init; }
    public bool CanTrim { get; init; }
    public bool IsExcluded { get; init; }
    public string ProtectionReason { get; init; } = string.Empty;
}

public sealed class ActiveGameInfo
{
    public string Name { get; init; } = string.Empty;
    public string Executable { get; init; } = string.Empty;
    public int Pid { get; init; }
    public string Source { get; init; } = "catalog";
}

public sealed class OptimizationResult
{
    public OptimizationTrigger Trigger { get; init; }
    public string Label { get; init; } = string.Empty;
    public string? TargetName { get; init; }
    public int ProcessesTrimmed { get; init; }
    public long WorkingSetFreedBytes { get; init; }
    public long AvailableDeltaBytes { get; init; }
    /// <summary>Изменение системного commit charge: положительное значение означает рост нагрузки.</summary>
    public long CommitDeltaBytes { get; init; }
    public bool StandbyPurgeAttempted { get; init; }
    public bool StandbyPurged { get; init; }
    public int StandbyPurgeStatus { get; init; }
    public StandbyPurgeScope StandbyScope { get; init; }
    public DateTime Time { get; init; } = DateTime.Now;
}

public sealed class MemorySnapshot
{
    public long TotalBytes { get; init; }
    public long AvailableBytes { get; init; }
    public long SystemCacheBytes { get; init; }
    public long CommitUsedBytes { get; init; }
    public long CommitLimitBytes { get; init; }
    public int ProcessCount { get; init; }
    public int ThreadCount { get; init; }
    public DateTime Timestamp { get; init; } = DateTime.Now;

    public long UsedBytes => Math.Max(0, TotalBytes - AvailableBytes);
    public double UsedFraction => TotalBytes > 0 ? Math.Clamp((double)UsedBytes / TotalBytes, 0, 1) : 0;
    public double UsedPercent => UsedFraction * 100.0;
    public double TotalGb => TotalBytes / ByteFormatter.GiB;
    public double AvailableGb => AvailableBytes / ByteFormatter.GiB;
    public double UsedGb => UsedBytes / ByteFormatter.GiB;
    public double CacheGb => SystemCacheBytes / ByteFormatter.GiB;
    public double CommitUsedGb => CommitUsedBytes / ByteFormatter.GiB;
    public double CommitLimitGb => CommitLimitBytes / ByteFormatter.GiB;
}

public sealed class EngineReport
{
    public MemorySnapshot Memory { get; init; } = new();
    public IReadOnlyList<ProcessInfo> Processes { get; init; } = Array.Empty<ProcessInfo>();
    public ActiveGameInfo? ActiveGame { get; init; }
    public int BackgroundCandidateCount { get; init; }
    public List<LogEntry> NewLogs { get; init; } = new();
    public OptimizationResult? Optimization { get; init; }
    public string? EndedGameName { get; init; }
}

public static class ByteFormatter
{
    public const double GiB = 1024d * 1024d * 1024d;
    public const double MiB = 1024d * 1024d;

    public static string Format(long bytes)
    {
        if (bytes <= 0) return "0 МБ";
        double mb = bytes / MiB;
        if (mb < 1) return $"{Math.Max(1, (int)Math.Round(bytes / 1024d))} КБ";
        if (mb < 1024) return $"{Math.Round(mb):0} МБ";
        return $"{(mb / 1024d).ToString("0.0", CultureInfo.CurrentCulture)} ГБ";
    }

    public static string FormatGb(double gb) => $"{gb.ToString("0.0", CultureInfo.CurrentCulture)} ГБ";

    public static string Plural(int n, string one, string few, string many)
    {
        int abs = Math.Abs(n) % 100;
        int last = abs % 10;
        if (abs > 10 && abs < 20) return many;
        return last switch
        {
            1 => one,
            2 or 3 or 4 => few,
            _ => many
        };
    }
}
