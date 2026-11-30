using Tagr.Core.Models;

namespace Tagr.Core.Matching;

/// <summary>
/// Ranks candidates and picks one by itself: among the results for this song (same title, and the same artist when
/// the file has one) it takes the earliest release, preferring the title exactly as written over "Remastered",
/// "Live" or edit versions. Only when nothing fits is the track left as no match (its results can still be chosen
/// from the list).
/// </summary>
public static class MatchClassifier
{
    public const double ConfidentScore = 0.85;
    public const double PlausibleScore = 0.5;

    /// <summary>How alike the artist must be (0–1) for a result to count as this song.</summary>
    public const double ArtistSimilarity = 0.75;

    public static MatchResult Classify(TrackFile track, TrackQuery query, IEnumerable<MatchCandidate> candidates)
    {
        var scored = candidates
            .Select(c => new ScoredCandidate(c, MatchScorer.Score(query, c.Tags)))
            .DistinctBy(c => (MatchScorer.Normalize(c.Tags.Title), MatchScorer.Normalize(c.Tags.Artist),
                              MatchScorer.Normalize(c.Tags.Album), c.Tags.Year, c.Tags.Genre))
            .OrderByDescending(c => c.Score)
            .ThenBy(c => c.Tags.Year ?? uint.MaxValue)
            .ToList();

        if (scored.Count == 0)
            return new MatchResult(track, query, scored, MatchStatus.NoMatch, -1, "No results");

        // Results that are this song: the title matches (ignoring "Remastered", "Live" and so on) and so does the
        // artist, when the file has one.
        var title = MatchScorer.Normalize(query.Title);
        var song = scored
            .Where(c => c.Score >= PlausibleScore
                        && MatchScorer.Normalize(c.Tags.Title) == title
                        && (string.IsNullOrWhiteSpace(query.Artist)
                            || MatchScorer.Similarity(query.Artist, c.Tags.Artist) >= ArtistSimilarity))
            .ToList();

        if (song.Count == 0)
            return new MatchResult(track, query, scored, MatchStatus.NoMatch, -1,
                scored[0].Score < PlausibleScore ? "No close match" : "Different song or artist");

        // Titled exactly as the song first (if any are), then the earliest release, then the best score.
        bool Exact(ScoredCandidate c) =>
            string.Equals(c.Tags.Title?.Trim(), query.Title?.Trim(), StringComparison.OrdinalIgnoreCase);
        var pool = song.Any(Exact) ? song.Where(Exact).ToList() : song;
        var pick = pool
            .OrderBy(c => c.Tags.Year ?? uint.MaxValue)
            .ThenByDescending(c => c.Score)
            .First();
        var years = song.Select(c => c.Tags.Year).Where(y => y is > 0).Select(y => y!.Value).Distinct().ToList();

        // The year written is the song's first release, even when the version picked is a later one.
        var index = scored.IndexOf(pick);
        if (years.Count > 0 && pick.Tags.Year != years.Min())
            scored[index] = pick with { Candidate = pick.Candidate with { Tags = pick.Tags with { Year = years.Min() } } };
        return new MatchResult(track, query, scored, MatchStatus.Confident, index,
            years.Count > 1 ? $"Earliest of {song.Count} releases" : "Match");
    }
}
