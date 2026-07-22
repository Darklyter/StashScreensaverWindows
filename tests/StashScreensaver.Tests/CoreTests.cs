using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StashScreensaver.Config;
using StashScreensaver.Core;

namespace StashScreensaver.Tests;

[TestClass]
public class RectITests
{
    [TestMethod]
    public void IntersectArea_Overlapping() =>
        Assert.AreEqual(25L, RectI.IntersectArea(new RectI(0, 0, 10, 10), new RectI(5, 5, 15, 15)));

    [TestMethod]
    public void IntersectArea_Disjoint_IsZero() =>
        Assert.AreEqual(0L, RectI.IntersectArea(new RectI(0, 0, 10, 10), new RectI(20, 20, 30, 30)));

    [TestMethod]
    public void Intersects_TouchingEdges_DoNotCount() =>
        Assert.IsFalse(RectI.Intersects(new RectI(0, 0, 10, 10), new RectI(10, 0, 20, 10)));

    [TestMethod]
    public void Inflate_GrowsAllSides()
    {
        var r = new RectI(10, 10, 20, 20).Inflate(2, 3);
        Assert.AreEqual(8, r.Left);
        Assert.AreEqual(7, r.Top);
        Assert.AreEqual(22, r.Right);
        Assert.AreEqual(23, r.Bottom);
    }
}

[TestClass]
public class LayoutPlannerTests
{
    private const int W = 3840, H = 2160;

    private static Func<ImageData?> Feed(params ImageData[] images)
    {
        var queue = new Queue<ImageData>(images.Concat(Enumerable.Repeat(images, 50).SelectMany(x => x)));
        return () => queue.Count > 0 ? queue.Dequeue() : null;
    }

    private static ImageData Img(string id, int w, int h) => new(id, "u", w, h);

    [TestMethod]
    public void PlanToFill_PlacementsWithinBounds_AndTiltInRange()
    {
        for (int seed = 0; seed < 20; seed++)
        {
            var planner = new LayoutPlanner(0.2, 0.75, new Random(seed));
            var planned = planner.PlanToFill(W, H,
                Feed(Img("a", 1706, 2560), Img("b", 2048, 1361), Img("c", 1080, 1080)),
                _ => { });

            Assert.IsTrue(planned.Count > 0, $"seed {seed}: nothing placed");
            foreach (var p in planned)
            {
                Assert.IsTrue(p.Placement.Rect.Left >= 0 && p.Placement.Rect.Top >= 0
                    && p.Placement.Rect.Right <= W && p.Placement.Rect.Bottom <= H,
                    $"seed {seed}: {p.Placement.Rect} out of bounds");
                Assert.IsTrue(Math.Abs(p.Placement.RotationDegrees) <= 8.0);
            }
        }
    }

    [TestMethod]
    public void PlanToFill_EmergentCount_FillsTowardTarget()
    {
        var planner = new LayoutPlanner(0.2, 0.75, new Random(42));
        var planned = planner.PlanToFill(W, H, Feed(Img("p", 1361, 2048)), _ => { });
        // Baseline ~11% of screen per image at 75% coverage → expect a healthy multi-image fill.
        Assert.IsTrue(planned.Count >= 5, $"expected >=5 images, got {planned.Count}");
    }

    [TestMethod]
    public void PlanToFill_MajorOverlapIsBounded()
    {
        var planner = new LayoutPlanner(0.2, 0.75, new Random(7));
        var planned = planner.PlanToFill(W, H, Feed(Img("p", 1361, 2048)), _ => { });
        foreach (var a in planned)
        {
            long area = a.Placement.Rect.Area;
            long overlap = planned.Where(b => b.Placement.Index != a.Placement.Index)
                                  .Sum(b => RectI.IntersectArea(a.Placement.Rect, b.Placement.Rect));
            // Each image was admitted with ≤20% of its own area overlapped at placement time;
            // later additions can add some more, so assert a generous systemic bound.
            Assert.IsTrue(overlap <= area, $"image {a.Image.Id} fully buried (overlap {overlap} of {area})");
        }
    }

    [TestMethod]
    public void SizeFor_Panorama_IsClampedToScreenWidth()
    {
        var planner = new LayoutPlanner(0.2, 0.75, new Random(3));
        var planned = planner.PlanToFill(1080, 1920, Feed(Img("wide", 6000, 400)), _ => { });
        foreach (var p in planned)
            Assert.IsTrue(p.Placement.Rect.Width <= 1080, $"panorama exceeds screen: {p.Placement.Rect}");
    }

    [TestMethod]
    public void PlanToFill_DegenerateDimensions_TerminatesAndUsesFallbackRatio()
    {
        // Width=0 records previously spun forever; the aspect guard + failure counter fix that.
        var planner = new LayoutPlanner(0.2, 0.75, new Random(5));
        var planned = planner.PlanToFill(W, H, Feed(Img("z", 0, 2048)), _ => { });
        Assert.IsTrue(planned.Count > 0); // fallback ratio makes them placeable
    }

    [TestMethod]
    public void Reposition_StaysInBounds_TiltWithin12()
    {
        var planner = new LayoutPlanner(0.2, 0.75, new Random(11));
        planner.PlanToFill(W, H, Feed(Img("a", 1706, 2560)), _ => { });
        for (int i = 0; i < 40; i++)
        {
            var p = planner.Reposition(0, W, H, Img("x", 1361, 2048));
            Assert.IsNotNull(p);
            Assert.IsTrue(p!.Value.Rect.Left >= 0 && p.Value.Rect.Top >= 0
                && p.Value.Rect.Right <= W && p.Value.Rect.Bottom <= H);
            Assert.IsTrue(Math.Abs(p.Value.RotationDegrees) <= 12.0);
        }
    }

