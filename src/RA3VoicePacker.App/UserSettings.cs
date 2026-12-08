using System.IO;
using System.Text.Json;

namespace RA3VoicePacker.App;

public sealed class UserSettings
{
    public string LastSdkDirectory { get; set; } = string.Empty;
    public string LastGameDirectory { get; set; } = string.Empty;

    private static string SettingsPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RA3VoicePacker",
            "settings.json");

    public static UserSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize<UserSettings>(json) ?? new UserSettings();
            }
        }
        catch
        {
            // Ignore corrupted local settings and fall back to defaults.
        }
        return new UserSettings();
    }

    public void Save()
    {
        try
        {
            string? dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsPath, json);
        }
        catch
        {
            // Persisting last SDK path is best-effort.
        }
    }
}
