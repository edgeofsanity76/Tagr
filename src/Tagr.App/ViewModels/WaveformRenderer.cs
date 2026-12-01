using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Tagr.Core.Audio;

namespace Tagr.App.ViewModels;

/// <summary>
/// Draws a song's waveform as three smooth, layered bands mirrored around the centre: deep blue for the lows (the full
/// loudness), cyan for the mids and white for the highs on top, with anti-aliased edges and a soft vertical gradient.
/// Heights are scaled to the song's own loudness, so a loud master isn't a solid block. Images are drawn once and kept.
/// </summary>
public static class WaveformRenderer
{
    /// <summary>Columns kept per song for drawing overviews (from the 150-per-second colour waveform).</summary>
    public const int OverviewColumns = 1200;

    /// <summary>Screen pixels per layout pixel (set by the main window), so small waveforms stay crisp on high-DPI screens.</summary>
    public static double Scale { get; set; } = 1;

    private static readonly (byte R, byte G, byte B) LowColour = (37, 84, 235), LowEdge = (24, 44, 150);
    private static readonly (byte R, byte G, byte B) MidColour = (34, 211, 238), MidEdge = (14, 140, 190);
    private static readonly (byte R, byte G, byte B) HighColour = (248, 250, 255), HighEdge = (190, 215, 255);

    /// <summary>Squeezes the colour waveform into <see cref="OverviewColumns"/> columns: max height, average colours.</summary>
    public static ushort[] Overview(TrackAnalysis a)
    {
        var src = a.ColorDetail;
        var result = new ushort[OverviewColumns];
        if (src.Length == 0) return result;
        for (var c = 0; c < OverviewColumns; c++)
        {
            int from = c * src.Length / OverviewColumns, to = Math.Max(from + 1, (c + 1) * src.Length / OverviewColumns);
            int h = 0, r = 0, g = 0, b = 0, n = 0;
            for (var i = from; i < to && i < src.Length; i++, n++)
            {
                var v = src[i];
                h = Math.Max(h, (v >> 2) & 31);
                r += (v >> 13) & 7; g += (v >> 10) & 7; b += (v >> 7) & 7;
            }
            n = Math.Max(1, n);
            result[c] = (ushort)(((r / n) << 13) | ((g / n) << 10) | ((b / n) << 7) | (h << 2));
        }
        return result;
    }

    /// <summary>The loud level of a song (98th percentile of its heights), which the waveform is scaled to.</summary>
    public static int Top(IEnumerable<ushort> columns)
    {
        var sorted = columns.Select(v => (v >> 2) & 31).OrderBy(h => h).ToArray();
        return sorted.Length == 0 ? 31 : Math.Max(1, sorted[(int)(sorted.Length * 0.98)]);
    }

    /// <summary>One column of waveform: loudness 0–1 and the share of lows, mids and highs (0–7 each).</summary>
    public readonly record struct Column(double Level, double Lo, double Me, double Hi)
    {
        public static Column From(ushort v, int top) =>
            new(Math.Min(1, ((v >> 2) & 31) / (double)top), (v >> 13) & 7, (v >> 10) & 7, (v >> 7) & 7);

        public static Column Lerp(Column a, Column b, double f) =>
            new(a.Level + (b.Level - a.Level) * f, a.Lo + (b.Lo - a.Lo) * f, a.Me + (b.Me - a.Me) * f, a.Hi + (b.Hi - a.Hi) * f);
    }

    /// <param name="width">Width in layout pixels (drawn at <see cref="Scale"/> times this).</param>
    /// <param name="barTicks">Where bars start (0–1 of the song): short ticks at the top and bottom edges, drawn only
    /// when they are far enough apart to read.</param>
    public static WriteableBitmap Draw(ushort[] overview, int width, int height, IReadOnlyList<double>? barTicks = null)
    {
        var scale = Math.Clamp(Scale, 1, 2);
        width = (int)Math.Round(width * scale);
        height = (int)Math.Round(height * scale);
        var pixels = new byte[width * height * 4];
        if (overview.Length > 0)
        {
            var top = Top(overview);
            // Smooth between overview columns (no blocky steps when stretched), then a light blur across columns.
            var cols = new Column[width];
            for (var x = 0; x < width; x++)
            {
                var pos = (x + 0.5) * overview.Length / width - 0.5;
                var i = (int)Math.Floor(pos);
                var a = Column.From(overview[Math.Clamp(i, 0, overview.Length - 1)], top);
                var b = Column.From(overview[Math.Clamp(i + 1, 0, overview.Length - 1)], top);
                cols[x] = Column.Lerp(a, b, pos - i);
            }
            if (width < overview.Length) cols = Smooth(cols); // squeezed: soften the peaks a little
            for (var x = 0; x < width; x++) PaintColumn(pixels, width, height, x, cols[x]);
        }
        if (barTicks is { Count: > 1 } && (barTicks[1] - barTicks[0]) * width >= 6 * scale)
        {
            var tick = Math.Max(2, height / 7);
            foreach (var f in barTicks)
            {
                var x = (int)Math.Round(f * (width - 1));
                if (x < 0 || x >= width) continue;
                for (var y = 0; y < tick; y++)
                {
                    Blend(pixels, width, x, y, (255, 255, 255), 0.55);
                    Blend(pixels, width, x, height - 1 - y, (255, 255, 255), 0.55);
                }
            }
        }
        return ToBitmap(pixels, width, height);
    }

