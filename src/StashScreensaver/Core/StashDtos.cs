using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace StashScreensaver.Core;

// GraphQL response shape for findImages. Field names are explicit because Stash mixes
// camelCase (findImages) and snake_case (visual_files) in the same document.

internal sealed class StashResponse
{
    [JsonPropertyName("data")] public StashData? Data { get; set; }

    // GraphQL reports query failures as HTTP 200 with an errors array and null data.
    [JsonPropertyName("errors")] public List<StashError>? Errors { get; set; }
}

internal sealed class StashError
{
    [JsonPropertyName("message")] public string? Message { get; set; }
}

internal sealed class StashData
{
    [JsonPropertyName("findImages")] public FindImages? FindImages { get; set; }
}

internal sealed class FindImages
{
    [JsonPropertyName("images")] public List<StashImage>? Images { get; set; }
}

internal sealed class StashImage
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("paths")] public StashPaths? Paths { get; set; }
    [JsonPropertyName("visual_files")] public List<VisualFile>? VisualFiles { get; set; }

    // Only requested when the debug overlay is enabled.
    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("studio")] public StashNamed? Studio { get; set; }
    [JsonPropertyName("performers")] public List<StashNamed>? Performers { get; set; }
    [JsonPropertyName("tags")] public List<StashNamed>? Tags { get; set; }

    // Only requested when the debug overlay + gallery metadata option are both enabled.
    [JsonPropertyName("galleries")] public List<StashGallery>? Galleries { get; set; }
}

internal sealed class StashGallery
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("studio")] public StashNamed? Studio { get; set; }
    [JsonPropertyName("performers")] public List<StashNamed>? Performers { get; set; }
    [JsonPropertyName("tags")] public List<StashNamed>? Tags { get; set; }
}

internal sealed class StashPaths
{
    [JsonPropertyName("image")] public string? Image { get; set; }
}

internal sealed class VisualFile
{
    [JsonPropertyName("width")] public int Width { get; set; }
    [JsonPropertyName("height")] public int Height { get; set; }
}

internal sealed class StashNamed
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
}
