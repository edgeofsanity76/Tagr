using Tagr.Core.Models;

namespace Tagr.Core.Tagging;

/// <summary>Combines a file's current tags with matched tags according to the chosen write mode.</summary>
public static class TagMerger
{
    public static TagData Merge(TagData current, TagData proposed, WriteMode mode) => mode switch
    {
        // Matched values win, but a value the provider doesn't have never blanks an existing tag.
        WriteMode.Overwrite => new TagData
        {
            Title = Prefer(proposed.Title, current.Title),
            Artist = Prefer(proposed.Artist, current.Artist),
            AlbumArtist = Prefer(proposed.AlbumArtist, current.AlbumArtist),
            Album = Prefer(proposed.Album, current.Album),
            Year = Prefer(proposed.Year, current.Year),
            Genre = Prefer(proposed.Genre, current.Genre),
            TrackNumber = Prefer(proposed.TrackNumber, current.TrackNumber),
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
        },
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    private static string? Prefer(string? first, string? second) =>
        string.IsNullOrWhiteSpace(first) ? second : first;

    private static uint? Prefer(uint? first, uint? second) =>
        first is null or 0 ? second : first;
}
