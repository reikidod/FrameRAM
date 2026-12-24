using RamTune.Models;

namespace RamTune.Services;

/// <summary>Кэш результатов сканирования установленных игр (%LOCALAPPDATA%\RamTune\games-cache.json).</summary>
public static class GamesCacheService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static GameScanResult? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var json = File.ReadAllText(path, Encoding.UTF8);
            var result = JsonSerializer.Deserialize<GameScanResult>(json, JsonOptions);
            if (result?.Games == null) return null;
            result.Games = result.Games
                .Where(g => !string.IsNullOrWhiteSpace(g.Name) && !string.IsNullOrWhiteSpace(g.Executable) &&
                            !string.IsNullOrWhiteSpace(g.InstallPath))
                .Select(g => string.IsNullOrWhiteSpace(g.ExecutablePath)
                    ? g with { ExecutablePath = Path.Combine(g.InstallPath, g.Executable) }
                    : g)
                .GroupBy(g => g.Executable, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            return result;
        }
        catch
        {
            return null;
        }
    }

    public static void Save(string path, GameScanResult result)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(result, JsonOptions);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            try
            {
                if (File.Exists(path))
                {
                    string backup = path + ".bak";
                    File.Replace(temp, path, backup, ignoreMetadataErrors: true);
                    try { if (File.Exists(backup)) File.Delete(backup); } catch { }
                }
                else
                {
                    File.Move(temp, path);
                }
            }
            catch
            {
                File.Move(temp, path, overwrite: true);
            }
        }
        catch
        {
            // Cache is not critical for app operation.
        }
    }
}
