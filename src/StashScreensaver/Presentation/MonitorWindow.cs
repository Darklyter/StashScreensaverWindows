using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using StashScreensaver.Interop;

namespace StashScreensaver.Presentation;

/// <summary>
/// One borderless, top-most, fullscreen window covering a single monitor: a Canvas image layer
/// under a splash/loading overlay. Positioned by physical pixels and exits on real input.
/// </summary>
public class MonitorWindow : Window
{
    private const double MouseMoveThreshold = 10; // px; ignores the spurious launch-time move
    private const int SplashFadeMs = 1500;

    private readonly MonitorInfo _physicalBounds;
    private readonly Grid _root = new();
    private readonly Grid _splash;
    private readonly TextBlock _status;
    private readonly ProgressBar _spinner;
    private Point? _firstMouse;

    /// <summary>Raised when the user dismisses the screensaver from this window.</summary>
    public event Action? ExitRequested;

    /// <summary>Raised when the user presses D (the one key that doesn't exit) to toggle the metadata overlay.</summary>
    public event Action? DebugToggleRequested;

    /// <summary>Absolute-positioned layer that holds the image slots.</summary>
    public Canvas ImageLayer { get; } = new();

    private readonly Border _hud;
    private readonly TextBlock _hudText;

    public MonitorWindow(MonitorInfo physicalBounds, Brush? background = null)
    {
        _physicalBounds = physicalBounds;

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = background ?? Brushes.Black; // honors the configured background color
        Cursor = Cursors.None;

        _spinner = new ProgressBar
        {
            IsIndeterminate = true,
            Width = 240,
            Height = 5,
            Margin = new Thickness(0, 0, 0, 26),
            Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)),
            Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2A)),
            BorderThickness = new Thickness(0)
        };

        _status = new TextBlock
        {
            Text = "Loading images, please wait",
            Foreground = Brushes.White,
            FontSize = 26,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 2, Opacity = 0.8, Color = Colors.Black }
        };

        var panel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(_spinner);
        panel.Children.Add(_status);

        _splash = new Grid { Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x0A, 0x0A)) };
        _splash.Children.Add(panel);

        // Live performance HUD (bottom-left), toggled with the metadata overlay via the D key.
        _hudText = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(0x8C, 0xE2, 0x8C)),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13
        };
        _hud = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)),
            Padding = new Thickness(8, 4, 8, 4),
            Margin = new Thickness(14),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Visibility = Visibility.Collapsed,
            Child = _hudText
        };

        _root.Children.Add(ImageLayer);
        _root.Children.Add(_hud);
        _root.Children.Add(_splash);
        Content = _root;

        MouseMove += OnMouseMove;
        MouseDown  += (_, _) => RequestExit();
        MouseWheel += (_, _) => RequestExit();
        KeyDown += (_, e) =>
        {
            // D toggles the metadata overlay live; every other key dismisses the saver.
            if (e.Key == System.Windows.Input.Key.D) DebugToggleRequested?.Invoke();
            else RequestExit();
        };
    }

    public void SetStatus(string text) => Dispatcher.Invoke(() => _status.Text = text);

    /// <summary>Shows/hides the live performance HUD.</summary>
    public void ShowHud(bool visible) => _hud.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Updates the HUD readout text.</summary>
    public void SetHud(string text) => _hudText.Text = text;

    /// <summary>Shows a terminal error on the splash (stops the spinner, keeps the overlay up).</summary>
    public void ShowError(string text) => Dispatcher.Invoke(() =>
    {
        _spinner.IsIndeterminate = false;
        _spinner.Visibility = Visibility.Collapsed;
        _status.Text = text;
    });

    /// <summary>Fades the splash away to reveal the collage.</summary>
    public void FadeOutSplash()
    {
        var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(SplashFadeMs));
        anim.Completed += (_, _) =>
        {
            _splash.Visibility = Visibility.Collapsed;
            _spinner.IsIndeterminate = false; // release the animation timer
        };
        _splash.BeginAnimation(UIElement.OpacityProperty, anim);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyPhysicalBounds();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        // Under PerMonitorV2, moving the HWND onto a different-DPI monitor makes WPF resize the
        // window to the OS-suggested rect, which breaks exact fullscreen coverage on mixed-DPI
        // setups. Re-assert the physical monitor bounds after WPF's default handling runs.
        Dispatcher.BeginInvoke(ApplyPhysicalBounds, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Positions by physical pixels (monitor bounds) via Win32, sidestepping WPF DIP scaling so
    /// the window lands exactly on its monitor regardless of that monitor's DPI.
    /// </summary>
    private void ApplyPhysicalBounds()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        NativeMethods.SetWindowPos(
            hwnd, NativeMethods.HWND_TOPMOST,
            _physicalBounds.X, _physicalBounds.Y,
            _physicalBounds.Width, _physicalBounds.Height,
            NativeMethods.SWP_SHOWWINDOW);
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_firstMouse is null) { _firstMouse = p; return; }

        var dx = Math.Abs(_firstMouse.Value.X - p.X);
        var dy = Math.Abs(_firstMouse.Value.Y - p.Y);
        if (dx > MouseMoveThreshold || dy > MouseMoveThreshold)
            RequestExit();
    }

    private void RequestExit() => ExitRequested?.Invoke();
}
