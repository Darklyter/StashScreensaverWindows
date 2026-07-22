using System;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace StashScreensaver.Core;

/// <summary>
/// Hand-rolled border-color extractor (the androidx.palette replacement). Downscales the image
/// to a small grid and picks a vibrant accent (high saturation × brightness), falling back to
/// the average color when nothing colorful stands out. "Close is good enough" per the scope.
/// </summary>
public static class PaletteExtractor
{
    private const int SampleSize = 24;

    public static Color BorderColor(BitmapSource source)
    {
        try
        {
            return Extract(source);
        }
        catch
        {
            return Colors.LightGray; // matches Android's getDominantColor(Color.LTGRAY) fallback
        }
    }

    private static Color Extract(BitmapSource source)
    {
        double sx = (double)SampleSize / Math.Max(1, source.PixelWidth);
        double sy = (double)SampleSize / Math.Max(1, source.PixelHeight);
        var scaled = new TransformedBitmap(source, new ScaleTransform(sx, sy));
        var bgra = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);

        int w = bgra.PixelWidth, h = bgra.PixelHeight;
        int stride = w * 4;
        var px = new byte[h * stride];
        bgra.CopyPixels(px, stride, 0);

        long sumR = 0, sumG = 0, sumB = 0, count = 0;
        double bestScore = 0;
        Color bestAccent = default;
        bool haveAccent = false;

        for (int i = 0; i < px.Length; i += 4)
        {
            byte b = px[i], g = px[i + 1], r = px[i + 2], a = px[i + 3];
            if (a < 16) continue; // ignore transparent

            sumR += r; sumG += g; sumB += b; count++;

            GetSatVal(r, g, b, out double sat, out double val);
            double score = sat * val;
            if (val > 0.2 && sat > 0.25 && score > bestScore)
            {
                bestScore = score;
                bestAccent = Color.FromRgb(r, g, b);
                haveAccent = true;
            }
        }

        if (haveAccent) return bestAccent;
        if (count == 0) return Colors.LightGray;

        return Color.FromRgb((byte)(sumR / count), (byte)(sumG / count), (byte)(sumB / count));
    }

    private static void GetSatVal(byte r, byte g, byte b, out double sat, out double val)
    {
        int max = Math.Max(r, Math.Max(g, b));
        int min = Math.Min(r, Math.Min(g, b));
        val = max / 255.0;
        sat = max == 0 ? 0 : (double)(max - min) / max;
    }
}
