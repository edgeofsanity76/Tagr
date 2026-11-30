using Tagr.Core.Models;

namespace Tagr.Core.Matching;

/// <summary>
/// Ranks candidates and picks one by itself, never asking: from the results by the same artist (any artist when the
/// file has none) it takes the earliest release of the song, preferring the title exactly as written over
/// "Remastered", "Live" or edit versions. Covers by a clearly different artist are never picked ("No changes").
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
            return new MatchResult(track, query, scored, MatchStatus.NoMatch, -1, "No changes");

        // Pick from results by the same artist (loosely: "feat.", "&"/"and", "The" and the artist in the file name
        // all count), the same title first. Only when the file has no artist at all may any artist be picked.
        // A result by a clearly different artist (a cover) is never picked.
        var title = MatchScorer.Normalize(query.Title);
        var plausible = scored.Where(c => c.Score >= PlausibleScore).ToList();
        var byArtist = string.IsNullOrWhiteSpace(query.Artist) ? plausible : plausible.Where(c => SameArtist(query.Artist, c.Tags.Artist)).ToList();
        var sameTitle = byArtist.Where(c => MatchScorer.Normalize(c.Tags.Title) == title).ToList();
        var song = sameTitle.Count > 0 ? sameTitle : byArtist;

        if (song.Count == 0)
            return new MatchResult(track, query, scored, MatchStatus.NoMatch, -1, "No changes");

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

    /// <summary>The same artist, loosely: ignores "feat." guests, "&amp;"/"and", "The", case and accents, and allows one
    /// to contain the other ("Nelly" and "Nelly feat. Kelly Rowland").</summary>
    public static bool SameArtist(string? fileArtist, string? resultArtist)
    {
        var a = MatchScorer.Normalize(fileArtist);
        var b = MatchScorer.Normalize(resultArtist);
        if (a.Length == 0 || b.Length == 0) return false;
        if (a == b || MatchScorer.Similarity(fileArtist, resultArtist) >= ArtistSimilarity) return true;
        static bool Contains(string x, string y) => $" {x} ".Contains($" {y} ", StringComparison.Ordinal);
        return Contains(a, b) || Contains(b, a);
    }
}
