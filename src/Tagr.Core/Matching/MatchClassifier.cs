using Tagr.Core.Models;

namespace Tagr.Core.Matching;

/// <summary>Ranks candidates and decides whether a match is confident or needs the user.</summary>
public static class MatchClassifier
{
    public const double ConfidentScore = 0.85;
    public const double PlausibleScore = 0.5;

    /// <summary>Candidates scoring within this of the best are treated as equally good.</summary>
    public const double TieMargin = 0.05;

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

        var best = scored[0].Score;
        if (best < PlausibleScore)
            return new MatchResult(track, query, scored, MatchStatus.NoMatch, -1, "No close match");

        // Equally good candidates (for example the same song on an album, a remaster and a compilation):
        // the earliest release wins, so the year and album are the original ones. Closeness to the file only breaks
        // ties between releases from the same year (or without a year).
        var close = scored.Where(c => c.Score >= best - TieMargin).ToList();
        // Prefer versions titled exactly as the song (not "- Remastered", "(Live)" and so on) when there are any.
        var exact = close.Where(c => MatchScorer.Normalize(c.Tags.Title) == MatchScorer.Normalize(query.Title)
                                     && c.Tags.Title?.Trim().Length == query.Title?.Trim().Length).ToList();
        var ties = (exact.Count > 0 ? exact : close)
            .Select(c => (Candidate: c, Closeness: MatchScorer.Closeness(query, c.Tags)))
            .OrderBy(t => t.Candidate.Tags.Year ?? uint.MaxValue)
            .ThenByDescending(t => t.Closeness)
            .ToList();
        var suggested = ties[0].Candidate;
        var index = scored.IndexOf(suggested);

        if (best < ConfidentScore)
            return new MatchResult(track, query, scored, MatchStatus.NeedsDecision, index, "Weak match");

        var tied = ties.Select(t => t.Candidate).ToList();
        var conflicts = new List<string>();
        if (tied.Select(c => MatchScorer.Normalize(c.Tags.Artist)).Distinct().Count() > 1) conflicts.Add("artist");
        if (tied.Select(c => c.Tags.Year).Where(y => y is not null).Distinct().Count() > 1) conflicts.Add("year");
        if (tied.Select(c => c.Tags.Genre?.ToLowerInvariant()).Where(g => g is not null).Distinct().Count() > 1) conflicts.Add("genre");

        if (conflicts.Count == 0)
            return new MatchResult(track, query, scored, MatchStatus.Confident, index, "Match");

        // Versions disagree: take the earliest release when it has a year.
        if (suggested.Tags.Year is not null)
            return new MatchResult(track, query, scored, MatchStatus.Confident, index, $"Earliest of {ties.Count} releases");

        return new MatchResult(track, query, scored, MatchStatus.NeedsDecision, index,
            $"Releases differ ({string.Join(", ", conflicts)})");
    }
}
