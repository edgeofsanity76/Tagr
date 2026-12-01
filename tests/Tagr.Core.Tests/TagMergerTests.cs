using Tagr.Core.Models;
using Tagr.Core.Tagging;

namespace Tagr.Core.Tests;

public class TagMergerTests
{
    private static readonly TagData Current = new() { Title = "wonderwall", Artist = "Oasis", Genre = null, Year = null };
    private static readonly TagData Proposed = new() { Title = "Wonderwall", Artist = null, Genre = "Britpop", Year = 1995 };

    [Fact]
    public void FillIn_keeps_existing_values_and_fills_gaps()
    {
        var merged = TagMerger.Merge(Current, Proposed, WriteMode.FillIn);

        Assert.Equal("wonderwall", merged.Title);
        Assert.Equal("Oasis", merged.Artist);
        Assert.Equal("Britpop", merged.Genre);
        Assert.Equal(1995u, merged.Year);
    }

    [Fact]
    public void Overwrite_replaces_values_but_never_blanks_them()
    {
        var merged = TagMerger.Merge(Current, Proposed, WriteMode.Overwrite);

        Assert.Equal("Wonderwall", merged.Title);
        Assert.Equal("Oasis", merged.Artist);
        Assert.Equal("Britpop", merged.Genre);
        Assert.Equal(1995u, merged.Year);
    }

    [Fact]
    public void Overwrite_takes_the_provider_album_year_album_artist_and_track()
    {
        var current = new TagData { Title = "Big Fun", Artist = "Inner City", Album = "Now That's What I Call Music! 13", AlbumArtist = "Various Artists", Year = 1999, TrackNumber = 7, Genre = "Pop" };
        var original = new TagData { Title = "Big Fun", Artist = "Inner City", Album = "Paradise", AlbumArtist = "Inner City", Year = 1988, TrackNumber = 2, Genre = "Electro" };

        var merged = TagMerger.Merge(current, original, WriteMode.Overwrite);

        Assert.Equal("Paradise", merged.Album);
        Assert.Equal("Inner City", merged.AlbumArtist);
        Assert.Equal(1988u, merged.Year);
        Assert.Equal(2u, merged.TrackNumber);
        Assert.Equal("Electro", merged.Genre);
    }

    [Fact]
    public void Overwrite_keeps_existing_values_the_provider_lacks()
    {
        var current = new TagData { Album = "Now 13", AlbumArtist = "Various Artists", Year = 1988, TrackNumber = 7 };

        var merged = TagMerger.Merge(current, new TagData { Title = "Big Fun" }, WriteMode.Overwrite);

        Assert.Equal("Now 13", merged.Album);
        Assert.Equal("Various Artists", merged.AlbumArtist);
        Assert.Equal(1988u, merged.Year);
        Assert.Equal(7u, merged.TrackNumber);
    }

    [Fact]
    public void Overwrite_still_fills_an_empty_album_and_year()
    {
        var merged = TagMerger.Merge(new TagData { Title = "Big Fun" }, new TagData { Album = "Paradise", Year = 1989 }, WriteMode.Overwrite);

        Assert.Equal("Paradise", merged.Album);
        Assert.Equal(1989u, merged.Year);
    }

    [Fact]
    public void Typed_album_and_year_still_win_in_overwrite_mode()
    {
        var current = new TagData { Album = "Now 13", Year = 1988 };
        var matched = TagMerger.Merge(current, new TagData { Album = "Single", Year = 2017 }, WriteMode.Overwrite);
        var edits = new TagEdits();
        edits.Set(TagField.Album, "Paradise", matched);
        edits.Set(TagField.Year, "1989", matched);

        var result = edits.ApplyTo(matched);

        Assert.Equal("Paradise", result.Album);
        Assert.Equal(1989u, result.Year);
    }

    [Fact]
    public void MissingFields_lists_empty_tags()
    {
        Assert.Equal(new[] { "Album", "Year", "Genre" }, Current.MissingFields());
    }

    [Fact]
    public void Bpm_on_the_file_is_kept_when_the_provider_has_none()
    {
        var merged = TagMerger.Merge(new TagData { Bpm = 124 }, new TagData { Title = "Song" }, WriteMode.Overwrite);

        Assert.Equal(124u, merged.Bpm);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 64)]
    [InlineData(3, 128)]
    [InlineData(4, 196)]
    [InlineData(5, 255)]
    public void Stars_round_trip_through_popm(byte stars, byte popm)
    {
        Assert.Equal(popm, Tagr.Core.Playlists.StarRating.ToPopm(stars));
        Assert.Equal(stars, Tagr.Core.Playlists.StarRating.FromPopm(popm));
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(50_000, (byte)1)]
    [InlineData(300_000, (byte)3)]
    [InlineData(900_000, (byte)5)]
    public void Popularity_becomes_stars(int rank, byte? stars) =>
        Assert.Equal(stars, new Tagr.Core.Playlists.Popularity(rank, false).Stars);

    [Fact]
    public void Rating_counts_as_a_change() =>
        Assert.False(TagWriter.Same(new TagData { Rating = 4 }, new TagData()));
}
