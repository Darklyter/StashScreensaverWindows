using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StashScreensaver.Config;

/// <summary>Loads/saves <see cref="AppConfig"/> as JSON under %APPDATA%\StashScreensaver.</summary>
public static class ConfigStore
{
    private static string Dir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StashScreensaver");

    private static string FilePath => Path.Combine(Dir, "config.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, Options);
                if (cfg is not null) return cfg;
            }
        }
        catch
        {
            // Corrupt/unreadable config falls back to defaults rather than crashing the saver.
        }
        return new AppConfig();
    }

    /// <summary>
    /// Saves the config atomically (temp file + move, so a crash mid-save can never leave
    /// truncated JSON that would silently reset all settings to defaults on next load).
    /// Returns null on success, or an error message the caller should surface — IO failures
    /// (redirected %APPDATA%, disk full, ACLs) must not crash the settings dialog.
    /// </summary>
    public static string? Save(AppConfig config)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(config, Options));
            File.Move(tmp, FilePath, overwrite: true);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
