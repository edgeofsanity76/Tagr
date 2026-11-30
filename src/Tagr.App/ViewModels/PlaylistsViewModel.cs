using Tagr.Core.Playlists;

namespace Tagr.App.ViewModels;

/// <summary>Smart playlist: picks songs from the library for a theme, a crowd and a play time.</summary>
public sealed class PlaylistsViewModel : PlaylistEditorViewModel
{
    private int _themeIndex;
    private int _crowdIndex;
    private string _keywords = "";
    private string _genres = "";
    private double _fromYear = double.NaN;
    private double _toYear = double.NaN;
    private double _hours = 3;
    private double _strictness = 50;
    private bool _useOnlinePopularity = true;
    private bool _avoidExplicit;
    private int _seed = Environment.TickCount;

    public PlaylistsViewModel() => ThemeIndex = 0;

    public IReadOnlyList<string> ThemeNames { get; } = PlaylistTheme.Presets.Select(t => t.Name).ToList();
    public IReadOnlyList<string> CrowdNames { get; } = Crowd.Presets.Select(c => c.Name).ToList();

    public int ThemeIndex
    {
        get => _themeIndex;
        set
        {
            if (value < 0 || value >= PlaylistTheme.Presets.Count) return;
            _themeIndex = value;
            OnPropertyChanged();
            var theme = PlaylistTheme.Presets[value];
            Keywords = string.Join(", ", theme.Keywords);
            Genres = string.Join(", ", theme.Genres);
            FromYear = theme.FromYear ?? double.NaN;
            ToYear = theme.ToYear ?? double.NaN;
            PlaylistName = $"{theme.Name} {DateTime.Now:yyyy-MM-dd}";
            Strictness = theme.DefaultStrictness * 100;
        }
    }

    /// <summary>0 (other songs mixed in) to 100 (theme songs only).</summary>
    public double Strictness { get => _strictness; set => SetProperty(ref _strictness, Math.Clamp(value, 0, 100)); }

    public int CrowdIndex
    {
        get => _crowdIndex;
        set
        {
            if (value < 0 || !SetProperty(ref _crowdIndex, value)) return;
            if (Crowd.Presets[value].FamilyFriendly) AvoidExplicit = true;
            OnPropertyChanged(nameof(CrowdHint));
        }
    }

    /// <summary>The years the crowd favours, e.g. "1978–2006".</summary>
    public string CrowdHint
    {
        get
        {
            var crowd = Crowd.Presets[_crowdIndex];
            if (crowd.IsEveryone) return "Any year";
            var (from, to) = crowd.Window(DateTime.Now.Year);
            return $"{from}–{to}";
        }
    }

    public string Keywords { get => _keywords; set => SetProperty(ref _keywords, value ?? ""); }
    public string Genres { get => _genres; set => SetProperty(ref _genres, value ?? ""); }
    public double FromYear { get => _fromYear; set => SetProperty(ref _fromYear, value); }
    public double ToYear { get => _toYear; set => SetProperty(ref _toYear, value); }
    public double Hours { get => _hours; set { if (SetProperty(ref _hours, double.IsNaN(value) ? 3 : Math.Clamp(value, 0.25, 24))) RefreshSummary(); } }
    public bool UseOnlinePopularity { get => _useOnlinePopularity; set => SetProperty(ref _useOnlinePopularity, value); }
    public bool AvoidExplicit { get => _avoidExplicit; set => SetProperty(ref _avoidExplicit, value); }

    protected override string Summary(int count, TimeSpan total) => $"{count:N0} songs · {Format(total)} of {Format(TimeSpan.FromHours(Hours))}";

    /// <summary>Creates a playlist. <paramref name="reshuffle"/> picks a different mix from the same settings.</summary>
    public async Task CreateAsync(bool reshuffle)
    {
        if (App.Library.IsScanning)
        {
            StatusText = "Waiting for the library scan";
            await App.Library.WaitForScanAsync();
        }
        var library = App.Library.AllTracks;
        if (library.Count == 0)
        {
            StatusText = "The library is empty";
            return;
        }

        if (reshuffle || Rows.Count == 0) _seed = Random.Shared.Next();
        var theme = PlaylistTheme.Presets[_themeIndex] with
        {
            Keywords = Split(Keywords),
            Genres = Split(Genres),
            FromYear = double.IsNaN(FromYear) ? null : (int)FromYear,
            ToYear = double.IsNaN(ToYear) ? null : (int)ToYear,
        };
        var request = new PlaylistRequest(theme, Crowd.Presets[_crowdIndex], TimeSpan.FromHours(Hours), _seed, AvoidExplicit)
        {
            LibraryRoots = App.Settings.LibraryFolders,
            Strictness = Strictness / 100,
        };

        Cts = new CancellationTokenSource();
        IsBusy = true;
        try
        {
            IReadOnlyDictionary<string, Popularity>? popularity = null;
            if (UseOnlinePopularity)
            {
                // Only look up the songs that could make it in: a few times as many as the playlist needs.
                var ranked = await Task.Run(() => PlaylistBuilder.Rank(library, request));
                var needed = (int)Math.Ceiling(request.Target.TotalMinutes / 3.8);
                var songs = ranked.Take(Math.Max(150, needed * 4))
                    .Select(r => (PlaylistBuilder.SongKey(r.Track), (string?)r.Artist, r.Title)).ToList();
                var progress = new Progress<(int Done, int Total)>(p =>
                    StatusText = p.Total == 0 ? "" : $"Checking popularity {p.Done:N0} of {p.Total:N0}");
                popularity = await App.Popularity.GetAsync(songs, progress, Cts.Token);
            }

            var playlist = await Task.Run(() => PlaylistBuilder.Build(library, request, popularity));
            Loading = true;
            Rows.Clear();
            foreach (var t in playlist.Tracks) Rows.Add(new PlaylistRow(t));
            Loading = false;

            StatusText = playlist.Tracks.Count == 0
                ? "No matching songs"
                : playlist.Total < request.Target - TimeSpan.FromMinutes(5)
                    ? $"Only {playlist.ThemeMatches:N0} matching songs"
                    : "";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Stopped";
        }
        finally
        {
            Loading = false;
            Cts.Dispose();
            Cts = null;
            IsBusy = false;
        }
    }

    private static IReadOnlyList<string> Split(string text) =>
        text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
