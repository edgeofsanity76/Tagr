using System.Collections.Concurrent;
using Microsoft.UI.Dispatching;
using Tagr.Core.Audio;

namespace Tagr.App.ViewModels;

/// <summary>What the lists show from a song's analysis.</summary>
/// <param name="BpmApprox">The beat wasn't clear: <see cref="Bpm"/> is the best estimate.</param>
public sealed record AnalysisSummary(double? Bpm, string? Key, string? Camelot, byte[] Preview, bool BpmApprox = false)
{
    /// <summary>The detected beat grid (for drawing it over the waveform), or null.</summary>
    public Tagr.Core.Audio.TempoResult? Tempo { get; init; }
    public double DurationSeconds { get; init; }

    /// <summary>The colour waveform squeezed to <see cref="WaveformRenderer.OverviewColumns"/> columns, for drawing.</summary>
    public ushort[] Overview { get; init; } = [];
}

public enum AnalysisPhase { None, Queued, Running, Failed }

/// <summary>Where one song is in the analysis queue; <paramref name="Fraction"/> is 0–1 while running.</summary>
public readonly record struct AnalysisState(AnalysisPhase Phase, double Fraction = 0);

/// <summary>
/// Analyses songs in the background when the user asks (tempo, key, waveforms, beatgrid) with worker threads at the
/// chosen priority. Results are cached on disk (see <see cref="AnalysisCache"/>); the library only reads that cache.
/// </summary>
public sealed class AnalysisService : ObservableObject
{
    private readonly DispatcherQueue _ui = DispatcherQueue.GetForCurrentThread();
    private readonly ConcurrentDictionary<string, AnalysisSummary> _results = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<(string Path, AnalysisSummary Summary)> _arrived = new();
    private readonly ConcurrentDictionary<string, AnalysisState> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, AnalysisState> _stateChanges = new(StringComparer.OrdinalIgnoreCase);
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

    /// <summary>Raised on the UI thread with songs whose place in the queue changed (queued, progress, failed, done).</summary>
    public event EventHandler<IReadOnlyDictionary<string, AnalysisState>>? StatesChanged;

    public AnalysisState GetState(string path) => _states.GetValueOrDefault(path);

    private void SetState(string path, AnalysisState state)
    {
        if (state.Phase == AnalysisPhase.None) _states.TryRemove(path, out _);
        else _states[path] = state;
        _stateChanges[path] = state;
    }

    public bool IsRunning { get => _isRunning; private set { if (SetProperty(ref _isRunning, value)) OnPropertyChanged(nameof(StatusText)); } }

    public double Progress => _total == 0 ? 0 : 100.0 * _done / _total;

    public string StatusText => IsRunning ? $"Analyzing {_done:N0} of {_total:N0}" : CanResume ? "Analysis stopped" : "";

    /// <summary>Stopped part-way: some songs still to do.</summary>
    public bool CanResume => !IsRunning && _jobs.CanResume(_results.ContainsKey);

    private readonly AnalysisJobs _jobs = new();

    /// <summary>The songs of the run that finished last.</summary>
    public IReadOnlyList<string> LastRun { get; private set; } = [];
    private ConcurrentQueue<string>? _queue;
    private string _current = "";

    /// <summary>The song being analysed now (file name), for the status bar.</summary>
    public string CurrentSong => IsRunning ? _current : "";

