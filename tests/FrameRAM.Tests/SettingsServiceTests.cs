using RamTune.Models;
using RamTune.Services;
using Xunit;

namespace FrameRAM.Tests;

public sealed class SettingsServiceTests
{
    [Fact]
    public void Save_and_load_round_trip_settings()
    {
        string directory = Path.Combine(Path.GetTempPath(), "FrameRAM-SettingsTests", Guid.NewGuid().ToString("N"));
        try
        {
            var service = new SettingsService(directory);
            var settings = new AppSettings { ThresholdGb = 2.25, AutopilotEnabled = false };

            Assert.True(service.Save(settings));

            var loaded = service.Load();
            Assert.Equal(2.25, loaded.ThresholdGb);
            Assert.False(loaded.AutopilotEnabled);
        }
        finally
        {
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Save_keeps_previous_valid_settings_as_backup()
    {
        string directory = Path.Combine(Path.GetTempPath(), "FrameRAM-SettingsTests", Guid.NewGuid().ToString("N"));
        try
        {
            var service = new SettingsService(directory);
            Assert.True(service.Save(new AppSettings { ThresholdGb = 1.0 }));
            Assert.True(service.Save(new AppSettings { ThresholdGb = 3.0 }));

            Assert.True(File.Exists(service.SettingsBackupPath));
            var backup = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(
                File.ReadAllText(service.SettingsBackupPath),
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            Assert.NotNull(backup);
            Assert.Equal(1.0, backup!.ThresholdGb);
            Assert.Equal(3.0, service.Load().ThresholdGb);
        }
        finally
        {
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Load_recovers_from_corrupt_current_settings_using_backup()
    {
        string directory = Path.Combine(Path.GetTempPath(), "FrameRAM-SettingsTests", Guid.NewGuid().ToString("N"));
        try
        {
            var service = new SettingsService(directory);
            Assert.True(service.Save(new AppSettings { ThresholdGb = 1.25 }));
            Assert.True(service.Save(new AppSettings { ThresholdGb = 2.75 }));
            File.WriteAllText(service.SettingsPath, "{ invalid json");

            Assert.Equal(1.25, service.Load().ThresholdGb);
        }
        finally
        {
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch { }
        }
    }
}
