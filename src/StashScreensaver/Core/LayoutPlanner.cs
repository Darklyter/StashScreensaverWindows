using System;
using System.Collections.Generic;

namespace StashScreensaver.Core;

/// <summary>A computed slot placement: where to put the image and how far to tilt it.</summary>
public readonly record struct Placement(int Index, RectI Rect, double RotationDegrees);

/// <summary>An image chosen for a slot during the initial fill, with its placement.</summary>
public readonly record struct PlannedImage(Placement Placement, ImageData Image);

/// <summary>
/// Scatter layout. Unlike the Android app (fixed image count), this packs images at a fixed
/// baseline size (with ±scale variance) until the screen reaches a target coverage — so the
/// number of images is emergent per monitor, driven by each picture's real aspect/orientation.
///
/// One instance per monitor; holds that monitor's current slot rectangles.
/// </summary>
public sealed class LayoutPlanner
{
    // Baseline on-screen size per image, as a fraction of screen area. Tuned to match the
    // app's existing look; the fill loop then adds images until TargetCoverage is reached.
    private const double BaselineAreaFraction = 0.11;

    private const double MajorOverlapFraction = 0.20; // max overlap allowed vs the new image's area
    private const int MaxSlots = 24;                  // safety cap per monitor
    private const int MaxConsecutiveFailures = 40;    // screen considered full after this many misses
    private const int MinImageHeight = 200;
    private const int PlacementAttempts = 250;
    private const int RepositionAttempts = 150;
    private const double OverlapPenalty = 30.0;
    private const double InitialTiltDegrees = 8.0;
    private const double RepositionTiltDegrees = 12.0;
    private const double DefaultRatio = 0.66;

    private const double ProtectedOverlapMultiplier = 12.0; // extra penalty vs protected (video) rects

    private readonly double _scaleVariance; // e.g. 0.20 => scale factor in [0.80, 1.20]
    private readonly double _targetCoverage; // fraction of the screen to fill, e.g. 0.75
    private readonly Random _rng;
    private readonly Dictionary<int, RectI> _rects = new();
    private readonly HashSet<int> _protected = new();

    public LayoutPlanner(double scaleVariance, double targetCoverage = 0.75, Random? random = null)
    {
        _scaleVariance = Math.Clamp(scaleVariance, 0.0, 0.9);
        _targetCoverage = Math.Clamp(targetCoverage, 0.1, 0.95);
        _rng = random ?? Random.Shared;
    }

    public IReadOnlyDictionary<int, RectI> CurrentRects => _rects;
    public RectI? Current(int index) => _rects.TryGetValue(index, out var r) ? r : null;

    /// <summary>
    /// Marks a slot's rect as protected: other slots' reposition scoring treats overlap with it
    /// far more severely (video slots use this so photos don't pile on top of them).
    /// </summary>
    public void MarkProtected(int index) => _protected.Add(index);

    /// <summary>
    /// Pulls images from <paramref name="nextImage"/> and packs them at baseline size (±variance)
    /// until ~<see cref="TargetCoverage"/> of the screen is covered without major overlap. Returns
    /// one <see cref="PlannedImage"/> per placed slot. Images that cannot be placed are handed to
    /// <paramref name="discard"/> (so the caller can release them back to the pool's dedup set).
    /// </summary>
    public List<PlannedImage> PlanToFill(int screenW, int screenH,
        Func<ImageData?> nextImage, Action<ImageData> discard)
    {
        _rects.Clear();
        var result = new List<PlannedImage>();
        if (screenW <= 0 || screenH <= 0) return result;

        long screenArea = (long)screenW * screenH;
        long targetArea = (long)(screenArea * _targetCoverage);
        long coveredArea = 0;
        int consecutiveFailures = 0;
        int index = 0;

        while (coveredArea < targetArea
               && result.Count < MaxSlots
               && consecutiveFailures < MaxConsecutiveFailures)
        {
            var img = nextImage();
            if (img is null) break;

            var (w, h) = SizeFor(img, screenArea, screenW, screenH);
            if (w <= 0 || h <= 0)
            {
                discard(img);
                consecutiveFailures++; // must advance a loop-exit guard, or degenerate sizes spin forever
                continue;
            }

            long imgArea = (long)w * h;
            long allowedOverlap = (long)(imgArea * MajorOverlapFraction);

            RectI? chosen = PlaceBest(w, h, screenW, screenH, allowedOverlap, out long overlap);
            if (chosen is null)
            {
                discard(img);            // couldn't fit acceptably — return it to the pool
                consecutiveFailures++;
                continue;
            }

            _rects[index] = chosen.Value;
            result.Add(new PlannedImage(new Placement(index, chosen.Value, RandomTilt(InitialTiltDegrees)), img));
            coveredArea += imgArea - overlap; // union approximation
            index++;
            consecutiveFailures = 0;
        }

        return result;
    }

