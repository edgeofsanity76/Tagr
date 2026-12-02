using Tagr.Core.Playlists;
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
            OnPropertyChanged(nameof(BpmKeyText));
            OnPropertyChanged(nameof(BpmTooltip));
            OnPropertyChanged(nameof(IsBpmEstimated));
            OnPropertyChanged(nameof(KeyText));
            OnPropertyChanged(nameof(KeyTooltip));
            OnPropertyChanged(nameof(Waveform));
            OnAnalysisChanged();
        }
    }

    /// <summary>"128.00" (the best estimate when the beat isn't clear), or blank while not analysed yet.</summary>
    public string BpmText => _analysis is null ? "" : _analysis.Bpm is { } bpm ? bpm.ToString("0.00") : "—";

    /// <summary>The beat wasn't clear, so the BPM is an estimate (Analyse again with detailed analysis on to try harder).</summary>
    public bool IsBpmEstimated => _analysis is { BpmApprox: true };

    public string? BpmTooltip => IsBpmEstimated ? "Estimated" : null;

    private AnalysisState _state;

    /// <summary>Queued, being analysed (with progress) or failed; shown in place of the waveform.</summary>
    public AnalysisState State
    {
        get => _state;
        set
        {
            if (_state == value) return;
            var phaseChanged = _state.Phase != value.Phase;
            _state = value;
            OnPropertyChanged(nameof(StateProgress));
            if (!phaseChanged) return;
            OnPropertyChanged(nameof(IsAnalysing));
            OnPropertyChanged(nameof(StateText));
            OnPropertyChanged(nameof(ShowStateText));
        }
    }

    public Microsoft.UI.Xaml.Visibility IsAnalysing => _state.Phase == AnalysisPhase.Running ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public double StateProgress => _state.Fraction * 100;
    public string StateText => _state.Phase switch { AnalysisPhase.Queued => "Queued", AnalysisPhase.Failed => "Failed", _ => "" };
    public Microsoft.UI.Xaml.Visibility ShowStateText => StateText.Length > 0 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    private byte? _rating;

    /// <summary>Star rating 1–5 (from the file's tag, or from popularity once looked up).</summary>
    public byte? Rating
    {
        get => _rating;
        set
        {
            if (_rating == value) return;
            _rating = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RatingText));
            OnPropertyChanged(nameof(RatingCell));
            OnPropertyChanged(nameof(BpmKeyText));
            OnAnalysisChanged();
        }
    }

    /// <summary>"★★★☆☆", or blank.</summary>
    public string RatingText => StarRating.Text(_rating);

    /// <summary>The stars for a Rating column: "★★★☆☆", or a dash when the song has no rating yet.</summary>
    public string RatingCell => RatingText.Length == 0 ? "—" : RatingText;

    /// <summary>Called when the analysis arrives or changes.</summary>
    protected virtual void OnAnalysisChanged() { }

    /// <summary>"124.00 BPM · Am · 8A" for lists without separate columns.</summary>
    public string BpmKeyText => _analysis is null ? "" :
        string.Join(" · ", new[] { BpmText == "—" ? null : BpmText + " BPM", _analysis.Key is null ? null : $"{_analysis.Key} · {_analysis.Camelot}", RatingText.Length == 0 ? null : RatingText }.Where(x => x is not null));

    /// <summary>Key with its Camelot code, for example "Am · 8A".</summary>
    public string KeyText => _analysis?.Key is { } key ? $"{key} · {_analysis.Camelot}" : _analysis is null ? "" : "—";

    public string KeyTooltip => _analysis?.Key is null
        ? "Not analyzed yet"
        : "Estimated from the music. Neighbouring keys on the Camelot wheel (one number either side, or the same number A/B) mix well.";

    /// <summary>The song's waveform overview, drawn like rekordbox's (blue, whiter where there's more treble).</summary>
    public ImageSource? Waveform => _waveform ??= _analysis is { Overview.Length: > 0 } a
        ? WaveformRenderer.Draw(a.Overview, WaveformWidth, WaveformHeight)
        : _analysis is { Preview.Length: > 0 } p ? Draw(p.Preview) : null;

    public static WriteableBitmap Draw(byte[] preview, int width = WaveformWidth, int heightPx = WaveformHeight,
        IEnumerable<(double Fraction, bool Bar)>? ticks = null)
    {
        var WaveformWidth = width;
        var WaveformHeight = heightPx;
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
        // Beat grid: short ticks top and bottom (white on each beat, red on the first beat of each bar), as players show it.
        if (ticks is not null)
            foreach (var (fraction, bar) in ticks)
            {
                var x = (int)Math.Round(fraction * (WaveformWidth - 1));
                if (x < 0 || x >= WaveformWidth) continue;
                var tick = bar ? WaveformHeight / 4 : WaveformHeight / 6;
                for (var y = 0; y < WaveformHeight; y++)
                {
                    if (y >= tick && y < WaveformHeight - tick) continue;
                    var i = (y * WaveformWidth + x) * 4;
                    pixels[i] = bar ? (byte)0x40 : (byte)0xFF; pixels[i + 1] = bar ? (byte)0x40 : (byte)0xFF; pixels[i + 2] = 0xFF; pixels[i + 3] = 0xFF;
                }
            }
        using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels, 0, pixels.Length);
        bitmap.Invalidate();
        return bitmap;
    }
}
