using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using Tagr.App.ViewModels;
using Tagr.Core.Audio;
using Tagr.Core.Models;
using Tagr.Core.Rekordbox;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Tagr.App.Views;

/// <summary>A grid that can show a mouse cursor of its own (WinUI only lets subclasses set it).</summary>
public sealed partial class CursorGrid : Grid
{
    private InputSystemCursorShape _shape = InputSystemCursorShape.Arrow;

    public void SetCursor(InputSystemCursorShape shape)
    {
        if (shape == _shape) return;
        _shape = shape;
        ProtectedCursor = InputSystemCursor.Create(shape);
    }
}

/// <summary>Songs waiting to be opened in the Beat grid page (from right-click › Edit grid anywhere).</summary>
public static class BeatGridQueue
{
    private static readonly List<TrackFile> Pending = [];

    /// <summary>Raised when songs are sent while the page is already open.</summary>
    internal static event Action? Sent;

    /// <summary>Sends songs to the Beat grid page and shows it.</summary>
    public static void Edit(IReadOnlyList<TrackFile> tracks)
    {
        if (tracks.Count == 0) return;
        lock (Pending) { Pending.Clear(); Pending.AddRange(tracks); }
        App.MainWindow?.ShowPage("grid");
        Sent?.Invoke();
    }

    internal static List<TrackFile> Take()
    {
        lock (Pending)
        {
            var list = Pending.ToList();
            Pending.Clear();
            return list;
        }
    }
}

/// <summary>
/// Beat-grid editor: the songs sent here in a list, the whole song as an overview, and the detailed waveform with the
/// grid on top. Grid lines can be dragged (Ctrl-drag changes the tempo), and every change glides into place. Saving
/// stores the grid for each changed song; it is used by every Rekordbox USB export and for the BPM tag.
/// </summary>
public sealed partial class BeatGridPage : Page
{
    private const int Fps = TrackAnalyzer.FramesPerSecond;
    private const double MaxPxPerSecond = 4000;
    private const double GrabDistance = 6; // pixels either side of a line that pick it up

    private readonly List<TrackFile> _tracks = [];
    private TrackFile? _track;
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
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer;
    private TrackAnalysis? _analysis;
    private ushort[] _overview = [];
    private TempoResult? _detected;
    private double _duration;
    private int _top = 31; // the song's loud level (98th percentile), so the waveform isn't a solid block
    private double _lastPosition;
    private readonly List<DateTime> _taps = [];
    private bool _loadingBpm;

    // The grid and the view: the target values, and the values shown, which glide towards them.
    private double _bpm = 120, _first; // _first: a bar's first beat, analysis timeline
    private double _bpmShown = 120, _firstShown;
    private double _view, _viewShown; // the time at the left edge
    private double _pps = 200, _ppsShown = 200; // pixels per second
    private bool _zooming;
    private double _zoomAnchorTime, _zoomAnchorX;
    private bool _animating;
    private TimeSpan _lastFrame;

    // The waveform is drawn a screen either side of the view, so moving around doesn't redraw it every frame.
    private double _bufStart, _bufEnd, _bufPps;

    private readonly List<Rectangle> _lines = [];

    // Dragging: the view (empty space), a grid line, or the overview.
    private enum Drag { None, View, Line, Overview }
    private Drag _drag;
    private double _dragX, _dragViewStart;
    private int _dragBeat, _dragAnchorBeat;
    private double _dragFirst, _dragPeriod;
    private bool _dragTempo;

    // The player plays on the same timeline as rekordbox, which is this much later than the analysis's.
    private static double PlayerToAnalysis(double seconds) => seconds - AnlzWriter.GridOffsetSeconds;

    public BeatGridPage()
    {
        InitializeComponent();
        _click.Source = MediaSource.CreateFromStream(ClickSound(), "audio/wav");
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(16);
        _timer.Tick += (_, _) => OnTick();
        BeatGridQueue.Sent += () => DispatcherQueue.TryEnqueue(TakeQueue);
        ShowEmpty();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _timer.Start();
        TakeQueue();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _timer.Stop();
        _player.Pause();
        PlayIcon.Glyph = "";
    }

