using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using Microsoft.UI.Dispatching;
using Tagr.Core.Matching;
using Tagr.Core.Models;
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
    private string _statusText = "Look up your library online to fix missing or wrong tags.";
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

    /// <summary>"All library folders" followed by each library folder.</summary>
    public IReadOnlyList<string> LibraryOptions { get => _libraryOptions; private set => SetProperty(ref _libraryOptions, value); }

    public int SelectedLibraryIndex
    {
        get => _selectedLibraryIndex;
        set
        {
            var before = SelectedFolder;
            if (!SetProperty(ref _selectedLibraryIndex, value) || _refreshingLibraries) return;
            if (string.Equals(before, SelectedFolder, StringComparison.OrdinalIgnoreCase)) return;

            // Results from another folder must not stay on screen, or Apply would write them.
            if (_rows.Count > 0)
            {
                SetRows([]);
                StatusText = "Library changed. Press Look up tracks to search this folder.";
            }
            App.Settings.MatchFolder = SelectedFolder;
            App.SaveSettings();
        }
    }

    /// <summary>The chosen library folder, or null for all of them.</summary>
    private string? SelectedFolder =>
        _selectedLibraryIndex > 0 && _selectedLibraryIndex < _libraryOptions.Count ? _libraryOptions[_selectedLibraryIndex] : null;

    /// <summary>Re-reads the folder list from the Library page, keeping the current choice if it still exists.</summary>
    public void RefreshLibraries()
    {
        var current = SelectedFolder ?? App.Settings.MatchFolder;
        _refreshingLibraries = true;
        try
        {
            LibraryOptions = [AllLibraries, .. App.Library.Folders];
            var index = current is null ? 0 : LibraryOptions.ToList().FindIndex(o => string.Equals(o, current, StringComparison.OrdinalIgnoreCase));
            SelectedLibraryIndex = Math.Max(0, index);
        }
        finally
        {
            _refreshingLibraries = false;
        }

        // A folder removed on the Library page takes its results with it.
        if (current is not null && SelectedFolder is null && _rows.Count > 0)
            SetRows([]);
    }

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

    public bool IsOverwrite
    {
        get => App.Settings.WriteMode == WriteMode.Overwrite;
        set
        {
            var mode = value ? WriteMode.Overwrite : WriteMode.FillIn;
            if (App.Settings.WriteMode == mode) return;
            App.Settings.WriteMode = mode;
            App.SaveSettings();
            foreach (var row in _rows) row.SetMode(mode);
            OnPropertyChanged();
            RefreshCounts();
        }
    }

    public string AllHeader => $"All ({_rows.Count:N0})";
    public string DecisionHeader => $"Needs your decision ({Count(ReviewSection.NeedsDecision)})";
    public string ReadyHeader => $"Ready to update ({Count(ReviewSection.Ready)})";
    public string NoMatchHeader => $"No match ({Count(ReviewSection.NoMatch)})";
    public string UpToDateHeader => $"Up to date ({Count(ReviewSection.UpToDate)})";

    public int ApplyCount => _rows.Count(r => r.WillApply);
    public string ApplyText => ApplyCount == 0 ? "Apply changes" : ApplyCount == 1 ? "Apply 1 change" : $"Apply {ApplyCount:N0} changes";
    public bool CanApply => IsIdle && ApplyCount > 0;
    public bool CanUndo => IsIdle && _updates.CanUndo;
    public bool ShowEmptyState => !IsBusy && _rows.Count == 0;

    public async Task MatchAsync()
    {
        var folder = SelectedFolder;
        var inLibrary = App.Library.AllTracks.Where(t => folder is null || IsInFolder(t.Path, folder)).ToList();
        var tracks = inLibrary
            .Where(t => !t.HasError && (!OnlyIncomplete || t.Current.MissingFields().Count > 0))
            .ToList();

        if (tracks.Count == 0)
        {
            StatusText = inLibrary.Count == 0
                ? folder is null
                    ? "Your library is empty. Add a folder on the Library page first."
                    : "No tracks found in that folder. Try Rescan on the Library page."
                : "Every track already has all its key tags. Set Look up to \"All tracks\" to check them all.";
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
        StatusText = $"Looking up {tracks.Count:N0} of {inLibrary.Count:N0} tracks on {provider.DisplayName}" +
                     (skipped.Count > 0 ? $" (skipping {string.Join(" and ", skipped)})" : "") +
                     "… Results appear below as they come in.";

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
            StatusText = $"Looked up {_rows.Count:N0} tracks. {Count(ReviewSection.Ready):N0} ready, " +
                         $"{Count(ReviewSection.NeedsDecision):N0} need your decision, {Count(ReviewSection.NoMatch):N0} not found.";
        }
        catch (OperationCanceledException)
        {
            FlushIncoming();
            StatusText = $"Lookup cancelled. Kept the {_rows.Count:N0} tracks already looked up.";
        }
        finally
        {
            _flushTimer.Stop();
            _cts.Dispose();
            _cts = null;
            IsLookingUp = false;
            IsBusy = false;
        }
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
        var mode = App.Settings.WriteMode;
        while (_incoming.TryDequeue(out var result))
        {
            var row = new MatchRow(result, mode);
            row.AcceptedChanged += OnRowChanged;
            _rows.Add(row);
            if (InSection(row) && PassesFilter(row)) AddVisible(VisibleRows, VisibleGroups, row);
        }
        RefreshCounts();
        OnPropertyChanged(nameof(FilterSummary));
    }

    public async Task ApplyAsync()
    {
        var toApply = _rows.Where(r => r.WillApply).ToList();
        if (toApply.Count == 0) return;

        _cts = new CancellationTokenSource();
        IsBusy = true;
        ProgressValue = 0;
        var progress = new Progress<ScanProgress>(p =>
        {
            if (p.Total == 0) return;
            ProgressValue = 100.0 * p.Processed / p.Total;
            StatusText = $"Writing tags… {p.Processed:N0} of {p.Total:N0}";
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
                ? $"Updated {outcome.Updated.Count:N0} files. You can undo this with Undo last update."
                : $"Updated {outcome.Updated.Count:N0} files. {outcome.Failures.Count:N0} couldn't be written (first: {outcome.Failures[0].Message}).";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Stopped. Files already written can be undone with Undo last update.";
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            IsBusy = false;
        }
    }

    public async Task UndoAsync()
    {
        IsBusy = true;
        StatusText = "Undoing the last update…";
        try
        {
            var outcome = await _updates.UndoLatestAsync(App.Settings.MaxParallelism);
            if (outcome is null)
            {
                StatusText = "Nothing to undo.";
                return;
            }
            App.Library.ReplaceTracks(outcome.Updated);
            SetRows([]);
            StatusText = $"Restored {outcome.Updated.Count:N0} files to how they were." +
                         (outcome.Failures.Count > 0 ? $" {outcome.Failures.Count:N0} couldn't be restored." : "");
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
        foreach (var row in _rows) row.AcceptedChanged += OnRowChanged;
        ApplySection();
        RefreshCounts();
    }

    private bool InSection(MatchRow row) => _section is not { } s || row.Section == s;

    /// <summary>Rebuilds the visible list (and its groups) from scratch for the current tab and grouping.</summary>
    private void ApplySection()
    {
        var rows = new ObservableCollection<MatchRow>();
        var groups = new ObservableCollection<MatchGroup>();
        foreach (var row in _rows.Where(r => InSection(r) && PassesFilter(r))) AddVisible(rows, groups, row);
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

    private int Count(ReviewSection section) => _rows.Count(r => r.Section == section);

    private static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m" : $"{t.Seconds}s";
}
