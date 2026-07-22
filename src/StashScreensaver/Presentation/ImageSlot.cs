using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using StashScreensaver.Config;
using StashScreensaver.Core;
using StashScreensaver.Diagnostics;
using WpfImage = System.Windows.Controls.Image;

namespace StashScreensaver.Presentation;

/// <summary>
/// One image on a monitor. Runs the Android startImageCycle loop: (stagger) → load → fade in →
/// wait (base ± variance) → fade out → reposition → repeat. Owns a Border (palette-colored, drop
/// shadow, rotated) wrapping an Image, positioned on the monitor's Canvas layer. During each
/// dwell the next image's bytes are prefetched so the following swap decodes locally with no
/// network wait; an optional Ken Burns drift-zoom animates the dwell.
/// </summary>
public sealed class ImageSlot
{
    private const int FadeMs = 1000;
    private const double KenBurnsScale = 1.05;

    private readonly int _index;
    private readonly Canvas _layer;
    private readonly LayoutPlanner _planner;
    private readonly ImagePool _pool;
    private readonly ImageService _images;
    private readonly AppConfig _config;
    private readonly double _dpiX, _dpiY;
    private readonly int _screenW, _screenH; // DIP

    private readonly Border _border;
    private readonly WpfImage _image;
    private readonly RotateTransform _rotate = new(0);
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly TextBlock _debugText;
    private readonly Border _overlayBorder;

    // Each slot gets its own persistent tempo (0.6–1.5x the base delay) so slots across the
    // whole desktop cycle at different rates and never fall into lockstep.
    private readonly double _periodScale = 0.6 + Random.Shared.NextDouble() * 0.9;

    private CancellationTokenSource? _cts;
    private string? _displayedId;

