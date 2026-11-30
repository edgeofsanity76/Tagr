using Microsoft.UI.Dispatching;
using Tagr.Core.Models;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Tagr.App.ViewModels;

/// <summary>A song in the play queue.</summary>
public sealed record PlayerItem(string Path, string Title, string Artist)
{
    public static PlayerItem From(TrackFile t) =>
        new(t.Path, t.Current.Title ?? t.ParsedName.Title, t.Current.Artist ?? t.ParsedName.Artist ?? "Unknown artist");
}

/// <summary>Plays MP3s and playlists through Windows' media player. Shown as the bar at the bottom of the window.</summary>
public sealed class PlayerViewModel : ObservableObject, IDisposable
{
    /// <summary>Stops playback and releases the media player (when the app closes).</summary>
    public void Dispose()
    {
        _timer.Stop();
        _player.Pause();
        _player.Source = null;
        _player.Dispose();
    }

    private readonly MediaPlayer _player = new() { AudioCategory = MediaPlayerAudioCategory.Media, Volume = 0.8 };
    private readonly DispatcherQueue _ui = DispatcherQueue.GetForCurrentThread();
    private readonly DispatcherQueueTimer _timer;
    private IReadOnlyList<PlayerItem> _queue = [];
    private int _index = -1;
    private bool _isPlaying;
    private double _position;
    private double _duration;
    private bool _updatingPosition;
    private string _error = "";

    public PlayerViewModel()
    {
        _player.MediaEnded += (_, _) => _ui.TryEnqueue(() => { if (!Move(+1)) Stop(); });
        _player.MediaFailed += (_, e) => _ui.TryEnqueue(() =>
        {
            Error = $"Couldn't play {System.IO.Path.GetFileName(Current?.Path)}: {e.ErrorMessage}";
            if (!Move(+1)) Stop();
        });
        _player.PlaybackSession.PlaybackStateChanged += (s, _) => _ui.TryEnqueue(() =>
            IsPlaying = s.PlaybackState is MediaPlaybackState.Playing or MediaPlaybackState.Opening or MediaPlaybackState.Buffering);
        _player.PlaybackSession.NaturalDurationChanged += (s, _) => _ui.TryEnqueue(() => Duration = s.NaturalDuration.TotalSeconds);

        // Poll the position a few times a second rather than on every change, which would flood the UI.
        _timer = _ui.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(250);
        _timer.Tick += (_, _) =>
        {
            _updatingPosition = true;
            Position = _player.PlaybackSession.Position.TotalSeconds;
            _updatingPosition = false;
        };
    }

    public PlayerItem? Current => _index >= 0 && _index < _queue.Count ? _queue[_index] : null;
    public bool HasQueue => Current is not null;
    public string Title => Current?.Title ?? "";
    public string Artist => Current?.Artist ?? "";
    public string QueueText => _queue.Count > 1 ? $"{_index + 1} of {_queue.Count}" : "";
    public bool CanGoNext => _index + 1 < _queue.Count;

    public bool IsPlaying
    {
        get => _isPlaying;
        private set { if (SetProperty(ref _isPlaying, value)) OnPropertyChanged(nameof(PlayPauseGlyph)); }
    }

    /// <summary>Pause or play icon for the main button.</summary>
    public string PlayPauseGlyph => IsPlaying ? "" : "";

    /// <summary>Seconds into the song. Setting it (by dragging the slider) jumps there.</summary>
    public double Position
    {
        get => _position;
        set
        {
            if (!SetProperty(ref _position, value)) return;
            OnPropertyChanged(nameof(PositionText));
            if (!_updatingPosition && Math.Abs(_player.PlaybackSession.Position.TotalSeconds - value) > 1)
                _player.PlaybackSession.Position = TimeSpan.FromSeconds(value);
        }
    }

    public double Duration
    {
        get => _duration;
        private set { if (SetProperty(ref _duration, Math.Max(0, value))) OnPropertyChanged(nameof(DurationText)); }
    }

    public string PositionText => Format(_position);
    public string DurationText => Format(_duration);

    /// <summary>0 to 100.</summary>
    public double Volume
    {
        get => _player.Volume * 100;
        set { _player.Volume = Math.Clamp(value / 100, 0, 1); OnPropertyChanged(); }
    }

    /// <summary>The last file that couldn't be played, if any.</summary>
    public string Error { get => _error; private set { if (SetProperty(ref _error, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => _error.Length > 0;

    /// <summary>Plays <paramref name="queue"/> starting at <paramref name="start"/>, then carries on through the rest.</summary>
    public void Play(IReadOnlyList<PlayerItem> queue, int start = 0)
    {
        if (queue.Count == 0) return;
        _queue = queue;
        _index = Math.Clamp(start, 0, queue.Count - 1);
        Error = "";
        Load();
    }

    public void PlayPause()
    {
        if (!HasQueue) return;
        if (IsPlaying) _player.Pause();
        else _player.Play();
    }

    public void Next() => Move(+1);

    /// <summary>Back to the start of the song, or to the previous song if it has only just started.</summary>
    public void Previous()
    {
        if (_player.PlaybackSession.Position > TimeSpan.FromSeconds(3) || _index == 0)
            _player.PlaybackSession.Position = TimeSpan.Zero;
        else
            Move(-1);
    }

    public void Stop()
    {
        _player.Pause();
        _player.Source = null;
        _timer.Stop();
        _queue = [];
        _index = -1;
        Position = 0;
        Duration = 0;
        IsPlaying = false;
        RaiseCurrentChanged();
    }

    private bool Move(int step)
    {
        var next = _index + step;
        if (next < 0 || next >= _queue.Count) return false;
        _index = next;
        Load();
        return true;
    }

    private void Load()
    {
        var item = _queue[_index];
        _player.Source = MediaSource.CreateFromUri(new Uri(item.Path));
        _player.Play();
        _timer.Start();
        _updatingPosition = true;
        Position = 0;
        _updatingPosition = false;
        Duration = 0;
        RaiseCurrentChanged();
    }

    private void RaiseCurrentChanged()
    {
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(HasQueue));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Artist));
        OnPropertyChanged(nameof(QueueText));
        OnPropertyChanged(nameof(CanGoNext));
    }

    private static string Format(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }
}
