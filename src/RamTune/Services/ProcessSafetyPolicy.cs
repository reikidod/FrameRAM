using RamTune.Models;

namespace RamTune.Services;

/// <summary>
/// Единственная точка принятия решений о защите процессов от оптимизации и завершения.
/// Политика намеренно работает по принципу fail-closed: неизвестная идентичность не даёт разрешения на действие.
/// </summary>
public static class ProcessSafetyPolicy
{
    public const long MinSingleTrimBytes = 24L * 1024 * 1024;

    private static readonly HashSet<string> CriticalProcessNames = new(StringComparer.OrdinalIgnoreCase)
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

    private static readonly HashSet<string> AdditionalTerminationProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "MsMpEng", "NisSrv", "MpDefenderCoreService",
        "SecurityHealthService", "SecurityHealthSystray",
        "System", "Registry", "smss", "csrss", "wininit", "services",
        "lsass", "winlogon", "svchost"
    };

    public static string NormalizeProcessName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        string normalized = name.Trim();
        if (normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            normalized = normalized[..^4];
        return normalized;
    }

    public static bool IsCriticalProcessName(string? name)
    {
        string normalized = NormalizeProcessName(name);
        return normalized.Length > 0 && CriticalProcessNames.Contains(normalized);
    }

    public static bool IsTerminationProtectedName(string? name)
    {
        string normalized = NormalizeProcessName(name);
        return normalized.Length > 0 &&
               (CriticalProcessNames.Contains(normalized) || AdditionalTerminationProtectedNames.Contains(normalized));
    }

    public static bool HasVerifiedIdentity(
        int pid,
        string? executableName,
        string? imagePath,
        long startTimeUtcTicks)
    {
        if (pid <= 4 || startTimeUtcTicks <= 0 ||
            string.IsNullOrWhiteSpace(executableName) ||
            string.IsNullOrWhiteSpace(imagePath) ||
            !Path.IsPathFullyQualified(imagePath))
            return false;

        string pathName = Path.GetFileName(imagePath);
        return pathName.Length > 0 &&
               string.Equals(
                   NormalizeProcessName(pathName),
                   NormalizeProcessName(executableName),
                   StringComparison.OrdinalIgnoreCase);
    }

    public static bool CanTrim(
        ProcessCategory category,
        int pid,
        string? executableName,
        string? imagePath,
        long startTimeUtcTicks,
        bool isExcluded,
        long workingSetBytes)
    {
        return category == ProcessCategory.Background &&
               !isExcluded &&
               workingSetBytes >= MinSingleTrimBytes &&
               !IsTerminationProtectedName(executableName) &&
               HasVerifiedIdentity(pid, executableName, imagePath, startTimeUtcTicks);
    }

    public static bool CanTerminate(
        ProcessCategory category,
        int pid,
        string? executableName,
        string? imagePath,
        long startTimeUtcTicks)
    {
        return (category is ProcessCategory.Background or ProcessCategory.Foreground or ProcessCategory.Game) &&
               !IsTerminationProtectedName(executableName) &&
               HasVerifiedIdentity(pid, executableName, imagePath, startTimeUtcTicks);
    }
}
