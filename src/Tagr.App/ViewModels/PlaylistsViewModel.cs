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

    public PlaylistsViewModel()
    {
        ThemeIndex = 0;
        Rows.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CreateText));
    }

    /// <summary>"Create" for a new playlist; with songs already in it, Create adds more.</summary>
    public string CreateText => Rows.Count == 0 ? "Create" : "Add more songs";

    /// <summary>The settings a smart playlist was made with, saved alongside its songs.</summary>
    private sealed record Settings
    {
        public int Theme { get; init; }
        public string Keywords { get; init; } = "";
        public string Genres { get; init; } = "";
        public int? FromYear { get; init; }
        public int? ToYear { get; init; }
        public double? Hours { get; init; }
        public double? SizeGb { get; init; }
        public bool FillStick { get; init; }
        public double Strictness { get; init; }
        public bool AvoidExplicit { get; init; }
        public List<string> Ages { get; init; } = [];
        public double? MinBpm { get; init; }
        public double? MaxBpm { get; init; }
        public double? MinStars { get; init; }
        public List<string> Keys { get; init; } = [];
        public bool HarmonicMix { get; init; }
        public string Artists { get; init; } = "";
        public string ExcludeArtists { get; init; } = "";
    }

    private static double? Value(double d) => double.IsNaN(d) ? null : d;

    private string SettingsJson() => System.Text.Json.JsonSerializer.Serialize(new Settings
    {
        Theme = _themeIndex, Keywords = Keywords, Genres = Genres,
        FromYear = double.IsNaN(FromYear) ? null : (int)FromYear, ToYear = double.IsNaN(ToYear) ? null : (int)ToYear,
        Hours = Value(Hours), SizeGb = Value(SizeGb), FillStick = _fillStick, Strictness = Strictness, AvoidExplicit = AvoidExplicit,
        Ages = [.. _ages], MinBpm = Value(MinBpm), MaxBpm = Value(MaxBpm), MinStars = Value(MinStars), Keys = [.. _keys],
        HarmonicMix = HarmonicMix, Artists = Artists, ExcludeArtists = ExcludeArtists,
    });

    /// <summary>Puts back the settings a saved smart playlist was made with. False if it has none.</summary>
    private bool ApplySettings(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        Settings? s;
        try { s = System.Text.Json.JsonSerializer.Deserialize<Settings>(json); }
        catch (System.Text.Json.JsonException) { return false; }
        if (s is null) return false;
        var name = PlaylistName;
        ThemeIndex = Math.Clamp(s.Theme, 0, PlaylistTheme.Presets.Count - 1); // sets the theme's defaults and a name, then:
        Keywords = s.Keywords;
        Genres = s.Genres;
        FromYear = s.FromYear ?? double.NaN;
        ToYear = s.ToYear ?? double.NaN;
        Hours = s.Hours ?? double.NaN;
        SizeGb = s.SizeGb ?? Tagr.Core.Rekordbox.UsbSize.Formatted(32);
        // Settings saved before the choice existed: a size with no length meant filling a stick.
        FillStick = s.FillStick || (s.SizeGb is not null && s.Hours is null);
        Strictness = s.Strictness;
        AvoidExplicit = s.AvoidExplicit;
        _ages.Clear();
        foreach (var a in s.Ages.Where(a => AgeGroups.Any(c => c.Name == a))) _ages.Add(a);
        OnPropertyChanged(nameof(CrowdText));
        OnPropertyChanged(nameof(CrowdHint));
        MinBpm = s.MinBpm ?? double.NaN;
        MaxBpm = s.MaxBpm ?? double.NaN;
        MinStars = s.MinStars ?? double.NaN;
        _keys.Clear();
        foreach (var k in s.Keys) _keys.Add(k);
        FiltersChanged();
        HarmonicMix = s.HarmonicMix;
        Artists = s.Artists;
        ExcludeArtists = s.ExcludeArtists;
        PlaylistName = name; // keep the playlist's own name
        return true;
    }

    /// <summary>Saves the songs together with the settings they were made with.</summary>
    public override void SaveCurrent()
    {
        if (Rows.Count == 0) return;
        try
        {
            Store.Save(PlaylistName, Rows.Select(r => r.Track), Description, SettingsJson());
            StatusText = $"Saved {SafeName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Couldn't save: {ex.Message}";
        }
        OnPropertyChanged(nameof(SavedPlaylists));
    }

    /// <summary>Opening a saved smart playlist also brings back the settings it was made with.</summary>
    public override async Task OpenAsync(string path, string name, bool addToCurrent)
    {
        await base.OpenAsync(path, name, addToCurrent);
        if (!addToCurrent && ApplySettings(PlaylistStore.ReadSettings(path)))
            StatusText = string.IsNullOrEmpty(StatusText) ? "Loaded with its settings: Add more songs adds to it" : StatusText;
    }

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
    /// <summary>Length in hours (used when filling to a length).</summary>
    public double Hours { get => _hours; set { if (SetProperty(ref _hours, double.IsNaN(value) ? 3 : Math.Clamp(value, 0.25, 24))) RefreshSummary(); } }

    private bool _fillStick;

    /// <summary>Fill a USB stick of <see cref="SizeGb"/> instead of playing for <see cref="Hours"/>.</summary>
    public bool FillStick
    {
        get => _fillStick;
        set
        {
            if (!SetProperty(ref _fillStick, value)) return;
            if (value && double.IsNaN(SizeGb)) SizeGb = Tagr.Core.Rekordbox.UsbSize.Formatted(32);
            OnPropertyChanged(nameof(FillLength));
            OnPropertyChanged(nameof(TargetIndex));
            RefreshSummary();
        }
    }

    public bool FillLength => !_fillStick;

    /// <summary>0 = fill to a length, 1 = fill a stick (for the radio buttons).</summary>
    public int TargetIndex { get => _fillStick ? 1 : 0; set { if (value is 0 or 1) FillStick = value == 1; } }

    private double _sizeGb = double.NaN;

    /// <summary>Stick size in GB (as printed on it); empty (NaN) for no size limit.</summary>
    /// <summary>The stick's formatted capacity in GB (a "32 GB" stick holds about 30.6 GB once formatted FAT32).</summary>
    public double SizeGb { get => _sizeGb; set { if (SetProperty(ref _sizeGb, double.IsNaN(value) ? Tagr.Core.Rekordbox.UsbSize.Formatted(32) : Math.Clamp(value, 0.5, 4000))) RefreshSummary(); } }

    /// <summary>The time limit used: the length entered, or 3 hours when neither limit is set.</summary>
    private TimeSpan TimeTarget => TimeSpan.FromHours(double.IsNaN(Hours) ? 3 : Hours);

    /// <summary>The stick size used, or null when filling to a length.</summary>
    private double? StickGb => _fillStick && !double.IsNaN(SizeGb) ? SizeGb : null;

    private bool LimitTime => StickGb is null;
    public bool AvoidExplicit { get => _avoidExplicit; set => SetProperty(ref _avoidExplicit, value); }

    // Filters: applied to the library before the theme picks songs.
    public double MinBpm { get => _minBpm; set { if (SetProperty(ref _minBpm, value)) FiltersChanged(); } }
    public double MaxBpm { get => _maxBpm; set { if (SetProperty(ref _maxBpm, value)) FiltersChanged(); } }
    public bool HarmonicMix { get => _harmonicMix; set => SetProperty(ref _harmonicMix, value); }
    public double MinStars { get => _minStars; set { if (SetProperty(ref _minStars, value)) { FiltersChanged(); OnPropertyChanged(nameof(RatingIndex)); } } }

    /// <summary>0 = any rating, 1–5 = at least that many stars (for the Rating choice).</summary>
    public int RatingIndex { get => double.IsNaN(MinStars) ? 0 : (int)MinStars; set => MinStars = value is >= 1 and <= 5 ? value : double.NaN; }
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
        // On a stick: songs plus their waveforms, covers and share of the Rekordbox database.
        return text + $" · {Tagr.Core.Rekordbox.UsbSize.Format(bytes)}" +
               (StickGb is { } gb ? $" (incl. ~{Tagr.Core.Rekordbox.UsbSize.Format(Tagr.Core.Rekordbox.UsbSize.DatabaseBytes(count))} Rekordbox database) of {Tagr.Core.Rekordbox.UsbSize.Format(Tagr.Core.Rekordbox.UsbSize.Usable(gb))} usable" : "");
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

        // With songs already in the playlist, Create adds more (not the same ones again); Shuffle starts afresh.
        var append = !reshuffle && Rows.Count > 0;
        if (append)
        {
            var have = Rows.Select(r => PlaylistBuilder.SongKey(r.Track.Track)).ToHashSet();
            library = library.Where(t => !have.Contains(PlaylistBuilder.SongKey(t))).ToList();
            if (library.Count == 0)
            {
                StatusText = "Every matching song is already in the playlist";
                return;
            }
        }
        if (reshuffle || append || Rows.Count == 0) _seed = Random.Shared.Next();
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
            TargetBytes = StickGb is { } stick ? Tagr.Core.Rekordbox.UsbSize.Usable(stick) : null,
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
            if (!append) Rows.Clear();
            foreach (var t in tracks) Rows.Add(new PlaylistRow(t));
            Loading = false;

            StatusText = append
                ? (playlist.Tracks.Count == 0 ? "No more matching songs" : $"Added {playlist.Tracks.Count:N0} songs")
                : playlist.Tracks.Count == 0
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
