using System;
using System.IO;

namespace StashScreensaver.Diagnostics;

/// <summary>Minimal append-only file logger for diagnosing the saver outside a console.</summary>
public static class Log
{
    private static readonly object Gate = new();
    public static readonly string Path =
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "stash_saver.log");

    public static void Reset()
    {
        try { File.WriteAllText(Path, $"--- session {DateTime.Now:HH:mm:ss} ---\n"); } catch { }
    }

    public static void W(string message)
    {
        try
        {
            lock (Gate)
                File.AppendAllText(Path, $"{DateTime.Now:HH:mm:ss.fff}  {message}\n");
        }
        catch { /* logging must never throw */ }
    }
}