    /// <summary>Paints one column: lows, then mids, then highs on top, each mirrored around the centre.</summary>
    public static void PaintColumn(byte[] pixels, int width, int height, int x, Column c, double margin = 0.04)
    {
        var mid = height / 2.0;
        var full = mid * (1 - margin);
        var amp = Math.Pow(Math.Max(0, c.Level), 0.8) * full;
        if (amp < 0.3) return;
        var m = Math.Max(1e-6, Math.Max(c.Lo, Math.Max(c.Me, c.Hi)));
        double lo = c.Lo / m, me = c.Me / m, hi = c.Hi / m;
        Layer(pixels, width, height, x, mid, amp * (0.45 + 0.55 * lo), LowColour, LowEdge, 1.0);
        Layer(pixels, width, height, x, mid, amp * (0.08 + 0.62 * me * me), MidColour, MidEdge, 0.9);
        Layer(pixels, width, height, x, mid, amp * (0.03 + 0.4 * hi * hi), HighColour, HighEdge, 0.95);
    }

    /// <summary>A mirrored band of half-height <paramref name="half"/>: anti-aliased ends, brighter in the middle.</summary>
    private static void Layer(byte[] pixels, int width, int height, int x, double mid, double half,
        (byte R, byte G, byte B) centre, (byte R, byte G, byte B) edge, double opacity)
    {
        if (half <= 0.05) return;
        double top = mid - half, bottom = mid + half;
        for (var y = Math.Max(0, (int)Math.Floor(top)); y <= Math.Min(height - 1, (int)Math.Ceiling(bottom)); y++)
        {
            var cover = Math.Min(bottom, y + 1) - Math.Max(top, y); // how much of this pixel the band covers
            if (cover <= 0) continue;
            var t = Math.Min(1, Math.Abs(y + 0.5 - mid) / half); // 0 at the centre, 1 at the edge
            var shade = t * t;
            var colour = ((byte)(centre.R + (edge.R - centre.R) * shade), (byte)(centre.G + (edge.G - centre.G) * shade), (byte)(centre.B + (edge.B - centre.B) * shade));
            Blend(pixels, width, x, y, colour, Math.Min(1, cover) * opacity);
        }
    }

    private static Column[] Smooth(Column[] cols)
    {
        var result = new Column[cols.Length];
        for (var i = 0; i < cols.Length; i++)
        {
            var a = cols[Math.Max(0, i - 1)]; var b = cols[i]; var c = cols[Math.Min(cols.Length - 1, i + 1)];
            result[i] = new((a.Level + 2 * b.Level + c.Level) / 4, b.Lo, b.Me, b.Hi);
        }
        return result;
    }

    /// <summary>Draws <paramref name="colour"/> over the pixel with the given opacity (premultiplied BGRA).</summary>
    public static void Blend(byte[] pixels, int width, int x, int y, (byte R, byte G, byte B) colour, double alpha)
    {
        var i = (y * width + x) * 4;
        if (i < 0 || i + 3 >= pixels.Length || alpha <= 0) return;
        var keep = 1 - alpha;
        pixels[i] = (byte)Math.Round(colour.B * alpha + pixels[i] * keep);
        pixels[i + 1] = (byte)Math.Round(colour.G * alpha + pixels[i + 1] * keep);
        pixels[i + 2] = (byte)Math.Round(colour.R * alpha + pixels[i + 2] * keep);
        pixels[i + 3] = (byte)Math.Round(255 * alpha + pixels[i + 3] * keep);
    }

    public static WriteableBitmap ToBitmap(byte[] pixels, int width, int height)
    {
        var bitmap = new WriteableBitmap(width, height);
        using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels, 0, pixels.Length);
        bitmap.Invalidate();
        return bitmap;
    }

    /// <summary>Lows blue, mids cyan, highs white, mixed by the square of each band's share (for single-colour marks).</summary>
    public static (double R, double G, double B) Colour(double lo, double me, double hi)
    {
        double wl = lo * lo, wm = me * me, wh = hi * hi * 0.6, sum = Math.Max(1e-9, wl + wm + wh);
        return ((wl * LowColour.R + wm * MidColour.R + wh * HighColour.R) / sum,
                (wl * LowColour.G + wm * MidColour.G + wh * HighColour.G) / sum,
                (wl * LowColour.B + wm * MidColour.B + wh * HighColour.B) / sum);
    }
}
