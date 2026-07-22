using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using StashScreensaver.Config;
using StashScreensaver.Core;
using StashScreensaver.Diagnostics;
using WpfImage = System.Windows.Controls.Image;

namespace StashScreensaver.Presentation;

/// <summary>
/// One looping marker-preview video on a monitor, styled like an ImageSlot (palette border, drop
/// shadow, tilt, fades, randomized dwell). Playback: animated WebP previews are frame-decoded
/// via WIC and cycled on a timer (WPF has no native animated-webp playback); true video types
/// (mp4/webm) play through a muted looping MediaElement. Markers whose media can't be decoded
/// on this machine (e.g. missing WebP codec) are skipped gracefully.
/// </summary>
public sealed class VideoSlot
{
    private const int FadeMs = 1000;
    private const int WebpFrameMs = 70; // ~14fps; ANMF per-frame timing isn't exposed by WPF
    private const double DwellMultiplier = 1.5; // videos linger a bit longer than stills

    // Markers currently displayed anywhere (all slots run on the one UI thread).
    private static readonly HashSet<string> OnScreen = new();

    private readonly int _index;
    private readonly LayoutPlanner _planner;
    private readonly ImageService _images;
    private readonly AppConfig _config;
    private readonly Func<List<VerifiedMarker>> _markers;
    private readonly int _screenW, _screenH;

    private readonly Border _border;
    private readonly Grid _content;
    private readonly WpfImage _image;
    private readonly RotateTransform _rotate = new(0);
    private readonly double _periodScale = 0.6 + Random.Shared.NextDouble() * 0.9;

    private MediaElement? _media;
    private DispatcherTimer? _frameTimer;
    private IReadOnlyList<BitmapSource>? _frames;
    private int _frameIndex;
    private int _lastW = 640, _lastH = 360; // assumed 16:9 until a preview reveals its size
    private string? _displayedId;
    private CancellationTokenSource? _cts;

    public VideoSlot(int index, Canvas layer, LayoutPlanner planner, ImageService images,
                     AppConfig config, Func<List<VerifiedMarker>> markers, int screenW, int screenH)
    {
        _index = index;
        _planner = planner;
        _images = images;
        _config = config;
        _markers = markers;
        _screenW = screenW;
        _screenH = screenH;

        _image = new WpfImage { Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        _content = new Grid();
        _content.Children.Add(_image);

        _border = new Border
        {
            Child = _content,
            BorderThickness = new Thickness(3),
            BorderBrush = Brushes.LightGray,
            Opacity = 0,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _rotate,
            Effect = new DropShadowEffect
            {
                BlurRadius = 25, ShadowDepth = 6, Direction = 315, Opacity = 0.7, Color = Colors.Black
            }
        };
        layer.Children.Add(_border);
    }

    public void ApplyPlacement(Placement p)
    {
        _border.Width = Math.Max(1, p.Rect.Width);
        _border.Height = Math.Max(1, p.Rect.Height);
        Canvas.SetLeft(_border, p.Rect.Left);
        Canvas.SetTop(_border, p.Rect.Top);
        _rotate.Angle = p.RotationDegrees;
    }

    public void Start()
    {
        _cts = new CancellationTokenSource();
        _ = RunAsync(_cts.Token);
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        StopPlayback();
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(Random.Shared.Next(0, 4000), ct);
            bool isFirst = true;

            while (!ct.IsCancellationRequested)
            {
                var marker = PickMarker();
                if (marker is null) { await Task.Delay(5000, ct); continue; }

                if (!isFirst)
                {
                    await FadeAsync(0, ct);
                    StopPlayback();
                    var synthetic = new ImageData($"marker:{marker.Id}", marker.Url, _lastW, _lastH);
                    var repl = _planner.Reposition(_index, _screenW, _screenH, synthetic);
                    if (repl is null) { ReleaseMarker(marker.Id); await Task.Delay(1000, ct); continue; }
                    ApplyPlacement(repl.Value);
                }

                bool playing = await BeginPlaybackAsync(marker, ct);
                if (!playing)
                {
                    ReleaseMarker(marker.Id);
                    await Task.Delay(2000, ct);
                    continue;
                }

                ZOrder.BringToFront(_border); // fresh video surfaces above overlapping images

                if (_displayedId is not null) ReleaseMarker(_displayedId);
                _displayedId = marker.Id;

                await FadeAsync(1, ct);
                isFirst = false;

                await Task.Delay(NextDelay(), ct);
            }
        }
        catch (OperationCanceledException) { /* normal shutdown */ }
        catch (Exception ex) { Log.W($"video#{_index} FAULTED: {ex}"); }
        finally
        {
            if (_displayedId is not null) ReleaseMarker(_displayedId);
        }
    }

    private VerifiedMarker? PickMarker()
    {
        var all = _markers();
        if (all.Count == 0) return null;
        // A few random tries to find one not already showing; with few verified markers and many
        // slots this can legitimately fail (slot just waits and retries).
        for (int i = 0; i < 8; i++)
        {
            var m = all[Random.Shared.Next(all.Count)];
            if (OnScreen.Add(m.Id)) return m;
        }
        return null;
    }

