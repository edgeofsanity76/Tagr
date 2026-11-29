using Tagr.Core.Models;

namespace Tagr.Core.Providers;

/// <summary>An online source of song metadata.</summary>
public interface IMetadataProvider
{
    /// <summary>Stable id saved in settings, e.g. "deezer".</summary>
    string Id { get; }

    string DisplayName { get; }

    /// <summary>One line shown in settings to help the user choose.</summary>
    string Description { get; }

    /// <summary>Returns the best candidates for a song, most relevant first.</summary>
    Task<IReadOnlyList<MatchCandidate>> SearchAsync(TrackQuery query, CancellationToken cancellationToken = default);
}