    [TestMethod]
    public void SameSeed_ReproducesIdenticalLayout()
    {
        List<PlannedImage> Run(int seed) =>
            new LayoutPlanner(0.2, 0.75, new Random(seed))
                .PlanToFill(W, H, Feed(Img("a", 1706, 2560), Img("b", 2048, 1361)), _ => { });

        var one = Run(99);
        var two = Run(99);
        Assert.AreEqual(one.Count, two.Count);
        for (int i = 0; i < one.Count; i++)
        {
            Assert.AreEqual(one[i].Placement.Rect.ToString(), two[i].Placement.Rect.ToString());
            Assert.AreEqual(one[i].Placement.RotationDegrees, two[i].Placement.RotationDegrees, 1e-9);
        }
    }
}

[TestClass]
public class ImagePoolTests
{
    private static List<ImageData> Batch(int start, int count) =>
        Enumerable.Range(start, count).Select(i => new ImageData(i.ToString(), "u", 100, 150)).ToList();

    [TestMethod]
    public async Task GetNext_NeverHandsOutDuplicateOnScreenIds()
    {
        var pool = new ImagePool(5, () => Task.FromResult(Batch(0, 30)));
        Assert.IsTrue(await pool.InitializeAsync());

        var seen = new HashSet<string>();
        for (int i = 0; i < 20; i++)
        {
            var img = pool.GetNext();
            Assert.IsNotNull(img);
            Assert.IsTrue(seen.Add(img!.Id), $"duplicate on-screen id {img.Id}");
        }
    }

    [TestMethod]
    public async Task Release_MakesIdAvailableAgain()
    {
        var pool = new ImagePool(2, () => Task.FromResult(Batch(0, 3)));
        await pool.InitializeAsync();

        var a = pool.GetNext()!;
        var b = pool.GetNext()!;
        var c = pool.GetNext()!;
        Assert.IsNull(pool.GetNext()); // all three on screen

        pool.Release(b.Id);
        var again = pool.GetNext();
        Assert.IsNotNull(again);
        Assert.AreEqual(b.Id, again!.Id);
    }

    [TestMethod]
    public async Task EmptyServer_InitializeReturnsFalse()
    {
        var pool = new ImagePool(5, () => Task.FromResult(new List<ImageData>()));
        Assert.IsFalse(await pool.InitializeAsync());
        Assert.IsNull(pool.GetNext());
    }
}

[TestClass]
public class AppConfigTests
{
    [DataTestMethod]
    [DataRow("http://192.168.1.71/", "192.168.1.71")]
    [DataRow("https://myhost/", "myhost")]
    [DataRow("192.168.1.71:9999", "192.168.1.71")]
    [DataRow("fe80::1234:5678", "[fe80::1234:5678]")]
    [DataRow("[fe80::1]", "[fe80::1]")]
    [DataRow("  192.168.1.71  ", "192.168.1.71")]
    [DataRow("myhost", "myhost")]
    public void NormalizeAddress_Cases(string input, string expected) =>
        Assert.AreEqual(expected, AppConfig.NormalizeAddress(input));
}

[TestClass]
public class StashClientQueryTests
{
    [TestMethod]
    public void CriterionFragment_Tag_IncludesUserExclusions()
    {
        var cfg = new AppConfig { ExcludedTags = "55, 77" };
        var frag = StashClient.CriterionFragment(cfg, new WeightedCriterion { Type = CriterionType.Tag, Id = 582 });
        StringAssert.Contains(frag, "value: [582]");
        StringAssert.Contains(frag, "excludes: [55,77]");
    }

    [TestMethod]
    public void CriterionFragment_Performer_GalleryLevel_WhenGalleryMetadata()
    {
        var cfg = new AppConfig { UseGalleryMetadata = true, ExcludedTags = "55" };
        var frag = StashClient.CriterionFragment(cfg, new WeightedCriterion { Type = CriterionType.Performer, Id = 176 });
        StringAssert.Contains(frag, "galleries_filter");
        StringAssert.Contains(frag, "performers: { modifier: INCLUDES, value: [176] }");
        StringAssert.Contains(frag, "EXCLUDES, value: [55]");
    }

    [TestMethod]
    public void CriterionFragment_Performer_ImageLevel_WhenNotGalleryMetadata()
    {
        var cfg = new AppConfig { UseGalleryMetadata = false };
        var frag = StashClient.CriterionFragment(cfg, new WeightedCriterion { Type = CriterionType.Performer, Id = 176 });
        StringAssert.Contains(frag, "performers: { modifier: INCLUDES, value: [176] }");
        Assert.IsFalse(frag.Contains("galleries_filter"), "no exclusions configured → no gallery filter needed");
    }

    [TestMethod]
    public void CriterionFragment_Studio_HonorsChildDepthAndExclusions()
    {
        var cfg = new AppConfig { IncludeChildStudios = true, ExcludedTags = "9" };
        var frag = StashClient.CriterionFragment(cfg, new WeightedCriterion { Type = CriterionType.Studio, Id = 107 });
        StringAssert.Contains(frag, "studios: { modifier: INCLUDES, value: [107], depth: 99 }");
        StringAssert.Contains(frag, "EXCLUDES, value: [9]");
    }
}
