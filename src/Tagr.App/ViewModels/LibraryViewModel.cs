using System.Collections.ObjectModel;
using Tagr.Core.Models;
using Tagr.Core.Scanning;

namespace Tagr.App.ViewModels;

public sealed class LibraryViewModel : ObservableObject
{
    private readonly LibraryScanner _scanner = new();
    private List<TrackRow> _all = [];
    private CancellationTokenSource? _cts;
    private string _filter = "";

    private IReadOnlyList<TrackRow> _visibleTracks = [];
    private bool _isScanning;
    private double _progressValue;
    private bool _isProgressIndeterminate;
    private string _statusText = "Add a folder to start";
    private int _issueCount;

    /// <summary>Advanced filters (the Filters panel).</summary>
    public LibraryFilter Filter { get; } = new();

    /// <summary>Raised to ask the page to select and show these songs (Show in library).</summary>
    public event EventHandler<IReadOnlyList<TrackRow>>? RevealRequested;

    /// <summary>Shows these songs in the track list: clears filters that would hide them, then selects them.</summary>
    public void Reveal(IEnumerable<string> paths)
    {
        var rows = paths.Select(p => _byPath.GetValueOrDefault(p)).OfType<TrackRow>().ToList();
        if (rows.Count == 0) return;
        if (rows.Any(r => !VisibleTracks.Contains(r)))
        {
            Filter.Clear();
            _filter = "";
            _openAlbum = null;
            OnPropertyChanged(nameof(OpenAlbum));
            OnPropertyChanged(nameof(HasOpenAlbum));
            ApplyFilter();
        }
        ShowAlbums = false;
        RevealRequested?.Invoke(this, rows);
    }

    public LibraryViewModel()
    {
        Filter.Load(App.Settings.LibraryFilter);
        Filter.Changed += (_, _) =>
        {
            App.Settings.LibraryFilter = Filter.Save();
            App.SaveSettings();
            ApplyFilter();
        };
        Folders = new ObservableCollection<string>(App.Settings.LibraryFolders);
    }

    /// <summary>The library folders, saved in settings.</summary>
    public ObservableCollection<string> Folders { get; }

    public IReadOnlyList<TrackFile> AllTracks => _all.Select(r => r.File).ToList();

    public IReadOnlyList<TrackRow> VisibleTracks { get => _visibleTracks; private set => SetProperty(ref _visibleTracks, value); }

    private List<AlbumItem> _albums = [];
    private IReadOnlyList<AlbumItem> _visibleAlbums = [];
    private AlbumItem? _openAlbum;
    private bool _showAlbums;

    /// <summary>Albums that match the filter, for the Albums view.</summary>
    public IReadOnlyList<AlbumItem> VisibleAlbums { get => _visibleAlbums; private set => SetProperty(ref _visibleAlbums, value); }

    /// <summary>Albums view (tiles) instead of the track list.</summary>
    public bool ShowAlbums
    {
        get => _showAlbums;
        set
        {
            if (!SetProperty(ref _showAlbums, value)) return;
            OnPropertyChanged(nameof(ShowTracks));
            if (value) OpenAlbum = null;
        }
    }

    public bool ShowTracks => !_showAlbums;

    /// <summary>The album whose songs the track list is showing (after clicking a tile), or null for all songs.</summary>
    public AlbumItem? OpenAlbum
    {
        get => _openAlbum;
        set
        {
            if (!SetProperty(ref _openAlbum, value)) return;
            OnPropertyChanged(nameof(HasOpenAlbum));
            OnPropertyChanged(nameof(OpenAlbumTitle));
            ApplyFilter();
        }
    }

    public bool HasOpenAlbum => _openAlbum is not null;
    public string OpenAlbumTitle => _openAlbum is { } a ? $"Album: {a.Title}" : "";

