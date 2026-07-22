using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using StashScreensaver.Config;
using StashScreensaver.Core;
using StashScreensaver.Diagnostics;
using StashScreensaver.Interop;

namespace StashScreensaver.Presentation;

/// <summary>
/// Owns the per-monitor windows, the shared image pool, and the slot lifecycle. Drives up to
/// MaxMonitors screens; each monitor gets its own layout planner and slots but draws from the
/// one shared pool (so the same image never shows on two monitors at once). Optionally mixes in
/// marker preview videos, supports live overlay toggling (D key), and rebuilds its windows when
/// the display topology changes mid-run.
/// </summary>
public class ScreensaverController
{
    private const int PoolLowWaterMark = 48;
    private const long MinSplashMs = 5000;

    private readonly List<MonitorWindow> _windows = new();
    private readonly List<ImageSlot> _imageSlots = new();
    private readonly List<VideoSlot> _videoSlots = new();

    private AppConfig _config = new();
    private StashClient? _client;
    private ImageService? _images;
    private ImagePool? _pool;
    private MarkerScanner? _scanner;
    private CancellationTokenSource? _scanCts;
    private DispatcherTimer? _displayChangeDebounce;
    private readonly PerfMonitor _perf = new();
    private List<MonitorInfo> _currentMonitors = new();
    private long _startTicks;
    private bool _overlayVisible;
    private volatile bool _closing;

    public void Start()
    {
        Log.Reset();
        _config = ConfigStore.Load();
        _client = new StashClient();
        _images = new ImageService(_config.ApiKey, _config.DiskCacheSizeMB);
        _overlayVisible = _config.DebugOverlay;

        // Perf sampler pushes its readout to every monitor's HUD (fires on the UI thread).
        _perf.Updated += line =>
        {
            string full = $"{line}   ·   {_imageSlots.Count} img, {_videoSlots.Count} vid";
            foreach (var w in _windows) w.SetHud(full);
        };

        var fetch = BuildFetchDelegate();
        _pool = new ImagePool(PoolLowWaterMark, fetch);

        if (_config.EnableMarkerVideos)
        {
            _scanner = new MarkerScanner(_config, MarkerStore.Load());
            _scanCts = new CancellationTokenSource();
        }

        BuildWindows(startPipeline: true);
    }

    private void BuildWindows(bool startPipeline)
    {
        _currentMonitors = SelectMonitors();
        Log.W($"BuildWindows monitors={_currentMonitors.Count} weighted={_config.WeightedCriteria.Count} markers={_config.EnableMarkerVideos}");

        var background = ResolveBackground();
        foreach (var monitor in _currentMonitors)
        {
            var window = new MonitorWindow(monitor, background);
            window.ExitRequested += ExitAll;
            window.DebugToggleRequested += ToggleOverlay;
            _windows.Add(window);
        }

        if (startPipeline)
        {
            // Start the async pipeline from Loaded (inside the dispatcher) so its await
            // continuations resume on the UI thread — creating WPF elements requires STA.
            bool started = false;
            _windows[0].Loaded += (_, _) =>
            {
                if (started) return;
                started = true;
                _ = RunAsync();
            };
        }

        foreach (var window in _windows)
            window.Show();
    }

    private Func<Task<List<ImageData>>> BuildFetchDelegate()
    {
        if (_config.WeightedCriteria.Count > 0)
        {
            var composer = new PoolComposer(_client!, _config);
            return () => composer.ComposeAsync(_config.RetrieveCount);
        }
        return () => _client!.FetchImagesAsync(_config);
    }

