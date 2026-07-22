using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using StashScreensaver.Diagnostics;

namespace StashScreensaver.Core;

/// <summary>
/// Downloads images and decodes them at a target pixel size (the Glide replacement). Bytes are
/// cached in memory (bounded by entry count AND total bytes) and on disk
/// (%LOCALAPPDATA%\StashScreensaver\cache, pruned to a size cap at startup), so a re-shown image
/// never re-downloads. Disk writes are atomic (tmp + move) so an interrupted session can never
/// leave a truncated file at a cache path; undecodable bytes are never cached, and a corrupt
/// disk entry is deleted and re-fetched instead of permanently poisoning that image. Decoding
/// happens off the UI thread and returns a frozen <see cref="BitmapSource"/> holding only decoded
/// pixels (no retained compressed buffer).
/// </summary>
public sealed class ImageService
{
    private const int MaxMemoryEntries = 48;
    private const long MaxMemoryBytes = 128L * 1024 * 1024;      // 128 MB of compressed bytes
    private const long MaxDiskCacheBytes = 2L * 1024 * 1024 * 1024; // 2 GB on disk

    private readonly HttpClient _http;
    private readonly string _cacheDir;

    private readonly object _memLock = new();
    private readonly Dictionary<string, byte[]> _mem = new();
    private readonly LinkedList<string> _order = new();
    private long _memBytes;

    public ImageService(string? apiKey = null, HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        if (!string.IsNullOrWhiteSpace(apiKey))
            _http.DefaultRequestHeaders.TryAddWithoutValidation("ApiKey", apiKey);
        _cacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "StashScreensaver", "cache");
        try { Directory.CreateDirectory(_cacheDir); } catch { /* fall back to network-only */ }

        // The disk cache persists across sessions; trim it in the background so it cannot
        // grow without bound and silently fill the drive.
        _ = Task.Run(PruneDiskCache);
    }

    /// <summary>Loads an image decoded to roughly <paramref name="targetWidth"/> px wide (aspect preserved).</summary>
    public async Task<BitmapSource?> LoadAsync(string url, int targetWidth, int targetHeight, CancellationToken ct)
    {
        var key = Hash(url);
        var path = Path.Combine(_cacheDir, key);

        // 1) Memory cache.
        if (TryGetMem(key, out var cached))
        {
            var fromMem = await Task.Run(() => Decode(cached, targetWidth), ct).ConfigureAwait(false);
            if (fromMem is not null) return fromMem;
            RemoveMem(key);            // poisoned entry — purge everywhere and refetch
            TryDelete(path);
        }
        else
        {
            // 2) Disk cache.
            byte[]? disk = null;
            try
            {
                if (File.Exists(path))
                    disk = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* unreadable — fall through to network */ }

            if (disk is not null)
            {
                var fromDisk = await Task.Run(() => Decode(disk, targetWidth), ct).ConfigureAwait(false);
                if (fromDisk is not null)
                {
                    AddMem(key, disk);
                    try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch { } // LRU touch for pruning
                    return fromDisk;
                }
                TryDelete(path);       // truncated/corrupt — remove so it can be re-fetched
            }
        }

        // 3) Network.
        byte[] data;
        try
        {
            data = await _http.GetByteArrayAsync(url, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }         // timeout / HTTP error — slot retries a fresh image

        var bmp = await Task.Run(() => Decode(data, targetWidth), ct).ConfigureAwait(false);
        if (bmp is null) return null;  // undecodable download — do NOT cache the bad bytes

        AddMem(key, data);
        await WriteCacheAtomicAsync(path, data).ConfigureAwait(false);
        return bmp;
    }

    private static BitmapSource? Decode(byte[] bytes, int targetWidth)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            if (targetWidth > 0) bmp.DecodePixelWidth = targetWidth; // height scales to preserve aspect
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            // Copy into a WriteableBitmap: a BitmapImage retains its compressed StreamSource
            // buffer for its whole lifetime, which would pin every displayed original in memory.
            var wb = new WriteableBitmap(bmp);
            wb.Freeze();
            return wb;
        }
        catch
        {
            return null; // undecodable/corrupt image — caller decides (skip / purge cache entry)
        }
    }

    /// <summary>Writes via a temp file + move so a cache path never holds a partial file.</summary>
    private static async Task WriteCacheAtomicAsync(string path, byte[] data)
    {
        try
        {
            // Deliberately not cancellable: either the temp write completes and is moved into
            // place, or an orphaned .tmp is left behind (cleaned up by the startup prune).
            var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            await File.WriteAllBytesAsync(tmp, data).ConfigureAwait(false);
            File.Move(tmp, path, overwrite: true);
        }
        catch { /* cache is best-effort */ }
    }

    private void PruneDiskCache()
    {
        try
        {
            var dir = new DirectoryInfo(_cacheDir);
            if (!dir.Exists) return;

            // Orphaned temp files from interrupted sessions.
            foreach (var tmp in dir.GetFiles("*.tmp"))
                try { tmp.Delete(); } catch { }

            var files = dir.GetFiles().Where(f => !f.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                                      .OrderBy(f => f.LastWriteTimeUtc)   // oldest (least recently used) first
                                      .ToList();
            long total = files.Sum(f => f.Length);
            if (total <= MaxDiskCacheBytes) return;

            long removed = 0;
            int count = 0;
            foreach (var f in files)
            {
                if (total <= MaxDiskCacheBytes) break;
                try { total -= f.Length; removed += f.Length; count++; f.Delete(); } catch { }
            }
            Log.W($"Disk cache pruned: {count} files, {removed / (1024 * 1024)} MB removed");
        }
        catch { /* pruning is best-effort */ }
    }

    private void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private bool TryGetMem(string key, out byte[] bytes)
    {
        lock (_memLock)
        {
            if (_mem.TryGetValue(key, out bytes!))
            {
                _order.Remove(key);
                _order.AddFirst(key);
                return true;
            }
            return false;
        }
    }

    private void RemoveMem(string key)
    {
        lock (_memLock)
        {
            if (_mem.Remove(key, out var old))
            {
                _memBytes -= old.Length;
                _order.Remove(key);
            }
        }
    }

    private void AddMem(string key, byte[] bytes)
    {
        lock (_memLock)
        {
            if (_mem.Remove(key, out var old))
            {
                _memBytes -= old.Length;
                _order.Remove(key);
            }
            // Bound by entry count AND total bytes — 48 multi-MB originals can otherwise pin
            // hundreds of MB of compressed data.
            while (_order.Last is { } lru &&
                   (_mem.Count >= MaxMemoryEntries || _memBytes + bytes.Length > MaxMemoryBytes))
            {
                if (_mem.Remove(lru.Value, out var evicted)) _memBytes -= evicted.Length;
                _order.RemoveLast();
            }
            _mem[key] = bytes;
            _memBytes += bytes.Length;
            _order.AddFirst(key);
        }
    }

    private static string Hash(string url)
    {
        var h = SHA1.HashData(Encoding.UTF8.GetBytes(url));
        return Convert.ToHexString(h);
    }
}