    /// <summary>Opens an album: switches to the track list showing just its songs.</summary>
    public void Open(AlbumItem album)
    {
        _showAlbums = false;
        OnPropertyChanged(nameof(ShowAlbums));
        OnPropertyChanged(nameof(ShowTracks));
        OpenAlbum = album;
    }

    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (SetProperty(ref _isScanning, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                OnPropertyChanged(nameof(ShowEmptyState));
            }
        }
    }

    public bool IsIdle => !IsScanning;

    public bool ShowEmptyState => !IsScanning && _all.Count == 0;

    public bool HasFolders => Folders.Count > 0;

    public double ProgressValue { get => _progressValue; private set => SetProperty(ref _progressValue, value); }

    public bool IsProgressIndeterminate { get => _isProgressIndeterminate; private set => SetProperty(ref _isProgressIndeterminate, value); }

    public string StatusText { get => _statusText; private set { if (SetProperty(ref _statusText, value)) OnPropertyChanged(nameof(HasStatus)); } }

    public bool HasStatus => _statusText.Length > 0;

    public string TotalText => _all.Count.ToString("N0");

    public int IssueCount { get => _issueCount; private set { if (SetProperty(ref _issueCount, value)) OnPropertyChanged(nameof(IssueText)); } }

    public string IssueText => IssueCount.ToString("N0");

    public string CompleteText => (_all.Count - IssueCount).ToString("N0");

    public async Task AddFolderAsync(string folder)
    {
        if (Folders.Any(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase))) return;
        Folders.Add(folder);
        SaveFolders();
        await RescanAsync();
    }

    public async Task RemoveFolderAsync(string folder)
    {
        if (!Folders.Remove(folder)) return;
        SaveFolders();
        await RescanAsync();
    }

    public async Task RescanAsync()
    {
        if (IsScanning) _cts?.Cancel();
        while (IsScanning) await Task.Delay(50);

        if (Folders.Count == 0)
        {
            SetTracks([]);
            StatusText = "Add a folder to start";
            return;
        }

        _cts = new CancellationTokenSource();
        IsScanning = true;
        IsProgressIndeterminate = true;
        ProgressValue = 0;
        StatusText = "Finding files";

        // Created on the UI thread, so reports are marshalled back to it.
        var progress = new Progress<ScanProgress>(p =>
        {
            if (p.Total == 0) return;
            IsProgressIndeterminate = false;
            ProgressValue = 100.0 * p.Processed / p.Total;
            StatusText = $"Reading {p.Processed:N0} of {p.Total:N0}";
        });

        try
        {
            var tracks = await _scanner.ScanAsync(Folders.ToList(), App.Settings.MaxParallelism, progress, _cts.Token);
            SetTracks(tracks);
            
            // Show tempo, key and waveforms already analysed (analysing is started on the Analyse & Tag page).
            ShowCachedAnalysis();
            StatusText = _all.Count == 0
                ? "No MP3 files found"
                : "";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Scan stopped";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Couldn't scan: {ex.Message}";
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            IsScanning = false;
        }
    }

    /// <summary>Swaps in freshly read copies of tracks after their tags were updated.</summary>
    public void ReplaceTracks(IEnumerable<TrackFile> updated)
    {
        var byPath = updated.ToDictionary(t => t.Path, StringComparer.OrdinalIgnoreCase);
        if (byPath.Count == 0) return;
        Diagnostics.Step($"Library updated after tagging ({byPath.Count} songs)");
        SetTracks(_all.Select(r => byPath.TryGetValue(r.File.Path, out var u) ? u : r.File).ToList());
    }

    public void Cancel() => _cts?.Cancel();

    /// <summary>Waits until a scan in progress (such as the one at start-up) has finished.</summary>
    /// <summary>Analyses every song in the library (songs already analysed are skipped).</summary>
    public void AnalyseAll() =>
        App.AnalysisService.Start(_all.Where(r => !r.File.HasError).Select(r => r.File.Path).ToList());

    public async Task WaitForScanAsync()
    {
        while (IsScanning) await Task.Delay(100);
    }

    public void SetFilter(string text)
    {
        _filter = text.Trim();
        ApplyFilter();
    }


    private readonly Dictionary<string, TrackRow> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private bool _listening;

    /// <summary>The songs of the last analysis run, whose ratings are looked up when it finishes.</summary>
    private List<TrackFile> LastAnalysed() =>
        App.AnalysisService.LastRun.Select(p => _byPath.GetValueOrDefault(p)?.File).OfType<TrackFile>().ToList();

    private void ShowCachedAnalysis()
    {
        var service = App.AnalysisService;
        if (!_listening)
        {
            service.Analysed += (_, results) =>
            {
                foreach (var (path, summary) in results)
                    if (_byPath.TryGetValue(path, out var row)) row.Analysis = summary;
                App.Playlists.ApplyAnalysis(results);
                App.ManualPlaylists.ApplyAnalysis(results);
                App.Review.ApplyAnalysis(results);
                if (Filter.Estimated || Filter.NotAnalysed || !double.IsNaN(Filter.MinBpm) || !double.IsNaN(Filter.MaxBpm)) ApplyFilter(); // results may change what matches
            };
            App.Ratings.Changed += (_, ratings) =>
            {
                foreach (var (path, r) in ratings)
                    if (_byPath.TryGetValue(path, out var row) && row.File.Current.Rating is null) row.Rating = r;
                App.Review.ApplyRatings(ratings);
                App.Playlists.ApplyRatings(ratings);
                App.ManualPlaylists.ApplyRatings(ratings);
            };
            // Analyzing also looks up each song's popularity rating.
            service.Finished += (_, _) => _ = App.Ratings.FetchAsync(LastAnalysed());
            service.StatesChanged += (_, states) =>
            {
                foreach (var (path, state) in states)
                    if (_byPath.TryGetValue(path, out var row)) row.State = state;
                App.Review.ApplyStates(states);
                App.Playlists.ApplyStates(states);
                App.ManualPlaylists.ApplyStates(states);
            };
            _listening = true;
        }
        service.LoadCached(_all.Where(r => !r.File.HasError).Select(r => r.File.Path).ToList());
        App.Ratings.LoadCached(_all.Where(r => !r.File.HasError).Select(r => r.File).ToList());
    }

    private void SetTracks(IReadOnlyList<TrackFile> tracks)
    {
        _all = tracks.Select(t => new TrackRow(t)).ToList();
        _byPath.Clear();
        foreach (var row in _all)
        {
            _byPath[row.File.Path] = row;
            if (_listening)
            {
                row.Analysis = App.AnalysisService.Get(row.File.Path);
                row.State = App.AnalysisService.GetState(row.File.Path);
            }
        }
        IssueCount = _all.Count(r => r.HasIssues);
        _albums = _all.Where(r => !string.IsNullOrWhiteSpace(r.File.Current.Album))
            .GroupBy(r => $"{r.File.Current.Album!.Trim()}|{r.Folder}", StringComparer.OrdinalIgnoreCase)
            .Select(g => new AlbumItem(g.Key, g.OrderBy(r => r.File.Current.TrackNumber ?? 999).ThenBy(r => r.FileName).ToList()))
            .OrderBy(a => a.Artist, StringComparer.CurrentCultureIgnoreCase).ThenBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        if (_openAlbum is { } open) _openAlbum = _albums.FirstOrDefault(a => a.Key == open.Key);
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(CompleteText));
        OnPropertyChanged(nameof(ShowEmptyState));
        ApplyFilter();
    }

    private void SaveFolders()
    {
        App.Settings.LibraryFolders = Folders.ToList();
        App.SaveSettings();
        OnPropertyChanged(nameof(HasFolders));
    }

    private string? _sortKey;
    private bool _sortDescending;

    /// <summary>Sorts by a column (see <see cref="LibraryColumns"/>); sorting by the same column again reverses it.</summary>
    public void SortBy(string key)
    {
        _sortDescending = _sortKey == key && !_sortDescending;
        _sortKey = key;
        ApplyFilter();
    }

    private static IComparable SortValue(TrackRow r, string key) => key switch
    {
        "Artist" => r.Artist, "Album" => r.Album, "AlbumArtist" => r.AlbumArtist, "Genre" => r.Genre,
        "Year" => r.File.Current.Year ?? 0, "Track" => r.File.Current.TrackNumber ?? 0, "Disc" => r.File.Extra?.Disc ?? 0,
        "Composer" => r.Composer, "Comment" => r.Comment, "Bpm" => r.Analysis?.Bpm ?? 0, "Key" => r.Analysis?.Camelot ?? "",
        "Duration" => r.File.Duration ?? TimeSpan.Zero, "Bitrate" => r.File.Extra?.Bitrate ?? 0, "FileName" => r.FileName,
        "Folder" => r.Folder, "Added" => r.File.Extra?.Added ?? DateTime.MinValue, "Status" => r.MissingCount, "Rating" => (int)(r.Rating ?? 0),
        _ => r.Title,
    };

    private void ApplyFilter()
    {
        VisibleAlbums = _albums.Where(a => a.Matches(_filter)).ToList();
        var album = _openAlbum?.Tracks.ToHashSet();
        var rows = _all.Where(r => (album is null || album.Contains(r)) && Filter.Matches(r) && r.Matches(_filter));
        if (_sortKey is { } key)
        {
            var comparer = Comparer<IComparable>.Create((a, b) =>
                a is string x && b is string y ? string.Compare(x, y, StringComparison.CurrentCultureIgnoreCase) : a.CompareTo(b));
            rows = _sortDescending ? rows.OrderByDescending(r => SortValue(r, key), comparer) : rows.OrderBy(r => SortValue(r, key), comparer);
        }
        VisibleTracks = rows.ToList();
    }
}
