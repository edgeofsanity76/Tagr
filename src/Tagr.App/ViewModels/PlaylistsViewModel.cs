using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Tagr.Core.Playlists;

namespace Tagr.App.ViewModels;

/// <summary>One song in the generated playlist.</summary>
public sealed class PlaylistRow(RankedTrack track) : ObservableObject
{
    private int _number;
    private string _startsAt = "";

    public RankedTrack Track { get; } = track;
    public string Title => Track.Title;
    public string Artist => Track.Artist;
    public string Year => Track.Year?.ToString() ?? "—";
    public string Genre => Track.Track.Current.Genre ?? "—";
    public string Length => PlaylistsViewModel.Format(Track.Duration, seconds: true);
    public string Reason => Track.Reason;
    public string Path => Track.Track.Path;

    public int Number { get => _number; set => SetProperty(ref _number, value); }

    /// <summary>When this song starts, counted from the start of the playlist (handy for planning a set).</summary>
    public string StartsAt { get => _startsAt; set => SetProperty(ref _startsAt, value); }
}

public sealed class PlaylistsViewModel : ObservableObject
{
    private int _themeIndex;
    private int _crowdIndex;
    private string _keywords = "";
    private string _genres = "";
    private double _fromYear = double.NaN;
    private double _toYear = double.NaN;
    private double _hours = 3;
    private bool _useOnlinePopularity = true;
    private bool _avoidExplicit;
    private string _name = "";
    private bool _isBusy;
    private string _statusText = "Choose a theme, who it's for and how long it should play, then press Create playlist.";
    private string _summaryText = "";
    private CancellationTokenSource? _cts;
    private int _seed = Environment.TickCount;

    public PlaylistsViewModel()
    {
        Rows.CollectionChanged += OnRowsChanged;
        ThemeIndex = 0;
    }

    public IReadOnlyList<string> ThemeNames { get; } = PlaylistTheme.Presets.Select(t => t.Name).ToList();
    public IReadOnlyList<string> CrowdNames { get; } = Crowd.Presets.Select(c => c.Name).ToList();

    /// <summary>The playlist. Drag to reorder; numbers and start times follow.</summary>
    public ObservableCollection<PlaylistRow> Rows { get; } = [];

    public int ThemeIndex
    {
        get => _themeIndex;
        set
        {
            if (value < 0 || value >= PlaylistTheme.Presets.Count) return;
            _themeIndex = value;
            OnPropertyChanged();
            // Load the preset into the editable boxes.
            var theme = PlaylistTheme.Presets[value];
            Keywords = string.Join(", ", theme.Keywords);
            Genres = string.Join(", ", theme.Genres);
            FromYear = theme.FromYear ?? double.NaN;
            ToYear = theme.ToYear ?? double.NaN;
            PlaylistName = $"{theme.Name} {DateTime.Now:yyyy-MM-dd}";
        }
    }

    public int CrowdIndex
    {
        get => _crowdIndex;
        set
        {
            if (value < 0 || !SetProperty(ref _crowdIndex, value)) return;
            if (Crowd.Presets[value].FamilyFriendly) AvoidExplicit = true; // sensible default for kids and teens
            OnPropertyChanged(nameof(CrowdHint));
        }
    }

    /// <summary>For example "Favours songs from 1978 to 2006".</summary>
    public string CrowdHint
    {
        get
        {
            var crowd = Crowd.Presets[_crowdIndex];
            if (crowd.IsEveryone) return "Songs from any year, popular ones first.";
            var (from, to) = crowd.Window(DateTime.Now.Year);
            return $"Favours songs from {from} to {to}, when this crowd was about {Crowd.NostalgiaFromAge}-{Crowd.NostalgiaToAge}.";
        }
    }

