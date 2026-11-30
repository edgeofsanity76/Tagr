namespace Tagr.Core.Models;

/// <summary>The set of tags Tagr reads, matches and writes.</summary>
public sealed record TagData
{
    public string? Title { get; init; }
    public string? Artist { get; init; }
    public string? AlbumArtist { get; init; }
    public string? Album { get; init; }
    public uint? Year { get; init; }
    public string? Genre { get; init; }
    public uint? TrackNumber { get; init; }

    /// <summary>Tempo (TBPM), whole beats per minute as ID3 stores it.</summary>
    public uint? Bpm { get; init; }

    /// <summary>Star rating 1–5 (POPM), or null for none.</summary>
    public byte? Rating { get; init; }

    public static TagData Empty { get; } = new();

    /// <summary>Names of the important tags that have no value.</summary>
    public IReadOnlyList<string> MissingFields()
    {
        var missing = new List<string>(5);
        if (IsBlank(Title)) missing.Add(nameof(Title));
        if (IsBlank(Artist)) missing.Add(nameof(Artist));
        if (IsBlank(Album)) missing.Add(nameof(Album));
        if (Year is null or 0) missing.Add(nameof(Year));
        if (IsBlank(Genre)) missing.Add(nameof(Genre));
        return missing;
    }

    internal static bool IsBlank(string? value) => string.IsNullOrWhiteSpace(value);
}
