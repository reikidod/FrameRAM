using RamTune.Models;

namespace RamTune.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public string DataDirectory { get; }
    public string SettingsPath { get; }
    public string GamesCachePath { get; }

    public SettingsService()
    {
        DataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RamTune");
        SettingsPath = Path.Combine(DataDirectory, "settings.json");
        GamesCachePath = Path.Combine(DataDirectory, "games-cache.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath, Encoding.UTF8);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (settings != null)
                {
                    settings.Normalize();
                    return settings;
                }
            }
        }
        catch (Exception ex)
        {
            LogPersistenceError("Load", ex);
            try
            {
                if (File.Exists(SettingsPath))
                    File.Copy(SettingsPath, SettingsPath + ".broken", overwrite: true);
            }
            catch (Exception backupError)
            {
                LogPersistenceError("Backup broken settings", backupError);
            }
        }

        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        string? temp = null;
        try
        {
            settings.Normalize();
            Directory.CreateDirectory(DataDirectory);
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            temp = SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temp, SettingsPath, overwrite: true);
        }
        catch (Exception ex)
        {
            LogPersistenceError("Save", ex);
            try
            {
                if (!string.IsNullOrWhiteSpace(temp) && File.Exists(temp))
                    File.Delete(temp);
            }
            catch (Exception cleanupError)
            {
                LogPersistenceError("Cleanup temporary settings", cleanupError);
            }
        }
    }

    private void LogPersistenceError(string operation, Exception exception)
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            File.AppendAllText(
                Path.Combine(DataDirectory, "settings.log"),
                $"[{DateTimeOffset.Now:O}] {operation} failed: {exception}{Environment.NewLine}");
        }
        catch
        {
            // Diagnostics must never prevent FrameRAM from starting or saving other settings.
        }
    }
}
