using Tagr.Core.Models;

namespace Tagr.Core.Matching;

/// <summary>
/// Ranks candidates and always picks one by itself: from the results for this song (same title and artist, else
/// same title, else anything close enough) it takes the earliest release, preferring the title exactly as written
/// over "Remastered", "Live" or edit versions. Only when no result is close is the track left as no match.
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

        // The best group of results to pick from: the same song by the same artist, else the same title by anyone,
        // else anything close enough. Tagr always picks; nothing is left for the user to choose.
        var title = MatchScorer.Normalize(query.Title);
        var plausible = scored.Where(c => c.Score >= PlausibleScore).ToList();
        var sameTitle = plausible.Where(c => MatchScorer.Normalize(c.Tags.Title) == title).ToList();
        var sameSong = sameTitle.Where(c => string.IsNullOrWhiteSpace(query.Artist)
                                            || MatchScorer.Similarity(query.Artist, c.Tags.Artist) >= ArtistSimilarity).ToList();
        var song = sameSong.Count > 0 ? sameSong : sameTitle.Count > 0 ? sameTitle : plausible;

        if (song.Count == 0)
            return new MatchResult(track, query, scored, MatchStatus.NoMatch, -1, "No close match");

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
