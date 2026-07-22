using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StashScreensaver.Config;
using StashScreensaver.Diagnostics;

namespace StashScreensaver.Core;

/// <summary>
/// Discovers scene markers that actually have generated previews. Stash has no "has generated
/// preview" filter, and the /preview endpoint silently serves a static PNG screenshot when no
/// preview was generated — so the only reliable test is a 1-byte ranged GET per marker checking
/// the Content-Type (video/* = video preview, image/webp = animated preview, image/png = fallback
/// → ignored). The sweep pages markers id-ascending with a persisted cursor, so a large library
/// (100k+ markers) is verified incrementally across sessions and never re-probed needlessly.
/// </summary>
public sealed class MarkerScanner
{
    private const int PageSize = 1000;
    private const int ProbeConcurrency = 4;   // gentle: runs while the saver is displaying
    private const int CheckpointEvery = 2000; // save the store every N markers probed
    private const int ResweepDays = 30;

    private readonly AppConfig _config;
    private readonly HttpClient _http;
    private readonly MarkerStore _store;
    private readonly object _storeLock = new();

    public MarkerScanner(AppConfig config, MarkerStore store, HttpClient? http = null)
    {
        _config = config;
        _store = store;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        if (!string.IsNullOrWhiteSpace(config.ApiKey))
            _http.DefaultRequestHeaders.TryAddWithoutValidation("ApiKey", config.ApiKey);
    }

    /// <summary>Snapshot of the currently verified markers (safe to call while scanning).</summary>
    public List<VerifiedMarker> VerifiedSnapshot()
    {
        lock (_storeLock) return _store.Verified.ToList();
    }

    /// <summary>
    /// Runs the incremental sweep until finished or cancelled: pages markers past the cursor,
    /// probes each preview, records hits. A completed sweep is re-run after 30 days (or when new
    /// markers appear past the cursor).
    /// </summary>
    public async Task ScanAsync(CancellationToken ct)
    {
        try
        {
            if (_store.LastSweepCompleted is { } done && (DateTime.UtcNow - done).TotalDays >= ResweepDays)
            {
                Log.W("MarkerScanner: periodic re-sweep — resetting cursor");
                lock (_storeLock) { _store.ScannedCount = 0; _store.LastSweepCompleted = null; }
            }
            // If a sweep already completed this period, the loop below resumes at the tail page
            // and only probes markers added since (they sort after the cursor, id-ascending).
            int probedSinceCheckpoint = 0;
            while (!ct.IsCancellationRequested)
            {
                int pageNumber = _store.ScannedCount / PageSize + 1;
                var page = await FetchMarkerPageAsync(pageNumber, _store.ScannedCount, ct).ConfigureAwait(false);
                if (page.Count == 0)
                {
                    lock (_storeLock)
                    {
                        if (_store.LastSweepCompleted is null)
                        {
                            _store.LastSweepCompleted = DateTime.UtcNow;
                            _store.Save();
                            Log.W($"MarkerScanner: sweep complete — {_store.Verified.Count} markers with generated previews");
                        }
                    }
                    return;
                }

                using var sem = new SemaphoreSlim(ProbeConcurrency);
                var hits = new List<VerifiedMarker>();
                await Task.WhenAll(page.Select(async m =>
                {
                    await sem.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        var type = await ProbeContentTypeAsync(m.Url, ct).ConfigureAwait(false);
                        if (type is not null &&
                            (type.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ||
                             type.Equals("image/webp", StringComparison.OrdinalIgnoreCase)))
                        {
                            lock (hits) hits.Add(new VerifiedMarker { Id = m.Id, Url = m.Url, ContentType = type, StreamUrl = m.StreamUrl });
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { /* transient probe failure — the next sweep retries it */ }
                    finally { sem.Release(); }
                })).ConfigureAwait(false);

                lock (_storeLock)
                {
                    var known = _store.Verified.Select(v => v.Id).ToHashSet();
                    _store.Verified.AddRange(hits.Where(h => !known.Contains(h.Id)));
                    _store.ScannedCount += page.Count;
                    probedSinceCheckpoint += page.Count;
                    if (probedSinceCheckpoint >= CheckpointEvery)
                    {
                        probedSinceCheckpoint = 0;
                        _store.Save();
                    }
                }
                if (hits.Count > 0)
                    Log.W($"MarkerScanner: +{hits.Count} verified (total {VerifiedSnapshot().Count}), scanned={_store.ScannedCount}");
            }
        }
        catch (OperationCanceledException) { /* saver dismissed mid-scan */ }
        catch (Exception ex) { Log.W($"MarkerScanner failed: {ex.Message}"); }
        finally
        {
            lock (_storeLock) _store.Save();
        }
    }

    private sealed record MarkerRef(string Id, string Url, string StreamUrl);

    /// <summary>
    /// Fetches one page of the id-ascending marker sweep. Paging by scanned-count keeps the
    /// cursor stable across sessions; deletions between sessions shift pages slightly, which at
    /// worst re-probes a few markers (harmless) — the periodic re-sweep covers any skips.
    /// </summary>
    private async Task<List<MarkerRef>> FetchMarkerPageAsync(int pageNumber, int scannedCount, CancellationToken ct)
    {
        string query = $$"""
            query {
              findSceneMarkers(filter: { per_page: {{PageSize}}, sort: "id", direction: ASC, page: {{pageNumber}} }) {
                scene_markers { id preview stream }
              }
            }
            """;

        var payload = JsonSerializer.Serialize(new { query });
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync(_config.GraphQlUrl, content, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));

        var result = new List<MarkerRef>();
        if (doc.RootElement.TryGetProperty("data", out var data) &&
            data.ValueKind == JsonValueKind.Object &&
            data.TryGetProperty("findSceneMarkers", out var fm) &&
            fm.TryGetProperty("scene_markers", out var arr))
        {
            foreach (var m in arr.EnumerateArray())
            {
                var id = m.GetProperty("id").GetString();
                var url = m.TryGetProperty("preview", out var p) ? p.GetString() : null;
                var stream = m.TryGetProperty("stream", out var s) ? s.GetString() : null;
                if (id is null || url is null) continue;
                result.Add(new MarkerRef(id, url, stream ?? ""));
            }
        }

        // If we're resuming mid-page (checkpoint fell inside a page), drop the already-scanned
        // prefix so those markers aren't double-counted.
        int withinPage = scannedCount % PageSize;
        if (withinPage > 0 && withinPage < result.Count)
            result = result.Skip(withinPage).ToList();
        else if (withinPage > 0 && result.Count <= withinPage)
            result.Clear();

        return result;
    }

    /// <summary>1-byte ranged GET; returns the Content-Type (the preview-existence discriminator).</summary>
    private async Task<string?> ProbeContentTypeAsync(string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Range = new RangeHeaderValue(0, 0);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        return resp.Content.Headers.ContentType?.MediaType;
    }
}
