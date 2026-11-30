using System.Collections.Concurrent;
using Microsoft.UI.Dispatching;
using Tagr.Core.Audio;

namespace Tagr.App.ViewModels;

/// <summary>What the lists show from a song's analysis.</summary>
public sealed record AnalysisSummary(double? Bpm, string? Key, string? Camelot, byte[] Preview);

/// <summary>
/// Analyses songs in the background when the user asks (tempo, key, waveforms, beatgrid) with worker threads at the
/// chosen priority. Results are cached on disk (see <see cref="AnalysisCache"/>); the library only reads that cache.
/// </summary>
public sealed class AnalysisService : ObservableObject
{
    private readonly DispatcherQueue _ui = DispatcherQueue.GetForCurrentThread();
    private readonly ConcurrentDictionary<string, AnalysisSummary> _results = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<(string Path, AnalysisSummary Summary)> _arrived = new();
    private readonly DispatcherQueueTimer _flush;
    private CancellationTokenSource? _cts;
    private int _done, _total;
    private bool _isRunning;

    public AnalysisService()
    {
        // Hand results to the lists a few times a second rather than one at a time.
        _flush = _ui.CreateTimer();
        _flush.Interval = TimeSpan.FromMilliseconds(400);
        _flush.Tick += (_, _) => Flush();
    }

    /// <summary>Raised on the UI thread with songs whose analysis has just become available.</summary>
    public event EventHandler<IReadOnlyDictionary<string, AnalysisSummary>>? Analysed;

    public bool IsRunning { get => _isRunning; private set { if (SetProperty(ref _isRunning, value)) OnPropertyChanged(nameof(StatusText)); } }

    public double Progress => _total == 0 ? 0 : 100.0 * _done / _total;

    public string StatusText => IsRunning ? $"Analysing {_done:N0} of {_total:N0}" : CanResume ? "Analysis stopped" : "";

    /// <summary>Stopped part-way: some songs still to do.</summary>
    public bool CanResume => !IsRunning && _requested.Any(p => !_results.ContainsKey(p));

    private IReadOnlyList<string> _requested = [];

    /// <summary>Shows what has already been analysed (reads the cache only, never analyses).</summary>
    public void LoadCached(IReadOnlyList<string> paths)
    {
        var todo = paths.Where(p => !_results.ContainsKey(p)).ToList();
        if (todo.Count == 0) return;
        _flush.Start();
        var thread = new Thread(() =>
        {
            foreach (var path in todo)
                if (App.Analysis.TryGet(path) is { } a) _arrived.Enqueue((path, Summarise(a)));
            _ui.TryEnqueue(() => { Flush(); if (!IsRunning) _flush.Stop(); });
        })
        { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Tagr analysis cache" };
        thread.Start();
    }

    /// <summary>Stops analysis; <see cref="Resume"/> carries on later (finished songs are kept).</summary>
    public void Stop() { Cancel(); RaiseState(); }

    public void Resume() => Start(_requested);

    /// <summary>Applies a changed priority setting to analysis in progress.</summary>
    public void Restart() { if (IsRunning) Start(_requested); }

    private void RaiseState() { OnPropertyChanged(nameof(CanResume)); OnPropertyChanged(nameof(StatusText)); }

    public AnalysisSummary? Get(string path) => _results.GetValueOrDefault(path);

    /// <summary>Analyses these songs in the background (songs already done are skipped), replacing any run in progress.</summary>
    public void Start(IReadOnlyList<string> paths)
    {
        _requested = paths;
        Cancel();
        var todo = paths.Where(p => !_results.ContainsKey(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (todo.Count == 0) return;

        var cts = _cts = new CancellationTokenSource();
        var queue = new ConcurrentQueue<string>(todo);
        _done = 0;
        _total = todo.Count;
        IsRunning = true;
        _flush.Start();
        RaiseProgress();

        // Analysis priority setting: fewer threads at lower priority keep CPU load down.
        var cores = Environment.ProcessorCount;
        var (workers, priority) = App.Settings.AnalysisPriority switch
        {
            Tagr.Core.Settings.AnalysisPriority.High => (Math.Clamp(App.Settings.MaxParallelism, 1, cores), ThreadPriority.Normal),
            Tagr.Core.Settings.AnalysisPriority.Normal => (Math.Max(1, cores / 2), ThreadPriority.BelowNormal),
            _ => (Math.Max(1, cores / 4), ThreadPriority.Lowest),
        };
        var remaining = workers;
        for (var w = 0; w < workers; w++)
        {
            var thread = new Thread(() =>
            {
                while (!cts.IsCancellationRequested && queue.TryDequeue(out var path))
                {
                    try
                    {
                        var a = App.Analysis.GetOrAnalyze(path, cts.Token);
                        _arrived.Enqueue((path, Summarise(a)));
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        Diagnostics.Log($"Couldn't analyse {path}", ex); // a damaged file is skipped
                    }
                    Interlocked.Increment(ref _done);
                }
                if (Interlocked.Decrement(ref remaining) == 0)
                    _ui.TryEnqueue(() => { if (_cts == cts) Finish(); });
            })
            {
                IsBackground = true,
                Priority = priority,
                Name = $"Tagr analysis {w + 1}",
            };
            thread.Start();
        }
    }

    /// <summary>Throws away the saved analysis of these songs and analyses them again.</summary>
    public void Reanalyse(IReadOnlyList<string> paths)
    {
        foreach (var p in paths)
        {
            _results.TryRemove(p, out _);
            App.Analysis.Forget(p);
        }
        Start(_requested.Concat(paths).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    public void Cancel()
    {
        _cts?.Cancel();
        _cts = null;
        if (IsRunning) Finish();
    }

    private void Finish()
    {
        Flush();
        _flush.Stop();
        IsRunning = false;
        RaiseProgress();
        RaiseState();
    }

    private void Flush()
    {
        var batch = new Dictionary<string, AnalysisSummary>(StringComparer.OrdinalIgnoreCase);
        while (_arrived.TryDequeue(out var item))
        {
            _results[item.Path] = item.Summary;
            batch[item.Path] = item.Summary;
        }
        if (batch.Count > 0) Analysed?.Invoke(this, batch);
        RaiseProgress();
    }

    private void RaiseProgress()
    {
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(StatusText));
    }

    private static AnalysisSummary Summarise(TrackAnalysis a) =>
        new(a.Tempo is { IsConfident: true } t ? t.Bpm : null, a.Key?.Name, a.Key?.Camelot, a.Preview);
}
