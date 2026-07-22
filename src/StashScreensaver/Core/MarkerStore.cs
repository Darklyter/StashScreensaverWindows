using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StashScreensaver.Core;

/// <summary>A scene marker verified to have a generated preview (video or animated webp).</summary>
public sealed class VerifiedMarker
{
    public string Id { get; set; } = "";
    public string Url { get; set; } = "";          // /preview endpoint (the eligibility check target)
    public string ContentType { get; set; } = "";  // video/* or image/webp
    public string StreamUrl { get; set; } = "";    // /stream endpoint (mp4 fallback playback)
}

/// <summary>
/// Persistent record of the marker-preview scan: which markers are verified to have generated
/// previews, and how far the incremental sweep has progressed. Stored in
/// %APPDATA%\StashScreensaver\markers.json so discovery accumulates across sessions.
/// </summary>
public sealed class MarkerStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public List<VerifiedMarker> Verified { get; set; } = new();
    public int ScannedCount { get; set; }             // markers probed so far (id-ascending sweep position)
    public DateTime? LastSweepCompleted { get; set; } // set when a full pass finishes; re-swept after 30 days

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "StashScreensaver", "markers.json");

    public static MarkerStore Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var store = JsonSerializer.Deserialize<MarkerStore>(File.ReadAllText(FilePath), Options);
                if (store is not null) return store;
            }
        }
        catch { /* corrupt store — rescan from scratch */ }
        return new MarkerStore();
    }

    public void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath)!;
            Directory.CreateDirectory(dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Options));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch { /* persistence is best-effort */ }
    }
}
