using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using RamTune.Models;

namespace RamTune.Services;

/// <summary>Найденная на компьютере установленная игра.</summary>
public sealed record InstalledGame(string Name, string Executable, string InstallPath, string Source, string ExecutablePath = "");

/// <summary>Человекочитаемые названия источников, откуда игра была узнана.</summary>
public static class GameSources
{
    public const string Steam = "steam";
    public const string Epic = "epic";
    public const string Gog = "gog";
    public const string Riot = "riot";
    public const string Xbox = "xbox";
    public const string Ea = "ea";
    public const string Ubisoft = "ubisoft";
    public const string BattleNet = "battlenet";
    public const string Registry = "registry";
    public const string StartMenu = "startmenu";
    public const string Folder = "folder";
    public const string Manual = "manual";

    public static string DisplayName(string? code) => (code ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        Steam => "Steam",
        Epic => "Epic Games",
        Gog => "GOG",
        Riot => "Riot",
        Xbox => "Xbox",
        Ea => "EA app",
        Ubisoft => "Ubisoft",
        BattleNet => "Battle.net",
        Registry => "Реестр",
        StartMenu => "Ярлык",
        Folder => "Папка",
        Manual => "Вручную",
        _ => string.Empty
    };
}

public sealed class GameScanResult
{
    public List<InstalledGame> Games { get; set; } = new();
    public DateTime ScannedAt { get; set; } = DateTime.Now;
}

/// <summary>
/// Автоматический поиск установленных игр: библиотеки Steam, манифесты Epic Games, GOG, Riot,
/// Xbox / Game Pass, EA app, Ubisoft Connect, Battle.net, записи реестра об удалении,
/// ярлыки меню «Пуск» и папки с явными признаками игры в корне дисков.
/// Сканер только читает файловую систему и реестр и никогда ничего не изменяет.
/// </summary>
public sealed class InstalledGamesScanner
{
    private static readonly Regex QuotedPairRegex = new("\"([^\"]*)\"\\s+\"([^\"]*)\"", RegexOptions.Compiled);
    private static readonly Regex YamlPathRegex = new(@"^product_install_full_path:\s*""?([^""\r\n]+?)""?\s*$", RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly HashSet<string> SkippedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "engine", "redist", "_commonredist", "redistributables", "support", "installers", "installer",
        "directx", "dotnet", "vcredist", "easyanticheat", "easyanticheat_eos", "battleye", "crashreport",
        "crashreports", "crashpad", "sdk", "tools", "tool", "thirdparty", "third_party", "mods", "workshop",
        "soundtrack", "ost", "artbook", "manual", "docs", "documentation", "backup", "backups", "logs"
    };