    public ImageSlot(int index, Canvas layer, LayoutPlanner planner, ImagePool pool,
                     ImageService images, AppConfig config,
                     double dpiScaleX, double dpiScaleY, int screenW, int screenH)
    {
        _index = index;
        _layer = layer;
        _planner = planner;
        _pool = pool;
        _images = images;
        _config = config;
        _dpiX = dpiScaleX;
        _dpiY = dpiScaleY;
        _screenW = screenW;
        _screenH = screenH;

        _image = new WpfImage { Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);

        // Metadata overlay is always built (initially hidden unless configured on) so the D key
        // can toggle it live without a restart.
        _debugText = new TextBlock
        {
            Foreground = Brushes.White,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Top,
            LineHeight = 16
        };
        _overlayBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)),
            Padding = new Thickness(8),
            // Caption band across the top only — without this the Border stretches over
            // the entire image and dims the whole picture.
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Visibility = config.DebugOverlay ? Visibility.Visible : Visibility.Collapsed,
            Child = _debugText
        };
        var grid = new Grid();
        grid.Children.Add(_image);
        grid.Children.Add(_overlayBorder);

        _border = new Border
        {
            Child = grid,
            BorderThickness = new Thickness(3), // BORDER_SIZE_DP
            BorderBrush = Brushes.LightGray,
            Opacity = 0,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup { Children = { _scale, _rotate } },
            Effect = new DropShadowEffect
            {
                BlurRadius = 25,
                ShadowDepth = 6,
                Direction = 315,
                Opacity = 0.7,
                Color = Colors.Black
            }
        };
        _layer.Children.Add(_border);
    }

    /// <summary>Shows/hides the metadata caption (driven by the D hotkey via the controller).</summary>
    public void SetOverlayVisible(bool visible) =>
        _overlayBorder.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Positions and sizes the border for a placement (called before the first load and on each reposition).</summary>
    public void ApplyPlacement(Placement p)
    {
        _border.Width = Math.Max(1, p.Rect.Width);
        _border.Height = Math.Max(1, p.Rect.Height);
        Canvas.SetLeft(_border, p.Rect.Left);
        Canvas.SetTop(_border, p.Rect.Top);
        _rotate.Angle = p.RotationDegrees;
    }

    public void Start(ImageData? firstImage)
    {
        _cts = new CancellationTokenSource();
        _ = RunAsync(firstImage, _cts.Token);
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    /// <summary>
    /// Returns an image acquired from the pool that will NOT be displayed, so its id doesn't
    /// stay stranded in the pool's on-screen dedup set. The currently displayed image is kept.
    /// </summary>
    private void ReleaseUndisplayed(ImageData img)
    {
        if (img.Id != _displayedId) _pool.Release(img.Id);
    }

    // Monotonic z-index shared across slots (all run on the one UI thread), so the most
    // recently refreshed image is always drawn in front of the others it overlaps.
    private static int _zTop;
    private void BringToFront() => Panel.SetZIndex(_border, ++_zTop);

    private static string FormatDebug(ImageData d)
    {
        string title = string.IsNullOrWhiteSpace(d.Title) ? "(untitled)" : d.Title;
        string studio = d.Studio is { } s ? $"{s.Name} (#{s.Id})" : "(none)";
        string performers = d.Performers is { Count: > 0 }
            ? string.Join(", ", d.Performers.Select(p => $"{p.Name} (#{p.Id})")) : "(none)";
        string tags = d.Tags is { Count: > 0 }
            ? string.Join(", ", d.Tags.Select(t => $"{t.Name} (#{t.Id})")) : "(none)";

        return $"Name: {title}\n" +
               $"Image ID: {d.Id}\n" +
               $"Studio: {studio}\n" +
               $"Performers: {performers}\n" +
               $"Tags: {tags}";
    }

    private async Task RunAsync(ImageData? firstImage, CancellationToken ct)
    {
        ImageData? current = firstImage;
        ImageData? next = null;
        try
        {
            // Random per-slot entrance (not index-based), so monitors don't cascade in sync.
            await Task.Delay(Random.Shared.Next(0, 4000), ct);

            bool isFirst = true;

            while (!ct.IsCancellationRequested)
            {
                current ??= _pool.GetNext();
                if (current is null) { await Task.Delay(2000, ct); continue; }

                if (!isFirst)
                {
                    await FadeAsync(0, ct);
                    var repl = _planner.Reposition(_index, _screenW, _screenH, current);
                    if (repl is null)
                    {
                        ReleaseUndisplayed(current); // don't strand the id in the dedup set
                        current = null;
                        await Task.Delay(500, ct);
                        continue;
                    }
                    ApplyPlacement(repl.Value);
                }

                int tw = (int)(_border.Width * _dpiX);
                int th = (int)(_border.Height * _dpiY);
                var bmp = await _images.LoadAsync(current.Url, tw, th, ct);

                if (bmp is null)
                {
                    // Failed/slow load: drop this image and retry a fresh one shortly,
                    // rather than leaving the slot blank for a whole refresh cycle.
                    ReleaseUndisplayed(current); // don't strand the id in the dedup set
                    current = null;
                    await Task.Delay(2000, ct);
                    continue;
                }

                // Palette pass resamples the bitmap — keep it off the UI thread (bmp is frozen).
                var borderColor = await Task.Run(() => PaletteExtractor.BorderColor(bmp), ct);

                _border.BorderBrush = new SolidColorBrush(borderColor);
                _image.Source = bmp;
                _debugText.Text = FormatDebug(current);
                BringToFront(); // a freshly-shown image sits on top of any it overlaps

                if (_displayedId is not null && _displayedId != current.Id)
                    _pool.Release(_displayedId);
                _displayedId = current.Id;

                await FadeAsync(1, ct);
                isFirst = false;
                current = null;

                var dwell = NextDelay();
                StartKenBurns(dwell);

                // Prefetch the upcoming image's bytes during the dwell so the next swap has no
                // network wait; if it fails, LoadAsync just falls back to a live download.
                next = _pool.GetNext();
                if (next is not null)
                    _ = _images.PrefetchAsync(next.Url, ct);

                await Task.Delay(dwell, ct);
                current = next;
                next = null;
            }
        }
        catch (OperationCanceledException) { /* normal shutdown */ }
        catch (Exception ex) { Log.W($"slot#{_index} FAULTED: {ex}"); }
        finally
        {
            if (_displayedId is not null) _pool.Release(_displayedId);
            if (current is not null) ReleaseUndisplayed(current);
            if (next is not null) ReleaseUndisplayed(next);
        }
    }

    /// <summary>Slow drift-zoom across the dwell (alternating in/out) — the classic photo-saver feel.</summary>
    private void StartKenBurns(TimeSpan dwell)
    {
        if (!_config.KenBurnsEnabled) return;
        bool zoomIn = Random.Shared.Next(2) == 0;
        double from = zoomIn ? 1.0 : KenBurnsScale;
        double to = zoomIn ? KenBurnsScale : 1.0;
        var duration = new Duration(dwell + TimeSpan.FromMilliseconds(FadeMs));
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(from, to, duration));
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(from, to, duration));
    }

    private async Task FadeAsync(double to, CancellationToken ct)
    {
        // RunContinuationsAsynchronously keeps the awaiting loop from resuming inline inside
        // a Cancel() call; TrySetCanceled makes cancellation surface as OperationCanceledException
        // (so RunAsync exits immediately instead of doing post-cancel layout/load work).
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(FadeMs));
        anim.Completed += (_, _) => tcs.TrySetResult();
        _border.BeginAnimation(UIElement.OpacityProperty, anim);
        // The registration must be disposed, or each fade permanently appends a node to the
        // slot CTS's registration list for the life of the session.
        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
        await tcs.Task;
    }

    private TimeSpan NextDelay()
    {
        // Combine this slot's persistent tempo with fresh per-cycle jitter, so the interval is
        // different every time and differs between slots — you can't predict which cycles next.
        double baseMs = _config.RefreshDelaySeconds * 1000.0;
        double variance = _config.DelayVariancePercent / 100.0;
        double jitter = 1.0 + (Random.Shared.NextDouble() * 2 - 1) * variance;
        double delay = baseMs * _periodScale * jitter;
        return TimeSpan.FromMilliseconds(Math.Max(2000, delay));
    }
}
