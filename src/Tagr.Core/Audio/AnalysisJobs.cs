namespace Tagr.Core.Audio;

/// <summary>
/// Which songs an analysis run is working on, and what a stopped run would resume. Starting a new run (for example
/// right-click › Analyse on a few songs) does only those songs; a stopped run is only carried on by Resume.
/// </summary>
public sealed class AnalysisJobs
{
    private List<string> _current = [];
    private List<string> _stopped = [];

    /// <summary>The songs of the run in progress.</summary>
    public IReadOnlyList<string> Current => _current;

    /// <summary>The songs a stopped run had left.</summary>
    public IReadOnlyList<string> Stopped => _stopped;

    /// <summary>Starts a new run of exactly these songs. A stopped run stays stopped (still resumable).</summary>
    public IReadOnlyList<string> Start(IEnumerable<string> paths)
    {
        _current = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return _current;
    }

    /// <summary>Adds songs to the run in progress.</summary>
    public IReadOnlyList<string> Add(IEnumerable<string> paths)
    {
        var added = paths.Where(p => !_current.Contains(p, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _current.AddRange(added);
        return added;
    }

    /// <summary>Stops the run: what it hadn't done yet can be resumed later.</summary>
    public void Stop(Func<string, bool> done)
    {
        _stopped = _current.Where(p => !done(p)).ToList();
        _current = [];
    }

    /// <summary>Carries on the stopped run.</summary>
    public IReadOnlyList<string> Resume()
    {
        _current = _stopped;
        _stopped = [];
        return _current;
    }

    public bool CanResume(Func<string, bool> done) => _stopped.Any(p => !done(p));

    /// <summary>The run finished.</summary>
    public void Finish() => _current = [];
}
