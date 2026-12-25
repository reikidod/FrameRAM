namespace RamTune.Models;

public sealed class GameDefinition
{
    public string Name { get; set; } = string.Empty;
    public string Executable { get; set; } = string.Empty;
    public bool IsBuiltIn { get; set; }

    /// <summary>Откуда игра узнана: steam, epic, gog, riot, xbox, ea, ubisoft, battlenet, registry, startmenu, folder, manual или пусто.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Папка установки (используется для отображения и ручного добавления).</summary>
    public string InstallPath { get; set; } = string.Empty;
}

public sealed class AppSettings
{
    public bool AutopilotEnabled { get; set; } = true;
    public double ThresholdGb { get; set; } = 1.5;
    public bool AutoGameBoost { get; set; } = true;
    public bool PurgeStandby { get; set; } = true;
    public int CheckIntervalSeconds { get; set; } = 15;
    public int BackgroundMinMb { get; set; } = 150;
    public int GameBackgroundMinMb { get; set; } = 64;
    public List<string> ExcludedProcesses { get; set; } = new();
    /// <summary>Processes FrameRAM must never trim or close. Matched by executable name.</summary>
    public List<string> ProtectedProcesses { get; set; } = new();
    public List<GameDefinition> CustomGames { get; set; } = new();
    public bool StartWithWindows { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool TrayNotifications { get; set; } = true;
    public List<string> ExtremeModeKeepProcesses { get; set; } = new()
    {
        "Discord.exe", "Steam.exe", "SteamWebHelper.exe", "RiotClientServices.exe",
        "vgtray.exe", "EasyAntiCheat_EOS.exe", "BEService.exe", "FACEIT.exe", "FACEITClient.exe"
    };
    public bool ExtremeModeCloseExplorerWindows { get; set; } = true;

    public void Normalize()
    {
        ThresholdGb = Math.Clamp(Math.Round(ThresholdGb * 4) / 4, 0.5, 4.0);
        CheckIntervalSeconds = Math.Clamp(CheckIntervalSeconds, 5, 60);
        BackgroundMinMb = Math.Clamp(BackgroundMinMb, 32, 1024);
        GameBackgroundMinMb = Math.Clamp(GameBackgroundMinMb, 32, 512);
        ExcludedProcesses ??= new List<string>();
        CustomGames ??= new List<GameDefinition>();
        ExtremeModeKeepProcesses ??= new List<string>();
        ProtectedProcesses ??= new List<string>();
        ProtectedProcesses = ProtectedProcesses.Concat(ExtremeModeKeepProcesses)
            .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        ExtremeModeKeepProcesses = ProtectedProcesses.ToList();
        ExtremeModeKeepProcesses = ExtremeModeKeepProcesses
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        ExcludedProcesses = ExcludedProcesses
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
