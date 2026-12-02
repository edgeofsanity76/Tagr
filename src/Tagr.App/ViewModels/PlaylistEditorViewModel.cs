using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Tagr.Core.Models;
using Tagr.Core.Playlists;

namespace Tagr.App.ViewModels;

/// <summary>One song in a playlist.</summary>
/// <summary>A playlist to export: its name and songs.</summary>
public sealed record ExportPlaylist(string Name, IReadOnlyList<RankedTrack> Tracks);

public sealed class PlaylistRow : AnalysedRow
{
    public PlaylistRow(RankedTrack track)
    {
        Track = track;
        Analysis = App.AnalysisService.Get(track.Track.Path);
        State = App.AnalysisService.GetState(track.Track.Path);
        Rating = track.Track.Current.Rating ?? App.Ratings.Get(track.Track.Path);
    }

    private int _number;

    public RankedTrack Track { get; }
    public string Title => Track.Title;
    public string Artist => Track.Artist;
    public string Year => Track.Year?.ToString() ?? "—";
    public string Genre => Track.Track.Current.Genre ?? "—";
    public string Length => PlaylistEditorViewModel.Format(Track.Duration, seconds: true);
    public string Path => Track.Track.Path;

    private long _bytes = -1;

    /// <summary>The file's size, read once.</summary>
    public long Bytes => _bytes >= 0 ? _bytes : _bytes = Tagr.Core.Rekordbox.UsbSize.FileBytes(Track.Track.Path);

    public int Number { get => _number; set => SetProperty(ref _number, value); }
}

/// <summary>
/// What every playlist page shares: the list of songs (reorder by dragging), saved playlists (open, combine, rename,
/// delete), and saving and exporting (M3U, Rekordbox XML, plain folder copy, Rekordbox USB).
/// </summary>
public abstract class PlaylistEditorViewModel : ObservableObject
{
    private string _name = "";
    private bool _isBusy;
    private string _statusText = "";
    private string _summaryText = "";
    protected CancellationTokenSource? Cts;
    protected readonly PlaylistStore Store = new();

    protected PlaylistEditorViewModel()
    {
        Rows.CollectionChanged += OnRowsChanged;
        Rows.CollectionChanged += EndSortOnEdit;
    }

    public ObservableCollection<PlaylistRow> Rows { get; } = [];

    public string PlaylistName { get => _name; set { if (SetProperty(ref _name, value ?? "")) OnNameChanged(); } }

    private string _description = "";

    /// <summary>A note about the playlist (saved with it), shown under its name.</summary>
    public string Description
    {
        get => _description;
        set
        {
            if (!SetProperty(ref _description, value ?? "")) return;
            OnPropertyChanged(nameof(HasDescription));
            if (!Loading) OnRowsEdited();
        }
    }

    public bool HasDescription => _description.Trim().Length > 0;

