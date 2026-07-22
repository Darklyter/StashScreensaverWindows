using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StashScreensaver.Config;
using StashScreensaver.Diagnostics;

namespace StashScreensaver.Core;

/// <summary>
/// Talks to a Stash server's GraphQL endpoint. Ports the query construction from the Android app
/// (orientation + resolution&gt;HD + tag/studio galleries_filter) and adds per-criterion and
/// general fetches used by the weighted pool composer, plus a performer filter.
/// </summary>
public sealed class StashClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private const string ResolutionFragment = "resolution: { value: STANDARD_HD, modifier: GREATER_THAN }";

    private readonly HttpClient _http;

    /// <summary>
    /// Human-readable description of the most recent query failure (HTTP error, exception, or
    /// GraphQL errors array), or null if the last query succeeded. Lets the UI distinguish
    /// "query rejected: unknown field X" from "server unreachable".
    /// </summary>
    public string? LastError { get; private set; }

    public StashClient(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    }

    /// <summary>Fetches a batch using the config's orientation/resolution/tag/studio filters.</summary>
    public Task<List<ImageData>> FetchImagesAsync(AppConfig config, CancellationToken ct = default) =>
        FetchGeneralAsync(config, config.RetrieveCount, ct);

    /// <summary>
    /// Fetches up to <paramref name="count"/> images using the config's base filters. When the
    /// orientation is "both", splits the batch into portrait/landscape by PortraitPercent and
    /// fetches the two halves in parallel.
    /// </summary>
    public async Task<List<ImageData>> FetchGeneralAsync(AppConfig config, int count, CancellationToken ct = default)
    {
        if (config.ImageOrientation != "both")
            return await FetchWithOrientationAsync(config, config.ImageOrientation, count, ct).ConfigureAwait(false);

        int portraitPct = Math.Clamp(config.PortraitPercent, 0, 100);
        int portraitCount = (int)Math.Round(count * portraitPct / 100.0);
        int landscapeCount = count - portraitCount;

        var portraitTask = portraitCount > 0
            ? FetchWithOrientationAsync(config, "portrait", portraitCount, ct)
            : Task.FromResult(new List<ImageData>());
        var landscapeTask = landscapeCount > 0
            ? FetchWithOrientationAsync(config, "landscape", landscapeCount, ct)
            : Task.FromResult(new List<ImageData>());

        await Task.WhenAll(portraitTask, landscapeTask).ConfigureAwait(false);

        var merged = new List<ImageData>(portraitTask.Result);
        merged.AddRange(landscapeTask.Result);
        Shuffle(merged);
        return merged;
    }

    /// <summary>Fetches up to <paramref name="count"/> images matching a single weighted criterion.</summary>
    public async Task<List<ImageData>> FetchByCriterionAsync(AppConfig config, WeightedCriterion c, int count, CancellationToken ct = default)
    {
        string body = OrientationFragment(config.ImageOrientation) + "\n" + ResolutionFragment + "\n" + CriterionFragment(config, c);
        return await RunAsync(config.GraphQlUrl, WrapQuery(count, body, true, config.UseGalleryMetadata), config.ApiKey, ct).ConfigureAwait(false);
    }

    private async Task<List<ImageData>> FetchWithOrientationAsync(AppConfig config, string orientation, int count, CancellationToken ct)
    {
        // Metadata is always requested (cheap on LAN) so the debug overlay can be toggled live
        // with the D key without a restart.
        string body = OrientationFragment(orientation) + "\n" + ResolutionFragment + "\n" + BuildGalleriesFilter(config);
        return await RunAsync(config.GraphQlUrl, WrapQuery(count, body, true, config.UseGalleryMetadata), config.ApiKey, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Connection check for the Settings "Test Connection" button. Exercises the exact URL,
    /// method, and auth path the runtime uses (a GraphQL POST with the ApiKey header) — a GET
    /// of the web root would report success even when the API key is wrong, since the Stash
    /// SPA serves its login page with HTTP 200.
    /// </summary>
    public async Task<string> TestConnectionAsync(AppConfig config, CancellationToken ct = default)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new { query = "query { version { version } }" });
            using var req = new HttpRequestMessage(HttpMethod.Post, config.GraphQlUrl)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            AddApiKey(req, config.ApiKey);
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);

            if ((int)resp.StatusCode == 401 || (int)resp.StatusCode == 403)
                return $"Server reached at {config.StashAddress} but authentication failed ({(int)resp.StatusCode}) — check the API key.";
            if (!resp.IsSuccessStatusCode)
                return $"Server reached at {config.StashAddress} but error: {(int)resp.StatusCode}";

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("errors", out var errors) && errors.GetArrayLength() > 0)
            {
                var msg = errors[0].TryGetProperty("message", out var m) ? m.GetString() : "unknown error";
                return $"Server reached at {config.StashAddress} but GraphQL error: {msg}";
            }

            string version = "";
            if (doc.RootElement.TryGetProperty("data", out var data) &&
                data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty("version", out var v) &&
                v.ValueKind == JsonValueKind.Object &&
                v.TryGetProperty("version", out var vv))
            {
                version = $" (Stash {vv.GetString()})";
            }
            return $"Success! Connected to {config.StashAddress}{version}";
        }
        catch (Exception ex)
        {
            return $"Error connecting to {config.StashAddress}: {ex.Message}";
        }
    }

    private async Task<List<ImageData>> RunAsync(string url, string query, string apiKey, CancellationToken ct)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new { query });
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            AddApiKey(req, apiKey);
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var parsed = JsonSerializer.Deserialize<StashResponse>(json, JsonOptions);

            // GraphQL failures arrive as HTTP 200 + errors array; without this check a rejected
            // query is indistinguishable from "no matching images".
            if (parsed?.Errors is { Count: > 0 } errors)
            {
                LastError = "query rejected: " + string.Join("; ", errors.Select(e => e.Message ?? "unknown error"));
                Log.W($"[StashClient] {LastError}");
                return new List<ImageData>();
            }

            LastError = null;
            return MapImages(parsed);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Log.W($"[StashClient] query failed: {ex.Message}");
            return new List<ImageData>();
        }
    }

    private static void AddApiKey(HttpRequestMessage req, string apiKey)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.TryAddWithoutValidation("ApiKey", apiKey);
    }

    private static void Shuffle(List<ImageData> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = Random.Shared.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    private static List<ImageData> MapImages(StashResponse? response)
    {
        var result = new List<ImageData>();
        var images = response?.Data?.FindImages?.Images;
        if (images is null) return result;

        foreach (var img in images)
        {
            var url = img.Paths?.Image;
            if (string.IsNullOrEmpty(url)) continue;
            var file = img.VisualFiles is { Count: > 0 } vf ? vf[0] : null;

            // Start with the image's own metadata, then (if galleries were fetched) merge in
            // each gallery's studio/performers/tags/title, deduped — additive, not a replacement.
            string? title = img.Title;
            NamedRef? studio = ToRef(img.Studio);
            var performers = new List<NamedRef>();
            var tags = new List<NamedRef>();
            var seenP = new HashSet<string>();
            var seenT = new HashSet<string>();
            AddRefs(performers, seenP, img.Performers);
            AddRefs(tags, seenT, img.Tags);

            if (img.Galleries != null)
            {
                foreach (var g in img.Galleries)
                {
                    studio ??= ToRef(g.Studio);
                    if (string.IsNullOrWhiteSpace(title)) title = g.Title;
                    AddRefs(performers, seenP, g.Performers);
                    AddRefs(tags, seenT, g.Tags);
                }
            }

            result.Add(new ImageData(
                img.Id ?? "unknown", url, file?.Width ?? 0, file?.Height ?? 0,
                title, studio,
                performers.Count > 0 ? performers : null,
                tags.Count > 0 ? tags : null));
        }
        return result;
    }

    private static NamedRef? ToRef(StashNamed? n) =>
        n?.Id is { } id ? new NamedRef(id, n.Name ?? "") : null;

    private static void AddRefs(List<NamedRef> into, HashSet<string> seen, List<StashNamed>? items)
    {
        if (items == null) return;
        foreach (var i in items)
            if (i.Id is { } id && seen.Add(id))
                into.Add(new NamedRef(id, i.Name ?? ""));
    }

    private static string WrapQuery(int perPage, string imageFilterBody, bool includeMetadata, bool includeGallery)
    {
        string metadata = includeMetadata
            ? "\n              title\n              studio { id name }\n              performers { id name }\n              tags { id name }"
            : "";
        string galleries = includeGallery
            ? "\n              galleries { id title studio { id name } performers { id name } tags { id name } }"
            : "";
        return $$"""
        query {
          findImages(
            filter: { per_page: {{perPage}}, sort: "random", direction: DESC }
            image_filter: {
              {{imageFilterBody}}
            }
          ) {
            images {
              id
              paths { image }
              visual_files {
                ... on ImageFile { width height }
              }{{metadata}}{{galleries}}
            }
          }
        }
        """;
    }

    private static string OrientationFragment(string orientation) => orientation switch
    {
        "portrait" => "orientation: { value: PORTRAIT },",
        "landscape" => "orientation: { value: LANDSCAPE },",
        _ => ""
    };

    /// <summary>
    /// Filter fragment for one weighted criterion (tag/studio via galleries_filter, performer at
    /// image level). The user's excluded tags are injected into every criterion query — weighting
    /// composes within the base filters, so weighted images must still honor content exclusions.
    /// </summary>
    internal static string CriterionFragment(AppConfig config, WeightedCriterion c) // internal for tests
    {
        var excluded = ParseIds(config.ExcludedTags);
        string excludedCsv = string.Join(",", excluded);

        switch (c.Type)
        {
            case CriterionType.Performer:
            {
                // Libraries that organize at the gallery level (UseGalleryMetadata) attach
                // performers to galleries, not images — an image-level performer filter would
                // silently match nothing there.
                if (config.UseGalleryMetadata)
                {
                    string tagsPart = excluded.Count > 0
                        ? $",\n  tags: {{ modifier: EXCLUDES, value: [{excludedCsv}] }}"
                        : "";
                    return "galleries_filter: {\n  performers: { modifier: INCLUDES, value: [" + c.Id + "] }" + tagsPart + "\n},";
                }

                string body = $"performers: {{ modifier: INCLUDES, value: [{c.Id}] }}";
                if (excluded.Count > 0)
                    body += ",\ngalleries_filter: {\n  tags: { modifier: EXCLUDES, value: [" + excludedCsv + "] }\n},";
                return body;
            }
            case CriterionType.Studio:
            {
                string tagsPart = excluded.Count > 0
                    ? $",\n              tags: {{ modifier: EXCLUDES, value: [{excludedCsv}] }}"
                    : "";
                return $$"""
                    galleries_filter: {
                      studios: { modifier: INCLUDES, value: [{{c.Id}}], depth: {{(config.IncludeChildStudios ? 99 : 0)}} }{{tagsPart}}
                    },
                    """;
            }
            default:
            {
                string excludesPart = excluded.Count > 0 ? $", excludes: [{excludedCsv}]" : "";
                return $$"""
                    galleries_filter: {
                      tags: { modifier: INCLUDES, value: [{{c.Id}}]{{excludesPart}} }
                    },
                    """;
            }
        }
    }

    /// <summary>Ports the Android tag/studio filter, nested under galleries_filter.</summary>
    private static string BuildGalleriesFilter(AppConfig config)
    {
        var included = ParseIds(config.IncludedTags);
        var excluded = ParseIds(config.ExcludedTags);
        var studios = ParseIds(config.IncludedStudios);

        var content = new StringBuilder();

        if (included.Count > 0 || excluded.Count > 0)
        {
            string modifier = included.Count > 0 ? "INCLUDES" : "EXCLUDES";
            string valuePart = included.Count > 0
                ? $"value: [{string.Join(",", included)}]"
                : $"value: [{string.Join(",", excluded)}]";
            string excludePart = included.Count > 0 && excluded.Count > 0
                ? $"\n          excludes: [{string.Join(",", excluded)}]"
                : "";

            content.Append($$"""
            tags: {
              modifier: {{modifier}}
              {{valuePart}}{{excludePart}}
            }
            """);
        }

        if (studios.Count > 0)
        {
            if (content.Length > 0) content.Append(",\n");
            int depth = config.IncludeChildStudios ? 99 : 0;
            content.Append($$"""
            studios: {
              modifier: INCLUDES
              value: [{{string.Join(",", studios)}}]
              depth: {{depth}}
            }
            """);
        }

        return content.Length > 0 ? $"galleries_filter: {{\n{content}\n}}," : "";
    }

    private static List<int> ParseIds(string csv) =>
        csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
           .Select(s => int.TryParse(s, out var v) ? v : (int?)null)
           .Where(v => v.HasValue)
           .Select(v => v!.Value)
           .ToList();
}
