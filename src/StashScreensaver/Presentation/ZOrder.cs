using System.Windows;
using System.Windows.Controls;

namespace StashScreensaver.Presentation;

/// <summary>
/// One monotonic z-index shared by every slot type (all slots run on the one UI thread), so
/// whichever slot most recently showed new content draws in front of anything it overlaps —
/// image and video slots compete on equal footing instead of images always burying videos.
/// </summary>
internal static class ZOrder
{
    private static int _top;
    public static void BringToFront(UIElement element) => Panel.SetZIndex(element, ++_top);
}