    /// <summary>
    /// Relocates one slot to a fresh, well-scoring spot (area minus overlap penalty), sized at
    /// baseline ±variance, with ±12° tilt. Keeps the emergent slot count unchanged.
    /// </summary>
    public Placement? Reposition(int index, int screenW, int screenH, ImageData image)
    {
        if (screenW <= 0 || screenH <= 0) return null;
        long screenArea = (long)screenW * screenH;

        double bestScore = double.NegativeInfinity;
        RectI? best = null;
        double bestRot = 0;

        for (int attempt = 0; attempt < RepositionAttempts; attempt++)
        {
            var (w, h) = SizeFor(image, screenArea, screenW, screenH);
            if (w <= 0 || h <= 0) continue;

            var candidate = RandomRect(w, h, screenW, screenH);

            double weightedOverlap = 0;
            foreach (var kv in _rects)
            {
                if (kv.Key == index) continue;
                long area = RectI.IntersectArea(candidate, kv.Value);
                weightedOverlap += _protected.Contains(kv.Key) ? area * ProtectedOverlapMultiplier : area;
            }

            double score = (double)w * h - weightedOverlap * OverlapPenalty;
            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
                bestRot = RandomTilt(RepositionTiltDegrees);
            }
        }

        if (best is RectI r)
        {
            _rects[index] = r;
            return new Placement(index, r, bestRot);
        }
        return null;
    }

    /// <summary>Baseline-area sizing for an image, jittered by the configured scale variance.</summary>
    private (int w, int h) SizeFor(ImageData image, long screenArea, int screenW, int screenH)
    {
        double ratio = AspectRatio(image);
        double baseH = Math.Sqrt(BaselineAreaFraction * screenArea / ratio);
        double factor = 1.0 + (_rng.NextDouble() * 2 - 1) * _scaleVariance; // [1-v, 1+v]
        int h = Math.Clamp((int)(baseH * factor), MinImageHeight, (int)(screenH * 0.95));
        int w = (int)(h * ratio);

        // Wide images (panoramas) can exceed the screen width, which would silently pin them at
        // left=0 with the right edge cropped off-screen; rescale to fit instead.
        int maxW = (int)(screenW * 0.95);
        if (w > maxW)
        {
            w = maxW;
            h = Math.Max(1, (int)(w / ratio));
        }
        return (w, h);
    }

    /// <summary>
    /// Tries many random positions and returns the one with the LEAST overlap (which naturally
    /// steers new images into empty regions, filling gaps and the screen edges). Returns null if
    /// even the best position overlaps more than <paramref name="allowedOverlap"/>.
    /// </summary>
    private RectI? PlaceBest(int w, int h, int screenW, int screenH, long allowedOverlap, out long overlap)
    {
        long bestOverlap = long.MaxValue;
        RectI bestRect = default;

        for (int attempt = 0; attempt < PlacementAttempts; attempt++)
        {
            var candidate = RandomRect(w, h, screenW, screenH);
            long ov = 0;
            foreach (var r in _rects.Values)
            {
                ov += RectI.IntersectArea(candidate, r);
                if (ov >= bestOverlap) break; // can't beat current best
            }
            if (ov < bestOverlap)
            {
                bestOverlap = ov;
                bestRect = candidate;
                if (ov == 0) break; // perfect gap found
            }
        }

        if (bestOverlap <= allowedOverlap)
        {
            overlap = bestOverlap;
            return bestRect;
        }
        overlap = 0;
        return null;
    }

    private RectI RandomRect(int w, int h, int screenW, int screenH)
    {
        // +1: Next's upper bound is exclusive; without it an image can never sit flush against
        // the right/bottom screen edge.
        int left = _rng.Next(0, Math.Max(1, screenW - w + 1));
        int top = _rng.Next(0, Math.Max(1, screenH - h + 1));
        return new RectI(left, top, left + w, top + h);
    }

    private static double AspectRatio(ImageData? img) =>
        img is { Width: > 0, Height: > 0 } ? (double)img.Width / img.Height : DefaultRatio;

    private double RandomTilt(double maxDegrees) => _rng.NextDouble() * (maxDegrees * 2) - maxDegrees;
}
