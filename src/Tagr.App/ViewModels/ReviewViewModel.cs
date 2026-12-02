using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using Microsoft.UI.Dispatching;
using Tagr.Core.Matching;
using Tagr.Core.Models;
using Tagr.Core.Playlists;
using Tagr.Core.Scanning;
using Tagr.Core.Tagging;

namespace Tagr.App.ViewModels;

public sealed class ReviewViewModel : ObservableObject
{
    private readonly UpdateService _updates = new(new UndoLog());
    private List<MatchRow> _rows = [];
    private CancellationTokenSource? _cts;

    /// <summary>The tab being shown; null is "All".</summary>
    private ReviewSection? _section;
    private MatchGroupBy _groupBy = MatchGroupBy.None;

    // Lookup results arrive on worker threads; they wait here until the next UI refresh adds them to the list.
    private readonly ConcurrentQueue<MatchResult> _incoming = new();
    private DispatcherQueueTimer? _flushTimer;

    private ObservableCollection<MatchRow> _visibleRows = [];
    private ObservableCollection<MatchGroup> _visibleGroups = [];
    private bool _isBusy;
    private bool _isLookingUp;
    private string _progressText = "";
    private double _progressValue;
    private string _statusText = "";
    private IReadOnlyList<string> _libraryOptions = [AllLibraries];
    private int _selectedLibraryIndex;
    private bool _refreshingLibraries;

    private const string AllLibraries = "All library folders";

    /// <summary>The rows in the current tab, in the order they were looked up (used when not grouped).</summary>
    public ObservableCollection<MatchRow> VisibleRows { get => _visibleRows; private set => SetProperty(ref _visibleRows, value); }

    /// <summary>The rows in the current tab under their group headings (used when grouped).</summary>
    public ObservableCollection<MatchGroup> VisibleGroups { get => _visibleGroups; private set => SetProperty(ref _visibleGroups, value); }

    public MatchGroupBy GroupBy
    {
        get => _groupBy;
        set
        {
            if (!SetProperty(ref _groupBy, value)) return;
            OnPropertyChanged(nameof(GroupByIndex));
            OnPropertyChanged(nameof(IsGrouped));
            ApplySection();
        }
    }

    /// <summary>For the Group by picker, whose items follow <see cref="MatchGroupBy"/>.</summary>
    public int GroupByIndex { get => (int)_groupBy; set { if (value >= 0) GroupBy = (MatchGroupBy)value; } }

    public bool IsGrouped => _groupBy != MatchGroupBy.None;

    // Tag filter: which tag, how to compare, and the text.
    private int _filterFieldIndex;
    private int _filterOpIndex;
    private string _filterText = "";

    /// <summary>0 is any tag, then Title, Artist, Album, Year, Genre (as <see cref="TagField"/> + 1), then file name.</summary>
    public int FilterFieldIndex { get => _filterFieldIndex; set { if (value >= 0 && SetProperty(ref _filterFieldIndex, value)) FilterChanged(); } }

    /// <summary>0 contains, 1 is exactly, 2 is empty, 3 is not empty.</summary>
    public int FilterOpIndex
    {
        get => _filterOpIndex;
        set
        {
            if (value < 0 || !SetProperty(ref _filterOpIndex, value)) return;
            OnPropertyChanged(nameof(FilterNeedsText));
            FilterChanged();
        }
    }

    public string FilterText { get => _filterText; set { if (SetProperty(ref _filterText, value ?? "")) FilterChanged(); } }

    /// <summary>"is empty" and "is not empty" don't need any text.</summary>
    public bool FilterNeedsText => _filterOpIndex < 2;

    public bool IsFiltered => _filterOpIndex >= 2 || _filterText.Trim().Length > 0;

    public string FilterSummary => IsFiltered ? $"Showing {VisibleRows.Count:N0} of {_rows.Count(InSection):N0}" : "";

