using System;

namespace StashScreensaver;

/// <summary>
/// Screensaver entry point. Windows invokes a .scr with one of:
///   /s            → run fullscreen
///   /c or /c:HWND → open the config dialog (also the no-arg default)
///   /p HWND       → render a preview into the given parent window handle
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var (mode, hwnd) = ScreensaverArgs.Parse(args);
        var app = new App();
        return mode switch
        {
            LaunchMode.Show    => app.RunScreensaver(),
            LaunchMode.Preview => app.RunPreview(hwnd),
            _                  => app.RunConfig(hwnd), // /c:HWND — own the Screen Saver dialog
        };
    }
}

internal enum LaunchMode { Config, Show, Preview }

internal static class ScreensaverArgs
{
    public static (LaunchMode mode, IntPtr hwnd) Parse(string[] args)
    {
        if (args.Length == 0) return (LaunchMode.Config, IntPtr.Zero);

        // The flag may carry an inline handle as "/c:12345" or "/p:12345".
        string raw = args[0].Trim();
        string flag = raw;
        string? inlineVal = null;
        int colon = raw.IndexOf(':');
        if (colon >= 0)
        {
            flag = raw[..colon];
            inlineVal = raw[(colon + 1)..];
        }

        switch (flag.ToLowerInvariant())
        {
            case "/s":
                return (LaunchMode.Show, IntPtr.Zero);

            case "/p":
                var h = ParseHwnd(inlineVal) ?? (args.Length > 1 ? ParseHwnd(args[1]) : null);
                return (LaunchMode.Preview, h ?? IntPtr.Zero);

            case "/c":
                // Windows passes the Screen Saver dialog's handle as "/c:HWND".
                return (LaunchMode.Config, ParseHwnd(inlineVal) ?? IntPtr.Zero);

            default:
                return (LaunchMode.Config, IntPtr.Zero);
        }
    }

    private static IntPtr? ParseHwnd(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        return long.TryParse(s.Trim(), out var v) ? new IntPtr(v) : null;
    }
}
