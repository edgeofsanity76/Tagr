using Tagr.Core.Models;

namespace Tagr.Core.Matching;

/// <summary>Ranks candidates and decides whether a match is confident or needs the user.</summary>
public static class MatchClassifier
{
    public const double ConfidentScore = 0.85;
    public const double PlausibleScore = 0.5;

    /// <summary>Candidates scoring within this of the best are treated as equally good.</summary>
    public const double TieMargin = 0.05;

    /// <summary>How much closer (see <see cref="MatchScorer.Closeness"/>) one version must be to win a tie outright.</summary>
    public const double ClosestMargin = 0.03;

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
            return new MatchResult(track, query, scored, MatchStatus.NoMatch, -1, "No results from the provider.");

        var best = scored[0].Score;
        if (best < PlausibleScore)
            return new MatchResult(track, query, scored, MatchStatus.NoMatch, -1, "Nothing close enough was found.");

        // Equally good candidates (for example the same song on an album, a remaster and a compilation).
        // Pick the one closest to the file as written (exact title, same artist and album), then the earliest release
        // so the year is the original one.
        var ties = scored.Where(c => c.Score >= best - TieMargin)
            .Select(c => (Candidate: c, Closeness: MatchScorer.Closeness(query, c.Tags)))
            .OrderByDescending(t => t.Closeness)
            .ThenBy(t => t.Candidate.Tags.Year ?? uint.MaxValue)
            .ToList();
        var suggested = ties[0].Candidate;
        var index = scored.IndexOf(suggested);

        if (best < ConfidentScore)
            return new MatchResult(track, query, scored, MatchStatus.NeedsDecision, index, "Closest match isn't a confident fit.");

        var tied = ties.Select(t => t.Candidate).ToList();
        var conflicts = new List<string>();
        if (tied.Select(c => MatchScorer.Normalize(c.Tags.Artist)).Distinct().Count() > 1) conflicts.Add("artist");
        if (tied.Select(c => c.Tags.Year).Where(y => y is not null).Distinct().Count() > 1) conflicts.Add("year");
        if (tied.Select(c => c.Tags.Genre?.ToLowerInvariant()).Where(g => g is not null).Distinct().Count() > 1) conflicts.Add("genre");

        if (conflicts.Count == 0)
            return new MatchResult(track, query, scored, MatchStatus.Confident, index, "Confident match.");

        // One version is clearly closer to the file than the rest: take it.
        if (ties.Count > 1 && ties[0].Closeness - ties[1].Closeness >= ClosestMargin)
            return new MatchResult(track, query, scored, MatchStatus.Confident, index,
                $"Picked the closest of {ties.Count} versions (they disagree on {string.Join(" and ", conflicts)}).");

        return new MatchResult(track, query, scored, MatchStatus.NeedsDecision, index,
            $"Matches disagree on {string.Join(" and ", conflicts)}. Picked the earliest release.");
    }
}
