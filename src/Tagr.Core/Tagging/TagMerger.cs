using Tagr.Core.Models;

namespace Tagr.Core.Tagging;

/// <summary>Combines a file's current tags with matched tags according to the chosen write mode.</summary>
public static class TagMerger
{
    public static TagData Merge(TagData current, TagData proposed, WriteMode mode) => mode switch
    {
        // The provider is the source of truth: its values replace every tag, but a value it doesn't have never blanks
        // an existing tag. (Values typed into the review grid are applied on top of this by the caller.)
        WriteMode.Overwrite => new TagData
        {
            Title = Prefer(proposed.Title, current.Title),
            Artist = Prefer(proposed.Artist, current.Artist),
            AlbumArtist = Prefer(proposed.AlbumArtist, current.AlbumArtist),
            Album = Prefer(proposed.Album, current.Album),
            Year = Prefer(proposed.Year, current.Year),
            Genre = Prefer(proposed.Genre, current.Genre),
            TrackNumber = Prefer(proposed.TrackNumber, current.TrackNumber),
            Bpm = Prefer(proposed.Bpm, current.Bpm),
            Rating = proposed.Rating ?? current.Rating,
        },
        WriteMode.FillIn => new TagData
        {
            Title = Prefer(current.Title, proposed.Title),
            Artist = Prefer(current.Artist, proposed.Artist),
            AlbumArtist = Prefer(current.AlbumArtist, proposed.AlbumArtist),
            Album = Prefer(current.Album, proposed.Album),
            Year = Prefer(current.Year, proposed.Year),
            Genre = Prefer(current.Genre, proposed.Genre),
            TrackNumber = Prefer(current.TrackNumber, proposed.TrackNumber),
            Bpm = Prefer(current.Bpm, proposed.Bpm),
            Rating = current.Rating ?? proposed.Rating,
        },
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    private static string? Prefer(string? first, string? second) =>
        string.IsNullOrWhiteSpace(first) ? second : first;

    private static uint? Prefer(uint? first, uint? second) =>
        first is null or 0 ? second : first;
}
