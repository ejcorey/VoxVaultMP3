using System.Text.Json;
using System.IO;

namespace VoxVaultMP3;

public sealed class AppSettings
{
    public string OutputFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "VoxVault Media");
    public string Language { get; set; } = "ko-KR";
    public string MediaKind { get; set; } = "Video";
    public string OutputFormat { get; set; } = "mp4";
    public string VideoFormat { get; set; } = "mp4";
    public string AudioFormat { get; set; } = "mp3";
    public string VideoQuality { get; set; } = "1080";
    public string AudioQuality { get; set; } = "256K";
    // Retained so 1.x settings migrate without losing the selected MP3 quality.
    public string Quality { get; set; } = "256K";
    public bool EmbedMetadata { get; set; } = true;
    public bool EmbedThumbnail { get; set; } = true;
    public bool SplitChapters { get; set; }
    public bool SaveSidecars { get; set; } = true;
    public bool HasSeenGettingStarted { get; set; }
    public DateTimeOffset? FirstOpenedAt { get; set; }
}

public static class SettingsStore
{
    private const long MaximumSettingsBytes = 1024 * 1024;
    public static readonly string DataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxVaultMedia");
    public static readonly string LegacyVoxVaultDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxVaultMP3");
    public static readonly string LegacyStoryVaultDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StoryVaultMP3");
    private static readonly string SettingsPath = Path.Combine(DataDirectory, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            var source = new[]
            {
                SettingsPath,
                Path.Combine(LegacyVoxVaultDirectory, "settings.json"),
                Path.Combine(LegacyStoryVaultDirectory, "settings.json")
            }.FirstOrDefault(File.Exists);
            if (source is not null)
            {
                var file = new FileInfo(source);
                if (file.Length <= 0 || file.Length > MaximumSettingsBytes) return new AppSettings();
                var json = File.ReadAllText(source);
                var settings = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                // The 1.x schema was MP3-only. Preserve that behavior instead of silently
                // changing an upgraded user's next recovered queue into video downloads.
                if (!root.TryGetProperty(nameof(AppSettings.MediaKind), out _))
                {
                    settings.MediaKind = nameof(MediaKind.Audio);
                    settings.OutputFormat = "mp3";
                    settings.AudioFormat = "mp3";
                }
                if (!string.IsNullOrWhiteSpace(settings.Quality) && settings.AudioQuality == "256K")
                    settings.AudioQuality = settings.Quality;
                return settings;
            }
        }
        catch
        {
            // A malformed settings file should never prevent the app from opening.
        }

        return new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(DataDirectory);
        settings.Quality = settings.AudioQuality;
        var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
        var temporaryPath = SettingsPath + ".tmp";
        File.WriteAllText(temporaryPath, json);
        File.Move(temporaryPath, SettingsPath, true);
    }
}
