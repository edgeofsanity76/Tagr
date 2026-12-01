using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Tagr.App.ViewModels;
using Tagr.Core.Audio;
using Tagr.Core.Models;
using Tagr.Core.Rekordbox;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Tagr.App.Views;

/// <summary>
/// Beat-grid editor for one song: the detailed waveform with the grid on top, playback with an optional metronome,
/// and controls to set beat 1, nudge the grid and change the tempo. Saving stores the grid for the song; it is used
/// by every Rekordbox USB export and for the BPM tag.
/// </summary>
public sealed partial class BeatGridWindow : Window
{
    private const int Fps = TrackAnalyzer.FramesPerSecond;
    private readonly TrackFile _track;
    private readonly MediaPlayer _player = new();
    private readonly MediaPlayer _click = new();
    private readonly DispatcherQueueTimer _timer;
    private TrackAnalysis? _analysis;
    private TempoResult? _detected;
    private double _bpm;
    private double _first; // a bar's first beat, analysis timeline
    private double _viewStart;
    private double _pxPerSecond = 200;
    private bool _dragging;
    private double _dragX, _dragStart;
    private double _lastPosition;
    private readonly List<DateTime> _taps = [];
    private bool _loadingBpm;
    private int _top = 31; // the song's loud level (98th percentile), so the waveform isn't a solid block

    // The player plays on the same timeline as rekordbox, which is this much later than the analysis's.
    private static double PlayerToAnalysis(double seconds) => seconds - AnlzWriter.GridOffsetSeconds;

