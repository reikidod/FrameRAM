namespace RamTune.Models;

public static class GameCatalog
{
    public static readonly IReadOnlyList<GameDefinition> BuiltIn = new List<GameDefinition>
    {
        G("Counter-Strike 2", "cs2.exe"),
        G("Dota 2", "dota2.exe"),
        G("VALORANT", "VALORANT-Win64-Shipping.exe"),
        G("League of Legends", "League of Legends.exe"),
        G("GTA V", "GTA5.exe"),
        G("Cyberpunk 2077", "Cyberpunk2077.exe"),
        G("The Witcher 3", "witcher3.exe"),
        G("Red Dead Redemption 2", "RDR2.exe"),
        G("Elden Ring", "eldenring.exe"),
        G("Apex Legends", "r5apex.exe"),
        G("PUBG: Battlegrounds", "TslGame.exe"),
        G("Fortnite", "FortniteClient-Win64-Shipping.exe"),
        G("Overwatch 2", "Overwatch.exe"),
        G("Minecraft (Bedrock)", "Minecraft.Windows.exe"),
        G("Roblox", "RobloxPlayerBeta.exe"),
        G("World of Tanks", "WorldOfTanks.exe"),
        G("Мир танков", "tanki.exe"),
        G("Escape from Tarkov", "EscapeFromTarkov.exe"),
        G("Destiny 2", "destiny2.exe"),
        G("Rocket League", "RocketLeague.exe"),
        G("Forza Horizon 5", "ForzaHorizon5.exe"),
        G("Battlefield 2042", "bf2042.exe"),
        G("Starfield", "Starfield.exe"),
        G("Baldur's Gate 3", "bg3.exe"),
        G("Baldur's Gate 3 (DX11)", "bg3_dx11.exe"),
        G("Hogwarts Legacy", "HogwartsLegacy.exe"),
        G("Rust", "RustClient.exe"),
        G("ARK: Survival Evolved", "ShooterGame.exe"),
        G("Sons of the Forest", "SonsOfTheForest.exe"),
        G("Palworld", "Palworld-Win64-Shipping.exe"),
        G("Helldivers 2", "helldivers2.exe"),
        G("Dead by Daylight", "DeadByDaylight-Win64-Shipping.exe"),
        G("Rainbow Six Siege", "RainbowSix.exe"),
        G("S.T.A.L.K.E.R. 2", "Stalker2-Win64-Shipping.exe"),
        G("Black Myth: Wukong", "b1-Win64-Shipping.exe"),
        G("Genshin Impact", "GenshinImpact.exe"),
        G("Honkai: Star Rail", "StarRail.exe"),
        G("Zenless Zone Zero", "ZenlessZoneZero.exe"),
        G("Crossout", "crossout.exe")
    };

    private static readonly Dictionary<string, GameDefinition> ByExecutable = BuiltIn
        .Where(g => !string.IsNullOrWhiteSpace(g.Executable))
        .GroupBy(g => g.Executable, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

    /// <summary>Находит встроенную игру по имени исполняемого файла (без учёта регистра).</summary>
    public static GameDefinition? FindByExecutable(string? executable)
    {
        if (string.IsNullOrWhiteSpace(executable)) return null;
        var name = Path.GetFileName(executable.Trim());
        return ByExecutable.TryGetValue(name, out var game) ? game : null;
    }

    private static GameDefinition G(string name, string exe) => new() { Name = name, Executable = exe, IsBuiltIn = true };
}