    public string Keywords { get => _keywords; set => SetProperty(ref _keywords, value ?? ""); }
    public string Genres { get => _genres; set => SetProperty(ref _genres, value ?? ""); }
    public double FromYear { get => _fromYear; set => SetProperty(ref _fromYear, value); }
    public double ToYear { get => _toYear; set => SetProperty(ref _toYear, value); }
    public double Hours { get => _hours; set => SetProperty(ref _hours, double.IsNaN(value) ? 3 : Math.Clamp(value, 0.25, 24)); }
    public bool UseOnlinePopularity { get => _useOnlinePopularity; set => SetProperty(ref _useOnlinePopularity, value); }
    public bool AvoidExplicit { get => _avoidExplicit; set => SetProperty(ref _avoidExplicit, value); }
    public string PlaylistName { get => _name; set => SetProperty(ref _name, value ?? ""); }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetProperty(ref _isBusy, value)) return;
            OnPropertyChanged(nameof(IsIdle));
            OnPropertyChanged(nameof(CanSave));
            OnPropertyChanged(nameof(ShowEmptyState));
        }
    }

    public bool IsIdle => !IsBusy;
    public bool CanSave => IsIdle && Rows.Count > 0;
    public bool HasPlaylist => Rows.Count > 0;
    public bool ShowEmptyState => !IsBusy && Rows.Count == 0;
    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

    /// <summary>For example "62 songs · 4h 02m (target 4h)".</summary>
    public string SummaryText { get => _summaryText; private set => SetProperty(ref _summaryText, value); }

    /// <summary>Creates a playlist. <paramref name="reshuffle"/> picks a different mix from the same settings.</summary>
    public async Task CreateAsync(bool reshuffle)
    {
        var library = App.Library.AllTracks;
        if (library.Count == 0)
        {
            StatusText = "Your library is empty. Add a folder on the Library page first.";
            return;
        }

        if (reshuffle || Rows.Count == 0) _seed = Random.Shared.Next();
        var preset = PlaylistTheme.Presets[_themeIndex];
        var theme = preset with
        {
            Keywords = Split(Keywords),
            Genres = Split(Genres),
            FromYear = double.IsNaN(FromYear) ? null : (int)FromYear,
            ToYear = double.IsNaN(ToYear) ? null : (int)ToYear,
        };
        var crowd = Crowd.Presets[_crowdIndex];
        var request = new PlaylistRequest(theme, crowd, TimeSpan.FromHours(Hours), _seed, AvoidExplicit)
        {
            LibraryRoots = App.Settings.LibraryFolders,
        };

        _cts = new CancellationTokenSource();
        IsBusy = true;
        try
        {
            IReadOnlyDictionary<string, Popularity>? popularity = null;
            if (UseOnlinePopularity)
            {
                // Only look up the songs that could make it in: the best few times as many as the playlist needs.
                var ranked = await Task.Run(() => PlaylistBuilder.Rank(library, request));
                var needed = (int)Math.Ceiling(request.Target.TotalMinutes / 3.8);
                var songs = ranked.Take(Math.Max(150, needed * 4))
                    .Select(r => (PlaylistBuilder.SongKey(r.Track), (string?)r.Artist, r.Title)).ToList();
                var progress = new Progress<(int Done, int Total)>(p =>
                    StatusText = p.Total == 0 ? "Using saved popularity…" : $"Checking how popular songs are on Deezer… {p.Done:N0} of {p.Total:N0}");
                popularity = await App.Popularity.GetAsync(songs, progress, _cts.Token);
            }

            StatusText = "Picking songs…";
            var playlist = await Task.Run(() => PlaylistBuilder.Build(library, request, popularity));

            Rows.Clear();
            foreach (var t in playlist.Tracks) Rows.Add(new PlaylistRow(t));

            StatusText = playlist.Tracks.Count == 0
                ? playlist.Candidates == 0
                    ? $"No songs in your library fit \"{theme.Name}\". Try other words, genres or years, or add a folder with suitable music."
                    : "No songs fit in that play time. Try a longer time."
                : playlist.Total < request.Target - TimeSpan.FromMinutes(5)
                    ? $"Only {playlist.Candidates:N0} songs in your library fit, so this is shorter than {Format(request.Target)}. Loosen the words, genres or years for more."
                    : $"Picked from {playlist.Candidates:N0} suitable songs" +
                      (popularity is null ? "." : ", most popular first.") +
                      (AvoidExplicit && popularity is null ? " Explicit songs can only be left out with online popularity on." : "");
        }
        catch (OperationCanceledException)
        {
            StatusText = "Stopped.";
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            IsBusy = false;
        }
    }

    public void Cancel() => _cts?.Cancel();

    public void Remove(PlaylistRow row) => Rows.Remove(row);

    public void Clear() => Rows.Clear();

    public string ToM3u() => PlaylistWriter.ToM3u(Rows.Select(r => r.Track));

    public string ToRekordboxXml() => PlaylistWriter.ToRekordboxXml(SafeName, Rows.Select(r => r.Track).ToList());

    /// <summary>The playlist name, usable as a file name.</summary>
    public string SafeName
    {
        get
        {
            var name = string.IsNullOrWhiteSpace(PlaylistName) ? "Playlist" : PlaylistName.Trim();
            return string.Concat(name.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        }
    }

    public void ReportSaved(string path) => StatusText = $"Saved {System.IO.Path.GetFileName(path)}.";

    /// <summary>Total size of the playlist's files, for the confirmation before exporting.</summary>
    public long TotalBytes => Rows.Sum(r => { try { return new FileInfo(r.Path).Length; } catch (IOException) { return 0L; } });

    /// <summary>Copies the playlist's songs to the drive and writes the rekordbox database for Pioneer players.</summary>
    public async Task ExportToUsbAsync(string driveRoot)
    {
        if (Rows.Count == 0) return;
        _cts = new CancellationTokenSource();
        IsBusy = true;
        try
        {
            var playlist = new Tagr.Core.Rekordbox.UsbPlaylist(SafeName, Rows.Select(r => r.Track.Track).ToList());
            var progress = new Progress<(int Done, int Total, string Step)>(p =>
                StatusText = p.Done < p.Total ? $"{p.Step}… {p.Done:N0} of {p.Total:N0}" : $"{p.Step}…");
            var result = await Task.Run(() => Tagr.Core.Rekordbox.RekordboxUsbExport.ExportAsync(driveRoot, [playlist], progress, _cts.Token));
            StatusText = $"Exported \"{SafeName}\" to {driveRoot}: {result.Tracks:N0} songs ({result.Copied:N0} copied, the rest were already there). " +
                         "Eject the drive safely before unplugging it.";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Export stopped. The drive's rekordbox database was not changed.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Couldn't export to {driveRoot}: {ex.Message}";
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            IsBusy = false;
        }
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Renumber and recount start times after every change, including drag-and-drop reordering.
        var start = TimeSpan.Zero;
        for (var i = 0; i < Rows.Count; i++)
        {
            Rows[i].Number = i + 1;
            Rows[i].StartsAt = Format(start, seconds: true);
            start += Rows[i].Track.Duration;
        }
        var target = TimeSpan.FromHours(Hours);
        SummaryText = Rows.Count == 0 ? "" : $"{Rows.Count:N0} songs · {Format(start)} (target {Format(target)})";
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(HasPlaylist));
        OnPropertyChanged(nameof(ShowEmptyState));
    }

    private static IReadOnlyList<string> Split(string text) =>
        text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>"4h 02m", "45m", or with seconds "3:45" / "1:03:45".</summary>
    public static string Format(TimeSpan t, bool seconds = false)
    {
        if (seconds) return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : $"{t.Minutes}m";
    }
}