    public BeatGridWindow(TrackFile track)
    {
        InitializeComponent();
        _track = track;
        SongText.Text = $"{track.Current.Artist ?? track.ParsedName.Artist} – {track.Current.Title ?? track.ParsedName.Title}";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1100, 520));
        ExtendsContentIntoTitleBar = false;

        _player.Source = MediaSource.CreateFromUri(new Uri(track.Path));
        _click.Source = MediaSource.CreateFromStream(ClickSound(), "audio/wav");
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(25);
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();
        Closed += (_, _) => { _timer.Stop(); _player.Dispose(); _click.Dispose(); };
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _analysis = await Task.Run(() => App.Analysis.GetOrAnalyze(_track.Path, default, null, App.Settings.DetailedAnalysis));
        _detected = _analysis.Tempo;
        var heights = _analysis.ColorDetail.Select(v => (v >> 2) & 31).OrderBy(h => h).ToArray();
        if (heights.Length > 0) _top = Math.Max(1, heights[(int)(heights.Length * 0.98)]);
        var edit = BeatGrids.Edit(_track.Path);
        var tempo = edit?.ToTempo() ?? _detected;
        if (tempo is null)
        {
            _bpm = 120;
            _first = 0;
        }
        else
        {
            _bpm = tempo.Bpm;
            _first = BarStart(tempo);
        }
        LoadingText.Visibility = Visibility.Collapsed;
        ShowBpm();
        Redraw();
    }

    /// <summary>The time of a bar's first beat for a detected grid (which may start mid-bar).</summary>
    private static double BarStart(TempoResult tempo) =>
        TempoDetector.Grid(tempo, tempo.FirstBeatSeconds + 60 / tempo.Bpm * 8).First(b => b.BeatInBar == 1).Seconds;

    private double Period => 60 / _bpm;

    // ---------- drawing ----------

    private void Redraw()
    {
        if (_analysis is null) return;
        var width = Math.Max(1, (int)WaveArea.ActualWidth);
        var height = Math.Max(1, (int)WaveArea.ActualHeight);
        var pixels = new byte[width * height * 4];
        var detail = _analysis.ColorDetail;
        var mid = height / 2;
        for (var x = 0; x < width; x++)
        {
            var t0 = _viewStart + x / _pxPerSecond;
            var t1 = _viewStart + (x + 1) / _pxPerSecond;
            int f0 = (int)(t0 * Fps), f1 = Math.Max(f0 + 1, (int)(t1 * Fps));
            if (f0 < 0 || f0 >= detail.Length) continue;
            int h = 0, r = 0, g = 0, b = 0, n = 0;
            for (var f = f0; f < f1 && f < detail.Length; f++, n++)
            {
                var v = detail[f];
                h = Math.Max(h, (v >> 2) & 31);
                r += (v >> 13) & 7; g += (v >> 10) & 7; b += (v >> 7) & 7;
            }
            n = Math.Max(1, n);
            var half = (int)(Math.Sqrt(Math.Min(1, h / (double)_top)) * (height / 2 - 4));
            var (cr, cg, cb) = WaveformRenderer.Colour(r / (double)n, g / (double)n, b / (double)n);
            byte rr = (byte)cr, gg = (byte)cg, bb = (byte)cb;
            for (var y = mid - half; y <= mid + half; y++) Put(pixels, width, x, y, bb, gg, rr);
        }
        // The grid: white beats, red bar starts, faint half-beats when zoomed in.
        var first = _first - Math.Ceiling((_first - _viewStart) / Period) * Period;
        var index = (int)Math.Round((first - _first) / Period);
        for (var t = first; t < _viewStart + width / _pxPerSecond; t += Period, index++)
        {
            var x = (int)Math.Round((t - _viewStart) * _pxPerSecond);
            if (x < 0 || x >= width) continue;
            var bar = ((index % 4) + 4) % 4 == 0;
            for (var y = 0; y < height; y++)
            {
                if (bar)
                {
                    // Bar starts: a clear red line, two pixels wide.
                    Put(pixels, width, x, y, 0x40, 0x40, 0xFF);
                    if (x + 1 < width) Put(pixels, width, x + 1, y, 0x40, 0x40, 0xFF);
                }
                else if (y < 14 || y >= height - 14 || y % 4 == 0)
                    Put(pixels, width, x, y, 0xE0, 0xE0, 0xE0); // beats: ticks top and bottom, dotted between
            }
        }
        var bitmap = new WriteableBitmap(width, height);
        using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels, 0, pixels.Length);
        bitmap.Invalidate();
        WaveImage.Source = bitmap;
        MovePlayhead();
    }

    private static void Put(byte[] pixels, int width, int x, int y, byte b, byte g, byte r)
    {
        if (y < 0 || y * width + x >= pixels.Length / 4) return;
        var i = (y * width + x) * 4;
        pixels[i] = b; pixels[i + 1] = g; pixels[i + 2] = r; pixels[i + 3] = 0xFF;
    }

    private void MovePlayhead()
    {
        var t = PlayerToAnalysis(_player.PlaybackSession.Position.TotalSeconds);
        Playhead.Height = WaveArea.ActualHeight;
        Canvas.SetLeft(Playhead, (t - _viewStart) * _pxPerSecond);
    }

    // ---------- playback, metronome ----------

    private void OnTick()
    {
        var pos = _player.PlaybackSession.Position.TotalSeconds;
        if (_player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
        {
            // Keep the playhead in view.
            var t = PlayerToAnalysis(pos);
            var width = WaveArea.ActualWidth / _pxPerSecond;
            if (t > _viewStart + width * 0.85 || t < _viewStart) { _viewStart = t - width * 0.15; Redraw(); }
            if (ClickToggle.IsChecked == true && _bpm > 0)
            {
                var before = Math.Floor((PlayerToAnalysis(_lastPosition) - _first) / Period);
                var now = Math.Floor((t - _first) / Period);
                if (now > before && pos > _lastPosition)
                {
                    _click.PlaybackSession.Position = TimeSpan.Zero;
                    _click.Play();
                }
            }
        }
        _lastPosition = pos;
        MovePlayhead();
    }

    private void Play_Click(object sender, RoutedEventArgs e) => TogglePlay();

    private void TogglePlay()
    {
        if (_player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
        {
            _player.Pause();
            PlayIcon.Glyph = "";
        }
        else
        {
            _player.Play();
            PlayIcon.Glyph = "";
        }
    }

    /// <summary>A short click (a few milliseconds of a 1.5 kHz tone) as a WAV file.</summary>
    private static Windows.Storage.Streams.IRandomAccessStream ClickSound()
    {
        const int rate = 44100, samples = 900;
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            w.Write("RIFF"u8.ToArray()); w.Write(36 + samples * 2); w.Write("WAVEfmt "u8.ToArray());
            w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write("data"u8.ToArray()); w.Write(samples * 2);
            for (var i = 0; i < samples; i++)
                w.Write((short)(Math.Sin(2 * Math.PI * 1500 * i / rate) * 12000 * (1 - i / (double)samples)));
        }
        var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        stream.WriteAsync(ms.ToArray().AsBuffer()).AsTask().Wait();
        stream.Seek(0);
        return stream;
    }

    // ---------- waveform mouse ----------

    private void Wave_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(WaveArea);
        var at = _viewStart + p.Position.X / _pxPerSecond; // keep the point under the mouse in place
        _pxPerSecond = Math.Clamp(_pxPerSecond * (p.Properties.MouseWheelDelta > 0 ? 1.25 : 0.8), 10, 4000);
        _viewStart = at - p.Position.X / _pxPerSecond;
        Redraw();
        e.Handled = true;
    }

    private void Wave_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _dragging = true;
        _dragX = e.GetCurrentPoint(WaveArea).Position.X;
        _dragStart = _viewStart;
        WaveArea.CapturePointer(e.Pointer);
    }

    private void Wave_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _viewStart = _dragStart - (e.GetCurrentPoint(WaveArea).Position.X - _dragX) / _pxPerSecond;
        Redraw();
    }

    private void Wave_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var x = e.GetCurrentPoint(WaveArea).Position.X;
        _dragging = false;
        WaveArea.ReleasePointerCapture(e.Pointer);
        // A click (not a drag) moves the playhead there.
        if (Math.Abs(x - _dragX) < 3)
            _player.PlaybackSession.Position = TimeSpan.FromSeconds(Math.Max(0, _viewStart + x / _pxPerSecond + AnlzWriter.GridOffsetSeconds));
    }

    private void Wave_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e) =>
        SetBeatOne(Snap(_viewStart + e.GetPosition(WaveArea).X / _pxPerSecond));

    /// <summary>The strongest rise in the waveform within 40 ms of <paramref name="t"/> (the kick itself).</summary>
    private double Snap(double t)
    {
        if (_analysis is null) return t;
        var d = _analysis.Detail;
        int from = Math.Max(1, (int)((t - 0.04) * Fps)), to = Math.Min(d.Length - 1, (int)((t + 0.04) * Fps));
        var best = (int)(t * Fps); var rise = -1;
        for (var f = from; f <= to; f++)
        {
            var r = (d[f] & 31) - (d[f - 1] & 31);
            if (r > rise) { rise = r; best = f; }
        }
        return best / (double)Fps;
    }

    private void SetBeatOne(double t)
    {
        _first = t;
        Redraw();
    }

    private void SetHere_Click(object sender, RoutedEventArgs e) =>
        SetBeatOne(PlayerToAnalysis(_player.PlaybackSession.Position.TotalSeconds));

    private void Root_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is NumberBox or TextBox) return;
        switch (e.Key)
        {
            case Windows.System.VirtualKey.Space: TogglePlay(); e.Handled = true; break;
            case Windows.System.VirtualKey.B: SetHere_Click(this, new RoutedEventArgs()); e.Handled = true; break;
            case Windows.System.VirtualKey.T: Tap_Click(this, new RoutedEventArgs()); e.Handled = true; break;
        }
    }

    // ---------- tempo ----------

    private void ShowBpm()
    {
        _loadingBpm = true;
        BpmBox.Value = Math.Round(_bpm, 2);
        _loadingBpm = false;
    }

    private void Bpm_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loadingBpm || double.IsNaN(sender.Value) || sender.Value < 40) return;
        _bpm = sender.Value;
        Redraw();
    }

    private void Double_Click(object sender, RoutedEventArgs e) { _bpm = Math.Min(250, _bpm * 2); ShowBpm(); Redraw(); }
    private void Half_Click(object sender, RoutedEventArgs e) { _bpm = Math.Max(40, _bpm / 2); ShowBpm(); Redraw(); }

    private void Tap_Click(object sender, RoutedEventArgs e)
    {
        var now = DateTime.UtcNow;
        if (_taps.Count > 0 && (now - _taps[^1]).TotalSeconds > 2) _taps.Clear();
        _taps.Add(now);
        if (_taps.Count > 8) _taps.RemoveAt(0);
        if (_taps.Count < 3) { TapText.Text = "Keep tapping…"; return; }
        var seconds = (_taps[^1] - _taps[0]).TotalSeconds / (_taps.Count - 1);
        _bpm = Math.Round(60 / seconds, 2);
        TapText.Text = $"{_taps.Count} taps";
        ShowBpm();
        Redraw();
    }

    // ---------- nudge, reset, save ----------

    private void Nudge_Click(object sender, RoutedEventArgs e)
    {
        var tag = (string)((FrameworkElement)sender).Tag;
        _first += tag switch
        {
            "half" => Period / 2,
            "-half" => -Period / 2,
            "beat" => Period,
            "-beat" => -Period,
            _ => double.Parse(tag, System.Globalization.CultureInfo.InvariantCulture),
        };
        Redraw();
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (_detected is null) return;
        _bpm = _detected.Bpm;
        _first = BarStart(_detected);
        ShowBpm();
        Redraw();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        // Keep the anchor near the start of the song (a bar start, so beat numbering is unchanged).
        var first = _first - Math.Floor(_first / (Period * 4)) * Period * 4;
        BeatGrids.Save(_track.Path, Math.Round(_bpm, 2), first);
        Close();
    }

    private void WaveArea_SizeChanged(object sender, SizeChangedEventArgs e) => Redraw();
}
