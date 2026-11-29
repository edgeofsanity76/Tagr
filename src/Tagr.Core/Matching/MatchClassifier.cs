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
            return new MatchResult(track, query, scored, MatchStatus.NoMatch, -1, "No results from the provider.");

        var best = scored[0].Score;
        if (best < PlausibleScore)
            return new MatchResult(track, query, scored, MatchStatus.NoMatch, -1, "Nothing close enough was found.");

        // Equally good candidates. Prefer the earliest release so the year is the original one.
        var ties = scored.Where(c => c.Score >= best - TieMargin).ToList();
        var suggested = ties.OrderBy(c => c.Tags.Year ?? uint.MaxValue).First();
        var index = scored.IndexOf(suggested);

        if (best < ConfidentScore)
            return new MatchResult(track, query, scored, MatchStatus.NeedsDecision, index, "Closest match isn't a confident fit.");

        var conflicts = new List<string>();
        if (ties.Select(c => MatchScorer.Normalize(c.Tags.Artist)).Distinct().Count() > 1) conflicts.Add("artist");
        if (ties.Select(c => c.Tags.Year).Where(y => y is not null).Distinct().Count() > 1) conflicts.Add("year");
        if (ties.Select(c => c.Tags.Genre?.ToLowerInvariant()).Where(g => g is not null).Distinct().Count() > 1) conflicts.Add("genre");

        return conflicts.Count > 0
            ? new MatchResult(track, query, scored, MatchStatus.NeedsDecision, index,
                $"Matches disagree on {string.Join(" and ", conflicts)}.")
            : new MatchResult(track, query, scored, MatchStatus.Confident, index, "Confident match.");
    }
}
