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
    private bool _issuesOnly;

    private IReadOnlyList<TrackRow> _visibleTracks = [];
    private bool _isScanning;
    private double _progressValue;
    private bool _isProgressIndeterminate;
    private string _statusText = "Add the folders that hold your music to get started.";
    private int _issueCount;

    public LibraryViewModel()
    {
        Folders = new ObservableCollection<string>(App.Settings.LibraryFolders);
    }

    /// <summary>The library folders, saved in settings.</summary>
    public ObservableCollection<string> Folders { get; }

    public IReadOnlyList<TrackFile> AllTracks => _all.Select(r => r.File).ToList();

    public IReadOnlyList<TrackRow> VisibleTracks { get => _visibleTracks; private set => SetProperty(ref _visibleTracks, value); }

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

    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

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
            StatusText = "Add the folders that hold your music to get started.";
            return;
        }

        _cts = new CancellationTokenSource();
        IsScanning = true;
        IsProgressIndeterminate = true;
        ProgressValue = 0;
        StatusText = "Finding MP3 files…";

        // Created on the UI thread, so reports are marshalled back to it.
        var progress = new Progress<ScanProgress>(p =>
        {
            if (p.Total == 0) return;
            IsProgressIndeterminate = false;
            ProgressValue = 100.0 * p.Processed / p.Total;
            StatusText = $"Reading tags… {p.Processed:N0} of {p.Total:N0}";
        });

        try
        {
            var tracks = await _scanner.ScanAsync(Folders.ToList(), App.Settings.MaxParallelism, progress, _cts.Token);
            SetTracks(tracks);
            
            // Analyse tempo, key and waveforms in the background (cached, so only new or changed songs take time).
            StartAnalysis();
            StatusText = _all.Count == 0
                ? "No MP3 files found in your folders."
                : $"Scanned {_all.Count:N0} tracks in {Folders.Count} {(Folders.Count == 1 ? "folder" : "folders")}. {IssueCount:N0} need attention.";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Scan cancelled.";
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
        SetTracks(_all.Select(r => byPath.TryGetValue(r.File.Path, out var u) ? u : r.File).ToList());
    }

    public void Cancel() => _cts?.Cancel();

    /// <summary>Waits until a scan in progress (such as the one at start-up) has finished.</summary>
    public async Task WaitForScanAsync()
    {
        while (IsScanning) await Task.Delay(100);
    }

    public void SetFilter(string text)
    {
        _filter = text.Trim();
        ApplyFilter();
    }

    public void SetIssuesOnly(bool issuesOnly)
    {
        _issuesOnly = issuesOnly;
        ApplyFilter();
    }

    private readonly Dictionary<string, TrackRow> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private bool _listening;

    private void StartAnalysis()
    {
        var service = App.AnalysisService;
        if (!_listening)
        {
            service.Analysed += (_, results) =>
            {
                foreach (var (path, summary) in results)
                    if (_byPath.TryGetValue(path, out var row)) row.Analysis = summary;
                App.Playlists.ApplyAnalysis(results);
            };
            _listening = true;
        }
        service.Start(_all.Where(r => !r.File.HasError).Select(r => r.File.Path).ToList());
    }

    private void SetTracks(IReadOnlyList<TrackFile> tracks)
    {
        _all = tracks.Select(t => new TrackRow(t)).ToList();
        _byPath.Clear();
        foreach (var row in _all)
        {
            _byPath[row.File.Path] = row;
            if (_listening) row.Analysis = App.AnalysisService.Get(row.File.Path);
        }
        IssueCount = _all.Count(r => r.HasIssues);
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

    private void ApplyFilter() =>
        VisibleTracks = _all.Where(r => (!_issuesOnly || r.HasIssues) && r.Matches(_filter)).ToList();
}
