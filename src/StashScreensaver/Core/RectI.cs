using System;

namespace StashScreensaver.Core;

/// <summary>
/// Integer rectangle (left, top, right, bottom) — the layout-math counterpart of android.Rect.
/// </summary>
public readonly struct RectI
{
    public readonly int Left;
    public readonly int Top;
    public readonly int Right;
    public readonly int Bottom;

    public RectI(int left, int top, int right, int bottom)
    {
        Left = left;
        Top = top;
        Right = right;
        Bottom = bottom;
    }

    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public long Area => (long)Width * Height;

    /// <summary>True if the two rectangles overlap (touching edges do not count).</summary>
    public static bool Intersects(in RectI a, in RectI b) =>
        a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    /// <summary>Area of the overlap between two rectangles (0 if they do not overlap).</summary>
    public static long IntersectArea(in RectI a, in RectI b)
    {
        int l = Math.Max(a.Left, b.Left);
        int t = Math.Max(a.Top, b.Top);
        int r = Math.Min(a.Right, b.Right);
        int btm = Math.Min(a.Bottom, b.Bottom);
        if (r <= l || btm <= t) return 0;
        return (long)(r - l) * (btm - t);
    }

    /// <summary>Returns a copy grown by (dx, dy) on every side.</summary>
    public RectI Inflate(int dx, int dy) => new(Left - dx, Top - dy, Right + dx, Bottom + dy);

    public override string ToString() => $"[{Left},{Top} {Width}x{Height}]";
}