    private static readonly HashSet<string> LauncherHelperNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam", "steamwebhelper", "steamservice", "gameoverlayui", "steamerrorreporter", "steamerrorreporter64",
        "epicgameslauncher", "epicwebhelper", "riotclient", "riotclientservices", "riotclientux",
        "riotclientcrashhandler", "galaxyclient", "galaxyservice", "galaxyserviceshell", "origin", "eadesktop",
        "eabackgroundservice", "battle.net", "battle.net launcher", "ubisoftconnect", "upc", "ubisoftgamelauncher",
        "ubisoftgamelauncher64", "start_protected_game", "beservice", "beclient_x64", "bsvc",
        "unins000", "unins001", "unins002", "unitycrashhandler32", "unitycrashhandler64", "crashpad_handler",
        "createdump", "wallpaperui", "wallpaperservice", "wallpaper32", "wallpaper64"
    };

    private static readonly string[] HelperMarkers =
    {
        "crashhandler", "crashreport", "crashpad", "crashsender", "crashuploader", "crashservice", "crashconsole",
        "helper", "launcher", "redist", "setup", "unins", "installer", "installshield", "subprocess", "reporter",
        "errorreport", "dxsetup", "vcredist", "oalinst", "webhelper", "overlay", "anticheat", "battleye",
        "easyanticheat", "activation", "editor", "dedicated", "benchmark", "bugreport", "bugsplat", "createdump",
        "uploader", "resourcecompiler", "unittest", "swiftshader", "webengine", "cefsubprocess", "install",
        "service", "server"
    };

    private static readonly HashSet<string> GenericExeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "game", "start", "client", "main", "run", "play", "app", "boot", "bootstrap", "shipping", "test", "sample"
    };

    private static readonly string[] NonGameTitleMarkers =
    {
        "steamworks common redistributables", "steam linux runtime", "steamvr", "wallpaper engine", "soundtrack",
        "dedicated server", "steam 360 video", "steam link", "steam controller", "steamworks shared", "proton ",
        " redistributable", "redistributable ", "ubisoft connect", "ea updater", "ea desktop", "ea app",
        "electronic arts", "gog galaxy", "riot client", "xbox app", "xbox console companion", "battle.net",
        "roblox studio", "overwolf", "playnite", "cheat engine", "mod organizer", "curseforge", "vortex mod"
    };

    private static readonly string[] LauncherDirectoryMarkers =
    {
        @"\electronic arts\ea desktop", @"\ea desktop\", @"\ea desktop", @"\ubisoft\ubisoft game launcher",
        @"\ubisoft game launcher", @"\riot games\riot client", @"\battle.net", @"\gog galaxy",
        @"\epic games\launcher", @"\steam\bin", @"\steam\steamapps\common\steamworks shared"
    };

    private static readonly string[] UninstallSoftwareMarkers =
    {
        "redistributable", "visual c++", "update for", "hotfix", "security update", "driver", "runtime",
        ".net ", "directx", "anti-cheat", "easy anti-cheat", "wallpaper engine", "mod manager", "cheat engine",
        "sdk", "launcher", "webhelper", "vulkan", "physx", "java ", "python "
    };

    private static readonly string[] RootSkipDirectoryNames =
    {
        "windows", "program files", "program files (x86)", "programdata", "users", "$recycle.bin",
        "system volume information", "recovery", "perflogs", "msocache", "config.msi", "documents and settings",
        "onedrivetemp", "temp", "tmp", "xboxgames", "steamlibrary", "nvidia", "amd", "intel", "drivers",
        "inetpub", "windows.old", "games", "игры", "gog games", "epic games", "riot games", "ea games",
        "ubisoft game launcher", "battle.net"
    };

    private static readonly Dictionary<string, string> RiotProductNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["valorant"] = "VALORANT",
        ["league_of_legends"] = "League of Legends",
        ["teamfighttactics"] = "Teamfight Tactics",
        ["bacon"] = "2XKO",
        ["lion"] = "Legends of Runeterra"
    };

    private static readonly string[] GamePathMarkers =
    {
        @"\steamapps\common\", @"\epic games\", @"\gog games\", @"\gog galaxy\games\", @"\riot games\",
        @"\xboxgames\", @"\ubisoft game launcher\games\", @"\ea games\", @"\origin games\", @"\battle.net\", @"\games\"
    };

    public Task<GameScanResult> ScanAsync(CancellationToken ct = default, bool includeDeepDriveScan = false)
        => Task.Run(() => Scan(ct, includeDeepDriveScan), ct);

    public GameScanResult Scan(CancellationToken ct = default, bool includeDeepDriveScan = false)
    {
        var found = new List<InstalledGame>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        RunSource(() => ScanSteam(found, seen, ct), ct);
        RunSource(() => ScanEpic(found, seen, ct), ct);
        RunSource(() => ScanGog(found, seen, ct), ct);
        RunSource(() => ScanRiot(found, seen, ct), ct);
        RunSource(() => ScanXbox(found, seen, ct), ct);
        RunSource(() => ScanEa(found, seen, ct), ct);
        RunSource(() => ScanUbisoft(found, seen, ct), ct);
        RunSource(() => ScanBattleNet(found, seen, ct), ct);
        RunSource(() => ScanRegistryUninstall(found, seen, ct), ct);
        RunSource(() => ScanStartMenu(found, seen, ct), ct);

        // Глубокий обход корней дисков может создавать заметную дисковую нагрузку.
        // Он выполняется только по явному запросу пользователя, не при запуске и не в фоне.
        if (includeDeepDriveScan)
            RunSource(() => ScanDriveRoots(found, seen, ct), ct);

        ct.ThrowIfCancellationRequested();
        found.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return new GameScanResult { Games = found, ScannedAt = DateTime.Now };
    }

    private static void RunSource(Action action, CancellationToken ct)
    {
        try
        {
            action();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Один источник не должен ломать весь скан (нет прав, ключа реестра или COM-объекта).
        }
    }

    // ------------------------------------------------------------------ Steam

    private static void ScanSteam(List<InstalledGame> found, HashSet<string> seen, CancellationToken ct)
    {
        string? root = FindSteamRoot();
        if (root == null) return;

        var libraries = new List<string>();
        void AddLibrary(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var full = Path.GetFullPath(path.Trim().Trim('"').Replace('/', '\\')).TrimEnd('\\');
                if (Directory.Exists(full) && !libraries.Contains(full, StringComparer.OrdinalIgnoreCase))
                    libraries.Add(full);
            }
            catch
            {
                // некорректный путь в libraryfolders.vdf
            }
        }

        AddLibrary(root);
        string vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
        {
            foreach (var line in SafeReadLines(vdf))
            {
                var m = QuotedPairRegex.Match(line);
                if (!m.Success) continue;
                string key = m.Groups[1].Value;
                string value = m.Groups[2].Value.Replace("\\\\", "\\");
                if (key.Equals("path", StringComparison.OrdinalIgnoreCase))
                {
                    AddLibrary(value);
                }
                else if (key.All(char.IsDigit) && value.Contains(":\\", StringComparison.Ordinal))
                {
                    AddLibrary(value);
                }
            }
        }

        foreach (var library in libraries)
        {
            ct.ThrowIfCancellationRequested();
            string steamapps = library.EndsWith("steamapps", StringComparison.OrdinalIgnoreCase)
                ? library
                : Path.Combine(library, "steamapps");
            if (!Directory.Exists(steamapps)) continue;

            foreach (var manifest in SafeEnumerateFiles(steamapps, "appmanifest_*.acf"))
            {
                ct.ThrowIfCancellationRequested();
                var kv = ParseKeyValues(manifest);
                if (!kv.TryGetValue("name", out var name) || string.IsNullOrWhiteSpace(name)) continue;
                if (kv.TryGetValue("StateFlags", out var stateText) && int.TryParse(stateText, out int flags) && (flags & 4) == 0)
                    continue;
                if (IsNonGameTitle(name)) continue;
                if (!kv.TryGetValue("installdir", out var installDirName) || string.IsNullOrWhiteSpace(installDirName)) continue;

                string dir = Path.Combine(steamapps, "common", installDirName);
                if (!Directory.Exists(dir)) continue;

                string? exe = FindBestExecutable(dir, name, null, ct);
                if (exe != null) AddGame(found, seen, name, exe, dir, GameSources.Steam);
            }
        }
    }

    private static string? FindSteamRoot()
    {
        var candidates = new List<string>();
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var full = Path.GetFullPath(path.Trim().Trim('"').Replace('/', '\\'));
                if (!candidates.Contains(full, StringComparer.OrdinalIgnoreCase)) candidates.Add(full);
            }
            catch
            {
                // ignore
            }
        }

        Add(ReadRegistryString(RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\Valve\Steam", "SteamPath"));
        Add(ReadRegistryString(RegistryHive.CurrentUser, RegistryView.Registry32, @"Software\Valve\Steam", "SteamPath"));
        Add(ReadRegistryString(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Valve\Steam", "InstallPath"));
        Add(ReadRegistryString(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Valve\Steam", "InstallPath"));
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam"));

        foreach (var c in candidates)
            if (Directory.Exists(c)) return c;
        return null;
    }

    private static Dictionary<string, string> ParseKeyValues(string path)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in SafeReadLines(path))
        {
            var m = QuotedPairRegex.Match(line);
            if (!m.Success) continue;
            string key = m.Groups[1].Value;
            string value = Regex.Unescape(m.Groups[2].Value);
            result.TryAdd(key, value);
        }
        return result;
    }

    // ------------------------------------------------------------------ Epic Games

    private static void ScanEpic(List<InstalledGame> found, HashSet<string> seen, CancellationToken ct)
    {
        string manifestsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (Directory.Exists(manifestsDir))
        {
            foreach (var file in SafeEnumerateFiles(manifestsDir, "*.item"))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions
                    {
                        AllowTrailingCommas = true,
                        CommentHandling = JsonCommentHandling.Skip
                    });
                    var root = doc.RootElement;
                    string? name = GetJsonString(root, "DisplayName");
                    string? location = GetJsonString(root, "InstallLocation");
                    string? launch = GetJsonString(root, "LaunchExecutable");
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(location)) continue;
                    if (IsNonGameTitle(name)) continue;
                    location = location.Trim().Trim('"').Replace('/', '\\');
                    if (!Directory.Exists(location)) continue;
                    string? exe = FindBestExecutable(location, name, launch, ct);
                    if (exe != null) AddGame(found, seen, name, exe, location, GameSources.Epic);
                }
                catch
                {
                    // повреждённый манифест пропускаем
                }
            }
        }

        string launcherInstalled = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "UnrealEngineLauncher", "LauncherInstalled.dat");
        if (!File.Exists(launcherInstalled)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(launcherInstalled));
            if (!doc.RootElement.TryGetProperty("InstallationList", out var list) || list.ValueKind != JsonValueKind.Array) return;
            foreach (var item in list.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                string? appName = GetJsonString(item, "AppName") ?? string.Empty;
                if (appName.StartsWith("UE_", StringComparison.OrdinalIgnoreCase)) continue;
                string? location = GetJsonString(item, "InstallLocation");
                if (string.IsNullOrWhiteSpace(location)) continue;
                location = location.Trim().Trim('"').Replace('/', '\\');
                if (!Directory.Exists(location)) continue;
                string name = GetJsonString(item, "DisplayName") ?? Path.GetFileName(location.TrimEnd('\\'));
                string? exe = FindBestExecutable(location, name, null, ct);
                if (exe != null) AddGame(found, seen, name, exe, location, GameSources.Epic);
            }
        }
        catch
        {
            // ignore
        }
    }

    private static string? GetJsonString(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (var prop in element.EnumerateObject())
        {
            if (!prop.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase)) continue;
            return prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : null;
        }
        return null;
    }

    // ------------------------------------------------------------------ GOG

    private static void ScanGog(List<InstalledGame> found, HashSet<string> seen, CancellationToken ct)
    {
        var roots = new List<RegistryKey>();
        foreach (var (hive, view) in RegistryCombos())
        {
            var key = OpenSubKey(hive, view, @"SOFTWARE\GOG.com\Games");
            if (key != null) roots.Add(key);
        }

        try
        {
            foreach (var gamesKey in roots)
            {
                using (gamesKey)
                {
                    foreach (var subName in SafeSubKeyNames(gamesKey))
                    {
                        ct.ThrowIfCancellationRequested();
                        using var gameKey = gamesKey.OpenSubKey(subName);
                        if (gameKey == null) continue;
                        string? name = ReadString(gameKey, "gameName", "GAMENAME", "displayName");
                        string? path = ReadString(gameKey, "path", "PATH", "installDir", "InstallLocation");
                        string? exe = ReadString(gameKey, "exe", "EXE", "executable");
                        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) continue;
                        name ??= Path.GetFileName(path.TrimEnd('\\'));
                        if (IsNonGameTitle(name)) continue;
                        string? best = FindBestExecutable(path, name, exe, ct);
                        if (best != null) AddGame(found, seen, name, best, path, GameSources.Gog);
                    }
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* ignore */ }
    }

    // ------------------------------------------------------------------ Riot Games

    private static void ScanRiot(List<InstalledGame> found, HashSet<string> seen, CancellationToken ct)
    {
        var visitedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string metadataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Riot Games", "Metadata");

        foreach (var yaml in SafeEnumerateFiles(metadataDir, "*product_settings.yaml", 2))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                string text = File.ReadAllText(yaml);
                var m = YamlPathRegex.Match(text);
                if (!m.Success) continue;
                string path = m.Groups[1].Value.Trim().Trim('"').Replace('/', '\\');
                if (!visitedPaths.Add(path) || !Directory.Exists(path)) continue;

                string productId = Path.GetFileName(Path.GetDirectoryName(yaml) ?? string.Empty);
                int dot = productId.IndexOf('.');
                if (dot > 0) productId = productId[..dot];
                if (productId.Equals("riot_client", StringComparison.OrdinalIgnoreCase)) continue;
                string name = RiotProductNames.TryGetValue(productId, out var pretty) ? pretty : Prettify(productId);
                if (IsNonGameTitle(name)) continue;

                string? exe = FindBestExecutable(path, name, null, ct, maxDepth: 6);
                if (exe != null) AddGame(found, seen, name, exe, path, GameSources.Riot);
            }
            catch
            {
                // ignore
            }
        }

        string installsJson = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Riot Games", "RiotClientInstalls.json");
        if (!File.Exists(installsJson)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(installsJson));
            if (!doc.RootElement.TryGetProperty("associated_client", out var assoc) || assoc.ValueKind != JsonValueKind.Object) return;
            foreach (var prop in assoc.EnumerateObject())
            {
                ct.ThrowIfCancellationRequested();
                string path = prop.Name.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');
                if (!visitedPaths.Add(path) || !Directory.Exists(path)) continue;
                string? name = GuessRiotNameFromPath(path);
                if (name == null) continue;
                string? exe = FindBestExecutable(path, name, null, ct, maxDepth: 6);
                if (exe != null) AddGame(found, seen, name, exe, path, GameSources.Riot);
            }
        }
        catch
        {
            // ignore
        }
    }

    private static string? GuessRiotNameFromPath(string path)
    {
        string lower = path.ToLowerInvariant();
        foreach (var pair in RiotProductNames)
        {
            if (lower.Contains(pair.Key.Replace('_', ' '), StringComparison.Ordinal)) return pair.Value;
        }
        foreach (var pair in RiotProductNames)
        {
            if (lower.Contains(pair.Key, StringComparison.Ordinal)) return pair.Value;
        }
        return null;
    }

    // ------------------------------------------------------------------ Xbox / Game Pass

    private static void ScanXbox(List<InstalledGame> found, HashSet<string> seen, CancellationToken ct)
    {
        var roots = new List<string>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                roots.Add(Path.Combine(drive.RootDirectory.FullName, "XboxGames"));
            }
        }
        catch
        {
            // ignore
        }
        roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "XboxGames"));

        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root)) continue;
            foreach (var gameDir in SafeEnumerateDirectories(root))
            {
                ct.ThrowIfCancellationRequested();
                string name = Path.GetFileName(gameDir);
                if (string.IsNullOrWhiteSpace(name) || name.Equals("GameSave", StringComparison.OrdinalIgnoreCase)) continue;
                if (IsNonGameTitle(name)) continue;

                string content = Path.Combine(gameDir, "Content");
                string searchDir = Directory.Exists(content) ? content : gameDir;
                bool xboxMarked = File.Exists(Path.Combine(gameDir, "MicrosoftGame.config"))
                                 || File.Exists(Path.Combine(content, "MicrosoftGame.config"))
                                 || Directory.Exists(content);
                string? exe = FindBestExecutable(searchDir, name, null, ct, maxDepth: 6);
                if (exe == null) continue;
                if (!xboxMarked && !HasGameSignature(searchDir, exe)) continue;
                AddGame(found, seen, name, exe, searchDir, GameSources.Xbox);
            }
        }
    }

    // ------------------------------------------------------------------ EA app / Origin

    private static void ScanEa(List<InstalledGame> found, HashSet<string> seen, CancellationToken ct)
    {
        string[] subKeys =
        {
            @"SOFTWARE\EA Games", @"SOFTWARE\Electronic Arts\EA Games", @"SOFTWARE\Origin Games",
            @"SOFTWARE\WOW6432Node\EA Games", @"SOFTWARE\WOW6432Node\Electronic Arts\EA Games", @"SOFTWARE\WOW6432Node\Origin Games"
        };
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, view) in RegistryCombos())
        {
            foreach (var sub in subKeys)
            {
                using var parent = OpenSubKey(hive, view, sub);
                if (parent == null) continue;
                foreach (var gameName in SafeSubKeyNames(parent))
                {
                    ct.ThrowIfCancellationRequested();
                    if (gameName.Contains("EA Core", StringComparison.OrdinalIgnoreCase) ||
                        gameName.Contains("EA Desktop", StringComparison.OrdinalIgnoreCase) ||
                        gameName.Equals("EADM", StringComparison.OrdinalIgnoreCase)) continue;
                    using var gameKey = parent.OpenSubKey(gameName);
                    if (gameKey == null) continue;
                    string? dir = ReadString(gameKey, "Install Dir", "InstallDir", "InstallLocation", "Install Path", "InstallPath");
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    dir = dir.Trim().Trim('"');
                    if (!visited.Add(gameName + "|" + dir) || !Directory.Exists(dir)) continue;
                    if (IsNonGameTitle(gameName)) continue;
                    string? exe = FindBestExecutable(dir, gameName, null, ct, maxDepth: 6);
                    if (exe != null) AddGame(found, seen, gameName, exe, dir, GameSources.Ea);
                }
            }
        }
    }

    // ------------------------------------------------------------------ Ubisoft Connect

    private static void ScanUbisoft(List<InstalledGame> found, HashSet<string> seen, CancellationToken ct)
    {
        string[] subKeys = { @"SOFTWARE\Ubisoft\Launcher\Installs", @"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs" };
        foreach (var (hive, view) in RegistryCombos())
        {
            foreach (var sub in subKeys)
            {
                using var parent = OpenSubKey(hive, view, sub);
                if (parent == null) continue;
                foreach (var installId in SafeSubKeyNames(parent))
                {
                    ct.ThrowIfCancellationRequested();
                    using var installKey = parent.OpenSubKey(installId);
                    if (installKey == null) continue;
                    string? dir = ReadString(installKey, "InstallDir", "Install Dir", "InstallLocation");
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    dir = dir.Trim().Trim('"');
                    if (!Directory.Exists(dir)) continue;
                    string name = Path.GetFileName(dir.TrimEnd('\\'));
                    if (string.IsNullOrWhiteSpace(name) || IsNonGameTitle(name)) continue;
                    string? exe = FindBestExecutable(dir, name, null, ct, maxDepth: 6);
                    if (exe != null) AddGame(found, seen, name, exe, dir, GameSources.Ubisoft);
                }
            }
        }
    }

    // ------------------------------------------------------------------ Battle.net

    private static void ScanBattleNet(List<InstalledGame> found, HashSet<string> seen, CancellationToken ct)
    {
        string[] subKeys = { @"SOFTWARE\Blizzard Entertainment", @"SOFTWARE\WOW6432Node\Blizzard Entertainment" };
        foreach (var (hive, view) in RegistryCombos())
        {
            foreach (var sub in subKeys)
            {
                using var parent = OpenSubKey(hive, view, sub);
                if (parent == null) continue;
                foreach (var gameName in SafeSubKeyNames(parent))
                {
                    ct.ThrowIfCancellationRequested();
                    if (gameName.Equals("Battle.net", StringComparison.OrdinalIgnoreCase)) continue;
                    using var gameKey = parent.OpenSubKey(gameName);
                    if (gameKey == null) continue;
                    string? dir = ReadString(gameKey, "InstallPath", "Install Path", "InstallDir");
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    dir = dir.Trim().Trim('"');
                    if (!Directory.Exists(dir) || IsNonGameTitle(gameName)) continue;
                    string? exe = FindBestExecutable(dir, gameName, null, ct, maxDepth: 6);
                    if (exe != null) AddGame(found, seen, gameName, exe, dir, GameSources.BattleNet);
                }
            }
        }
    }

    // ------------------------------------------------------------------ Uninstall registry

    private static void ScanRegistryUninstall(List<InstalledGame> found, HashSet<string> seen, CancellationToken ct)
    {
        var uninstallRoots = new (RegistryHive Hive, RegistryView View)[]
        {
            (RegistryHive.LocalMachine, RegistryView.Registry64),
            (RegistryHive.LocalMachine, RegistryView.Registry32),
            (RegistryHive.CurrentUser, RegistryView.Registry64),
            (RegistryHive.CurrentUser, RegistryView.Registry32)
        };
        foreach (var (hive, view) in uninstallRoots)
        {
            using var root = OpenSubKey(hive, view, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if (root == null) continue;
            foreach (var subName in SafeSubKeyNames(root))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var key = root.OpenSubKey(subName);
                    if (key == null) continue;
                    string? name = ReadString(key, "DisplayName");
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (IsNonGameTitle(name)) continue;
                    string lowerName = name.ToLowerInvariant();
                    if (UninstallSoftwareMarkers.Any(m => lowerName.Contains(m, StringComparison.Ordinal))) continue;
                    if (ReadInt(key, "SystemComponent") == 1) continue;
                    if (!string.IsNullOrWhiteSpace(ReadString(key, "ParentKeyName"))) continue;
                    string? releaseType = ReadString(key, "ReleaseType");
                    if (releaseType != null && (releaseType.Contains("Update", StringComparison.OrdinalIgnoreCase) ||
                                                releaseType.Contains("Hotfix", StringComparison.OrdinalIgnoreCase))) continue;

                    string? dir = CleanDirectory(ReadString(key, "InstallLocation"))
                                 ?? DirectoryFromPathLike(ReadString(key, "DisplayIcon"))
                                 ?? DirectoryFromPathLike(ReadString(key, "UninstallString"));
                    if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                    if (IsSystemDirectory(dir)) continue;
                    if (!QuickProbe(dir)) continue;

                    string? exe = FindBestExecutable(dir, name, null, ct);
                    if (exe == null || !HasGameSignature(dir, exe)) continue;
                    AddGame(found, seen, name, exe, dir, GameSources.Registry);
                }
                catch (OperationCanceledException) { throw; }
                catch
                {
                    // ignore damaged entry
                }
            }
        }
    }

    // ------------------------------------------------------------------ Start Menu shortcuts

    private static void ScanStartMenu(List<InstalledGame> found, HashSet<string> seen, CancellationToken ct)
    {
        var programDirs = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs")
        };

        foreach (var programs in programDirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(programs)) continue;
            int processed = 0;
            foreach (var lnk in SafeEnumerateFilesRecursive(programs, "*.lnk", 300, ct))
            {
                ct.ThrowIfCancellationRequested();
                processed++;
                string fileName = Path.GetFileNameWithoutExtension(lnk).ToLowerInvariant();
                if (processed > 260) break;
                if (fileName.Contains("uninstall") || fileName.Contains("readme") || fileName.Contains("help") ||
                    fileName.Contains("website") || fileName.Contains("documentation") || fileName.Contains("manual") ||
                    fileName.Contains("editor") || fileName.Contains("settings") || fileName.Contains("config")) continue;

                string? target = ResolveShortcutTarget(lnk);
                if (string.IsNullOrWhiteSpace(target)) continue;
                try { target = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"')); } catch { }
                if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(target)) continue;
                if (IsHelperExe(Path.GetFileName(target))) continue;
                if (IsSystemDirectory(Path.GetDirectoryName(target))) continue;

                string dir = Path.GetDirectoryName(target) ?? string.Empty;
                if (dir.Length == 0) continue;
                string? parent = Path.GetDirectoryName(dir);
                if (!QuickProbe(dir) && parent != null && !IsSystemDirectory(parent) && QuickProbe(parent))
                    dir = parent;
                else if (!QuickProbe(dir))
                    continue;

                string? exe = FindBestExecutable(dir, Path.GetFileName(dir), null, ct);
                if (exe == null || !HasGameSignature(dir, exe)) continue;
                AddGame(found, seen, Path.GetFileNameWithoutExtension(lnk), exe, dir, GameSources.StartMenu);
            }
        }
    }

    private static string? ResolveShortcutTarget(string lnkPath)
    {
        object? shell = null;
        object? shortcut = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return null;
            shell = Activator.CreateInstance(shellType);
            if (shell == null) return null;
            shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
            if (shortcut == null) return null;
            var shortcutType = shortcut.GetType();
            return shortcutType.InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null) as string;
        }
        catch
        {
            return null;
        }
        finally
        {
            try { if (shortcut != null) Marshal.FinalReleaseComObject(shortcut); } catch { }
            try { if (shell != null) Marshal.FinalReleaseComObject(shell); } catch { }
        }
    }

    // ------------------------------------------------------------------ Loose folders in drive roots

    private static void ScanDriveRoots(List<InstalledGame> found, HashSet<string> seen, CancellationToken ct)
    {
        IEnumerable<DriveInfo> drives;
        try { drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).ToList(); }
        catch { return; }

        foreach (var drive in drives)
        {
            ct.ThrowIfCancellationRequested();
            string root = drive.RootDirectory.FullName;
            foreach (var dir in SafeEnumerateDirectories(root))
            {
                ct.ThrowIfCancellationRequested();
                string name = Path.GetFileName(dir);
                if (string.IsNullOrWhiteSpace(name)) continue;
                string lower = name.ToLowerInvariant();
                if (lower.StartsWith("$", StringComparison.Ordinal) || lower.StartsWith(".", StringComparison.Ordinal)) continue;
                if (IsSystemDirectory(dir)) continue;

                if (lower is "games" or "игры")
                {
                    // Общая папка с играми: проверяем вложенные каталоги на один уровень.
                    foreach (var sub in SafeEnumerateDirectories(dir))
                    {
                        ct.ThrowIfCancellationRequested();
                        string subName = Path.GetFileName(sub);
                        if (!string.IsNullOrWhiteSpace(subName)) ProbeLooseGameFolder(sub, subName, ct, found, seen);
                    }
                    continue;
                }

                if (RootSkipDirectoryNames.Contains(lower)) continue;

                FileAttributes attrs;
                try { attrs = File.GetAttributes(dir); } catch { continue; }
                if ((attrs & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;

                ProbeLooseGameFolder(dir, name, ct, found, seen);
            }
        }
    }

    private static void ProbeLooseGameFolder(string dir, string displayName, CancellationToken ct, List<InstalledGame> found, HashSet<string> seen)
    {
        if (!QuickProbe(dir)) return;
        string? exe = FindBestExecutable(dir, displayName, null, ct, maxDepth: 5);
        if (exe == null || !HasGameSignature(dir, exe)) return;
        AddGame(found, seen, displayName, exe, dir, GameSources.Folder);
    }

    // ------------------------------------------------------------------ candidate selection

    private static string? FindBestExecutable(string installDir, string displayName, string? preferredRelative, CancellationToken ct, int maxDepth = 5)
    {
        if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir)) return null;
        installDir = Path.GetFullPath(installDir).TrimEnd('\\');

        var candidates = CollectExecutables(installDir, maxDepth, 700, ct);
        string? preferredName = null;
        if (!string.IsNullOrWhiteSpace(preferredRelative))
        {
            string rel = preferredRelative.Trim().Trim('"').Replace('/', '\\');
            preferredName = Path.GetFileName(rel);
            try
            {
                string full = Path.IsPathRooted(rel) ? rel : Path.Combine(installDir, rel);
                if (File.Exists(full) && !candidates.Contains(full, StringComparer.OrdinalIgnoreCase))
                    candidates.Add(full);
            }
            catch
            {
                // ignore
            }
        }

        string? best = null;
        int bestScore = int.MinValue;
        foreach (var exe in candidates)
        {
            ct.ThrowIfCancellationRequested();
            string fileName = Path.GetFileName(exe);
            if (IsHelperExe(fileName)) continue;
            long size;
            try
            {
                var fi = new FileInfo(exe);
                if (!fi.Exists) continue;
                size = fi.Length;
            }
            catch
            {
                continue;
            }
            if (size < 50 * 1024) continue;

            int score = ScoreCandidate(exe, installDir, displayName, size, preferredName);
            if (score > bestScore)
            {
                bestScore = score;
                best = exe;
            }
        }
        return best;
    }

    private static int ScoreCandidate(string exePath, string installDir, string displayName, long size, string? preferredName)
    {
        string fileName = Path.GetFileName(exePath);
        string stem = Path.GetFileNameWithoutExtension(exePath);
        string lowerStem = stem.ToLowerInvariant();
        int score = 0;

        if (GameCatalog.FindByExecutable(fileName) != null) score += 1600;
        if (lowerStem.EndsWith("-win64-shipping", StringComparison.Ordinal) || lowerStem.EndsWith("-win32-shipping", StringComparison.Ordinal))
            score += 1100;
        else if (lowerStem.EndsWith("-shipping", StringComparison.Ordinal))
            score += 700;

        string normStem = NormalizeToken(stem);
        string normName = NormalizeToken(displayName);
        string normFolder = NormalizeToken(Path.GetFileName(installDir));
        if (normStem.Length >= 3)
        {
            if (normStem == normName || normStem == normFolder) score += 480;
            else if ((normName.Length >= 4 && normName.Contains(normStem, StringComparison.Ordinal)) ||
                     (normFolder.Length >= 4 && (normFolder.Contains(normStem, StringComparison.Ordinal) || normStem.Contains(normFolder, StringComparison.Ordinal))))
                score += 320;
        }

        string rel = exePath.Length > installDir.Length ? exePath[(installDir.Length + 1)..] : fileName;
        int depth = rel.Count(c => c == '\\');
        score += Math.Max(0, 5 - depth) * 24;
        score += (int)Math.Min(520, Math.Log2(Math.Max(2, size)) * 20);

        if (preferredName != null && fileName.Equals(preferredName, StringComparison.OrdinalIgnoreCase)) score += 120;
        if (GenericExeNames.Contains(stem)) score -= 450;

        try
        {
            string? exeDir = Path.GetDirectoryName(exePath);
            if (!string.IsNullOrEmpty(exeDir))
            {
                if (File.Exists(Path.Combine(exeDir, "steam_api64.dll")) || File.Exists(Path.Combine(exeDir, "steam_api.dll")))
                    score += 180;
                if (File.Exists(Path.Combine(exeDir, "UnityPlayer.dll")))
                    score += 240;
            }
        }
        catch
        {
            // ignore
        }

        return score;
    }

    private static List<string> CollectExecutables(string root, int maxDepth, int maxFiles, CancellationToken ct)
    {
        var results = new List<string>();
        if (!Directory.Exists(root)) return results;
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((root, 0));
        int visited = 0;
        while (queue.Count > 0 && visited < maxFiles)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, depth) = queue.Dequeue();
            foreach (var file in SafeEnumerateFiles(dir, "*.exe"))
            {
                results.Add(file);
                if (++visited >= maxFiles) break;
            }
            if (depth >= maxDepth) continue;

            foreach (var sub in SafeEnumerateDirectories(dir))
            {
                string name = Path.GetFileName(sub);
                if (string.IsNullOrWhiteSpace(name) || SkippedDirectoryNames.Contains(name)) continue;
                try
                {
                    if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue;
                }
                catch
                {
                    continue;
                }
                queue.Enqueue((sub, depth + 1));
            }
        }
        return results;
    }

    private static bool IsHelperExe(string exeName)
    {
        string norm = Path.GetFileNameWithoutExtension(exeName).ToLowerInvariant();
        if (norm.Length == 0) return true;
        if (LauncherHelperNames.Contains(norm)) return true;
        foreach (var marker in HelperMarkers)
            if (norm.Contains(marker, StringComparison.Ordinal)) return true;
        return false;
    }

    private static string NormalizeToken(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    /// <summary>Быстрая проверка папки без глубокого обхода: есть ли в ней явные признаки игры.</summary>
    private static bool QuickProbe(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return false;
            string[] files;
            try { files = Directory.GetFiles(dir); } catch { return false; }
            bool hasExe = false, hasCatalogExe = false, hasShippingExe = false, hasUnityPlayer = false, hasSteamApi = false, hasXboxConfig = false;
            foreach (var f in files)
            {
                string n = Path.GetFileName(f);
                if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    if (IsHelperExe(n)) continue;
                    hasExe = true;
                    if (GameCatalog.FindByExecutable(n) != null) hasCatalogExe = true;
                    if (n.EndsWith("-Win64-Shipping.exe", StringComparison.OrdinalIgnoreCase)) hasShippingExe = true;
                }
                else if (n.Equals("UnityPlayer.dll", StringComparison.OrdinalIgnoreCase)) hasUnityPlayer = true;
                else if (n.Equals("steam_api64.dll", StringComparison.OrdinalIgnoreCase) || n.Equals("steam_api.dll", StringComparison.OrdinalIgnoreCase)) hasSteamApi = true;
                else if (n.Equals("MicrosoftGame.config", StringComparison.OrdinalIgnoreCase) || n.Equals("AppxManifest.xml", StringComparison.OrdinalIgnoreCase)) hasXboxConfig = true;
            }

            if (!hasExe && !hasShippingExe) return false;
            if (hasCatalogExe || hasShippingExe || hasSteamApi || hasXboxConfig) return true;

            string[] dirs;
            try { dirs = Directory.GetDirectories(dir); } catch { dirs = Array.Empty<string>(); }
            bool hasDataDir = false, hasEngineDir = false;
            foreach (var d in dirs)
            {
                string n = Path.GetFileName(d);
                if (n.EndsWith("_Data", StringComparison.OrdinalIgnoreCase)) hasDataDir = true;
                if (n.Equals("Engine", StringComparison.OrdinalIgnoreCase)) hasEngineDir = true;
            }
            if (hasUnityPlayer && hasDataDir) return true;
            if (hasEngineDir && hasExe) return true;
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool HasGameSignature(string dir, string exePath)
    {
        string exeName = Path.GetFileName(exePath);
        if (GameCatalog.FindByExecutable(exeName) != null) return true;
        if (exeName.EndsWith("-Win64-Shipping.exe", StringComparison.OrdinalIgnoreCase)) return true;
        string lower = dir.ToLowerInvariant();
        if (GamePathMarkers.Any(m => lower.Contains(m, StringComparison.Ordinal))) return true;

        try
        {
            string root = dir;
            if (File.Exists(Path.Combine(root, "UnityPlayer.dll")) || File.Exists(Path.Combine(root, "steam_api64.dll")) ||
                File.Exists(Path.Combine(root, "steam_api.dll")) || File.Exists(Path.Combine(root, "MicrosoftGame.config")))
                return true;

            string? exeDir = Path.GetDirectoryName(exePath);
            if (!string.IsNullOrEmpty(exeDir) && !exeDir.Equals(root, StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(Path.Combine(exeDir, "steam_api64.dll")) || File.Exists(Path.Combine(exeDir, "steam_api.dll")))
                    return true;
            }

            var dirs = SafeEnumerateDirectories(root);
            if (File.Exists(Path.Combine(root, "UnityPlayer.dll")) &&
                dirs.Any(d => Path.GetFileName(d).EndsWith("_Data", StringComparison.OrdinalIgnoreCase)))
                return true;

            // Unreal Engine: <Project>\Binaries\Win64\*-Win64-Shipping.exe + Engine\Binaries
            if (dirs.Any(d => Path.GetFileName(d).Equals("Engine", StringComparison.OrdinalIgnoreCase)) &&
                exeName.EndsWith("-Shipping.exe", StringComparison.OrdinalIgnoreCase))
                return true;

            // Unity: папка *_Data рядом с игрой и UnityPlayer.dll в корне или в папке exe.
            string? parent = exeDir;
            for (int i = 0; i < 3 && !string.IsNullOrEmpty(parent); i++)
            {
                if (File.Exists(Path.Combine(parent, "UnityPlayer.dll")) &&
                    SafeEnumerateDirectories(parent).Any(d => Path.GetFileName(d).EndsWith("_Data", StringComparison.OrdinalIgnoreCase)))
                    return true;
                parent = Path.GetDirectoryName(parent);
            }
        }
        catch
        {
            // ignore
        }
        return false;
    }

    private static bool IsNonGameTitle(string name)
    {
        string lower = name.Trim().ToLowerInvariant();
        if (lower.Length == 0) return true;
        foreach (var marker in NonGameTitleMarkers)
            if (lower.Contains(marker, StringComparison.Ordinal)) return true;
        return false;
    }

    private static bool IsLauncherDirectory(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        string lower = dir.TrimEnd('\\').ToLowerInvariant();
        if (lower.Contains(@"\ubisoft game launcher\games", StringComparison.Ordinal)) return false;
        if (lower.Contains(@"\steamapps\common\", StringComparison.Ordinal)) return false;
        foreach (var marker in LauncherDirectoryMarkers)
            if (lower.Contains(marker, StringComparison.Ordinal)) return true;
        return false;
    }

    private static void AddGame(List<InstalledGame> found, HashSet<string> seen, string name, string exePath, string installDir, string source)
    {
        try
        {
            string exe = Path.GetFileName(exePath);
            if (string.IsNullOrWhiteSpace(exe)) return;
            string dir = Path.GetFullPath(installDir).TrimEnd('\\');
            if (IsLauncherDirectory(dir)) return;
            if (!File.Exists(Path.Combine(dir, exe)) && !Path.GetDirectoryName(exePath)!.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) return;

            var catalog = GameCatalog.FindByExecutable(exe);
            if (catalog != null) name = catalog.Name;

            name = Regex.Replace(name ?? string.Empty, @"\s+", " ").Trim();
            if (name.Length == 0) name = Path.GetFileNameWithoutExtension(exe);
            if (!seen.Add(exe)) return;
            found.Add(new InstalledGame(name, exe, dir, source, exePath));
        }
        catch
        {
            // ignore
        }
    }

    // ------------------------------------------------------------------ registry & fs helpers

    private static IEnumerable<(RegistryHive Hive, RegistryView View)> RegistryCombos()
    {
        yield return (RegistryHive.LocalMachine, RegistryView.Registry64);
        yield return (RegistryHive.LocalMachine, RegistryView.Registry32);
        yield return (RegistryHive.CurrentUser, RegistryView.Registry64);
        yield return (RegistryHive.CurrentUser, RegistryView.Registry32);
    }

    private static RegistryKey? OpenSubKey(RegistryHive hive, RegistryView view, string path)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            return baseKey.OpenSubKey(path);
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadRegistryString(RegistryHive hive, RegistryView view, string subKey, string valueName)
    {
        try
        {
            using var key = OpenSubKey(hive, view, subKey);
            return key == null ? null : ReadString(key, valueName);
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadString(RegistryKey key, params string[] names)
    {
        foreach (var name in names)
        {
            try
            {
                var value = key.GetValue(name);
                if (value is string s && !string.IsNullOrWhiteSpace(s)) return s.Trim();
            }
            catch
            {
                // ignore
            }
        }
        return null;
    }

    private static int? ReadInt(RegistryKey key, string name)
    {
        try
        {
            var value = key.GetValue(name);
            if (value == null) return null;
            return Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }
        catch
        {
            return null;
        }
    }

    private static IEnumerable<string> SafeSubKeyNames(RegistryKey key)
    {
        string[] names;
        try { names = key.GetSubKeyNames(); } catch { return Array.Empty<string>(); }
        return names;
    }

    private static string? CleanDirectory(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            string p = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
            if (Directory.Exists(p)) return Path.GetFullPath(p).TrimEnd('\\');
        }
        catch
        {
            // ignore
        }
        return null;
    }

    private static string? DirectoryFromPathLike(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            string s = Environment.ExpandEnvironmentVariables(raw.Trim());
            if (s.StartsWith('"'))
            {
                int end = s.IndexOf('"', 1);
                if (end > 1) s = s[1..end];
            }
            else
            {
                int exeIdx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (exeIdx > 0) s = s[..(exeIdx + 4)];
                int icoIdx = s.IndexOf(".ico", StringComparison.OrdinalIgnoreCase);
                if (icoIdx > 0) s = s[..(icoIdx + 4)];
            }
            s = s.Trim().Trim('"').TrimEnd(',');
            if (Directory.Exists(s)) return Path.GetFullPath(s).TrimEnd('\\');
            if (File.Exists(s))
            {
                string? dir = Path.GetDirectoryName(s);
                return string.IsNullOrEmpty(dir) ? null : Path.GetFullPath(dir).TrimEnd('\\');
            }
            // Иногда в DisplayIcon путь с ",0" без кавычек.
            int comma = s.LastIndexOf(',');
            if (comma > 3)
            {
                string trimmed = s[..comma].Trim().Trim('"');
                if (File.Exists(trimmed))
                {
                    string? dir = Path.GetDirectoryName(trimmed);
                    return string.IsNullOrEmpty(dir) ? null : Path.GetFullPath(dir).TrimEnd('\\');
                }
            }
        }
        catch
        {
            // ignore
        }
        return null;
    }

    private static bool IsSystemDirectory(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return true;
        string full;
        try { full = Path.GetFullPath(dir).TrimEnd('\\'); } catch { return true; }
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
        if (full.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase) || full.Equals(windows, StringComparison.OrdinalIgnoreCase))
            return true;
        if (full.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) || full.EndsWith(@"\WindowsApps", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    private static string Prettify(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "Игра";
        var parts = id.Replace('-', '_').Split(new[] { '_' }, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", parts.Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
    }

    private static IEnumerable<string> SafeReadLines(string path)
    {
        try { return File.ReadAllLines(path); }
        catch { return Array.Empty<string>(); }
    }

    private static IEnumerable<string> SafeEnumerateFiles(string dir, string pattern, int depth = 0)
    {
        if (!Directory.Exists(dir)) return Array.Empty<string>();
        if (depth <= 0)
        {
            try { return Directory.GetFiles(dir, pattern, SearchOption.TopDirectoryOnly); }
            catch { return Array.Empty<string>(); }
        }

        var results = new List<string>();
        var queue = new Queue<(string Dir, int Level)>();
        queue.Enqueue((dir, 0));
        while (queue.Count > 0)
        {
            var (current, level) = queue.Dequeue();
            try
            {
                foreach (var f in Directory.GetFiles(current, pattern)) results.Add(f);
            }
            catch
            {
                // ignore
            }
            if (level >= depth) continue;
            foreach (var sub in SafeEnumerateDirectories(current)) queue.Enqueue((sub, level + 1));
        }
        return results;
    }

    private static IEnumerable<string> SafeEnumerateFilesRecursive(string dir, string pattern, int maxFiles, CancellationToken ct)
    {
        var results = new List<string>();
        var queue = new Queue<string>();
        queue.Enqueue(dir);
        while (queue.Count > 0 && results.Count < maxFiles)
        {
            ct.ThrowIfCancellationRequested();
            string current = queue.Dequeue();
            try
            {
                foreach (var f in Directory.GetFiles(current, pattern))
                {
                    results.Add(f);
                    if (results.Count >= maxFiles) break;
                }
            }
            catch
            {
                // ignore
            }
            foreach (var sub in SafeEnumerateDirectories(current)) queue.Enqueue(sub);
        }
        return results;
    }

    private static string[] SafeEnumerateDirectories(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch { return Array.Empty<string>(); }
    }
}
