using System;
using System.Collections.Generic;
using System.Linq;

namespace StashScreensaver.Config;

/// <summary>
/// All user settings, mirroring the Android app's SharedPreferences plus Windows-specific
/// additions. Serialized to %APPDATA%\StashScreensaver\config.json by <see cref="ConfigStore"/>.
/// </summary>
public sealed class AppConfig
{
    // --- Server ---
    public string StashAddress { get; set; } = "192.168.1.71";
    public string StashPort { get; set; } = "9999";
    public string ApiKey { get; set; } = "";                   // optional Stash API key (ApiKey header)

    // --- Query ---
    public int RetrieveCount { get; set; } = 250;
    public string ImageOrientation { get; set; } = "both";     // portrait | landscape | both
    public int PortraitPercent { get; set; } = 50;             // portrait share of pool when orientation is "both"
    public string IncludedTags { get; set; } = "";             // CSV of numeric Stash tag IDs
    public string ExcludedTags { get; set; } = "";
    public string IncludedStudios { get; set; } = "";          // CSV of numeric Stash studio IDs
    public bool IncludeChildStudios { get; set; } = true;
    public List<WeightedCriterion> WeightedCriteria { get; set; } = new();

    // --- Display ---
    // Image count is now emergent (packed to fill the screen); size is baseline ± this variance.
    public int ScaleVariancePercent { get; set; } = 20;        // per-image size jitter, ±%
    public int TargetCoveragePercent { get; set; } = 75;       // how much of each screen to fill
    public int RefreshDelaySeconds { get; set; } = 30;
    public int DelayVariancePercent { get; set; } = 20;

    // --- Appearance ---
    public string BgColorType { get; set; } = "black";         // black | grey | white | other
    public string BgCustomHex { get; set; } = "#000000";

    // --- Windows-specific ---
    public int MaxMonitors { get; set; } = 4;
    public bool DebugOverlay { get; set; } = false;           // overlay Stash metadata on each image (D toggles live)
    public bool UseGalleryMetadata { get; set; } = true;      // treat gallery metadata as the image's (overlay + performer weighting)
    public bool KenBurnsEnabled { get; set; } = true;         // slow drift-zoom on displayed images
    public int DiskCacheSizeMB { get; set; } = 2048;          // disk image cache budget
    public bool EnableMarkerVideos { get; set; } = false;     // mix in Stash marker preview videos (only markers with generated previews)
    public int MaxVideosPerMonitor { get; set; } = 1;         // video slots per monitor when markers are enabled

    public string BaseUrl => $"http://{NormalizeAddress(StashAddress)}:{StashPort}";
    public string GraphQlUrl => $"{BaseUrl}/graphql";

    /// <summary>
    /// Makes a pasted address safe for URL interpolation: strips an http(s):// scheme and
    /// trailing slashes, drops a trailing ":port" (the Port field governs), and brackets a
    /// bare IPv6 literal.
    /// </summary>
    public static string NormalizeAddress(string address)
    {
        var a = address.Trim();
        if (a.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) a = a[7..];
        else if (a.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) a = a[8..];
        a = a.TrimEnd('/');

        if (a.StartsWith('[')) return a; // already-bracketed IPv6

        int colons = a.Count(ch => ch == ':');
        if (colons == 1)
        {
            // "host:port" pasted into the address field — the Port setting governs.
            var host = a[..a.IndexOf(':')];
            var suffix = a[(a.IndexOf(':') + 1)..];
            if (suffix.Length > 0 && suffix.All(char.IsDigit)) a = host;
        }
        else if (colons >= 2)
        {
            a = $"[{a}]"; // bare IPv6 literal must be bracketed in a URL
        }
        return a;
    }
}
