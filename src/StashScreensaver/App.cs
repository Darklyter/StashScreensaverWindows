using System;
using System.Threading;
using System.Windows;
using StashScreensaver.Presentation;
using StashScreensaver.Preview;
using StashScreensaver.Settings;

namespace StashScreensaver;

/// <summary>
/// Code-only WPF Application (no App.xaml, so we own Main via Program). Each Run* method
/// sets up one launch mode and starts the dispatcher loop.
/// </summary>
public class App : Application
{
    private ScreensaverController? _controller;
    private PreviewHost? _preview;
    private Mutex? _instanceMutex; // held for the process lifetime

    public int RunScreensaver()
    {
        // Single-instance guard: a manual "Preview Full Screen" run doesn't reset the Windows
        // idle timer, so the system can launch a second /s over it — two stacked topmost
        // instances where Esc only dismisses the hidden one. First instance wins.
        _instanceMutex = new Mutex(true, @"Local\StashScreensaver.ShowMode", out bool createdNew);
        if (!createdNew) return 0;

        // Explicit shutdown: display-hotplug rebuilds close and recreate every window, which
        // OnLastWindowClose would misread as "exit". The controller calls Shutdown() on input.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _controller = new ScreensaverController();
        _controller.Start();
        return Run();
    }

    public int RunConfig(IntPtr ownerHwnd)
    {
        ShutdownMode = ShutdownMode.OnLastWindowClose;
        return Run(new ConfigWindow(ownerHwnd));
    }

    public int RunPreview(IntPtr parent)
    {
        // No WPF Window is added to the app, so exit is explicit (when the parent goes away).
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _preview = new PreviewHost(parent);
        _preview.Start();
        int code = Run();
        _preview.Dispose();
        return code;
    }
}
