using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Tagr.App.ViewModels;

/// <summary>A list row that shows a song's analysis: tempo, key and a small waveform. Filled in when the analysis arrives.</summary>
public abstract class AnalysedRow : ObservableObject
{
    private AnalysisSummary? _analysis;
    private ImageSource? _waveform;

    public const int WaveformWidth = 120, WaveformHeight = 24;

    public AnalysisSummary? Analysis
    {
        get => _analysis;
        set
        {
            if (!SetProperty(ref _analysis, value)) return;
            _waveform = null;
            OnPropertyChanged(nameof(BpmText));
            OnPropertyChanged(nameof(KeyText));
            OnPropertyChanged(nameof(KeyTooltip));
            OnPropertyChanged(nameof(Waveform));
        }
    }

    /// <summary>"128.00", or a dash when the beat isn't clear, or blank while not analysed yet.</summary>
    public string BpmText => _analysis is null ? "" : _analysis.Bpm is { } bpm ? bpm.ToString("0.00") : "—";

    /// <summary>Key with its Camelot code, for example "Am · 8A".</summary>
    public string KeyText => _analysis?.Key is { } key ? $"{key} · {_analysis.Camelot}" : _analysis is null ? "" : "—";

    public string KeyTooltip => _analysis?.Key is null
        ? "Not analysed yet"
        : "Estimated from the music. Neighbouring keys on the Camelot wheel (one number either side, or the same number A/B) mix well.";

    /// <summary>The song's waveform overview, drawn like rekordbox's (blue, whiter where there's more treble).</summary>
    public ImageSource? Waveform => _waveform ??= _analysis is { Preview.Length: > 0 } a ? Draw(a.Preview) : null;

    private static WriteableBitmap Draw(byte[] preview)
    {
        var bitmap = new WriteableBitmap(WaveformWidth, WaveformHeight);
        var pixels = new byte[WaveformWidth * WaveformHeight * 4]; // BGRA, premultiplied; transparent background
        for (var x = 0; x < WaveformWidth; x++)
        {
            var column = preview[x * preview.Length / WaveformWidth];
            var height = (int)Math.Round((column & 31) / 31.0 * WaveformHeight);
            var white = (column >> 5) / 7.0 * 0.75;
            byte r = (byte)(0x00 + (255 - 0x00) * white), g = (byte)(0x6E + (255 - 0x6E) * white), b = 0xFF;
            for (var y = WaveformHeight - height; y < WaveformHeight; y++)
            {
                var i = (y * WaveformWidth + x) * 4;
                pixels[i] = b; pixels[i + 1] = g; pixels[i + 2] = r; pixels[i + 3] = 0xFF;
            }
        }
        using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels, 0, pixels.Length);
        bitmap.Invalidate();
        return bitmap;
    }
}