    public void ClearFilter()
    {
        _filterText = "";
        _filterOpIndex = 0;
        _filterFieldIndex = 0;
        OnPropertyChanged(nameof(FilterText));
        OnPropertyChanged(nameof(FilterOpIndex));
        OnPropertyChanged(nameof(FilterFieldIndex));
        OnPropertyChanged(nameof(FilterNeedsText));
        FilterChanged();
    }

    private void FilterChanged()
    {
        ApplySection();
        OnPropertyChanged(nameof(IsFiltered));
    }

    private bool PassesFilter(MatchRow row)
    {
        if (!IsFiltered) return true;
        var text = _filterText.Trim();
        IEnumerable<string> values = _filterFieldIndex switch
        {
            0 => [.. Enum.GetValues<TagField>().Select(row.FilterValue), row.FileName],
            >= 1 and <= 5 => [row.FilterValue((TagField)(_filterFieldIndex - 1))],
            _ => [row.FileName],
        };
        return _filterOpIndex switch
        {
            0 => values.Any(v => v.Contains(text, StringComparison.CurrentCultureIgnoreCase)),
            1 => values.Any(v => string.Equals(v.Trim(), text, StringComparison.CurrentCultureIgnoreCase)),
            2 => values.Any(v => v.Trim().Length == 0),
            _ => values.Any(v => v.Trim().Length > 0),
        };
    }

    /// <summary>Clicking a column heading groups by it; clicking it again turns grouping off.</summary>
    public void ToggleGroupBy(MatchGroupBy by) => GroupBy = GroupBy == by ? MatchGroupBy.None : by;

    private string? _sortKey;
    private bool _sortDescending;

    public string? SortColumn => _sortKey;
    public bool SortDescending => _sortDescending;

    /// <summary>Sorts the list by a column; the same column again reverses it.</summary>
    public void SortBy(string key)
    {
        _sortDescending = _sortKey == key && !_sortDescending;
        _sortKey = key;
        ApplySection();
    }

    private IEnumerable<MatchRow> Sorted(IEnumerable<MatchRow> rows)
    {
        if (_sortKey is not { } key) return rows;
        Func<MatchRow, IComparable> value = key switch
        {
            "Artist" => r => r.Track.Current.Artist ?? r.Track.ParsedName.Artist ?? "",
            "Album" => r => r.Track.Current.Album ?? "",
            "Year" => r => r.Track.Current.Year ?? uint.MaxValue,
            "Genre" => r => r.Track.Current.Genre ?? "",
            _ => r => r.Track.Current.Title ?? r.Track.ParsedName.Title,
        };
        var comparer = Comparer<IComparable>.Create((a, b) =>
            a is string x && b is string y ? string.Compare(x, y, StringComparison.CurrentCultureIgnoreCase) : a.CompareTo(b));
        return _sortDescending ? rows.OrderByDescending(value, comparer) : rows.OrderBy(value, comparer);
    }

    /// <summary>True while tracks are being looked up (not while writing or undoing).</summary>
    public bool IsLookingUp { get => _isLookingUp; private set => SetProperty(ref _isLookingUp, value); }

