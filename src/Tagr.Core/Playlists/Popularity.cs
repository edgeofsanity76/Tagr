namespace Tagr.Core.Playlists;

/// <summary>How popular a song is online. Rank is Deezer's track rank (higher is more popular, up to about 1,000,000).</summary>
public sealed record Popularity(int Rank, bool Explicit)
{
    /// <summary>Rank on a 0 to 1 scale. A logarithmic scale, because the top hits are far ahead of everything else.</summary>
    public double Score => Rank <= 0 ? 0 : Math.Clamp(Math.Log10(Rank) / 6.0, 0, 1);
}

/// <summary>Looks up popularity for songs. Implemented online by <see cref="DeezerPopularity"/>.</summary>
public interface IPopularitySource
{
    /// <summary>Returns what is known (from the cache or online) for each song key, see <see cref="PlaylistBuilder.SongKey"/>.</summary>
    Task<IReadOnlyDictionary<string, Popularity>> GetAsync(
        IReadOnlyList<(string Key, string? Artist, string Title)> songs,
        IProgress<(int Done, int Total)>? progress,
        CancellationToken cancellationToken);
}
