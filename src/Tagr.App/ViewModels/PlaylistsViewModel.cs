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
    private bool _avoidExplicit;
    private int _seed = Environment.TickCount;
    private double _minBpm = double.NaN;
    private double _maxBpm = double.NaN;
    private double _minStars = double.NaN;
    private bool _harmonicMix;
    private string _artists = "";
    private string _excludeArtists = "";
    private readonly HashSet<string> _keys = new(StringComparer.OrdinalIgnoreCase);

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
            PlaylistName = UnusedName(theme.Name);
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

    private readonly HashSet<string> _ages = [];

    /// <summary>The age groups to choose from (everything but "Everyone": choosing none means everyone).</summary>
    public IReadOnlyList<Crowd> AgeGroups { get; } = Crowd.Presets.Where(c => !c.IsEveryone).ToList();

    public bool IsAgeSelected(string name) => _ages.Contains(name);

    public void SetAge(string name, bool on)
    {
        if (!(on ? _ages.Add(name) : _ages.Remove(name))) return;
        if (on && AgeGroups.First(c => c.Name == name).FamilyFriendly) AvoidExplicit = true;
        OnPropertyChanged(nameof(CrowdText));
        OnPropertyChanged(nameof(CrowdHint));
    }

    private List<Crowd> SelectedCrowds => AgeGroups.Where(c => _ages.Contains(c.Name)).ToList();

    /// <summary>"Everyone", or the chosen groups, e.g. "18-30, 45-60".</summary>
    public string CrowdText => _ages.Count == 0 ? "Everyone" : string.Join(", ", SelectedCrowds.Select(c => c.Name));

    /// <summary>The years the chosen groups favour, e.g. "1978–2006, 2008–2026".</summary>
    public string CrowdHint
    {
        get
        {
            if (_ages.Count == 0) return "Any year";
            var year = DateTime.Now.Year;
            return string.Join(", ", SelectedCrowds.Select(c => c.Window(year)).Select(w => $"{w.From}–{w.To}"));
        }
    }

    public string Keywords { get => _keywords; set => SetProperty(ref _keywords, value ?? ""); }
    public string Genres { get => _genres; set => SetProperty(ref _genres, value ?? ""); }
    public double FromYear { get => _fromYear; set => SetProperty(ref _fromYear, value); }
    public double ToYear { get => _toYear; set => SetProperty(ref _toYear, value); }
    /// <summary>Length in hours; empty (NaN) for no time limit when a size limit is set.</summary>
    public double Hours { get => _hours; set { if (SetProperty(ref _hours, double.IsNaN(value) ? double.NaN : Math.Clamp(value, 0.25, 24))) RefreshSummary(); } }

    private double _sizeGb = double.NaN;

    /// <summary>Stick size in GB (as printed on it); empty (NaN) for no size limit.</summary>
    public double SizeGb { get => _sizeGb; set { if (SetProperty(ref _sizeGb, double.IsNaN(value) ? double.NaN : Math.Clamp(value, 0.5, 4000))) RefreshSummary(); } }

    /// <summary>The time limit used: the length entered, or 3 hours when neither limit is set.</summary>
    private TimeSpan TimeTarget => TimeSpan.FromHours(double.IsNaN(Hours) ? 3 : Hours);

    private bool LimitTime => !double.IsNaN(Hours) || double.IsNaN(SizeGb);
    public bool AvoidExplicit { get => _avoidExplicit; set => SetProperty(ref _avoidExplicit, value); }

    // Filters: applied to the library before the theme picks songs.
    public double MinBpm { get => _minBpm; set { if (SetProperty(ref _minBpm, value)) FiltersChanged(); } }
    public double MaxBpm { get => _maxBpm; set { if (SetProperty(ref _maxBpm, value)) FiltersChanged(); } }
    public bool HarmonicMix { get => _harmonicMix; set => SetProperty(ref _harmonicMix, value); }
    public double MinStars { get => _minStars; set { if (SetProperty(ref _minStars, value)) FiltersChanged(); } }
    public string Artists { get => _artists; set { if (SetProperty(ref _artists, value ?? "")) FiltersChanged(); } }
    public string ExcludeArtists { get => _excludeArtists; set { if (SetProperty(ref _excludeArtists, value ?? "")) FiltersChanged(); } }

    public IReadOnlyList<string> KeyCodes => HarmonicOrder.AllCodes;
    public bool IsKeySelected(string code) => _keys.Contains(code);
    public void SetKey(string code, bool on) { if (on ? _keys.Add(code) : _keys.Remove(code)) FiltersChanged(); }
    public string KeysText => _keys.Count == 0 ? "Any key" : string.Join(", ", HarmonicOrder.AllCodes.Where(_keys.Contains));

    /// <summary>Genres in the library, most common first.</summary>
    public IReadOnlyList<string> LibraryGenres => App.Library.AllTracks
        .SelectMany(t => (t.Current.Genre ?? "").Split([';', ',', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        .GroupBy(g => g, StringComparer.OrdinalIgnoreCase)
        .OrderByDescending(g => g.Count()).Select(g => g.Key).Take(60).ToList();

    public void AddGenre(string genre)
    {
        var list = Split(Genres).ToList();
        if (list.Contains(genre, StringComparer.OrdinalIgnoreCase)) return;
        list.Add(genre);
        Genres = string.Join(", ", list);
    }

    public int FilterCount =>
        (double.IsNaN(MinBpm) && double.IsNaN(MaxBpm) ? 0 : 1) + (_keys.Count > 0 ? 1 : 0) + (double.IsNaN(MinStars) ? 0 : 1) +
        (string.IsNullOrWhiteSpace(Artists) ? 0 : 1) + (string.IsNullOrWhiteSpace(ExcludeArtists) ? 0 : 1);

    public string FiltersHeader => FilterCount == 0 ? "Filters" : $"Filters ({FilterCount})";

    private void FiltersChanged()
    {
        OnPropertyChanged(nameof(FilterCount));
        OnPropertyChanged(nameof(FiltersHeader));
        OnPropertyChanged(nameof(KeysText));
    }

    private bool PassesFilters(Tagr.Core.Models.TrackFile t, IReadOnlyList<string> include, IReadOnlyList<string> exclude)
    {
        var artist = t.Current.Artist ?? t.ParsedName.Artist ?? "";
        if (include.Count > 0 && !include.Any(a => artist.Contains(a, StringComparison.CurrentCultureIgnoreCase))) return false;
        if (exclude.Any(a => artist.Contains(a, StringComparison.CurrentCultureIgnoreCase))) return false;
        if (!double.IsNaN(MinStars) && ((t.Current.Rating ?? App.Ratings.Get(t.Path)) ?? 0) < MinStars) return false;
        if (double.IsNaN(MinBpm) && double.IsNaN(MaxBpm) && _keys.Count == 0) return true;

        // Tempo and key come from the analysis; songs not analysed yet can't pass these filters.
        var a2 = App.AnalysisService.Get(t.Path);
        if (!double.IsNaN(MinBpm) || !double.IsNaN(MaxBpm))
        {
            if (a2?.Bpm is not { } bpm) return false;
            if (!double.IsNaN(MinBpm) && bpm < MinBpm) return false;
            if (!double.IsNaN(MaxBpm) && bpm > MaxBpm) return false;
        }
        return _keys.Count == 0 || (a2?.Camelot is { } c && _keys.Contains(c));
    }

    protected override string Summary(int count, TimeSpan total)
    {
        var text = $"{count:N0} songs · {Format(total)}" + (LimitTime ? $" of {Format(TimeTarget)}" : "");
        var bytes = TotalExportBytes;
        return text + $" · {Tagr.Core.Rekordbox.UsbSize.Format(bytes)}" +
               (double.IsNaN(SizeGb) ? "" : $" of {Tagr.Core.Rekordbox.UsbSize.Format(Tagr.Core.Rekordbox.UsbSize.Usable(SizeGb))} usable");
    }

    /// <summary>Creates a playlist. <paramref name="reshuffle"/> picks a different mix from the same settings.</summary>
    public async Task CreateAsync(bool reshuffle)
    {
        if (App.Library.IsScanning)
        {
            StatusText = "Waiting for the library scan";
            await App.Library.WaitForScanAsync();
        }
        var all = App.Library.AllTracks;
        if (all.Count == 0)
        {
            StatusText = "The library is empty";
            return;
        }
        var include = Split(Artists);
        var exclude = Split(ExcludeArtists);
        var library = all.Where(t => PassesFilters(t, include, exclude)).ToList();
        if (library.Count == 0)
        {
            StatusText = "No songs pass the filters";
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
        var request = new PlaylistRequest(theme, Crowd.Presets[0], TimeTarget, _seed, AvoidExplicit)
        {
            LimitTime = LimitTime,
            TargetBytes = double.IsNaN(SizeGb) ? null : Tagr.Core.Rekordbox.UsbSize.Usable(SizeGb),
            Crowds = SelectedCrowds,
            LibraryRoots = App.Settings.LibraryFolders,
            Strictness = Strictness / 100,
        };

        Cts = new CancellationTokenSource();
        IsBusy = true;
        try
        {
            var playlist = await Task.Run(() => PlaylistBuilder.Build(library, request));
            IReadOnlyList<RankedTrack> tracks = playlist.Tracks;
            if (HarmonicMix)
                tracks = HarmonicOrder.Order(tracks, t => App.AnalysisService.Get(t.Track.Path)?.Camelot, t => App.AnalysisService.Get(t.Track.Path)?.Bpm);
            Loading = true;
            Rows.Clear();
            foreach (var t in tracks) Rows.Add(new PlaylistRow(t));
            Loading = false;

            StatusText = playlist.Tracks.Count == 0
                ? "No matching songs"
                : playlist.StoppedBySize
                    ? $"Filled {SizeGb:0.#} GB"
                : request.LimitTime && playlist.Total < request.Target - TimeSpan.FromMinutes(5)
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

    /// <summary>The name, or "name 2", "name 3"… if a saved playlist already has it.</summary>
    private string UnusedName(string name)
    {
        var candidate = name;
        for (var n = 2; Store.Exists(candidate); n++) candidate = $"{name} {n}";
        return candidate;
    }

    private static IReadOnlyList<string> Split(string text) =>
        text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
