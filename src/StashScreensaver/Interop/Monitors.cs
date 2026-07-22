using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace StashScreensaver.Interop;

/// <summary>A single display's physical-pixel bounds.</summary>
public readonly record struct MonitorInfo(int X, int Y, int Width, int Height, bool IsPrimary);

/// <summary>Enumerates connected monitors via Win32 (no WinForms dependency).</summary>
public static class Monitors
{
    public static List<MonitorInfo> GetAll()
    {
        var result = new List<MonitorInfo>();

        // Delegate kept on the stack for the duration of the synchronous enum call.
        NativeMethods.MonitorEnumProc callback = (IntPtr hMonitor, IntPtr _, ref NativeMethods.RECT _, IntPtr _) =>
        {
            var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            if (NativeMethods.GetMonitorInfo(hMonitor, ref mi))
            {
                var r = mi.rcMonitor;
                bool primary = (mi.dwFlags & NativeMethods.MONITORINFOF_PRIMARY) != 0;
                result.Add(new MonitorInfo(r.Left, r.Top, r.Width, r.Height, primary));
            }
            return true; // continue enumeration
        };

        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        return result;
    }

    public static MonitorInfo Primary()
    {
        var all = GetAll();
        foreach (var m in all)
            if (m.IsPrimary) return m;
        return all.Count > 0 ? all[0] : new MonitorInfo(0, 0, 1920, 1080, true);
    }
}
