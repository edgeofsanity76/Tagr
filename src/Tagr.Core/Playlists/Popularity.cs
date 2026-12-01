namespace Tagr.Core.Playlists;

/// <summary>How popular a song is online. Rank is Deezer's track rank (higher is more popular, up to about 1,000,000).</summary>
public sealed record Popularity(int Rank, bool Explicit)
{
    /// <summary>Rank on a 0 to 1 scale. A logarithmic scale, because the top hits are far ahead of everything else.</summary>
    public double Score => Rank <= 0 ? 0 : Math.Clamp(Math.Log10(Rank) / 6.0, 0, 1);

    /// <summary>
    /// Popularity as 1–5 stars, or null when Deezer doesn't know the song. Deezer ranks run up to about 1,000,000 and
    /// most songs sit well below the top, so the steps get wider towards the top.
    /// </summary>
    public byte? Stars => Rank switch
    {
        <= 0 => null,
        >= 700_000 => 5,
        >= 450_000 => 4,
        >= 250_000 => 3,
        >= 100_000 => 2,
        _ => 1,
    };
}

/// <summary>Converts between stars (1–5) and the ID3 POPM byte as Windows Media Player writes it.</summary>
public static class StarRating
{
    public static byte ToPopm(byte stars) => stars switch { <= 1 => 1, 2 => 64, 3 => 128, 4 => 196, _ => 255 };

    public static byte? FromPopm(byte value) => value switch
    {
        0 => null,
        < 32 => 1,
        < 96 => 2,
        < 160 => 3,
        < 224 => 4,
        _ => 5,
    };

    public static string Text(byte? stars) => stars is > 0 ? new string('★', stars.Value) + new string('☆', 5 - stars.Value) : "";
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
