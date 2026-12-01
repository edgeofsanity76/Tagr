using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Tagr.Core.Audio;

namespace Tagr.App.ViewModels;

/// <summary>
/// Draws a song's waveform like rekordbox's three-band view: mirrored around the centre, lows blue, mids amber and
/// highs white, with heights scaled to the song's own loudness (so a loud master isn't a solid block).
/// </summary>
public static class WaveformRenderer
{
    /// <summary>Columns kept per song for drawing overviews (from the 150-per-second colour waveform).</summary>
    public const int OverviewColumns = 1200;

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

    /// <param name="barTicks">Where bars start (0–1 of the song): drawn as short ticks at the top and bottom edges,
    /// only when they are far enough apart to read.</param>
    public static WriteableBitmap Draw(ushort[] overview, int width, int height, IReadOnlyList<double>? barTicks = null)
    {
        var bitmap = new WriteableBitmap(width, height);
        var pixels = new byte[width * height * 4];
        if (overview.Length > 0)
        {
            // Scale to the 98th percentile of the song's heights (not the loudest moment) with a gentle curve.
            var sorted = overview.Select(v => (v >> 2) & 31).OrderBy(h => h).ToArray();
            var top = Math.Max(1, sorted[(int)(sorted.Length * 0.98)]);
            var mid = (height - 1) / 2.0;
            for (var x = 0; x < width; x++)
            {
                var v = overview[(int)((long)x * overview.Length / width)];
                var level = Math.Min(1, ((v >> 2) & 31) / (double)top);
                var half = Math.Sqrt(level) * mid * 0.95;
                var (r, g, b) = Colour((v >> 13) & 7, (v >> 10) & 7, (v >> 7) & 7);
                for (var y = (int)Math.Floor(mid - half); y <= (int)Math.Ceiling(mid + half); y++)
                {
                    if (y < 0 || y >= height) continue;
                    // A little darker towards the edges gives the waveform some depth.
                    var shade = 1 - 0.35 * Math.Abs(y - mid) / Math.Max(1, half);
                    Put(pixels, width, x, y, (byte)(b * shade), (byte)(g * shade), (byte)(r * shade));
                }
            }
        }
        if (barTicks is { Count: > 1 } && (barTicks[1] - barTicks[0]) * width >= 6)
        {
            var tick = Math.Max(2, height / 8);
            foreach (var f in barTicks)
            {
                var x = (int)Math.Round(f * (width - 1));
                if (x < 0 || x >= width) continue;
                for (var y = 0; y < tick; y++)
                {
                    Put(pixels, width, x, y, 0x50, 0x50, 0xFF);
                    Put(pixels, width, x, height - 1 - y, 0x50, 0x50, 0xFF);
                }
            }
        }
        using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels, 0, pixels.Length);
        bitmap.Invalidate();
        return bitmap;
    }

    /// <summary>
    /// Lows blue, mids amber, highs white, mixed by the square of each band's share so the strongest band shows
    /// clearly instead of everything averaging to grey.
    /// </summary>
    public static (double R, double G, double B) Colour(double lo, double me, double hi)
    {
        double wl = lo * lo, wm = me * me, wh = hi * hi * 0.6, sum = Math.Max(1e-9, wl + wm + wh);
        return ((wl * 30 + wm * 255 + wh * 235) / sum, (wl * 110 + wm * 150 + wh * 240) / sum, (wl * 255 + wm * 30 + wh * 255) / sum);
    }

    private static void Put(byte[] pixels, int width, int x, int y, byte b, byte g, byte r)
    {
        var i = (y * width + x) * 4;
        pixels[i] = b; pixels[i + 1] = g; pixels[i + 2] = r; pixels[i + 3] = 0xFF;
    }
}
