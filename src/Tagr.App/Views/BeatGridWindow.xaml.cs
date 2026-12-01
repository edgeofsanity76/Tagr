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
    private readonly IReadOnlyList<TrackFile> _tracks;
    private TrackFile _track;
    private int _index;

    /// <summary>Each song's grid while editing (saved together with Save).</summary>
    private sealed class State
    {
        public double Bpm;
        public double First;
        public bool Dirty;
        public TempoResult? Detected;
        public bool Estimated;
    }

    private readonly Dictionary<string, State> _states = new(StringComparer.OrdinalIgnoreCase);
    private bool _loadingList;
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

    public BeatGridWindow(TrackFile track) : this([track], 0) { }

    /// <summary>Edits the grids of several songs (from a multi-selection), starting with <paramref name="start"/>.</summary>
    public BeatGridWindow(IReadOnlyList<TrackFile> tracks, int start)
    {
        InitializeComponent();
        _tracks = tracks;
        _track = tracks[start];
        var many = tracks.Count > 1;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(many ? 1380 : 1100, 560));
        if (!many)
        {
            ListColumn.Width = new GridLength(0);
            ListCard.Visibility = Visibility.Collapsed;
            Root.ColumnSpacing = 0;
        }
        ExtendsContentIntoTitleBar = false;
        if (File.Exists(AppInfo.IconPath)) AppWindow.SetIcon(AppInfo.IconPath);

        _click.Source = MediaSource.CreateFromStream(ClickSound(), "audio/wav");
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(25);
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();
        Closed += (_, _) => { _timer.Stop(); _player.Dispose(); _click.Dispose(); };
        FillList();
        Open(start);
    }

    private static string Name(TrackFile t) =>
        $"{t.Current.Artist ?? t.ParsedName.Artist} – {t.Current.Title ?? t.ParsedName.Title}";

    private void FillList()
    {
        _loadingList = true;
        var selected = SongList.SelectedItems.OfType<ListViewItem>().Select(i => (int)i.Tag).ToHashSet();
        SongList.Items.Clear();
        for (var i = 0; i < _tracks.Count; i++)
        {
            var t = _tracks[i];
            var state = _states.GetValueOrDefault(t.Path);
            var bpm = state?.Bpm ?? App.AnalysisService.Get(t.Path)?.Bpm;
            var estimated = state?.Estimated ?? App.AnalysisService.Get(t.Path)?.BpmApprox == true;
            var marks = (state?.Dirty == true ? "● " : "") + (estimated && state?.Dirty != true && BeatGrids.Edit(t.Path) is null ? "⚠ " : "");
            var item = new ListViewItem
            {
                Tag = i,
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = marks + Name(t), TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock { Text = bpm is { } b ? $"{b:0.00} BPM" : "Not analyzed", Opacity = 0.6, FontSize = 12 },
                    },
                },
            };
            SongList.Items.Add(item);
            if (selected.Contains(i) || (selected.Count == 0 && i == _index)) SongList.SelectedItems.Add(item);
        }
        CountText.Text = $"{_tracks.Count} songs";
        _loadingList = false;
    }

    /// <summary>Switches to another song, keeping the grid being edited for this one.</summary>
    private void Open(int index)
    {
        Stash();
        _index = Math.Clamp(index, 0, _tracks.Count - 1);
        _track = _tracks[_index];
        SongText.Text = Name(_track);
        _player.Pause();
        PlayIcon.Glyph = "\uE768";
        _player.Source = MediaSource.CreateFromUri(new Uri(_track.Path));
        _analysis = null;
        LoadingText.Visibility = Visibility.Visible;
        WaveImage.Source = null;
        _ = LoadAsync(_track);
    }

    private void Stash()
    {
        if (_analysis is null) return;
        var state = _states.GetValueOrDefault(_track.Path);
        if (state is null) return;
        state.Bpm = _bpm;
        state.First = _first;
    }

    private void MarkDirty()
    {
        if (_states.GetValueOrDefault(_track.Path) is not { } state) return;
        state.Bpm = _bpm;
        state.First = _first;
        if (state.Dirty) return;
        state.Dirty = true;
        FillList();
    }

    /// <summary>The grid for a song: being edited, saved by hand, or detected. Null when it can't be analyzed.</summary>
    private State? StateFor(TrackFile t, TrackAnalysis? a)
    {
        if (_states.TryGetValue(t.Path, out var known)) return known;
        a ??= App.Analysis.TryGet(t.Path);
        if (a is null) return null;
        var edit = BeatGrids.Edit(t.Path);
        var tempo = edit?.ToTempo() ?? a.Tempo;
        var state = new State
        {
            Bpm = tempo?.Bpm ?? 120,
            First = tempo is null ? 0 : BarStart(tempo),
            Detected = a.Tempo,
            Estimated = edit is null && a.Tempo is { IsConfident: false },
        };
        _states[t.Path] = state;
        return state;
    }

    private async Task LoadAsync(TrackFile track)
    {
        var analysis = await Task.Run(() => App.Analysis.GetOrAnalyze(track.Path, default, null, App.Settings.DetailedAnalysis));
        if (track != _track) return; // moved on to another song meanwhile
        _analysis = analysis;
        _detected = analysis.Tempo;
        var heights = analysis.ColorDetail.Select(v => (v >> 2) & 31).OrderBy(h => h).ToArray();
        if (heights.Length > 0) _top = Math.Max(1, heights[(int)(heights.Length * 0.98)]);
        var state = StateFor(track, analysis)!;
        _bpm = state.Bpm;
        _first = state.First;
        _viewStart = Math.Max(0, _first - 1);
        LoadingText.Visibility = Visibility.Collapsed;
        ShowBpm();
        Redraw();
    }

    private void SongList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingList || SongList.SelectedItems.Count != 1) return;
        var index = (int)((ListViewItem)SongList.SelectedItems[0]).Tag;
        if (index != _index) Open(index);
    }

    private void Previous_Click(object sender, RoutedEventArgs e) => Step(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => Step(+1);

    private void Step(int by)
    {
        if (_tracks.Count < 2) return;
        Open((_index + by + _tracks.Count) % _tracks.Count);
        _loadingList = true;
        SongList.SelectedItems.Clear();
        SongList.SelectedItems.Add(SongList.Items[_index]);
        SongList.ScrollIntoView(SongList.Items[_index]);
        _loadingList = false;
    }

    /// <summary>The same change to every song ticked in the list.</summary>
    private void Bulk_Click(object sender, RoutedEventArgs e)
    {
        Stash();
        var op = (string)((FrameworkElement)sender).Tag;
        var indexes = SongList.SelectedItems.OfType<ListViewItem>().Select(i => (int)i.Tag).ToList();
        foreach (var i in indexes)
        {
            if (StateFor(_tracks[i], null) is not { } st) continue; // not analyzed yet
            var period = 60 / st.Bpm;
            switch (op)
            {
                case "beat": st.First += period; break;
                case "-beat": st.First -= period; break;
                case "half": st.First += period / 2; break;
                case "double": st.Bpm = Math.Min(250, st.Bpm * 2); break;
                case "half-tempo": st.Bpm = Math.Max(40, st.Bpm / 2); break;
                case "reset" when st.Detected is { } d: st.Bpm = d.Bpm; st.First = BarStart(d); break;
            }
            st.Dirty = true;
            if (i == _index) { _bpm = st.Bpm; _first = st.First; ShowBpm(); Redraw(); }
        }
        FillList();
    }

    /// <summary>The time of a bar's first beat for a detected grid (which may start mid-bar).</summary>
    private static double BarStart(TempoResult tempo) =>
        TempoDetector.Grid(tempo, tempo.FirstBeatSeconds + 60 / tempo.Bpm * 8).First(b => b.BeatInBar == 1).Seconds;

    private double Period => 60 / _bpm;

    // ---------- drawing ----------

    private void Redraw()
    {
        if (_analysis is null) return;
        var scale = Math.Clamp(WaveArea.XamlRoot?.RasterizationScale ?? 1, 1, 2);
        var width = Math.Max(1, (int)(WaveArea.ActualWidth * scale));
        var height = Math.Max(1, (int)(WaveArea.ActualHeight * scale));
        var pixels = new byte[width * height * 4];
        var detail = _analysis.ColorDetail;
        var pxPerSecond = _pxPerSecond * scale;
        for (var x = 0; x < width; x++)
        {
            var t0 = _viewStart + x / pxPerSecond;
            var t1 = _viewStart + (x + 1) / pxPerSecond;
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
            WaveformRenderer.PaintColumn(pixels, width, height, x,
                new WaveformRenderer.Column(Math.Min(1, h / (double)_top), r / (double)n, g / (double)n, b / (double)n), margin: 0.08);
        }
        // The grid: white beats, red bar starts, faint half-beats when zoomed in.
        var first = _first - Math.Ceiling((_first - _viewStart) / Period) * Period;
        var index = (int)Math.Round((first - _first) / Period);
        var line = (int)Math.Round(scale);
        var tickLength = (int)(14 * scale);
        for (var t = first; t < _viewStart + width / pxPerSecond; t += Period, index++)
        {
            var x = (int)Math.Round((t - _viewStart) * pxPerSecond);
            if (x < 0 || x >= width) continue;
            var bar = ((index % 4) + 4) % 4 == 0;
            for (var y = 0; y < height; y++)
            {
                if (bar)
                {
                    // Bar starts: a clear red line, two (screen-sized) pixels wide.
                    for (var dx = 0; dx < 2 * line && x + dx < width; dx++) Put(pixels, width, x + dx, y, 0x40, 0x40, 0xFF);
                }
                else if (y < tickLength || y >= height - tickLength || y / line % 4 == 0)
                    for (var dx = 0; dx < line && x + dx < width; dx++)
                        WaveformRenderer.Blend(pixels, width, x + dx, y, (0xF0, 0xF0, 0xF0), 0.8); // beats: ticks top and bottom, dotted between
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
        MarkDirty();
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
            case Windows.System.VirtualKey.PageDown: Step(+1); e.Handled = true; break;
            case Windows.System.VirtualKey.PageUp: Step(-1); e.Handled = true; break;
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
        MarkDirty();
        Redraw();
    }

    private void Double_Click(object sender, RoutedEventArgs e) { _bpm = Math.Min(250, _bpm * 2); ShowBpm(); MarkDirty(); Redraw(); }
    private void Half_Click(object sender, RoutedEventArgs e) { _bpm = Math.Max(40, _bpm / 2); ShowBpm(); MarkDirty(); Redraw(); }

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
        MarkDirty();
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
        MarkDirty();
        Redraw();
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (_detected is null) return;
        _bpm = _detected.Bpm;
        _first = BarStart(_detected);
        ShowBpm();
        MarkDirty();
        Redraw();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>Saves every song whose grid was changed.</summary>
    private void Save_Click(object sender, RoutedEventArgs e)
    {
        Stash();
        foreach (var (path, st) in _states.Where(kv => kv.Value.Dirty))
        {
            // Keep the anchor near the start of the song (a bar start, so beat numbering is unchanged).
            var bar = 60 / st.Bpm * 4;
            BeatGrids.Save(path, Math.Round(st.Bpm, 2), st.First - Math.Floor(st.First / bar) * bar);
        }
        Close();
    }

    private void WaveArea_SizeChanged(object sender, SizeChangedEventArgs e) => Redraw();
}
