using System.Collections.Generic;

namespace StashScreensaver.Core;

/// <summary>A Stash entity referenced by id + display name (studio, performer, tag).</summary>
public sealed record NamedRef(string Id, string Name);

/// <summary>
/// A single image to display: Stash id, full-image URL, and native pixel dimensions. The
/// optional metadata (title/studio/performers/tags) is only fetched when the debug overlay is on.
/// </summary>
public sealed record ImageData(
    string Id,
    string Url,
    int Width,
    int Height,
    string? Title = null,
    NamedRef? Studio = null,
    IReadOnlyList<NamedRef>? Performers = null,
    IReadOnlyList<NamedRef>? Tags = null);
