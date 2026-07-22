using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using StashScreensaver.Diagnostics;

namespace StashScreensaver.Core;

/// <summary>
/// Endless image source shared by all monitors. Ports the Android shuffle-queue + silent
/// background refill (getNextImageData) and adds cross-monitor dedup so the same image is
/// never shown on two monitors at once.
///
/// Threading: GetNext is called from the UI thread; refills complete on background threads.
/// All mutable state is guarded by <see cref="_lock"/>.
/// </summary>
public sealed class ImagePool
{
    private readonly object _lock = new();
    private readonly int _lowWaterMark;
    private readonly Func<Task<List<ImageData>>> _fetchBatch;

    private const long RefillFailureBackoffMs = 30_000;

    private List<ImageData> _master = new();
    private List<ImageData> _queue = new();
    private List<ImageData> _pending = new();
    private readonly HashSet<string> _onScreen = new();
    private bool _refilling;
    private long _lastRefillFailureTicks = long.MinValue;

    public ImagePool(int lowWaterMark, Func<Task<List<ImageData>>> fetchBatch)
    {
        _lowWaterMark = Math.Max(1, lowWaterMark);
        _fetchBatch = fetchBatch;
    }

    /// <summary>Fetches the first batch. Returns false if the server yielded nothing.</summary>
    public async Task<bool> InitializeAsync()
    {
        var batch = await _fetchBatch().ConfigureAwait(false);
        lock (_lock)
        {
            _master = batch;
            _queue = Shuffle(batch);
        }
        return batch.Count > 0;
    }

    /// <summary>
    /// Returns the next image not currently on any monitor, or null if the pool is empty.
    /// Marks it on-screen; call <see cref="Release"/> when it leaves the screen.
    /// </summary>
    public ImageData? GetNext()
    {
        lock (_lock)
        {
            // Guard bounds the scan so a fully-displayed small pool can't spin forever.
            int guard = _master.Count + _queue.Count + _pending.Count + 16;
            for (int i = 0; i < guard; i++)
            {
                if (_queue.Count == 0)
                {
                    if (_pending.Count > 0)
                    {
                        _master = _pending;
                        _pending = new List<ImageData>();
                    }
                    if (_master.Count == 0) return null;
                    _queue = Shuffle(_master);
                }

                var candidate = _queue[0];
                _queue.RemoveAt(0);
                MaybeRefill();

                if (_onScreen.Add(candidate.Id))
                    return candidate;
                // Otherwise it's already showing elsewhere — skip and try the next one.
            }
            return null;
        }
    }

    /// <summary>Marks an image as no longer displayed, freeing it to be shown again.</summary>
    public void Release(string id)
    {
        lock (_lock) { _onScreen.Remove(id); }
    }

    // Must be called under _lock.
    private void MaybeRefill()
    {
        if (_refilling || _pending.Count > 0) return;
        if (_queue.Count >= _lowWaterMark) return;
        // Back off after a failed refill so a down server isn't hammered on every GetNext.
        if (Environment.TickCount64 - _lastRefillFailureTicks < RefillFailureBackoffMs) return;

        _refilling = true;
        _ = Task.Run(async () =>
        {
            try
            {
                var batch = await _fetchBatch().ConfigureAwait(false);
                lock (_lock)
                {
                    if (batch.Count > 0) _pending = batch;
                    else _lastRefillFailureTicks = Environment.TickCount64;
                }
            }
            catch (Exception ex)
            {
                // Fire-and-forget task: never let an exception go unobserved/silent.
                Log.W($"Pool refill failed: {ex.Message}");
                lock (_lock) { _lastRefillFailureTicks = Environment.TickCount64; }
            }
            finally
            {
                lock (_lock) { _refilling = false; }
            }
        });
    }

    private static List<ImageData> Shuffle(List<ImageData> source)
    {
        var list = new List<ImageData>(source);
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = Random.Shared.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
        return list;
    }
}
