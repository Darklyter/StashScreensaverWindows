using System;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Threading;

namespace StashScreensaver.Diagnostics;

/// <summary>
/// Samples this process's CPU, render frame rate, and memory once per second and raises a
/// formatted line for the on-screen HUD. CPU is reported system-wide (normalized by logical
/// core count) plus the equivalent whole-core load; FPS counts WPF composition frames, which
/// reveals UI-thread strain (a healthy saver holds the monitor refresh rate). Only runs while
/// the HUD is visible — the per-frame hook is removed when stopped.
/// </summary>
public sealed class PerfMonitor
{
    private readonly Process _proc = Process.GetCurrentProcess();
    private readonly int _cores = Math.Max(1, Environment.ProcessorCount);

    private DispatcherTimer? _timer;
    private TimeSpan _lastCpu;
    private DateTime _lastTime;
    private int _frameCount;
    private bool _running;

    /// <summary>Raised on the UI thread ~1×/second with the formatted HUD line.</summary>
    public event Action<string>? Updated;

    public void Start()
    {
        if (_running) return;
        _running = true;

        _proc.Refresh();
        _lastCpu = _proc.TotalProcessorTime;
        _lastTime = DateTime.UtcNow;
        _frameCount = 0;

        CompositionTarget.Rendering += OnRendering;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += OnTick;
        _timer.Start();
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnRendering;
        _timer?.Stop();
        _timer = null;
    }

    private void OnRendering(object? sender, EventArgs e) => _frameCount++;

    private void OnTick(object? sender, EventArgs e)
    {
        _proc.Refresh();
        var now = DateTime.UtcNow;
        var cpu = _proc.TotalProcessorTime;

        double wall = (now - _lastTime).TotalSeconds;
        double coreFraction = wall > 0 ? (cpu - _lastCpu).TotalSeconds / wall : 0; // whole cores used
        double systemPct = coreFraction / _cores * 100.0;
        int fps = wall > 0 ? (int)Math.Round(_frameCount / wall) : 0;
        long memMB = _proc.WorkingSet64 / (1024 * 1024);

        _lastCpu = cpu;
        _lastTime = now;
        _frameCount = 0;

        Updated?.Invoke($"CPU {systemPct:0.0}% ({coreFraction:0.0} cores)   {fps} fps   {memMB} MB");
    }
}
