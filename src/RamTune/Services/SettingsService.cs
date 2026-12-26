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
    public string SettingsBackupPath { get; }

    public SettingsService(string? dataDirectory = null)
    {
        DataDirectory = string.IsNullOrWhiteSpace(dataDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RamTune")
            : Path.GetFullPath(dataDirectory);
        SettingsPath = Path.Combine(DataDirectory, "settings.json");
        SettingsBackupPath = SettingsPath + ".bak";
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

        // If the current file is damaged, attempt the last known-good copy before defaults.
        try
        {
            if (File.Exists(SettingsBackupPath))
            {
                var backupJson = File.ReadAllText(SettingsBackupPath, Encoding.UTF8);
                var backupSettings = JsonSerializer.Deserialize<AppSettings>(backupJson, JsonOptions);
                if (backupSettings != null)
                {
                    backupSettings.Normalize();
                    return backupSettings;
                }
            }
        }
        catch (Exception ex)
        {
            LogPersistenceError("Load backup", ex);
        }

        return new AppSettings();
    }

    /// <summary>Returns false when settings could not be persisted; the previous file is retained as a backup.</summary>
    public bool Save(AppSettings settings)
    {
        string? temp = null;
        string? backupTemp = null;
        try
        {
            settings.Normalize();
            Directory.CreateDirectory(DataDirectory);
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            string suffix = Guid.NewGuid().ToString("N");
            temp = SettingsPath + "." + suffix + ".tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            if (File.Exists(SettingsPath))
            {
                backupTemp = SettingsBackupPath + "." + suffix + ".tmp";
                File.Copy(SettingsPath, backupTemp, overwrite: false);
                File.Move(backupTemp, SettingsBackupPath, overwrite: true);
                backupTemp = null;
            }

            File.Move(temp, SettingsPath, overwrite: true);
            temp = null;
            return true;
        }
        catch (Exception ex)
        {
            LogPersistenceError("Save", ex);
            return false;
        }
        finally
        {
            TryDeleteTemporaryFile(temp);
            TryDeleteTemporaryFile(backupTemp);
        }
    }

    private void TryDeleteTemporaryFile(string? path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex)
        {
            LogPersistenceError("Cleanup temporary settings", ex);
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
