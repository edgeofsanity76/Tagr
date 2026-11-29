using System.Collections.Concurrent;
using Tagr.Core.Models;
using Tagr.Core.Providers;
using Tagr.Core.Scanning;

namespace Tagr.Core.Matching;

/// <summary>Looks tracks up with a provider in parallel. Identical songs are only looked up once.</summary>
public sealed class MatchService(IMetadataProvider provider)
{
    private readonly ConcurrentDictionary<string, Task<IReadOnlyList<MatchCandidate>>> _cache = new();

    /// <param name="onResult">
    /// Called with each result as soon as that track has been looked up (on a worker thread, in completion order),
    /// so callers can show results while the rest are still being looked up.
    /// </param>
    public async Task<IReadOnlyList<MatchResult>> MatchAsync(
        IReadOnlyList<TrackFile> tracks,
        int maxParallelism,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default,
        Action<MatchResult>? onResult = null)
    {
        var results = new MatchResult[tracks.Count];
        var done = 0;
        progress?.Report(new ScanProgress(0, tracks.Count));

        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, maxParallelism), CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(Enumerable.Range(0, tracks.Count), options, async (i, ct) =>
        {
            results[i] = await MatchOneAsync(tracks[i], ct).ConfigureAwait(false);
            onResult?.Invoke(results[i]);
            progress?.Report(new ScanProgress(Interlocked.Increment(ref done), tracks.Count));
        }).ConfigureAwait(false);

        return results;
    }

    public async Task<MatchResult> MatchOneAsync(TrackFile track, CancellationToken cancellationToken)
    {
        var query = track.ToQuery();
        if (string.IsNullOrWhiteSpace(query.Title))
            return new MatchResult(track, query, [], MatchStatus.NoMatch, -1, "No title in the tags or file name.");

        try
        {
            var candidates = await SearchCachedAsync(query, cancellationToken).ConfigureAwait(false);

            // A slightly wrong artist tag can stop a strict search finding anything; try a looser one.
            if (candidates.Count == 0 && !string.IsNullOrWhiteSpace(query.Artist))
                candidates = await SearchCachedAsync(new TrackQuery(null, $"{query.Artist} {query.Title}", null), cancellationToken).ConfigureAwait(false);

            return MatchClassifier.Classify(track, query, candidates);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException && !cancellationToken.IsCancellationRequested)
        {
            return new MatchResult(track, query, [], MatchStatus.NoMatch, -1, $"Lookup failed: {ex.Message}");
        }
    }

    private Task<IReadOnlyList<MatchCandidate>> SearchCachedAsync(TrackQuery query, CancellationToken ct)
    {
        var key = $"{MatchScorer.Normalize(query.Artist)}|{MatchScorer.Normalize(query.Title)}";
        var task = _cache.GetOrAdd(key, _ => provider.SearchAsync(query, ct));
        if (task.IsFaulted || task.IsCanceled)
        {
            _cache.TryRemove(key, out _);
            task = _cache.GetOrAdd(key, _ => provider.SearchAsync(query, ct));
        }
        return task;
    }
}
