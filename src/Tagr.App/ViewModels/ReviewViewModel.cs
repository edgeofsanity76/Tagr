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
    private ReviewSection _section = ReviewSection.NeedsDecision;

    private IReadOnlyList<MatchRow> _visibleRows = [];
    private bool _isBusy;
    private double _progressValue;
    private string _statusText = "Look up your library online to fix missing or wrong tags.";
    private bool _onlyIncomplete = true;
    private IReadOnlyList<string> _libraryOptions = [AllLibraries];
    private int _selectedLibraryIndex;
    private bool _refreshingLibraries;

    private const string AllLibraries = "All library folders";

    public IReadOnlyList<MatchRow> VisibleRows { get => _visibleRows; private set => SetProperty(ref _visibleRows, value); }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsIdle));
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
    public bool OnlyIncomplete { get => _onlyIncomplete; set => SetProperty(ref _onlyIncomplete, value); }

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

    public string DecisionHeader => $"Needs your decision ({Count(ReviewSection.NeedsDecision)})";
    public string ReadyHeader => $"Ready to update ({Count(ReviewSection.Ready)})";
    public string NoMatchHeader => $"No match ({Count(ReviewSection.NoMatch)})";
    public string UpToDateHeader => $"Up to date ({Count(ReviewSection.UpToDate)})";

    public int ApplyCount => _rows.Count(r => r.WillApply);
    public string ApplyText => ApplyCount == 0 ? "Apply changes" : $"Apply {ApplyCount:N0} changes";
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
                : "Every track already has all its key tags. Turn off \"Only tracks with missing tags\" to check them all.";
            return;
        }

        var provider = App.Providers.Get(App.Settings.ProviderId);
        var service = new MatchService(provider);
        _cts = new CancellationTokenSource();
        IsBusy = true;
        ProgressValue = 0;
        StatusText = $"Looking up {tracks.Count:N0} tracks on {provider.DisplayName}…";

        var started = DateTime.UtcNow;
        var progress = new Progress<ScanProgress>(p =>
        {
            if (p.Total == 0) return;
            ProgressValue = 100.0 * p.Processed / p.Total;
            var elapsed = DateTime.UtcNow - started;
            var remaining = p.Processed > 0 ? TimeSpan.FromTicks(elapsed.Ticks * (p.Total - p.Processed) / p.Processed) : TimeSpan.Zero;
            StatusText = $"Looking up on {provider.DisplayName}… {p.Processed:N0} of {p.Total:N0}" +
                         (p.Processed > 5 ? $", about {Format(remaining)} left" : "");
        });

        try
        {
            var results = await service.MatchAsync(tracks, App.Settings.MaxParallelism, progress, _cts.Token);
            SetRows(results.Select(r => new MatchRow(r, App.Settings.WriteMode)));
            SelectBestSection();
            StatusText = $"Looked up {results.Count:N0} tracks. {Count(ReviewSection.Ready):N0} ready, " +
                         $"{Count(ReviewSection.NeedsDecision):N0} need your decision, {Count(ReviewSection.NoMatch):N0} not found.";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Lookup cancelled.";
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            IsBusy = false;
        }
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

    public void SetSection(ReviewSection section)
    {
        _section = section;
        ApplySection();
    }

    /// <summary>Ticks every row in the current section that has a suggested match.</summary>
    public void AcceptAllInSection(bool accept)
    {
        foreach (var row in _rows.Where(r => r.Section == _section && r.Selected is not null))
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

    private void SelectBestSection()
    {
        _section = Count(ReviewSection.NeedsDecision) > 0 ? ReviewSection.NeedsDecision : ReviewSection.Ready;
        OnPropertyChanged(nameof(SectionIndex));
        ApplySection();
    }

    public int SectionIndex => (int)_section;

    private void ApplySection() => VisibleRows = _rows.Where(r => r.Section == _section).ToList();

    private void OnRowChanged(object? sender, EventArgs e) => RefreshApply();

    private void RefreshCounts()
    {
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
