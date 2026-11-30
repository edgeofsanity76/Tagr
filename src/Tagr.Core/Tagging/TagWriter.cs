using Tagr.Core.Models;
using Tagr.Core.Scanning;

namespace Tagr.Core.Tagging;

/// <summary>Writes tags to MP3 files, touching only the fields that change.</summary>
public static class TagWriter
{
    static TagWriter()
    {
        // ID3v2.3 is the version Windows Explorer, Rekordbox and most players read most reliably.
        TagLib.Id3v2.Tag.DefaultVersion = 3;
        TagLib.Id3v2.Tag.ForceDefaultVersion = true;
    }

    /// <summary>Writes every field where <paramref name="to"/> differs from <paramref name="from"/>. Returns false if nothing changed.</summary>
    public static bool WriteChanges(string path, TagData from, TagData to)
    {
        if (Same(from, to)) return false;

        using var file = TagLib.File.Create(path);
        file.GetTag(TagLib.TagTypes.Id3v2, create: true); // make sure there is a modern tag to write to
        var tag = file.Tag;

        if (!Same(from.Title, to.Title)) tag.Title = to.Title;
        if (!Same(from.Artist, to.Artist)) tag.Performers = ToArray(to.Artist);
        if (!Same(from.AlbumArtist, to.AlbumArtist)) tag.AlbumArtists = ToArray(to.AlbumArtist);
        if (!Same(from.Album, to.Album)) tag.Album = to.Album;
        if (!Same(from.Year, to.Year)) tag.Year = to.Year ?? 0;
        if (!Same(from.Genre, to.Genre)) tag.Genres = ToArray(to.Genre);
        if (!Same(from.TrackNumber, to.TrackNumber)) tag.Track = to.TrackNumber ?? 0;
        if (!Same(from.Bpm, to.Bpm)) tag.BeatsPerMinute = to.Bpm ?? 0;
        if (from.Rating != to.Rating && file.GetTag(TagLib.TagTypes.Id3v2, create: true) is TagLib.Id3v2.Tag id3)
        {
            // Windows (and Rekordbox when importing) read the rating Windows Media Player writes.
            var popm = TagLib.Id3v2.PopularimeterFrame.Get(id3, "Windows Media Player 9 Series", create: true);
            popm.Rating = to.Rating is { } stars ? Playlists.StarRating.ToPopm(stars) : (byte)0;
        }

        file.Save();
        return true;
    }

    /// <summary>
    /// Puts a file back how it was before an update. A field the user has changed since then is left alone.
    /// </summary>
    public static bool Restore(UndoEntry entry)
    {
        var now = LibraryScanner.ReadTrack(entry.Path);
        if (now.HasError) return false;
        var c = now.Current;
        var target = new TagData
        {
            Title = Same(c.Title, entry.After.Title) ? entry.Before.Title : c.Title,
            Artist = Same(c.Artist, entry.After.Artist) ? entry.Before.Artist : c.Artist,
            AlbumArtist = Same(c.AlbumArtist, entry.After.AlbumArtist) ? entry.Before.AlbumArtist : c.AlbumArtist,
            Album = Same(c.Album, entry.After.Album) ? entry.Before.Album : c.Album,
            Year = Same(c.Year, entry.After.Year) ? entry.Before.Year : c.Year,
            Genre = Same(c.Genre, entry.After.Genre) ? entry.Before.Genre : c.Genre,
            TrackNumber = Same(c.TrackNumber, entry.After.TrackNumber) ? entry.Before.TrackNumber : c.TrackNumber,
            Bpm = Same(c.Bpm, entry.After.Bpm) ? entry.Before.Bpm : c.Bpm,
            Rating = c.Rating == entry.After.Rating ? entry.Before.Rating : c.Rating,
        };
        return WriteChanges(entry.Path, c, target);
    }

    public static bool Same(TagData a, TagData b) =>
        Same(a.Title, b.Title) && Same(a.Artist, b.Artist) && Same(a.AlbumArtist, b.AlbumArtist) && Same(a.Album, b.Album)
        && Same(a.Year, b.Year) && Same(a.Genre, b.Genre) && Same(a.TrackNumber, b.TrackNumber) && Same(a.Bpm, b.Bpm) && a.Rating == b.Rating;

    private static bool Same(string? a, string? b) =>
        string.Equals(string.IsNullOrWhiteSpace(a) ? null : a.Trim(), string.IsNullOrWhiteSpace(b) ? null : b.Trim(), StringComparison.Ordinal);

    private static bool Same(uint? a, uint? b) => (a is 0 ? null : a) == (b is 0 ? null : b);

    private static string[] ToArray(string? value) => string.IsNullOrWhiteSpace(value) ? [] : [value.Trim()];
}
