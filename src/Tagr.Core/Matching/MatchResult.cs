using Tagr.Core.Models;

namespace Tagr.Core.Matching;

public enum MatchStatus
{
    /// <summary>One clear, confident match.</summary>
    Confident,

    /// <summary>Several plausible matches that disagree, or a weak match. The user should choose.</summary>
    NeedsDecision,

    /// <summary>Nothing usable was found.</summary>
    NoMatch,
}

public sealed record ScoredCandidate(MatchCandidate Candidate, double Score)
{
    public TagData Tags => Candidate.Tags;
}

public sealed record MatchResult(
    TrackFile Track,
    TrackQuery Query,
    IReadOnlyList<ScoredCandidate> Candidates,
    MatchStatus Status,
    int SuggestedIndex,
    string Reason)
{
    public ScoredCandidate? Suggested => SuggestedIndex >= 0 && SuggestedIndex < Candidates.Count ? Candidates[SuggestedIndex] : null;
}
