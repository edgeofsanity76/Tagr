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
    private string? _folderPath;
    private bool _isScanning;
    private double _progressValue;
    private bool _isProgressIndeterminate;
    private string _statusText = "Choose a folder to scan your music library.";
    private int _issueCount;

    public IReadOnlyList<TrackRow> VisibleTracks { get => _visibleTracks; private set => SetProperty(ref _visibleTracks, value); }

    public string? FolderPath { get => _folderPath; private set => SetProperty(ref _folderPath, value); }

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

    public double ProgressValue { get => _progressValue; private set => SetProperty(ref _progressValue, value); }

    public bool IsProgressIndeterminate { get => _isProgressIndeterminate; private set => SetProperty(ref _isProgressIndeterminate, value); }

    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

    public string TotalText => _all.Count.ToString("N0");

    public int IssueCount { get => _issueCount; private set { if (SetProperty(ref _issueCount, value)) OnPropertyChanged(nameof(IssueText)); } }

    public string IssueText => IssueCount.ToString("N0");

    public string CompleteText => (_all.Count - IssueCount).ToString("N0");

    public async Task ScanAsync(string folder)
    {
        if (IsScanning) return;

        _cts = new CancellationTokenSource();
        FolderPath = folder;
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
            var tracks = await _scanner.ScanAsync(folder, App.Settings.MaxParallelism, progress, _cts.Token);
            _all = tracks.Select(t => new TrackRow(t)).ToList();
            IssueCount = _all.Count(r => r.HasIssues);
            StatusText = _all.Count == 0
                ? "No MP3 files found in that folder."
                : $"Scanned {_all.Count:N0} tracks. {IssueCount:N0} need attention.";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Scan cancelled.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Couldn't scan that folder: {ex.Message}";
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            IsScanning = false;
            OnPropertyChanged(nameof(TotalText));
            OnPropertyChanged(nameof(CompleteText));
            OnPropertyChanged(nameof(ShowEmptyState));
            ApplyFilter();
        }
    }

    public void Cancel() => _cts?.Cancel();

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

    private void ApplyFilter() =>
        VisibleTracks = _all.Where(r => (!_issuesOnly || r.HasIssues) && r.Matches(_filter)).ToList();
}
