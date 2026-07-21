using System.Text.Json;
using System.IO;

namespace VoxVaultMP3;

public sealed class AppSettings
{
    public string OutputFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "VoxVault");
    public string Quality { get; set; } = "256K";
    public bool EmbedMetadata { get; set; } = true;
    public bool EmbedThumbnail { get; set; } = true;
    public bool SplitChapters { get; set; }
    public bool SaveSidecars { get; set; } = true;
}

public static class SettingsStore
{
    private static readonly string SettingsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxVaultMP3");
    private static readonly string SettingsPath = Path.Combine(SettingsDirectory, "settings.json");
    private static readonly string LegacySettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StoryVaultMP3", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            var source = File.Exists(SettingsPath) ? SettingsPath : LegacySettingsPath;
            if (File.Exists(source))
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(source)) ?? new AppSettings();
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
        Directory.CreateDirectory(SettingsDirectory);
        var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(SettingsPath, json);
    }
}