    public bool IsBusy
    {
        get => _isBusy;
        protected set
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
    public bool ShowEmptyState => !IsLoadingList && (!IsBusy && Rows.Count == 0);
    public string StatusText { get => _statusText; protected set => SetProperty(ref _statusText, value); }

    private bool _isLoadingList;
    private string _loadingText = "";

    /// <summary>A playlist is being read (its songs looked up): the list shows a spinner.</summary>
    public bool IsLoadingList { get => _isLoadingList; protected set { if (SetProperty(ref _isLoadingList, value)) OnPropertyChanged(nameof(ShowEmptyState)); } }

    public string LoadingText { get => _loadingText; protected set => SetProperty(ref _loadingText, value); }

    private bool _isExporting;
    private double _exportProgress;
    private string _exportText = "";

    /// <summary>A USB export is running (the bar with overall progress and Stop shows).</summary>
    public bool IsExporting { get => _isExporting; private set => SetProperty(ref _isExporting, value); }

    /// <summary>All the playlists of the export together, 0–100.</summary>
    public double ExportProgress { get => _exportProgress; private set => SetProperty(ref _exportProgress, value); }

    /// <summary>"Copying 120 of 400 songs", "Analysing…", "Writing playlists…".</summary>
    public string ExportText { get => _exportText; private set => SetProperty(ref _exportText, value); }

    private bool _exportPreparing;

    /// <summary>Getting ready to export (reading the stick, working out what to copy): the bar runs without a figure.</summary>
    public bool ExportPreparing { get => _exportPreparing; private set => SetProperty(ref _exportPreparing, value); }

    /// <summary>Shows (or with null, hides) what the export is doing before it starts, so the pause isn't silent.</summary>
    public void SetPreparing(string? text)
    {
        ExportPreparing = text is not null;
        IsExporting = text is not null;
        ExportText = text ?? "";
    }

    /// <summary>For example "62 songs · 4h 02m".</summary>
    public string SummaryText { get => _summaryText; private set => SetProperty(ref _summaryText, value); }

    /// <summary>Saved playlists, newest first.</summary>
    public IReadOnlyList<SavedPlaylist> SavedPlaylists => Store.List();

    /// <summary>The playlist name, usable as a file name.</summary>
    public string SafeName => PlaylistStore.SafeName(string.IsNullOrWhiteSpace(PlaylistName) ? "Playlist" : PlaylistName);

    public long TotalBytes => Rows.Sum(r => r.Bytes);

    /// <summary>Room the songs take on a USB stick with their analysis files and covers.</summary>
    public long TotalExportBytes => Rows.Sum(r => r.Bytes + Tagr.Core.Rekordbox.UsbSize.Overhead(r.Track.Duration));

    public void Cancel() => Cts?.Cancel();

    public void Remove(PlaylistRow row) => Rows.Remove(row);

    public void Clear() => Rows.Clear();

    public void ApplyRatings(IReadOnlyDictionary<string, byte> ratings)
    {
        foreach (var row in Rows)
            if (row.Track.Track.Current.Rating is null && ratings.TryGetValue(row.Path, out var r)) row.Rating = r;
    }

    public void ApplyStates(IReadOnlyDictionary<string, AnalysisState> states)
    {
        foreach (var row in Rows)
            if (states.TryGetValue(row.Path, out var state)) row.State = state;
    }

    public void ApplyAnalysis(IReadOnlyDictionary<string, AnalysisSummary> results)
    {
        foreach (var row in Rows)
            if (results.TryGetValue(row.Path, out var summary)) row.Analysis = summary;
    }

    /// <summary>Adds songs to the end, skipping ones already in the playlist.</summary>
    public int AddTracks(IEnumerable<TrackFile> tracks, string reason = "") => AddPrepared(Prepare(tracks, reason));

    /// <summary>Songs as playlist entries with their original year (safe to run off the UI thread).</summary>
    private static List<RankedTrack> Prepare(IEnumerable<TrackFile> tracks, string reason = "")
    {
        var year = DateTime.Now.Year;
        var roots = App.Settings.LibraryFolders;
        return tracks.Select(t => new RankedTrack(t, 0, reason, PlaylistBuilder.OriginalYear(t, roots, year))).ToList();
    }

    /// <summary>Adds prepared songs not already in the playlist (the same song from another album counts as in it).</summary>
    private int AddPrepared(IReadOnlyList<RankedTrack> prepared)
    {
        var before = Rows.Count;
        var combined = PlaylistTracks.Combine([Rows.Select(r => r.Track), prepared], r => r.Track);
        var wasLoading = Loading;
        Loading = true;
        foreach (var t in combined.Skip(before)) Rows.Add(new PlaylistRow(t));
        Loading = wasLoading;
        if (!wasLoading && Rows.Count != before) OnRowsEdited();
        return Rows.Count - before;
    }

    private string? _sortKey;
    private bool _sortDescending;
    private bool _sorting;

    /// <summary>Raised when the column the list is sorted by changes (any other change to the list ends the sort).</summary>
    public event EventHandler? SortChanged;

    private void EndSortOnEdit(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (_sorting || _sortKey is null) return;
        _sortKey = null;
        SortChanged?.Invoke(this, EventArgs.Empty);
    }

    public string? SortKey => _sortKey;
    public bool SortDescending => _sortDescending;

    /// <summary>
    /// Puts the playlist in order of a column (clicking the same column again reverses it). This changes the playlist's
    /// order, as dragging songs does.
    /// </summary>
    public void SortBy(string key)
    {
        _sortDescending = _sortKey == key && !_sortDescending;
        _sortKey = key;
        Func<PlaylistRow, IComparable> value = key switch
        {
            "Bpm" => r => r.Analysis?.Bpm ?? double.MaxValue,
            "Key" => r => r.Analysis?.Camelot is { Length: > 1 } c && int.TryParse(c[..^1], out var n) ? n * 2 + (c[^1] == 'B' ? 1 : 0) : int.MaxValue,
            "Year" => r => r.Track.Year ?? int.MaxValue,
            "Genre" => r => r.Track.Track.Current.Genre ?? "\uffff",
            "Rating" => r => (int)(r.Rating ?? 0),
            "Time" => r => r.Track.Duration,
            "Artist" => r => r.Artist,
            "Number" => r => r.Number,
            _ => r => r.Title,
        };
        var comparer = Comparer<IComparable>.Create((a, b) =>
            a is string x && b is string y ? string.Compare(x, y, StringComparison.CurrentCultureIgnoreCase) : a.CompareTo(b));
        var sorted = (_sortDescending ? Rows.OrderByDescending(value, comparer) : Rows.OrderBy(value, comparer)).ToList();
        if (!sorted.SequenceEqual(Rows))
        {
            _sorting = true;
            Loading = true;
            Rows.Clear();
            foreach (var r in sorted) Rows.Add(r);
            Loading = false;
            _sorting = false;
            OnRowsEdited();
        }
        SortChanged?.Invoke(this, EventArgs.Empty);
    }

    public string ToM3u() => PlaylistWriter.ToM3u(Rows.Select(r => r.Track));

    public string ToRekordboxXml() => PlaylistWriter.ToRekordboxXml(SafeName, Rows.Select(r => r.Track).ToList());

    public void ReportSaved(string path) => StatusText = $"Saved {System.IO.Path.GetFileName(path)}";

    public void ReportStatus(string text) => StatusText = text;

    public bool IsSaved(string name) => Store.Exists(name);

    public virtual void SaveCurrent()
    {
        if (Rows.Count == 0) return;
        try
        {
            Store.Save(PlaylistName, Rows.Select(r => r.Track), Description);
            StatusText = $"Saved {SafeName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Couldn't save: {ex.Message}";
        }
        OnPropertyChanged(nameof(SavedPlaylists));
    }

    /// <summary>Opens a saved playlist or an M3U file, replacing the playlist or adding to it.</summary>
    public virtual async Task OpenAsync(string path, string name, bool addToCurrent)
    {
        IReadOnlyList<string> paths;
        try
        {
            paths = PlaylistReader.ReadM3u(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Couldn't open {System.IO.Path.GetFileName(path)}: {ex.Message}";
            return;
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        IsLoadingList = true;
        List<RankedTrack> tracks;
        IReadOnlyList<TrackFile> library;
        try
        {
            // The songs' details come from the library; while it is still being read at start-up, wait for it rather
            // than reading every file's tags a second time.
            if (App.Library.IsScanning)
            {
                LoadingText = $"Waiting for the library before opening {name}…";
                await App.Library.WaitForScanAsync();
            }
            library = App.Library.AllTracks;
            LoadingText = $"Loading {name}…";
            // Finding the songs and working out their years happens off the UI thread.
            tracks = await Task.Run(() => Prepare(PlaylistTracks.Resolve(paths, library)));
        }
        finally
        {
            IsLoadingList = false;
        }
        var missing = paths.Count - tracks.Count;
        if (addToCurrent)
        {
            var added = AddPrepared(tracks);
            StatusText = $"Added {added:N0} songs" + (missing > 0 ? $" ({missing:N0} not found)" : "");
        }
        else
        {
            Loading = true;
            Rows.Clear();
            AddPrepared(tracks);
            PlaylistName = name;
            Description = PlaylistStore.ReadDescription(path);
            Loading = false;
            Diagnostics.Log($"Opened {name}: {Rows.Count} songs in {clock.Elapsed.TotalSeconds:0.0} s (library {(library.Count > 0 ? "ready" : "still loading")})", null);
            StatusText = missing > 0 ? $"{missing:N0} songs not found" : "";
        }
    }

    /// <summary>True while a playlist is being loaded (so pages don't treat it as an edit).</summary>
    private bool _loading;

    /// <summary>
    /// Rows are being filled in bulk: the list isn't renumbered or summed after every row (which made big playlists
    /// slow to open), but once when loading ends.
    /// </summary>
    protected bool Loading
    {
        get => _loading;
        set
        {
            if (_loading == value) return;
            _loading = value;
            if (!value) RowsSettled();
        }
    }

    public virtual void RenameSaved(string oldName, string newName)
    {
        try
        {
            Store.Rename(oldName, newName);
            if (string.Equals(PlaylistName, oldName, StringComparison.Ordinal)) PlaylistName = newName;
            StatusText = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Couldn't rename: {ex.Message}";
        }
        OnPropertyChanged(nameof(SavedPlaylists));
    }

    public virtual void DeleteSaved(string name)
    {
        try
        {
            Store.Delete(name);
            StatusText = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Couldn't delete: {ex.Message}";
        }
        OnPropertyChanged(nameof(SavedPlaylists));
    }

    /// <summary>The playlist being edited, for the export commands.</summary>
    private Tagr.Core.Rekordbox.UsbExportResult? LastUsbResult { get; set; }

    public IReadOnlyList<ExportPlaylist> CurrentForExport() => [new(SafeName, Rows.Select(r => r.Track).ToList())];

    /// <summary>Saved playlists with their songs (library songs where known), for exporting several at once.</summary>
    public async Task<IReadOnlyList<ExportPlaylist>> LoadForExportAsync(IEnumerable<SavedPlaylist> saved)
    {
        var library = App.Library.AllTracks;
        var list = saved.ToList();
        LoadingText = list.Count == 1 ? $"Reading {list[0].Name}…" : $"Reading {list.Count} playlists…";
        IsLoadingList = true;
        try
        {
            return await ReadAsync();
        }
        finally
        {
            IsLoadingList = false;
        }

        Task<List<ExportPlaylist>> ReadAsync() => Task.Run(() => list.Select(p =>
        {
            IReadOnlyList<string> paths;
            try { paths = PlaylistReader.ReadM3u(p.Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { paths = []; }
            return new ExportPlaylist(p.Name, PlaylistTracks.Resolve(paths, library).Select(t => new RankedTrack(t, 0, "")).ToList());
        }).ToList());
    }

    /// <summary>Copies each playlist's songs as plain files into a folder named after it.</summary>
    public async Task ExportToFolderAsync(string root, IReadOnlyList<ExportPlaylist> playlists)
    {
        if (playlists.All(p => p.Tracks.Count == 0)) return;
        Cts = new CancellationTokenSource();
        IsBusy = true;
        try
        {
            var songs = 0;
            foreach (var playlist in playlists)
            {
                var progress = new Progress<(int Done, int Total)>(p => StatusText = $"{playlist.Name}: copying {p.Done:N0} of {p.Total:N0}");
                var result = await Task.Run(() => FolderExport.ExportAsync(root, playlist.Name, playlist.Tracks, progress, Cts.Token));
                songs += result.Songs;
            }
            StatusText = playlists.Count == 1
                ? $"Copied {songs:N0} songs to {System.IO.Path.Combine(root, PlaylistStore.SafeName(playlists[0].Name))}"
                : $"Copied {playlists.Count:N0} playlists ({songs:N0} songs) to {root}";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Stopped";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Couldn't copy: {ex.Message}";
        }
        finally
        {
            Cts.Dispose();
            Cts = null;
            IsBusy = false;
        }
    }

    /// <summary>Copies the songs to a drive and writes the Rekordbox database and analysis files, all playlists in one go.</summary>
    /// <param name="skip">Songs to leave out (ones the user chose to skip because they aren't analysed).</param>
    /// <returns>True when the export finished (the drive's database was written).</returns>
    public async Task<bool> ExportToUsbAsync(string driveRoot, IReadOnlyList<ExportPlaylist> playlists, Tagr.Core.Rekordbox.UsbExportOptions options, IReadOnlySet<string>? skip = null)
    {
        if (playlists.All(p => p.Tracks.Count == 0)) return false;
        App.ExportsRunning++;
        Cts = new CancellationTokenSource();
        IsBusy = true;
        try
        {
            // One copy per song across the playlists, as the export does, so progress follows the files really copied.
            var usb = Tagr.Core.Rekordbox.RekordboxUsbExport.OneCopyPerSong(playlists.Select(p => new Tagr.Core.Rekordbox.UsbPlaylist(p.Name,
                p.Tracks.Select(r => r.Track).Where(t => skip is null || !skip.Contains(t.Path)).ToList())).ToList()).ToList();
            var progress = new Progress<(int Done, int Total, string Step)>(p =>
                StatusText = p.Done < p.Total ? $"{p.Step} {p.Done:N0} of {p.Total:N0}" : p.Step);

            // Each playlist's progress: its songs copied, then analysed (a song shared by playlists counts for each).
            var byPath = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < usb.Count; i++)
                foreach (var t in usb[i].Tracks.DistinctBy(t => t.Path, StringComparer.OrdinalIgnoreCase))
                    (byPath.TryGetValue(t.Path, out var l) ? l : byPath[t.Path] = []).Add(i);
            var sizes = usb.Select(p => Math.Max(1, p.Tracks.Select(t => t.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count())).ToArray();
            var copiedCount = new int[usb.Count];
            var analysedCount = new int[usb.Count];
            var seen = new HashSet<(string, bool)>();
            foreach (var p in usb) OnPlaylistProgress(p.Name, 0, "Waiting…", true);
            var songs = Math.Max(1, byPath.Count);
            int copiedAll = 0, analysedAll = 0;
            ExportProgress = 0;
            ExportPreparing = false;
            ExportText = $"Copying 0 of {songs:N0} songs";
            IsExporting = true;
            var trackProgress = new Progress<Tagr.Core.Rekordbox.UsbTrackStep>(step =>
            {
                if (!seen.Add((step.Path.ToLowerInvariant(), step.Analysed)) || !byPath.TryGetValue(step.Path, out var lists)) return;
                if (step.Analysed) analysedAll++; else copiedAll++;
                ExportProgress = Math.Min(99, (copiedAll + analysedAll) * 50.0 / songs);
                ExportText = copiedAll < songs ? $"Copying {copiedAll:N0} of {songs:N0} songs"
                    : analysedAll < songs ? $"Analysing {analysedAll:N0} of {songs:N0} songs" : "Writing the playlists…";
                foreach (var i in lists)
                {
                    if (step.Analysed) analysedCount[i]++; else copiedCount[i]++;
                    var fraction = (copiedCount[i] + analysedCount[i]) / (2.0 * sizes[i]);
                    var text = copiedCount[i] < sizes[i] ? $"Copying {copiedCount[i]} of {sizes[i]}" : analysedCount[i] < sizes[i] ? $"Analysing {analysedCount[i]} of {sizes[i]}" : "Ready, writing playlists…";
                    OnPlaylistProgress(usb[i].Name, Math.Min(99, fraction * 100), text, true);
                }
            });
            bool finished = false;
            try
            {
                var result = await Task.Run(() => Tagr.Core.Rekordbox.RekordboxUsbExport.ExportAsync(
                    driveRoot, usb, progress, Cts.Token, App.Analysis, App.Settings.MaxParallelism, PlayerLayoutSettings.Current(),
                    BeatGrids.ShiftsForExport(), BeatGrids.EditsForExport(), ArtworkResizer.Resize, options, trackProgress));
                finished = true;
                foreach (var p in usb) OnPlaylistProgress(p.Name, 100, $"✓ Exported to {driveRoot.TrimEnd('\\')}", false);
                LastUsbResult = result;
            }
            finally
            {
                IsExporting = false;
                if (!finished) foreach (var p in usb) OnPlaylistProgress(p.Name, 0, "Export didn't finish", false);
            }
            var result2 = LastUsbResult!;
            var added = options.Mode == Tagr.Core.Rekordbox.UsbExportMode.Append ? "Added" : "Exported";
            StatusText = $"{added} {usb.Count:N0} playlist{(usb.Count == 1 ? "" : "s")} ({result2.Tracks:N0} songs, {result2.Copied:N0} copied) to {driveRoot}";
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusText = "Stopped. The drive's playlists weren't changed; export again to finish (songs already copied are skipped).";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            StatusText = $"Couldn't export: {ex.Message}";
            Diagnostics.Log($"USB export to {driveRoot} failed", ex);
        }
        finally
        {
            App.ExportsRunning--;
            Cts.Dispose();
            Cts = null;
            IsBusy = false;
        }
        return false;
    }

    protected virtual void OnNameChanged() { }

    /// <summary>A playlist's share of a USB export moved on (shown on the Playlists list).</summary>
    protected virtual void OnPlaylistProgress(string name, double progress, string text, bool running) { }

    protected virtual void OnRowsEdited() { }

    protected virtual string Summary(int count, TimeSpan total) =>
        $"{count:N0} songs · {Format(total)} · {Tagr.Core.Rekordbox.UsbSize.Format(TotalBytes)}";

    protected void RefreshSummary()
    {
        var total = TimeSpan.FromTicks(Rows.Sum(r => r.Track.Duration.Ticks));
        SummaryText = Rows.Count == 0 ? "" : Summary(Rows.Count, total);
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (Loading) return; // done once when loading ends
        RowsSettled();
        OnRowsEdited();
    }

    /// <summary>Renumbers the rows (also after drag-and-drop) and updates the totals.</summary>
    private void RowsSettled()
    {
        for (var i = 0; i < Rows.Count; i++) Rows[i].Number = i + 1;
        RefreshSummary();
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(HasPlaylist));
        OnPropertyChanged(nameof(ShowEmptyState));
    }

    /// <summary>"4h 02m", "45m", or with seconds "3:45" / "1:03:45".</summary>
    public static string Format(TimeSpan t, bool seconds = false)
    {
        if (seconds) return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : $"{t.Minutes}m";
    }
}