    private static void ReleaseMarkerStatic(string id) => OnScreen.Remove(id);
    private void ReleaseMarker(string id)
    {
        if (id != _displayedId) ReleaseMarkerStatic(id);
        else { ReleaseMarkerStatic(id); _displayedId = null; }
    }

    // WIC WebP codec availability is machine-dependent ("WebP Image Extensions" Store package);
    // remember a failure so every cycle doesn't retry a decode that can't work.
    private static bool _webpCodecBroken;

    private async Task<bool> BeginPlaybackAsync(VerifiedMarker marker, CancellationToken ct)
    {
        // Preference order: a true video preview plays directly; an animated webp is
        // frame-decoded locally (cached bytes, zero server load); when the local WebP codec is
        // missing, fall back to the marker's mp4 stream endpoint (MediaElement-compatible).
        if (marker.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
            return BeginMediaPlayback(marker.Url, marker.Id);

        if (!_webpCodecBroken && await BeginWebpPlaybackAsync(marker, ct))
            return true;

        if (!string.IsNullOrEmpty(marker.StreamUrl))
            return BeginMediaPlayback(marker.StreamUrl, marker.Id);
        return false;
    }

    /// <summary>Muted looping MediaElement streaming an mp4 from Stash.</summary>
    private bool BeginMediaPlayback(string url, string markerId)
    {
        try
        {
            _image.Visibility = Visibility.Collapsed;
            _media = new MediaElement
            {
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Manual,
                IsMuted = true,
                Volume = 0,
                Stretch = Stretch.Fill,
                Source = new Uri(url)
            };
            _media.MediaEnded += (_, _) => { _media.Position = TimeSpan.Zero; _media.Play(); };
            _media.MediaFailed += (_, _) => Log.W($"video#{_index} MediaElement failed for marker {markerId}");
            _content.Children.Add(_media);
            _media.Play();
            _border.BorderBrush = Brushes.DimGray; // no cheap frame access for palette here
            return true;
        }
        catch (Exception ex)
        {
            Log.W($"video#{_index} media start failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Animated WebP preview: decode every frame via WIC and cycle them on a timer.</summary>
    private async Task<bool> BeginWebpPlaybackAsync(VerifiedMarker marker, CancellationToken ct)
    {
        var bytes = await _images.GetBytesAsync(marker.Url, ct);
        if (bytes is null) return false;

        var frames = await Task.Run(() => DecodeFrames(bytes), ct);
        if (frames is null || frames.Count == 0) return false;

        _frames = frames;
        _frameIndex = 0;
        _lastW = frames[0].PixelWidth;
        _lastH = frames[0].PixelHeight;
        _image.Visibility = Visibility.Visible;
        _image.Source = frames[0];
        _border.BorderBrush = new SolidColorBrush(await Task.Run(() => PaletteExtractor.BorderColor(frames[0]), ct));

        if (frames.Count > 1)
        {
            _frameTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(WebpFrameMs)
            };
            _frameTimer.Tick += (_, _) =>
            {
                _frameIndex = (_frameIndex + 1) % _frames!.Count;
                _image.Source = _frames[_frameIndex];
            };
            _frameTimer.Start();
        }
        return true;
    }

    private static List<BitmapSource>? DecodeFrames(byte[] bytes)
    {
        try
        {
            // Requires a WIC WebP codec (ships with Windows 11 via "WebP Image Extensions").
            var decoder = BitmapDecoder.Create(new MemoryStream(bytes),
                BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var frames = new List<BitmapSource>(decoder.Frames.Count);
            foreach (var frame in decoder.Frames)
            {
                var f = new WriteableBitmap(frame); // drop decoder/stream retention
                f.Freeze();
                frames.Add(f);
            }
            return frames;
        }
        catch (Exception ex)
        {
            if (!_webpCodecBroken)
                Log.W($"webp decode unavailable — falling back to mp4 streams. Install 'WebP Image Extensions' from the Microsoft Store for local playback. ({ex.Message})");
            _webpCodecBroken = true;
            return null;
        }
    }

    private void StopPlayback()
    {
        _frameTimer?.Stop();
        _frameTimer = null;
        _frames = null;
        if (_media is not null)
        {
            try { _media.Stop(); _media.Close(); } catch { }
            _content.Children.Remove(_media);
            _media = null;
        }
    }

    private async Task FadeAsync(double to, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(FadeMs));
        anim.Completed += (_, _) => tcs.TrySetResult();
        _border.BeginAnimation(UIElement.OpacityProperty, anim);
        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
        await tcs.Task;
    }

    private TimeSpan NextDelay()
    {
        double baseMs = _config.RefreshDelaySeconds * 1000.0 * DwellMultiplier;
        double variance = _config.DelayVariancePercent / 100.0;
        double jitter = 1.0 + (Random.Shared.NextDouble() * 2 - 1) * variance;
        return TimeSpan.FromMilliseconds(Math.Max(4000, baseMs * _periodScale * jitter));
    }
}