    /// <summary>Shows what has already been analysed (reads the cache only, never analyses).</summary>
    public void LoadCached(IReadOnlyList<string> paths)
    {
        var todo = paths.Where(p => !_results.ContainsKey(p)).ToList();
        if (todo.Count == 0) return;
        _flush.Start();
        var thread = new Thread(() =>
        {
            foreach (var path in todo)
                if (App.Analysis.TryGet(path) is { } a) _arrived.Enqueue((path, Summarise(a, path)));
            _ui.TryEnqueue(() => { Flush(); if (!IsRunning) _flush.Stop(); });
        })
        { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Tagr analysis cache" };
        thread.Start();
    }

    /// <summary>Stops analysis; <see cref="Resume"/> carries on later (finished songs are kept).</summary>
    public void Stop()
    {
        _jobs.Stop(_results.ContainsKey);
        Cancel();
        RaiseState();
    }

    public void Resume() => Run(_jobs.Resume());

    /// <summary>Applies a changed priority setting to analysis in progress.</summary>
    public void Restart() { if (IsRunning) Run(_jobs.Current); }

    private void RaiseState() { OnPropertyChanged(nameof(CanResume)); OnPropertyChanged(nameof(StatusText)); }

    public AnalysisSummary? Get(string path) => _results.GetValueOrDefault(path);

    /// <summary>Analyses these songs in the background (songs already done are skipped), replacing any run in progress.</summary>
    private readonly HashSet<string> _detailed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised on the UI thread when a run finishes (not when it is stopped).</summary>
    public event EventHandler? Finished;

    /// <summary>Starts a new run of exactly these songs (a stopped run stays stopped until Resume).</summary>
    public void Start(IReadOnlyList<string> paths) => Run(_jobs.Start(paths));

    /// <summary>Adds songs to the run in progress, or starts a run of just these songs.</summary>
    public void Add(IReadOnlyList<string> paths)
    {
        if (!IsRunning || _queue is null)
        {
            Start(paths);
            return;
        }
        foreach (var p in _jobs.Add(paths).Where(p => !_results.ContainsKey(p)))
        {
            SetState(p, new AnalysisState(AnalysisPhase.Queued));
            _queue.Enqueue(p);
            Interlocked.Increment(ref _total);
        }
        RaiseProgress();
    }

    private void Run(IReadOnlyList<string> paths)
    {
        Cancel();
        var todo = paths.Where(p => !_results.ContainsKey(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (todo.Count == 0) return;
        foreach (var p in todo) SetState(p, new AnalysisState(AnalysisPhase.Queued));

        var cts = _cts = new CancellationTokenSource();
        var queue = _queue = new ConcurrentQueue<string>(todo);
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
                        SetState(path, new AnalysisState(AnalysisPhase.Running));
                        _current = Path.GetFileNameWithoutExtension(path);
                        var last = 0.0;
                        bool detailed;
                        lock (_detailed) detailed = _detailed.Remove(path) | App.Settings.DetailedAnalysis;
                        var a = App.Analysis.GetOrAnalyze(path, cts.Token, f =>
                        {
                            if (f - last < 0.02) return; // a few dozen updates per song at most
                            last = f;
                            SetState(path, new AnalysisState(AnalysisPhase.Running, f));
                        }, detailed);
                        _arrived.Enqueue((path, Summarise(a, path)));
                        SetState(path, default);
                    }
                    catch (OperationCanceledException)
                    {
                        SetState(path, default);
                        break;
                    }
                    catch (Exception ex)
                    {
                        Diagnostics.Log($"Couldn't analyse {path}", ex); // a damaged file is skipped
                        SetState(path, new AnalysisState(AnalysisPhase.Failed));
                    }
                    Interlocked.Increment(ref _done);
                }
                if (Interlocked.Decrement(ref remaining) == 0)
                    _ui.TryEnqueue(() =>
                    {
                        if (_cts != cts) return;
                        Finish();
                        if (cts.IsCancellationRequested) return;
                        if (!queue.IsEmpty) { Run(queue.ToList()); return; } // songs added just as the workers finished
                        LastRun = _jobs.Current;
                        _jobs.Finish();
                        Finished?.Invoke(this, EventArgs.Empty);
                    });
            })
            {
                IsBackground = true,
                Priority = priority,
                Name = $"Tagr analysis {w + 1}",
            };
            thread.Start();
        }
    }

    /// <summary>Analyses these songs again; <paramref name="detailed"/> uses the slower, more thorough tempo detection.</summary>
    public void Reanalyse(IReadOnlyList<string> paths, bool detailed = false)
    {
        foreach (var p in paths)
        {
            _results.TryRemove(p, out _);
            App.Analysis.Forget(p);
            if (detailed) lock (_detailed) _detailed.Add(p);
        }
        Add(paths);
    }

    /// <summary>
    /// Analyzes one song straight away on its own thread (ahead of any run in progress), for example the song being
    /// played. The result arrives through <see cref="Analysed"/> like any other.
    /// </summary>
    public void AnalyzeNow(string path)
    {
        if (_results.ContainsKey(path) || _states.TryGetValue(path, out var s) && s.Phase == AnalysisPhase.Running) return;
        SetState(path, new AnalysisState(AnalysisPhase.Running));
        _flush.Start();
        var detailed = App.Settings.DetailedAnalysis;
        var thread = new Thread(() =>
        {
            try
            {
                var last = 0.0;
                var a = App.Analysis.GetOrAnalyze(path, CancellationToken.None, f =>
                {
                    if (f - last < 0.02) return;
                    last = f;
                    SetState(path, new AnalysisState(AnalysisPhase.Running, f));
                }, detailed);
                _arrived.Enqueue((path, Summarise(a, path)));
                SetState(path, default);
            }
            catch (Exception ex)
            {
                Diagnostics.Log($"Couldn't analyse {path}", ex);
                SetState(path, new AnalysisState(AnalysisPhase.Failed));
            }
            _ui.TryEnqueue(() => { Flush(); if (!IsRunning) _flush.Stop(); });
        })
        { IsBackground = true, Priority = ThreadPriority.Normal, Name = "Tagr analysis (playing)" };
        thread.Start();
    }

    /// <summary>Analyses songs that haven't been, and gives songs with an estimated tempo a detailed analysis.</summary>
    public void AnalyseMissing(IReadOnlyList<string> missing, IReadOnlyList<string> estimated)
    {
        foreach (var p in estimated)
        {
            _results.TryRemove(p, out _);
            App.Analysis.Forget(p);
            lock (_detailed) _detailed.Add(p);
        }
        Add(missing.Concat(estimated).ToList());
    }

    public void Cancel()
    {
        foreach (var (path, state) in _states)
            if (state.Phase is AnalysisPhase.Queued or AnalysisPhase.Running) SetState(path, default);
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
        if (!_stateChanges.IsEmpty)
        {
            var changes = new Dictionary<string, AnalysisState>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in _stateChanges.Keys)
                if (_stateChanges.TryRemove(key, out var st)) changes[key] = st;
            StatesChanged?.Invoke(this, changes);
        }
        RaiseProgress();
    }

    private void RaiseProgress()
    {
        OnPropertyChanged(nameof(CurrentSong));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(StatusText));
    }

    private static AnalysisSummary Summarise(TrackAnalysis a) => Summarise(a, null);

    /// <summary>What the lists show; a grid set by hand replaces the detected tempo.</summary>
    private static AnalysisSummary Summarise(TrackAnalysis a, string? path)
    {
        var edit = path is null ? null : BeatGrids.Edit(path);
        var tempo = edit?.ToTempo() ?? a.Tempo;
        return new(tempo?.Bpm, a.Key?.Name, a.Key?.Camelot, a.Preview, edit is null && a.Tempo is { IsConfident: false })
        {
            Tempo = tempo,
            DurationSeconds = a.Duration.TotalSeconds,
            Overview = WaveformRenderer.Overview(a),
        };
    }

    /// <summary>Re-reads a song's analysis (after its grid was edited) so every list shows the new BPM.</summary>
    public void Refresh(string path)
    {
        if (App.Analysis.TryGet(path) is not { } a) return;
        _arrived.Enqueue((path, Summarise(a, path)));
        Flush();
    }
}
