namespace Tagr.Core.Models;

/// <summary>One possible match for a track returned by a metadata provider.</summary>
public sealed record MatchCandidate(string ProviderId, string? SourceId, TagData Tags);