    /// <summary>For example "312 of 1,204 looked up · about 3m left".</summary>
    public string ProgressText { get => _progressText; private set => SetProperty(ref _progressText, value); }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                OnPropertyChanged(nameof(ShowEmptyState));
                OnPropertyChanged(nameof(CanApply));
                OnPropertyChanged(nameof(CanUndo));
            }
        }
    }

    public bool IsIdle => !IsBusy;

    public double ProgressValue { get => _progressValue; private set => SetProperty(ref _progressValue, value); }

    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

    /// <summary>What Match &amp; update works on: the whole library, one folder, or the songs in a playlist.</summary>
    private sealed record Scope(ScopeKind Kind, string Label, string? Value = null)
    {
        public string Key => $"{Kind}|{Value}";
    }

    private enum ScopeKind { All, Folder, CurrentPlaylist, PlaylistFile, Browse }

    private IReadOnlyList<Scope> _scopes = [new(ScopeKind.All, AllLibraries)];

    /// <summary>Raised when "Open a playlist file…" is chosen; the page shows a file picker and calls <see cref="AddPlaylistFile"/>.</summary>
    public event EventHandler? BrowseForPlaylistRequested;

    /// <summary>
    /// "All library folders", each library folder, the playlist on the Playlists tab, recently opened playlist files,
    /// and "Open a playlist file…".
    /// </summary>
    public IReadOnlyList<string> LibraryOptions { get => _libraryOptions; private set => SetProperty(ref _libraryOptions, value); }

    public int SelectedLibraryIndex
    {
        get => _selectedLibraryIndex;
        set
        {
            if (value < 0 || value >= _scopes.Count) return;
            if (_scopes[value].Kind == ScopeKind.Browse && !_refreshingLibraries)
            {
                // Not a real choice: ask for a file, and keep the current choice until one is picked.
                OnPropertyChanged();
                BrowseForPlaylistRequested?.Invoke(this, EventArgs.Empty);
                return;
            }

            var before = SelectedScope;
            if (!SetProperty(ref _selectedLibraryIndex, value) || _refreshingLibraries) return;
            if (before.Key.Equals(SelectedScope.Key, StringComparison.OrdinalIgnoreCase)) return;

            // Results from another folder or playlist must not stay on screen, or Apply would write them.
            if (_rows.Count > 0)
            {
                SetRows([]);
                StatusText = "";
            }
            Remember(SelectedScope);
        }
    }

    private Scope SelectedScope =>
        _selectedLibraryIndex >= 0 && _selectedLibraryIndex < _scopes.Count ? _scopes[_selectedLibraryIndex] : _scopes[0];

    /// <summary>Adds a playlist file to the list (and the recent list) and selects it.</summary>
    public void AddPlaylistFile(string path)
    {
        var recent = App.Settings.RecentPlaylistFiles;
        recent.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        recent.Insert(0, path);
        if (recent.Count > 5) recent.RemoveRange(5, recent.Count - 5);
        App.SaveSettings();

        RefreshLibraries();
        var index = _scopes.ToList().FindIndex(s => s.Kind == ScopeKind.PlaylistFile && string.Equals(s.Value, path, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) SelectedLibraryIndex = index;
    }

    private static void Remember(Scope scope)
    {
        App.Settings.MatchFolder = scope.Kind == ScopeKind.Folder ? scope.Value : null;
        App.Settings.MatchPlaylistFile = scope.Kind == ScopeKind.PlaylistFile ? scope.Value : null;
        App.SaveSettings();
    }

    /// <summary>Re-reads folders, the current playlist and recent playlist files, keeping the current choice if it still exists.</summary>
    public void RefreshLibraries()
    {
        var current = _scopes.Count > 1 || _selectedLibraryIndex > 0
            ? SelectedScope
            : App.Settings.MatchPlaylistFile is { } file ? new Scope(ScopeKind.PlaylistFile, "", file)
            : App.Settings.MatchFolder is { } folder ? new Scope(ScopeKind.Folder, "", folder)
            : _scopes[0];

        var scopes = new List<Scope> { new(ScopeKind.All, AllLibraries) };
        scopes.AddRange(App.Library.Folders.Select(f => new Scope(ScopeKind.Folder, f, f)));
        if (App.Playlists.Rows.Count > 0)
            scopes.Add(new(ScopeKind.CurrentPlaylist, $"Playlist: {App.Playlists.SafeName} ({App.Playlists.Rows.Count:N0} songs)"));
        scopes.AddRange(App.Settings.RecentPlaylistFiles.Where(File.Exists)
            .Select(p => new Scope(ScopeKind.PlaylistFile, $"Playlist file: {Path.GetFileName(p)}", p)));
        scopes.Add(new(ScopeKind.Browse, "Open a playlist file…"));

        _refreshingLibraries = true;
        try
        {
            _scopes = scopes;
            LibraryOptions = scopes.Select(s => s.Label).ToList();
            var index = scopes.FindIndex(s => s.Key.Equals(current.Key, StringComparison.OrdinalIgnoreCase));
            _selectedLibraryIndex = -1; // make sure the picker is told, even if the number is the same
            SelectedLibraryIndex = Math.Max(0, index);
        }
        finally
        {
            _refreshingLibraries = false;
        }

        // A folder or playlist that has gone takes its results with it.
        if (current.Kind != ScopeKind.All && SelectedScope.Kind == ScopeKind.All && _rows.Count > 0)
            SetRows([]);
    }

    /// <summary>The tracks to look up for the current choice, and a name for it in messages.</summary>
    private async Task<(List<TrackFile> Tracks, string Name)> TracksInScopeAsync()
    {
        var scope = SelectedScope;
        var library = App.Library.AllTracks;
        switch (scope.Kind)
        {
            case ScopeKind.Folder:
                return (library.Where(t => IsInFolder(t.Path, scope.Value!)).ToList(), "that folder");

            case ScopeKind.CurrentPlaylist:
                return (await FromPathsAsync(App.Playlists.Rows.Select(r => r.Path).ToList(), library), "the playlist");

            case ScopeKind.PlaylistFile:
                IReadOnlyList<string> paths;
                try
                {
                    paths = PlaylistReader.ReadM3u(scope.Value!);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    StatusText = $"Couldn't read {Path.GetFileName(scope.Value)}: {ex.Message}";
                    return ([], "the playlist file");
                }
                return (await FromPathsAsync(paths, library), "the playlist file");

            default:
                return (library.ToList(), "your library");
        }
    }

    /// <summary>
    /// The playlist's songs, in playlist order. Songs in the library use what was scanned; MP3s outside the library
    /// folders are read from disk so they can be tagged too. Missing files are skipped.
    /// </summary>
    private static Task<List<TrackFile>> FromPathsAsync(IReadOnlyList<string> paths, IReadOnlyList<TrackFile> library) => Task.Run(() =>
    {
        var byPath = library.GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        return paths.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => byPath.TryGetValue(p, out var t) ? t
                : p.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) && File.Exists(p) ? LibraryScanner.ReadTrack(p)
                : null)
            .OfType<TrackFile>()
            .ToList();
    });

    /// <summary>Only look up tracks that have missing tags (much faster on a big library).</summary>
    public bool OnlyIncomplete
    {
        get => App.Settings.LookupOnlyIncomplete;
        set
        {
            if (App.Settings.LookupOnlyIncomplete == value) return;
            App.Settings.LookupOnlyIncomplete = value;
            App.SaveSettings();
            OnPropertyChanged();
        }
    }

    /// <summary>Write confident matches straight away instead of waiting for Apply.</summary>
    public bool AutoUpdate
    {
        get => App.Settings.AutoUpdate;
        set
        {
            if (App.Settings.AutoUpdate == value) return;
            App.Settings.AutoUpdate = value;
            App.SaveSettings();
            OnPropertyChanged();
        }
    }

    public string AllHeader => $"All ({_rows.Count:N0})";
    public string DecisionHeader => $"Check ({Count(ReviewSection.NeedsDecision)})";
    public string ReadyHeader => $"Ready ({Count(ReviewSection.Ready)})";
    public string NoMatchHeader => $"No changes ({Count(ReviewSection.NoMatch)})";
    public string UpToDateHeader => $"Up to date ({Count(ReviewSection.UpToDate)})";

    public int ApplyCount => _rows.Count(r => r.WillApply);
    public string ApplyText => ApplyCount == 0 ? "Apply" : $"Apply ({ApplyCount:N0})";
    public bool CanApply => IsIdle && ApplyCount > 0;
    public bool CanUndo => IsIdle && _updates.CanUndo;
    public bool ShowEmptyState => !IsBusy && _rows.Count == 0;

    /// <param name="only">Look up just these tracks (from a right-click), ignoring the scope and the Look up setting.</param>
    public async Task MatchAsync(IReadOnlyList<TrackFile>? only = null)
    {
        if (IsBusy) return;
        if (only is null && App.Library.IsScanning)
        {
            StatusText = "Waiting for the library scan";
            await App.Library.WaitForScanAsync();
        }
        var (inLibrary, scopeName) = only is null ? await TracksInScopeAsync() : (only.ToList(), "the selection");
        var tracks = inLibrary
            .Where(t => !t.HasError && (only is not null || !OnlyIncomplete || t.Current.MissingFields().Count > 0))
            .ToList();

        if (tracks.Count == 0)
        {
            if (StatusText.StartsWith("Couldn't read", StringComparison.Ordinal)) return;
            StatusText = inLibrary.Count == 0
                ? SelectedScope.Kind switch
                {
                    ScopeKind.All => "The library is empty",
                    ScopeKind.Folder => "No tracks in that folder",
                    _ => $"No songs from {scopeName} found",
                }
                : $"All tracks in {scopeName} have complete tags";
            return;
        }

        var provider = App.Providers.Get(App.Settings.ProviderId);
        var service = new MatchService(provider);
        _cts = new CancellationTokenSource();
        IsBusy = true;
        IsLookingUp = true;
        ProgressValue = 0;
        ProgressText = $"0 of {tracks.Count:N0} looked up";
        var unreadable = inLibrary.Count(t => t.HasError);
        var complete = inLibrary.Count - unreadable - tracks.Count;
        var skipped = new List<string>();
        if (complete > 0) skipped.Add($"{complete:N0} with complete tags");
        if (unreadable > 0) skipped.Add($"{unreadable:N0} unreadable");
        StatusText = $"Looking up {tracks.Count:N0} tracks on {provider.DisplayName}" +
                     (skipped.Count > 0 ? $" ({string.Join(", ", skipped)} skipped)" : "");

        // Start with an empty list and show every tab, so results can be watched as they arrive.
        _incoming.Clear();
        SetRows([]);
        ShowSection(null);

        var started = DateTime.UtcNow;
        var progress = new Progress<ScanProgress>(p =>
        {
            if (p.Total == 0) return;
            ProgressValue = 100.0 * p.Processed / p.Total;
            var elapsed = DateTime.UtcNow - started;
            var remaining = p.Processed > 0 ? TimeSpan.FromTicks(elapsed.Ticks * (p.Total - p.Processed) / p.Processed) : TimeSpan.Zero;
            ProgressText = $"{p.Processed:N0} of {p.Total:N0} looked up ({ProgressValue:0}%)" +
                           (p.Processed > 5 && p.Processed < p.Total ? $" · about {Format(remaining)} left" : "");
        });

        // Add results to the list a few times a second rather than one by one, so big libraries stay responsive.
        _flushTimer ??= CreateFlushTimer();
        _flushTimer.Start();

        try
        {
            await service.MatchAsync(tracks, App.Settings.MaxParallelism, progress, _cts.Token, _incoming.Enqueue);
            FlushIncoming();
            await App.Ratings.FetchAsync(tracks, _cts.Token); // popularity stars go in with the matches
            StatusText = $"{Count(ReviewSection.Ready):N0} ready · {Count(ReviewSection.NoMatch):N0} no changes";
        }
        catch (OperationCanceledException)
        {
            FlushIncoming();
            StatusText = $"Stopped after {_rows.Count:N0} tracks";
        }
        finally
        {
            _flushTimer.Stop();
            _cts.Dispose();
            _cts = null;
            IsLookingUp = false;
            IsBusy = false;
        }

        if (AutoUpdate) await ApplyAsync(confidentOnly: true);
    }

    private DispatcherQueueTimer CreateFlushTimer()
    {
        var timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(250);
        timer.Tick += (_, _) => FlushIncoming();
        return timer;
    }

    /// <summary>Moves results that have arrived since the last refresh into the list.</summary>
    private void FlushIncoming()
    {
        if (_incoming.IsEmpty) return;
        var mode = WriteMode.Overwrite; // the provider is the source of truth
        while (_incoming.TryDequeue(out var result))
        {
            var row = new MatchRow(result, mode);
            row.AcceptedChanged += OnRowChanged;
            _rows.Add(row);
            _byPath = null;
            if (InSection(row) && PassesFilter(row)) AddVisible(VisibleRows, VisibleGroups, row);
        }
        RefreshCounts();
        OnPropertyChanged(nameof(FilterSummary));
    }

    /// <param name="confidentOnly">Auto-update: only matches Tagr picked itself; anything that needs a decision stays.</param>
    public async Task ApplyAsync(bool confidentOnly = false)
    {
        var toApply = _rows.Where(r => r.WillApply && (!confidentOnly || r.Result.Status == MatchStatus.Confident)).ToList();
        if (toApply.Count == 0) return;

        _cts = new CancellationTokenSource();
        IsBusy = true;
        ProgressValue = 0;
        var progress = new Progress<ScanProgress>(p =>
        {
            if (p.Total == 0) return;
            ProgressValue = 100.0 * p.Processed / p.Total;
            StatusText = $"Writing {p.Processed:N0} of {p.Total:N0}";
        });

        try
        {
            var outcome = await _updates.ApplyAsync(
                toApply.Select(r => new TagUpdate(r.Track, r.Proposed!)).ToList(),
                App.Settings.MaxParallelism, progress, _cts.Token);

            App.Library.ReplaceTracks(outcome.Updated);
            var failed = outcome.Failures.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            SetRows(_rows.Where(r => !toApply.Contains(r) || failed.Contains(r.Track.Path)));

            StatusText = outcome.Failures.Count == 0
                ? $"Updated {outcome.Updated.Count:N0}" + (confidentOnly ? $" automatically · {Count(ReviewSection.NoMatch):N0} no changes" : "")
                : $"Updated {outcome.Updated.Count:N0} · {outcome.Failures.Count:N0} failed ({outcome.Failures[0].Message})";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Stopped";
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            IsBusy = false;
        }
    }

    /// <summary>
    /// Analyses tempo, key and waveforms for the chosen tracks in the background. If the list doesn't already show
    /// them, it is filled with those tracks (not looked up yet) so each one's progress can be seen.
    /// </summary>
    public async Task AnalyseAsync()
    {
        if (App.Library.IsScanning) await App.Library.WaitForScanAsync();
        var (tracks, _) = await TracksInScopeAsync();
        tracks = tracks.Where(t => !t.HasError).ToList();
        if (tracks.Count == 0) { StatusText = "No tracks"; return; }
        var shown = _rows.Select(r => r.Track.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!tracks.All(t => shown.Contains(t.Path)))
        {
            SetRows(tracks.Select(t => new MatchRow(new MatchResult(t, t.ToQuery(), [], MatchStatus.NoMatch, -1, NotLookedUp), WriteMode.Overwrite)));
            ShowSection(null);
        }
        App.AnalysisService.Start(tracks.Select(t => t.Path).ToList());

        // Auto-update: write the BPM tags once the analysis has finished.
        if (AutoUpdate && !App.AnalysisService.IsRunning)
        {
            await App.Ratings.FetchAsync(tracks); // everything was analysed already
            await WriteBpmAsync(tracks);
        }
        else if (AutoUpdate)
        {
            async void OnFinished(object? s, EventArgs e)
            {
                App.AnalysisService.Finished -= OnFinished;
                await App.Ratings.FetchAsync(tracks);
                await WriteBpmAsync(tracks);
            }
            App.AnalysisService.Finished += OnFinished;
        }
    }

    /// <summary>
    /// Writes the detected tempo (whole BPM) to the songs' BPM tag where it differs, as one update Undo reverses.
    /// Songs not analysed yet are skipped.
    /// </summary>
    public async Task WriteBpmAsync(IReadOnlyList<TrackFile> tracks)
    {
        var updates = tracks
            .Select(t => (Track: t, Bpm: App.AnalysisService.Get(t.Path)?.Bpm))
            .Where(x => x.Bpm is not null)
            .Select(x => new TagUpdate(x.Track, x.Track.Current with
            {
                Bpm = (uint)Math.Round(x.Bpm!.Value),
                Rating = App.Ratings.Get(x.Track.Path) ?? x.Track.Current.Rating,
            }))
            .Where(u => !TagWriter.Same(u.Track.Current, u.Target))
            .ToList();
        if (updates.Count == 0) { StatusText = "BPM already up to date"; return; }
        await WriteAsync(updates);
    }

    /// <summary>Writes BPM for every analysed track in the chosen tracks.</summary>
    public async Task WriteBpmForScopeAsync()
    {
        var (tracks, _) = await TracksInScopeAsync();
        await WriteBpmAsync(tracks.Where(t => !t.HasError).ToList());
    }

    /// <summary>Starts analysing the chosen tracks in the background (alongside a lookup).</summary>
    public async Task StartAnalysisForScopeAsync()
    {
        if (App.Library.IsScanning) await App.Library.WaitForScanAsync();
        var (tracks, _) = await TracksInScopeAsync();
        App.AnalysisService.Start(tracks.Where(t => !t.HasError).Select(t => t.Path).ToList());
    }

    /// <summary>Reason given to rows added by Analyse that haven't been looked up.</summary>
    public const string NotLookedUp = "Not looked up";

    private Dictionary<string, MatchRow>? _byPath;

    private Dictionary<string, MatchRow> ByPath => _byPath ??= _rows
        .GroupBy(r => r.Track.Path, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

    public void ApplyAnalysis(IReadOnlyDictionary<string, AnalysisSummary> results)
    {
        foreach (var (path, summary) in results)
            if (ByPath.TryGetValue(path, out var row)) row.Analysis = summary;
    }

    public void ApplyRatings(IReadOnlyDictionary<string, byte> ratings)
    {
        foreach (var (path, r) in ratings)
            if (ByPath.TryGetValue(path, out var row)) row.Rating = r;
    }

    public void ApplyStates(IReadOnlyDictionary<string, AnalysisState> states)
    {
        foreach (var (path, state) in states)
            if (ByPath.TryGetValue(path, out var row)) row.State = state;
    }

    /// <summary>Writes tags typed in the Edit tags dialog (can be undone like any update).</summary>
    public async Task WriteAsync(IReadOnlyList<TagUpdate> updates)
    {
        if (updates.Count == 0 || IsBusy) return;
        IsBusy = true;
        StatusText = "Writing";
        try
        {
            var outcome = await _updates.ApplyAsync(updates.ToList(), App.Settings.MaxParallelism, null, CancellationToken.None);
            App.Library.ReplaceTracks(outcome.Updated);
            StatusText = outcome.Failures.Count == 0
                ? $"Updated {outcome.Updated.Count:N0}"
                : $"Updated {outcome.Updated.Count:N0} · {outcome.Failures.Count:N0} failed ({outcome.Failures[0].Message})";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task UndoAsync()
    {
        IsBusy = true;
        StatusText = "Undoing";
        try
        {
            var outcome = await _updates.UndoLatestAsync(App.Settings.MaxParallelism);
            if (outcome is null)
            {
                StatusText = "Nothing to undo";
                return;
            }
            App.Library.ReplaceTracks(outcome.Updated);
            SetRows([]);
            StatusText = $"Restored {outcome.Updated.Count:N0}" +
                         (outcome.Failures.Count > 0 ? $" · {outcome.Failures.Count:N0} failed" : "");
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void Cancel() => _cts?.Cancel();

    /// <summary>Shows one tab: null for All, otherwise that section.</summary>
    public void SetSection(ReviewSection? section)
    {
        if (_section == section) return;
        _section = section;
        ApplySection();
    }

    /// <summary>Tab position: 0 is All, then one per <see cref="ReviewSection"/>.</summary>
    public int SectionIndex => _section is { } s ? (int)s + 1 : 0;

    private void ShowSection(ReviewSection? section)
    {
        _section = section;
        OnPropertyChanged(nameof(SectionIndex));
        ApplySection();
    }

    /// <summary>Ticks (or unticks) every row in the list as shown, after the tab and filter, that has something to apply.</summary>
    public void AcceptAllInSection(bool accept)
    {
        foreach (var row in VisibleRows.Where(r => r.Selected is not null || r.HasEdits).ToList())
            row.IsAccepted = accept;
    }

    private void SetRows(IEnumerable<MatchRow> rows)
    {
        foreach (var row in _rows) row.AcceptedChanged -= OnRowChanged;
        _rows = rows.ToList();
        _byPath = null;
        foreach (var row in _rows) row.AcceptedChanged += OnRowChanged;
        ApplySection();
        RefreshCounts();
    }

    private bool InSection(MatchRow row) => _section is not { } s || (row.IsLookedUp && row.Section == s);

    /// <summary>Rebuilds the visible list (and its groups) from scratch for the current tab and grouping.</summary>
    private void ApplySection()
    {
        var rows = new ObservableCollection<MatchRow>();
        var groups = new ObservableCollection<MatchGroup>();
        foreach (var row in Sorted(_rows.Where(r => InSection(r) && PassesFilter(r)))) AddVisible(rows, groups, row);
        VisibleRows = rows;
        VisibleGroups = groups;
        OnPropertyChanged(nameof(FilterSummary));
    }

    private void AddVisible(ObservableCollection<MatchRow> rows, ObservableCollection<MatchGroup> groups, MatchRow row)
    {
        rows.Add(row);
        if (_groupBy == MatchGroupBy.None) return;

        var key = row.GroupKey(_groupBy);
        var group = groups.FirstOrDefault(g => g.Key == key);
        if (group is null)
        {
            group = new MatchGroup(key, SortKey(row, key));
            var at = 0;
            while (at < groups.Count && Compare(groups[at].SortKey, group.SortKey) <= 0) at++;
            groups.Insert(at, group);
        }
        group.Add(row);
    }

    private string SortKey(MatchRow row, string key) => _groupBy switch
    {
        MatchGroupBy.Status => ((int)row.Section).ToString(), // follow the workflow: decisions first
        MatchGroupBy.Year => row.Track.Current.Year is { } y ? y.ToString("D4") : "9999", // "No year" last
        _ => key,
    };

    private static int Compare(string a, string b)
    {
        var c = string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase);
        return c != 0 ? c : string.CompareOrdinal(a, b);
    }

    private void OnRowChanged(object? sender, EventArgs e) => RefreshApply();

    private void RefreshCounts()
    {
        OnPropertyChanged(nameof(AllHeader));
        OnPropertyChanged(nameof(DecisionHeader));
        OnPropertyChanged(nameof(ReadyHeader));
        OnPropertyChanged(nameof(NoMatchHeader));
        OnPropertyChanged(nameof(UpToDateHeader));
        OnPropertyChanged(nameof(ShowEmptyState));
        RefreshApply();
    }

    private void RefreshApply()
    {
        OnPropertyChanged(nameof(ApplyCount));
        OnPropertyChanged(nameof(ApplyText));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanUndo));
    }

    private static bool IsInFolder(string path, string folder)
    {
        var root = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private int Count(ReviewSection section) => _rows.Count(r => r.IsLookedUp && r.Section == section);

    private static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m" : $"{t.Seconds}s";
}