    /// <summary>Adds songs sent from elsewhere to the list and opens the first of them.</summary>
    private void TakeQueue()
    {
        var sent = BeatGridQueue.Take();
        if (sent.Count == 0) return;
        Stash();
        foreach (var t in sent)
            if (!_tracks.Any(x => string.Equals(x.Path, t.Path, StringComparison.OrdinalIgnoreCase)))
                _tracks.Add(t);
        var first = _tracks.FindIndex(x => string.Equals(x.Path, sent[0].Path, StringComparison.OrdinalIgnoreCase));
        FillList();
        Open(first);
        SelectInList(first);
    }

    private void ShowEmpty()
    {
        var empty = _tracks.Count == 0;
        EmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        Editor.Opacity = empty ? 0.5 : 1;
        Editor.IsHitTestVisible = !empty;
        if (empty) SongText.Text = "No song open";
    }

    private static string SongName(TrackFile t) =>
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
                        new TextBlock { Text = marks + SongName(t), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap },
                        new TextBlock { Text = bpm is { } b ? $"{b:0.00} BPM" : "Not analyzed", Opacity = 0.6, FontSize = 12 },
                    },
                },
            };
            SongList.Items.Add(item);
            if (selected.Contains(i) || (selected.Count == 0 && i == _index)) SongList.SelectedItems.Add(item);
        }
        CountText.Text = _tracks.Count == 1 ? "1 song" : $"{_tracks.Count} songs";
        _loadingList = false;
        ShowEmpty();
    }

    private void SelectInList(int index)
    {
        if (index < 0 || index >= SongList.Items.Count) return;
        _loadingList = true;
        SongList.SelectedItems.Clear();
        SongList.SelectedItems.Add(SongList.Items[index]);
        SongList.ScrollIntoView(SongList.Items[index]);
        _loadingList = false;
    }

    /// <summary>Switches to another song, keeping the grid being edited for this one.</summary>
    private void Open(int index)
    {
        if (_tracks.Count == 0) return;
        Stash();
        _index = Math.Clamp(index, 0, _tracks.Count - 1);
        var track = _track = _tracks[_index];
        SongText.Text = SongName(track);
        _player.Pause();
        PlayIcon.Glyph = "";
        _player.Source = MediaSource.CreateFromUri(new Uri(track.Path));
        _analysis = null;
        LoadingText.Visibility = Visibility.Visible;
        WaveImage.Source = null;
        OverviewImage.Source = null;
        foreach (var l in _lines) l.Visibility = Visibility.Collapsed;
        _ = LoadAsync(track);
    }

    private void Stash()
    {
        if (_analysis is null || _track is null) return;
        if (_states.GetValueOrDefault(_track.Path) is not { } state) return;
        state.Bpm = _bpm;
        state.First = _first;
    }

    private void MarkDirty()
    {
        SavedText.Text = "";
        if (_track is null || _states.GetValueOrDefault(_track.Path) is not { } state) return;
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
        _duration = Math.Max(1, analysis.ColorDetail.Length / (double)Fps);
        _overview = WaveformRenderer.Overview(analysis);
        _top = WaveformRenderer.Top(analysis.ColorDetail);
        var state = StateFor(track, analysis)!;
        _bpm = _bpmShown = state.Bpm;
        _first = _firstShown = state.First;
        _pps = _ppsShown = 200;
        _view = _viewShown = ClampView(_first - 1, _pps);
        _bufPps = 0;
        LoadingText.Visibility = Visibility.Collapsed;
        var length = TimeSpan.FromSeconds(_duration);
        var detectedText = _detected is null ? "no clear beat found" : $"detected {_detected.Bpm:0.00} BPM" + (_detected.IsConfident ? "" : " (estimated)");
        SongInfo.Text = string.Join(" · ", new[] { $"{(int)length.TotalMinutes}:{length.Seconds:00}", analysis.Key?.Name, detectedText }.Where(x => !string.IsNullOrEmpty(x)))
                        + (BeatGrids.Edit(track.Path) is not null ? " · grid set by hand" : "");
        ShowBpm();
        RenderOverview();
        Render();
        ShowPosition();
    }

    private void SongList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingList || SongList.SelectedItems.Count != 1) return;
        var index = (int)((ListViewItem)SongList.SelectedItems[0]).Tag;
        if (index != _index || _analysis is null) Open(index);
    }

    private void Previous_Click(object sender, RoutedEventArgs e) => Step(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => Step(+1);

    private void Step(int by)
    {
        if (_tracks.Count < 2) return;
        Open((_index + by + _tracks.Count) % _tracks.Count);
        SelectInList(_index);
    }

    /// <summary>The same change to every song ticked in the list.</summary>
    private void Bulk_Click(object sender, RoutedEventArgs e)
    {
        Stash();
        var op = (string)((FrameworkElement)sender).Tag;
        foreach (var i in SongList.SelectedItems.OfType<ListViewItem>().Select(i => (int)i.Tag).ToList())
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
            if (i == _index) { _bpm = st.Bpm; _first = st.First; ShowBpm(); GridChanged(); }
        }
        SavedText.Text = "";
        FillList();
    }

    /// <summary>The time of a bar's first beat for a detected grid (which may start mid-bar).</summary>
    private static double BarStart(TempoResult tempo) =>
        TempoDetector.Grid(tempo, tempo.FirstBeatSeconds + 60 / tempo.Bpm * 8).First(b => b.BeatInBar == 1).Seconds;

    private double Period => 60 / _bpm;

    // ---------- view ----------

    private double AreaWidth => Math.Max(1, WaveArea.ActualWidth);

    /// <summary>Zoomed all the way out, the whole song fills the view.</summary>
    private double MinPps => AreaWidth / _duration;

    /// <summary>The view never goes past either end of the song.</summary>
    private double ClampView(double start, double pps) => Math.Clamp(start, 0, Math.Max(0, _duration - AreaWidth / pps));

    /// <summary>Starts the frame loop that glides the shown grid and view towards their targets.</summary>
    private void Animate()
    {
        if (_animating) { return; }
        _animating = true;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, object e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        var dt = _lastFrame == TimeSpan.Zero ? 1 / 60.0 : Math.Clamp((now - _lastFrame).TotalSeconds, 0.001, 0.1);
        _lastFrame = now;
        var k = 1 - Math.Exp(-dt / 0.06); // about 60 ms to settle most of the way

        static double Toward(double shown, double target, double k, double close) =>
            Math.Abs(target - shown) < close ? target : shown + (target - shown) * k;

        _ppsShown = Toward(_ppsShown, _pps, k, _pps * 0.001);
        if (_zooming)
        {
            _viewShown = ClampView(_zoomAnchorTime - _zoomAnchorX / _ppsShown, _ppsShown);
            if (_ppsShown == _pps) _zooming = false;
        }
        else _viewShown = Toward(_viewShown, _view, k, 0.5 / _pps);
        _firstShown = Toward(_firstShown, _first, k, 0.0002);
        _bpmShown = Toward(_bpmShown, _bpm, k, 0.0005);

        var settled = _ppsShown == _pps && _viewShown == _view && _firstShown == _first && _bpmShown == _bpm;
        Render();
        if (!settled) return;
        CompositionTarget.Rendering -= OnFrame;
        _animating = false;
        Render(); // with the waveform drawn sharply at the final zoom
    }

    /// <summary>Places everything for the shown values; redraws the waveform only when the view leaves what was drawn.</summary>
    private void Render()
    {
        if (_analysis is null) return;
        var visible = AreaWidth / _ppsShown;
        var zoomedSince = Math.Abs(_bufPps - _ppsShown) > 0.01 * _ppsShown;
        if ((zoomedSince && !_animating) || _bufPps == 0 || _viewShown < _bufStart - 1e-6 || _viewShown + visible > _bufEnd + 1e-6)
            RenderBuffer();

        // Stretch the drawn part to the shown zoom (exact once the animation settles).
        Canvas.SetLeft(WaveImage, (_bufStart - _viewShown) * _ppsShown);
        WaveImage.Width = Math.Max(1, (_bufEnd - _bufStart) * _ppsShown);
        WaveImage.Height = WaveArea.ActualHeight;

        PlaceLines();
        MovePlayhead();
        PlaceViewport();
    }

    /// <summary>Draws the waveform from a screen before the view to a screen after it, at the shown zoom.</summary>
    private void RenderBuffer()
    {
        if (_analysis is null) return;
        var scale = Math.Clamp(WaveArea.XamlRoot?.RasterizationScale ?? 1, 1, 2);
        var visible = AreaWidth / _ppsShown;
        _bufStart = Math.Max(0, _viewShown - visible);
        _bufEnd = Math.Min(_duration, _viewShown + 2 * visible);
        _bufPps = _ppsShown;
        var pxPerSecond = _ppsShown * scale;
        var width = Math.Clamp((int)Math.Ceiling((_bufEnd - _bufStart) * pxPerSecond), 1, 16000);
        var height = Math.Max(1, (int)(WaveArea.ActualHeight * scale));
        var pixels = new byte[width * height * 4];
        var detail = _analysis.ColorDetail;
        var secondsPerPx = (_bufEnd - _bufStart) / width;
        for (var x = 0; x < width; x++)
        {
            var t0 = _bufStart + x * secondsPerPx;
            var t1 = t0 + secondsPerPx;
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
        WaveImage.Source = WaveformRenderer.ToBitmap(pixels, width, height);
    }

    /// <summary>The grid lines over the whole song (from its start to its end), at exact (sub-pixel) positions.</summary>
    private void PlaceLines()
    {
        var period = 60 / _bpmShown;
        var height = WaveArea.ActualHeight;
        var visible = AreaWidth / _ppsShown;
        // Thin out lines that would crowd together: beats, then bars only, then every few bars.
        var step = period * _ppsShown >= 6 ? 1 : 4;
        while (step * period * _ppsShown < 10) step *= 2;
        var from = Math.Max(0, _viewShown);
        var to = Math.Min(_duration, _viewShown + visible);
        var k = (int)Math.Ceiling((from - _firstShown) / period);
        k = (int)Math.Ceiling(k / (double)step) * step;
        var used = 0;
        for (; ; k += step)
        {
            var t = _firstShown + k * period;
            if (t > to) break;
            if (t < from) continue;
            var bar = ((k % 4) + 4) % 4 == 0;
            if (used == _lines.Count)
            {
                var rect = new Rectangle { IsHitTestVisible = false };
                _lines.Add(rect);
                GridCanvas.Children.Add(rect);
            }
            var line = _lines[used++];
            line.Visibility = Visibility.Visible;
            line.Width = bar ? 2 : 1;
            line.Height = height;
            line.Fill = bar ? BarBrush : BeatBrush;
            Canvas.SetLeft(line, (t - _viewShown) * _ppsShown - line.Width / 2);
            if (used > 2000) break;
        }
        for (var i = used; i < _lines.Count; i++) _lines[i].Visibility = Visibility.Collapsed;
        PlaceBarNumbers(period, from, to);
        PlaceRuler(from, to);
    }

    private readonly List<TextBlock> _barLabels = [];
    private readonly List<(TextBlock Label, Rectangle Tick)> _rulerMarks = [];

    /// <summary>Bar numbers above the red lines (bar 1 is the first bar that starts in the song), thinned out when crowded.</summary>
    private void PlaceBarNumbers(double period, double from, double to)
    {
        var bar = 4 * period;
        var b0 = _firstShown - Math.Floor(_firstShown / bar) * bar; // the first bar start in the song
        var every = 1;
        while (every * bar * _ppsShown < 30) every *= 2;
        var n = (int)Math.Ceiling((from - b0) / bar);
        n = (int)Math.Ceiling(n / (double)every) * every;
        var used = 0;
        for (; ; n += every)
        {
            var t = b0 + n * bar;
            if (t > to || used > 500) break;
            if (used == _barLabels.Count)
            {
                var label = new TextBlock { FontSize = 11, Foreground = BarBrush, IsHitTestVisible = false };
                _barLabels.Add(label);
                BarNumbers.Children.Add(label);
            }
            var tb = _barLabels[used++];
            tb.Visibility = Visibility.Visible;
            tb.Text = (n + 1).ToString();
            Canvas.SetLeft(tb, (t - _viewShown) * _ppsShown + 3);
            Canvas.SetTop(tb, 3);
        }
        for (var i = used; i < _barLabels.Count; i++) _barLabels[i].Visibility = Visibility.Collapsed;
    }

    /// <summary>A time ruler under the waveform, with a sensible step for the zoom.</summary>
    private void PlaceRuler(double from, double to)
    {
        double[] steps = [0.1, 0.25, 0.5, 1, 2, 5, 10, 15, 30, 60, 120];
        var step = steps.FirstOrDefault(x => x * _ppsShown >= 70, 120);
        var used = 0;
        for (var t = Math.Ceiling(from / step) * step; t <= to && used < 300; t += step)
        {
            if (used == _rulerMarks.Count)
            {
                var label = new TextBlock { FontSize = 11, Opacity = 0.6, IsHitTestVisible = false };
                var tick = new Rectangle { Width = 1, Height = 5, Fill = BeatBrush, Opacity = 0.6, IsHitTestVisible = false };
                _rulerMarks.Add((label, tick));
                Ruler.Children.Add(label);
                Ruler.Children.Add(tick);
            }
            var (tb, mark) = _rulerMarks[used++];
            tb.Visibility = mark.Visibility = Visibility.Visible;
            var time = TimeSpan.FromSeconds(t);
            tb.Text = step < 1 ? $"{(int)time.TotalMinutes}:{time.Seconds:00}.{time.Milliseconds / 100}" : $"{(int)time.TotalMinutes}:{time.Seconds:00}";
            var x = (t - _viewShown) * _ppsShown;
            Canvas.SetLeft(mark, x);
            Canvas.SetLeft(tb, x + 3);
            Canvas.SetTop(tb, 3);
        }
        for (var i = used; i < _rulerMarks.Count; i++) _rulerMarks[i].Label.Visibility = _rulerMarks[i].Tick.Visibility = Visibility.Collapsed;
    }

    /// <summary>The playhead's bar, beat in the bar and time, under the toolbar.</summary>
    private void ShowPosition()
    {
        var t = PlayerToAnalysis(_player.PlaybackSession.Position.TotalSeconds);
        var time = TimeSpan.FromSeconds(Math.Max(0, t));
        TimeText.Text = $"{(int)time.TotalMinutes}:{time.Seconds:00}.{time.Milliseconds / 10:00}";
        if (_analysis is null || _bpm <= 0) return;
        var k = (int)Math.Floor((t - _first) / Period + 1e-6);
        var beat = ((k % 4) + 4) % 4;
        var bar = 4 * Period;
        var b0 = _first - Math.Floor(_first / bar) * bar;
        BarText.Text = $"Bar {Math.Max(0, (int)Math.Floor((t - b0) / bar + 1e-6) + 1)}";
        for (var i = 0; i < BeatDots.Children.Count; i++)
            ((Microsoft.UI.Xaml.Shapes.Ellipse)BeatDots.Children[i]).Opacity = i == beat ? 1 : 0.35;
    }

    private static readonly SolidColorBrush BarBrush = new(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x45, 0x45));
    private static readonly SolidColorBrush BeatBrush = new(Windows.UI.Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF));

    /// <summary>The whole song with the bars marked, drawn again when the grid changes.</summary>
    private void RenderOverview()
    {
        if (_analysis is null || Overview.ActualWidth < 2) return;
        var bars = new List<double>();
        var bar = 4 * Period;
        for (var t = _first - Math.Floor(_first / bar) * bar; t < _duration; t += bar) bars.Add(t / _duration);
        OverviewImage.Source = WaveformRenderer.Draw(_overview, (int)Overview.ActualWidth, (int)Math.Max(8, Overview.ActualHeight), bars);
        PlaceViewport();
    }

    private void PlaceViewport()
    {
        if (_analysis is null) return;
        var w = Overview.ActualWidth;
        var left = _viewShown / _duration * w;
        var width = Math.Min(w, AreaWidth / _ppsShown / _duration * w);
        Canvas.SetLeft(Viewport, Math.Clamp(left, 0, Math.Max(0, w - width)));
        Viewport.Width = Math.Max(6, width);
        Viewport.Height = Overview.ActualHeight;
    }

    private void MovePlayhead()
    {
        var t = PlayerToAnalysis(_player.PlaybackSession.Position.TotalSeconds);
        Playhead.Height = WaveArea.ActualHeight;
        Canvas.SetLeft(Playhead, (t - _viewShown) * _ppsShown - 1);
        if (_analysis is null) return;
        OverviewPlayhead.Height = Overview.ActualHeight;
        Canvas.SetLeft(OverviewPlayhead, Math.Clamp(t / _duration, 0, 1) * Overview.ActualWidth - 1);
    }

    /// <summary>The grid target changed: glide to it, and redraw the overview's bar marks.</summary>
    private void GridChanged()
    {
        Animate();
        RenderOverview();
    }

    private void WaveArea_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // The waveform is drawn wider than the view: keep it inside the card.
        WaveArea.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        BarNumbers.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, 20) };
        Ruler.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, 20) };
        if (_analysis is null) return;
        _pps = _ppsShown = Math.Max(_pps, MinPps);
        _view = _viewShown = ClampView(_view, _pps);
        _bufPps = 0;
        RenderOverview();
        Render();
    }

    // ---------- playback, metronome ----------

    private void OnTick()
    {
        var pos = _player.PlaybackSession.Position.TotalSeconds;
        if (_player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing && _analysis is not null)
        {
            // Keep the playhead in view (gliding, not jumping).
            var t = PlayerToAnalysis(pos);
            var visible = AreaWidth / _pps;
            if (_drag == Drag.None && (t > _view + visible * 0.85 || t < _view))
            {
                _view = ClampView(t - visible * 0.15, _pps);
                Animate();
            }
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
        ShowPosition();
    }

    private void Play_Click(object sender, RoutedEventArgs e) => TogglePlay();

    private void TogglePlay()
    {
        if (_track is null) return;
        if (_player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
        {
            _player.Pause();
            PlayIcon.Glyph = "";
        }
        else
        {
            App.Player.Stop(); // not on top of the main player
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

    /// <summary>The grid line nearest <paramref name="x"/> (its beat number from beat 1), if one is within reach.</summary>
    private int? LineAt(double x)
    {
        if (_analysis is null) return null;
        var period = 60 / _bpmShown;
        if (period * _ppsShown < 2 * GrabDistance) return null; // lines too close together to pick one
        var t = _viewShown + x / _ppsShown;
        var k = (int)Math.Round((t - _firstShown) / period);
        var lineT = _firstShown + k * period;
        if (lineT < 0 || lineT > _duration) return null;
        return Math.Abs((lineT - _viewShown) * _ppsShown - x) <= GrabDistance ? k : null;
    }

    private void Wave_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (_analysis is null) return;
        var p = e.GetCurrentPoint(WaveArea);
        var delta = p.Properties.MouseWheelDelta;
        if (p.Properties.IsHorizontalMouseWheel || e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Shift))
        {
            // Sideways: scroll through the song.
            _view = ClampView(_view - delta / 120.0 * (AreaWidth / _pps) * 0.15 * (p.Properties.IsHorizontalMouseWheel ? -1 : 1), _pps);
            _zooming = false;
        }
        else
        {
            // Zoom around the point under the mouse.
            _zoomAnchorX = p.Position.X;
            _zoomAnchorTime = _viewShown + p.Position.X / _ppsShown;
            _pps = Math.Clamp(_pps * Math.Pow(1.25, delta / 120.0), MinPps, MaxPxPerSecond);
            _view = ClampView(_zoomAnchorTime - _zoomAnchorX / _pps, _pps);
            _zooming = true;
        }
        Animate();
        e.Handled = true;
    }

    /// <summary>Zoom in or out around the middle of the view, or show the whole song.</summary>
    private void Zoom_Click(object sender, RoutedEventArgs e)
    {
        if (_analysis is null) return;
        var tag = (string)((FrameworkElement)sender).Tag;
        _zoomAnchorX = AreaWidth / 2;
        _zoomAnchorTime = _viewShown + _zoomAnchorX / _ppsShown;
        _pps = tag switch
        {
            "in" => Math.Min(MaxPxPerSecond, _pps * 1.6),
            "out" => Math.Max(MinPps, _pps / 1.6),
            _ => MinPps,
        };
        _view = ClampView(_zoomAnchorTime - _zoomAnchorX / _pps, _pps);
        _zooming = true;
        Animate();
    }

    private void Wave_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_analysis is null) return;
        var x = e.GetCurrentPoint(WaveArea).Position.X;
        _dragX = x;
        WaveArea.CapturePointer(e.Pointer);
        if (LineAt(x) is { } k)
        {
            // Pick up a grid line. Ctrl: stretch the tempo around the bar line before it (or the one before that).
            _drag = Drag.Line;
            _dragBeat = k;
            _dragFirst = _first;
            _dragPeriod = Period;
            _dragTempo = e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control);
            var a = (int)Math.Floor(k / 4.0) * 4;
            _dragAnchorBeat = a == k ? a - 4 : a;
            _firstShown = _first;
            _bpmShown = _bpm;
            e.Handled = true;
            return;
        }
        _drag = Drag.View;
        _dragViewStart = _viewShown;
    }

    private void Wave_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var x = e.GetCurrentPoint(WaveArea).Position.X;
        switch (_drag)
        {
            case Drag.View:
                _view = _viewShown = ClampView(_dragViewStart - (x - _dragX) / _ppsShown, _ppsShown);
                _zooming = false;
                Render();
                break;
            case Drag.Line:
                DragLine(x, e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Menu));
                break;
            default:
                WaveArea.SetCursor(LineAt(x) is null ? InputSystemCursorShape.Arrow : InputSystemCursorShape.SizeWestEast);
                break;
        }
    }

    /// <summary>Moves the line being dragged to <paramref name="x"/>: the whole grid follows, or (Ctrl) the tempo stretches.</summary>
    private void DragLine(double x, bool noSnap)
    {
        var t = _viewShown + x / _ppsShown;
        if (!noSnap) t = SnapNear(t);
        if (_dragTempo)
        {
            var anchorTime = _dragFirst + _dragAnchorBeat * _dragPeriod;
            var period = (t - anchorTime) / (_dragBeat - _dragAnchorBeat);
            if (period <= 60 / 250.0 || period >= 60 / 40.0) return;
            _bpm = 60 / period;
            _first = anchorTime - _dragAnchorBeat * period;
            ShowBpm();
            DragText.Text = $"{_bpm:0.00} BPM";
        }
        else
        {
            _first = t - _dragBeat * _dragPeriod;
            var shift = (_first - _dragFirst) * 1000;
            DragText.Text = _dragBeat % 4 == 0 ? $"Beat 1 · {shift:+0;-0} ms" : $"{shift:+0;-0} ms";
        }
        _firstShown = _first;
        _bpmShown = _bpm;
        DragBadge.Visibility = Visibility.Visible;
        Canvas.SetLeft(DragBadge, Math.Clamp(x + 8, 0, Math.Max(0, AreaWidth - 120)));
        Canvas.SetTop(DragBadge, 6);
        MarkDirty();
        Render();
    }

    private void Wave_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var x = e.GetCurrentPoint(WaveArea).Position.X;
        var was = _drag;
        _drag = Drag.None;
        WaveArea.ReleasePointerCapture(e.Pointer);
        DragBadge.Visibility = Visibility.Collapsed;
        if (was == Drag.Line) { RenderOverview(); return; }
        // A click (not a drag) moves the playhead there.
        if (was == Drag.View && Math.Abs(x - _dragX) < 3)
        {
            _player.PlaybackSession.Position = TimeSpan.FromSeconds(Math.Max(0, _viewShown + x / _ppsShown + AnlzWriter.GridOffsetSeconds));
            MovePlayhead();
            ShowPosition();
        }
    }

    private void Wave_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_drag == Drag.None) WaveArea.SetCursor(InputSystemCursorShape.Arrow);
    }

    private void Wave_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_analysis is null || LineAt(e.GetPosition(WaveArea).X) is not null) return;
        SetBeatOne(Snap(_viewShown + e.GetPosition(WaveArea).X / _ppsShown));
    }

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

    /// <summary>While dragging: the nearest clear rise (a transient) within 25 ms, or <paramref name="t"/> itself.</summary>
    private double SnapNear(double t)
    {
        if (_analysis is null) return t;
        var d = _analysis.Detail;
        int from = Math.Max(1, (int)((t - 0.025) * Fps)), to = Math.Min(d.Length - 1, (int)((t + 0.025) * Fps));
        int best = -1, rise = 3; // at least this much of a jump (out of 31) to count
        for (var f = from; f <= to; f++)
        {
            var r = (d[f] & 31) - (d[f - 1] & 31);
            if (r > rise) { rise = r; best = f; }
        }
        return best < 0 ? t : best / (double)Fps;
    }

    private void SetBeatOne(double t)
    {
        _first = t;
        MarkDirty();
        GridChanged();
    }

    private void SetHere_Click(object sender, RoutedEventArgs e) =>
        SetBeatOne(PlayerToAnalysis(_player.PlaybackSession.Position.TotalSeconds));

    // ---------- overview ----------

    private void Overview_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_analysis is null) return;
        _drag = Drag.Overview;
        Overview.CapturePointer(e.Pointer);
        MoveViewTo(e.GetCurrentPoint(Overview).Position.X, glide: true);
    }

    private void Overview_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_drag == Drag.Overview) MoveViewTo(e.GetCurrentPoint(Overview).Position.X, glide: false);
    }

    private void Overview_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _drag = Drag.None;
        Overview.ReleasePointerCapture(e.Pointer);
    }

    /// <summary>Centres the view on a point of the overview.</summary>
    private void MoveViewTo(double x, bool glide)
    {
        var t = x / Math.Max(1, Overview.ActualWidth) * _duration;
        _view = ClampView(t - AreaWidth / _pps / 2, _pps);
        _zooming = false;
        if (glide) { Animate(); return; }
        _viewShown = _view;
        Render();
    }

    private void Page_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is NumberBox or TextBox) return;
        switch (e.Key)
        {
            case Windows.System.VirtualKey.Space: TogglePlay(); e.Handled = true; break;
            case Windows.System.VirtualKey.B: SetHere_Click(this, new RoutedEventArgs()); e.Handled = true; break;
            case Windows.System.VirtualKey.T: Tap_Click(this, new RoutedEventArgs()); e.Handled = true; break;
            case Windows.System.VirtualKey.PageDown: Step(+1); e.Handled = true; break;
            case Windows.System.VirtualKey.PageUp: Step(-1); e.Handled = true; break;
            case Windows.System.VirtualKey.Left: Nudge(-0.001 * (IsShift ? 10 : 1)); e.Handled = true; break;
            case Windows.System.VirtualKey.Right: Nudge(0.001 * (IsShift ? 10 : 1)); e.Handled = true; break;
        }
    }

    private static bool IsShift =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    // ---------- tempo ----------

    private void ShowBpm()
    {
        _loadingBpm = true;
        BpmBox.Value = Math.Round(_bpm, 2);
        _loadingBpm = false;
    }

    private void Bpm_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loadingBpm || double.IsNaN(sender.Value) || sender.Value < 40 || _analysis is null) return;
        _bpm = sender.Value;
        MarkDirty();
        GridChanged();
    }

    private void Double_Click(object sender, RoutedEventArgs e) { _bpm = Math.Min(250, _bpm * 2); ShowBpm(); MarkDirty(); GridChanged(); }
    private void Half_Click(object sender, RoutedEventArgs e) { _bpm = Math.Max(40, _bpm / 2); ShowBpm(); MarkDirty(); GridChanged(); }

    private void Tap_Click(object sender, RoutedEventArgs e)
    {
        if (_analysis is null) return;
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
        GridChanged();
    }

    // ---------- nudge, reset, save ----------

    private void Nudge_Click(object sender, RoutedEventArgs e)
    {
        var tag = (string)((FrameworkElement)sender).Tag;
        Nudge(tag switch
        {
            "half" => Period / 2,
            "-half" => -Period / 2,
            "beat" => Period,
            "-beat" => -Period,
            _ => double.Parse(tag, System.Globalization.CultureInfo.InvariantCulture),
        });
    }

    private void Nudge(double seconds)
    {
        if (_analysis is null) return;
        _first += seconds;
        MarkDirty();
        GridChanged();
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (_detected is null) return;
        _bpm = _detected.Bpm;
        _first = BarStart(_detected);
        ShowBpm();
        MarkDirty();
        GridChanged();
    }

    /// <summary>Forgets unsaved changes for every song and shows this one as saved (or detected).</summary>
    private void Discard_Click(object sender, RoutedEventArgs e)
    {
        _states.Clear();
        FillList();
        if (_track is not null && _analysis is not null)
        {
            var state = StateFor(_track, _analysis)!;
            _bpm = state.Bpm;
            _first = state.First;
            ShowBpm();
            GridChanged();
        }
        SavedText.Text = "Changes discarded";
    }

    /// <summary>Saves every song whose grid was changed.</summary>
    private void Save_Click(object sender, RoutedEventArgs e)
    {
        Stash();
        var saved = 0;
        foreach (var (path, st) in _states.Where(kv => kv.Value.Dirty))
        {
            // Keep the anchor near the start of the song (a bar start, so beat numbering is unchanged).
            var bar = 60 / st.Bpm * 4;
            BeatGrids.Save(path, Math.Round(st.Bpm, 2), st.First - Math.Floor(st.First / bar) * bar);
            st.Dirty = false;
            st.Estimated = false;
            saved++;
        }
        FillList();
        SavedText.Text = saved == 0 ? "Nothing to save" : saved == 1 ? "Saved" : $"Saved {saved} songs";
    }
}
