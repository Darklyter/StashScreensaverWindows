using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using StashScreensaver.Interop;

namespace StashScreensaver.Preview;

/// <summary>
/// Renders a static card into the tiny preview window Windows supplies via /p HWND. Per the
/// scope, live preview is intentionally out of scope; this just shows a branded placeholder
/// and exits when the settings dialog (the parent window) closes.
/// </summary>
public sealed class PreviewHost : IDisposable
{
    private readonly IntPtr _parent;
    private HwndSource? _source;
    private DispatcherTimer? _watchdog;

    public PreviewHost(IntPtr parent) => _parent = parent;

    public void Start()
    {
        if (_parent == IntPtr.Zero || !NativeMethods.IsWindow(_parent))
        {
            Application.Current.Shutdown();
            return;
        }

        NativeMethods.GetClientRect(_parent, out var rc);

        var p = new HwndSourceParameters("StashScreensaverPreview")
        {
            ParentWindow = _parent,
            WindowStyle = NativeMethods.WS_CHILD | NativeMethods.WS_VISIBLE,
            PositionX = 0,
            PositionY = 0,
            Width = Math.Max(1, rc.Width),
            Height = Math.Max(1, rc.Height),
        };
        _source = new HwndSource(p) { RootVisual = BuildCard() };

        // The preview host process must die when the settings dialog closes its preview window.
        _watchdog = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _watchdog.Tick += (_, _) =>
        {
            if (!NativeMethods.IsWindow(_parent))
                Application.Current.Shutdown();
        };
        _watchdog.Start();
    }

    private static Visual BuildCard()
    {
        var grid = new Grid { Background = Brushes.Black };
        grid.Children.Add(new TextBlock
        {
            Text = "Stash\nScreensaver",
            Foreground = Brushes.White,
            FontSize = 11,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        return grid;
    }

    public void Dispose()
    {
        _watchdog?.Stop();
        _source?.Dispose();
    }
}
