using System.Text.Json;

namespace MeroPen.Services;

public sealed class AppSettings
{
    public string Tool { get; set; } = "Pen";
    public string ColorHex { get; set; } = "#FF4D4F";
    public double Thickness { get; set; } = 4.5;
    public int? ToolbarX { get; set; }
    public int? ToolbarY { get; set; }
    public bool SeenIntro { get; set; }
    public string? LastSaveDir { get; set; }
    public bool AutoCheckUpdates { get; set; } = true;
    public DateTime? LastAutoUpdateCheckUtc { get; set; }
}

public static class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MeroPen");

    public static string SettingsPath => Path.Combine(SettingsDirectory, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsPath))
                return new AppSettings();
            var json = File.ReadAllText(SettingsPath);
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, JsonOptions));
        }
        catch
        {
            // Settings are best-effort and must never crash the app.
        }
    }
}
