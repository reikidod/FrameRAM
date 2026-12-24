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
            if (!File.Exists(SettingsPath))
                return new AppSettings();

            var json = File.ReadAllText(SettingsPath, Encoding.UTF8);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (settings != null)
            {
                settings.Normalize();
                return settings;
            }
        }
        catch (JsonException)
        {
            try
            {
                if (File.Exists(SettingsPath))
                    File.Copy(SettingsPath, SettingsPath + ".broken-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture), overwrite: true);
            }
            catch
            {
                // ignore
            }
            return new AppSettings();
        }
        catch (IOException)
        {
            // Transient I/O error: do not overwrite a possibly valid config with defaults.
            return new AppSettings();
        }
        catch (UnauthorizedAccessException)
        {
            return new AppSettings();
        }

        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        try
        {
            settings.Normalize();
            Directory.CreateDirectory(DataDirectory);
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            var temp = SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            try
            {
                if (File.Exists(SettingsPath))
                {
                    string backup = SettingsPath + ".bak";
                    File.Replace(temp, SettingsPath, backup, ignoreMetadataErrors: true);
                    try { if (File.Exists(backup)) File.Delete(backup); } catch { }
                }
                else
                {
                    File.Move(temp, SettingsPath);
                }
            }
            catch
            {
                File.Move(temp, SettingsPath, overwrite: true);
            }
        }
        catch
        {
            // Settings must not crash the app because of disk errors.
        }
    }
}