    /// <summary>Maps the configured background color to a brush (safe fallback: black).</summary>
    private Brush ResolveBackground()
    {
        Color color = _config.BgColorType switch
        {
            "grey" => Color.FromRgb(0x44, 0x44, 0x44),
            "white" => Colors.White,
            "other" => ParseHexOrBlack(_config.BgCustomHex),
            _ => Colors.Black
        };
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Color ParseHexOrBlack(string hex)
    {
        try
        {
            var converted = ColorConverter.ConvertFromString(hex.Trim());
            return converted is Color c ? c : Colors.Black;
        }
        catch
        {
            return Colors.Black;
        }
    }

    /// <summary>
    /// Up to MaxMonitors screens, primary first (then left-to-right) so capping the count can
    /// never leave the primary monitor uncovered and interactive.
    /// </summary>
    private List<MonitorInfo> SelectMonitors()
    {
        var all = Monitors.GetAll();
        if (all.Count == 0) all.Add(Monitors.Primary());
        var ordered = all.OrderByDescending(m => m.IsPrimary).ThenBy(m => m.X).ToList();
        int cap = Math.Clamp(_config.MaxMonitors, 1, 4);
        return ordered.Count <= cap ? ordered : ordered.GetRange(0, cap);
    }

    private async Task RunAsync()
    {
        try
        {
            _startTicks = Environment.TickCount64;
            foreach (var w in _windows) w.SetStatus("Retrieving Images...");

            // A transient fetch failure at startup must not be terminal — the saver may sit for
            // hours, so keep retrying with backoff until dismissed or the server answers.
            int attempt = 0;
            while (!_closing)
            {
                bool ok = await _pool!.InitializeAsync();
                Log.W($"Pool init ok={ok} attempt={attempt + 1}");
                if (ok) break;

                attempt++;
                int waitSeconds = attempt switch { 1 => 5, 2 => 15, _ => 60 };
                string reason = Truncate(_client?.LastError ?? "connection failed", 120);
                foreach (var w in _windows)
                    w.SetStatus($"Stash server unreachable ({reason}) — retrying in {waitSeconds}s...");
                await Task.Delay(waitSeconds * 1000);
                if (_closing) return;
                foreach (var w in _windows) w.SetStatus("Retrieving Images...");
            }
            if (_closing) return;

            await SetupAllWindowsAsync(honorMinSplash: true);
            ApplyOverlayState(); // show HUD + start perf sampler if debug overlay is on at launch

            // Background marker discovery (incremental across sessions) + display hotplug watch.
            if (_scanner is not null && _scanCts is not null)
                _ = _scanner.ScanAsync(_scanCts.Token);
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        }
        catch (Exception ex)
        {
            Log.W($"RunAsync faulted: {ex}");
            // Stop the splash spinners so a failure doesn't animate the GPU all session.
            foreach (var w in _windows)
                w.ShowError("Error: unexpected failure (see stash_saver.log)");
        }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    private async Task SetupAllWindowsAsync(bool honorMinSplash)
    {
        foreach (var window in _windows)
            await SetupWindowAsync(window, honorMinSplash);
    }

    private async Task SetupWindowAsync(MonitorWindow window, bool honorMinSplash)
    {
        // The canvas must be measured before we can plan a layout against its size.
        while (window.ImageLayer.ActualWidth <= 0 || window.ImageLayer.ActualHeight <= 0)
        {
            if (_closing) return;
            await Task.Delay(50);
        }

        int w = (int)window.ImageLayer.ActualWidth;   // DIP
        int h = (int)window.ImageLayer.ActualHeight;  // DIP
        var dpi = VisualTreeHelper.GetDpi(window);

        double scaleVariance = Math.Clamp(_config.ScaleVariancePercent / 100.0, 0.0, 0.9);
        double targetCoverage = _config.TargetCoveragePercent / 100.0;
        var planner = new LayoutPlanner(scaleVariance, targetCoverage);

        // Pack images at baseline size (+/- variance) until the screen reaches target coverage.
        var planned = planner.PlanToFill(w, h,
            () => _pool!.GetNext(),
            img => _pool!.Release(img.Id));

        Log.W($"window {w}x{h} dpi={dpi.DpiScaleX:0.00} -> {planned.Count} images");

        var slots = new List<ImageSlot>();
        for (int i = 0; i < planned.Count; i++)
        {
            var slot = new ImageSlot(i, window.ImageLayer, planner, _pool!, _images!, _config,
                                     dpi.DpiScaleX, dpi.DpiScaleY, w, h);
            slot.ApplyPlacement(planned[i].Placement);
            slot.SetOverlayVisible(_overlayVisible);
            slots.Add(slot);
            _imageSlots.Add(slot);
        }

        // Video slots for marker previews (they idle politely until the scanner verifies some).
        var videos = new List<VideoSlot>();
        if (_config.EnableMarkerVideos && _scanner is not null)
        {
            int videoCount = Math.Clamp(_config.MaxVideosPerMonitor, 0, 4);
            for (int k = 0; k < videoCount; k++)
            {
                int index = planned.Count + k; // planner indexes continue past the image slots
                var synthetic = new ImageData($"marker-slot:{index}", "", 640, 360);
                var placement = planner.Reposition(index, w, h, synthetic);
                if (placement is null) continue;
                planner.MarkProtected(index); // photos steer well clear of video rects
                var vslot = new VideoSlot(index, window.ImageLayer, planner, _images!, _config,
                                          () => _scanner.VerifiedSnapshot(), w, h);
                vslot.ApplyPlacement(placement.Value);
                videos.Add(vslot);
                _videoSlots.Add(vslot);
            }
        }

        // Honor a minimum splash time so it never flickers past on a fast start.
        if (honorMinSplash)
        {
            long elapsed = Environment.TickCount64 - _startTicks;
            if (elapsed < MinSplashMs)
                await Task.Delay((int)(MinSplashMs - elapsed));
        }

        window.FadeOutSplash();

        for (int i = 0; i < slots.Count; i++)
            slots[i].Start(planned[i].Image);
        foreach (var v in videos)
            v.Start();
    }

    private void ToggleOverlay()
    {
        _overlayVisible = !_overlayVisible;
        ApplyOverlayState();
    }

    /// <summary>Applies the current overlay/HUD visibility to all slots and windows, and starts
    /// or stops the perf sampler. Safe to call after each (re)build of the windows.</summary>
    private void ApplyOverlayState()
    {
        foreach (var s in _imageSlots)
            s.SetOverlayVisible(_overlayVisible);
        foreach (var w in _windows)
        {
            w.ShowHud(_overlayVisible);
            if (!_overlayVisible) w.SetHud("");
        }
        if (_overlayVisible) _perf.Start();
        else _perf.Stop();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        // May fire on a non-UI thread and fires repeatedly during a topology change — marshal
        // to the dispatcher and debounce before rebuilding.
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_closing) return;
            _displayChangeDebounce ??= CreateDebounce();
            _displayChangeDebounce.Stop();
            _displayChangeDebounce.Start();
        });
    }

    private DispatcherTimer CreateDebounce()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            if (_closing) return;
            var fresh = SelectMonitors();
            if (fresh.SequenceEqual(_currentMonitors)) return;

            Log.W($"Display topology changed: {_currentMonitors.Count} -> {fresh.Count} monitors; rebuilding");
            TeardownWindows();
            BuildWindows(startPipeline: false);
            await SetupAllWindowsAsync(honorMinSplash: false);
            ApplyOverlayState(); // re-apply HUD/overlay to the freshly built windows
        };
        return timer;
    }

    private void TeardownWindows()
    {
        foreach (var s in _imageSlots) s.Stop();
        foreach (var v in _videoSlots) v.Stop();
        _imageSlots.Clear();
        _videoSlots.Clear();
        foreach (var wnd in _windows.ToArray())
        {
            wnd.ExitRequested -= ExitAll;
            wnd.DebugToggleRequested -= ToggleOverlay;
            wnd.Close();
        }
        _windows.Clear();
    }

    private void ExitAll()
    {
        if (_closing) return;
        _closing = true;

        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _displayChangeDebounce?.Stop();
        _perf.Stop();
        _scanCts?.Cancel();

        foreach (var s in _imageSlots) s.Stop();
        foreach (var v in _videoSlots) v.Stop();
        foreach (var wnd in _windows.ToArray())
            wnd.Close();

        // ShutdownMode is OnExplicitShutdown (so hotplug rebuilds can close every window
        // without ending the app) — exit must therefore be explicit.
        Application.Current?.Shutdown();
    }
}
