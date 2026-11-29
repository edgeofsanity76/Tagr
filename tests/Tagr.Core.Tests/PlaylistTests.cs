using System.Xml.Linq;
using Tagr.Core.Models;
using Tagr.Core.Playlists;

namespace Tagr.Core.Tests;

public class PlaylistTests
{
    private static int _n;

    private static TrackFile Song(string artist, string title, uint? year = 2000, string? genre = "Pop", string? album = "Hits", double minutes = 3.5) =>
        new($@"D:\Music\{artist} - {title} {Interlocked.Increment(ref _n)}.mp3",
            new TagData { Artist = artist, Title = title, Year = year, Genre = genre, Album = album },
            new ParsedName(artist, title, null), Duration: TimeSpan.FromMinutes(minutes));

    private static PlaylistTheme Theme(string name) => PlaylistTheme.Presets.First(t => t.Name == name);
    private static Crowd Everyone => Crowd.Presets[0];
    private static Crowd CrowdNamed(string name) => Crowd.Presets.First(c => c.Name == name);

    private static List<TrackFile> Library(int count) =>
        Enumerable.Range(0, count).Select(i => Song($"Artist {i % 12}", $"Song {i}", (uint)(1980 + i % 40))).ToList();

    [Fact]
    public void Fills_close_to_the_target_without_going_far_over()
    {
        var target = TimeSpan.FromHours(1);
        var playlist = PlaylistBuilder.Build(Library(200), new PlaylistRequest(Theme("Anything (no theme)"), Everyone, target));

        Assert.InRange(playlist.Total, target - TimeSpan.FromMinutes(4), target + PlaylistBuilder.Overrun);
    }

    [Fact]
    public void Same_artist_never_plays_twice_in_a_row()
    {
        var playlist = PlaylistBuilder.Build(Library(300), new PlaylistRequest(Theme("Anything (no theme)"), Everyone, TimeSpan.FromHours(3), Seed: 7));

        for (var i = 1; i < playlist.Tracks.Count; i++)
            Assert.NotEqual(playlist.Tracks[i - 1].Artist, playlist.Tracks[i].Artist);
    }

    [Fact]
    public void Spreading_keeps_every_track()
    {
        var ranked = Library(10).Select(t => new RankedTrack(t, 1, "")).Concat(
            [new RankedTrack(Song("Artist 1", "Extra"), 1, ""), new RankedTrack(Song("Artist 1", "Extra 2"), 1, "")]).ToList();

        Assert.Equal(ranked.Count, PlaylistBuilder.SpreadArtists(ranked).Count);
    }

    [Fact]
    public void Christmas_only_uses_christmas_songs()
    {
        var library = Library(100);
        library.Add(Song("Wham!", "Last Christmas", 1984));
        library.Add(Song("Mariah Carey", "All I Want for Christmas Is You", 1994));
        library.Add(Song("Various", "Fairytale of New York", 1987, album: "The Best Christmas Album"));

        var playlist = PlaylistBuilder.Build(library, new PlaylistRequest(Theme("Christmas"), Everyone, TimeSpan.FromHours(2)));

        Assert.Equal(3, playlist.Tracks.Count);
    }

    [Fact]
    public void Christmas_songs_are_kept_out_of_a_birthday_party()
    {
        var library = Library(100);
        library.Add(Song("Wham!", "Last Christmas", 1984));

        var ranked = PlaylistBuilder.Rank(library, new PlaylistRequest(Theme("Birthday party"), Everyone, TimeSpan.FromHours(5)));

        Assert.DoesNotContain(ranked, r => r.Title == "Last Christmas");
    }

    [Fact]
    public void Eighties_night_only_uses_eighties_songs()
    {
        var ranked = PlaylistBuilder.Rank(Library(200), new PlaylistRequest(Theme("80s night"), Everyone, TimeSpan.FromHours(2)));

        Assert.NotEmpty(ranked);
        Assert.All(ranked, r => Assert.InRange((int)r.Track.Current.Year!.Value, 1980, 1989));
    }

    [Fact]
    public void Crowd_favours_songs_from_when_they_were_young()
    {
        // In 2026 a 45-60 crowd was 12-25 between 1978 and 2006.
        var library = new[] { Song("Old", "Hit", 1990), Song("New", "Hit", 2024) };

        var ranked = PlaylistBuilder.Rank(library, new PlaylistRequest(Theme("Anything (no theme)"), CrowdNamed("45-60"), TimeSpan.FromHours(1), CurrentYear: 2026));

        Assert.Equal("Old", ranked[0].Artist);
        Assert.Equal((1978, 2006), CrowdNamed("45-60").Window(2026));
    }

    [Fact]
    public void Popular_songs_rank_higher_and_explicit_ones_can_be_left_out()
    {
        var hit = Song("A", "Big Hit");
        var flop = Song("B", "Deep Cut");
        var rude = Song("C", "Rude Song");
        var pop = new Dictionary<string, Popularity>
        {
            [PlaylistBuilder.SongKey(hit)] = new(950_000, false),
            [PlaylistBuilder.SongKey(flop)] = new(5_000, false),
            [PlaylistBuilder.SongKey(rude)] = new(990_000, true),
        };

        var ranked = PlaylistBuilder.Rank([hit, flop, rude], new PlaylistRequest(Theme("Anything (no theme)"), Everyone, TimeSpan.FromHours(1), AvoidExplicit: true), pop);

        Assert.Equal(["Big Hit", "Deep Cut"], ranked.Select(r => r.Title));
    }

    [Fact]
    public void Same_song_on_two_compilations_is_used_once_and_short_or_long_tracks_are_skipped()
    {
        var library = new[]
        {
            Song("Wham!", "Last Christmas", album: "Now 4"),
            Song("Wham!", "Last Christmas", album: "Now Christmas"),
            Song("Intro", "Jingle", minutes: 0.5),
            Song("DJ", "Megamix", minutes: 25),
        };

        var ranked = PlaylistBuilder.Rank(library, new PlaylistRequest(Theme("Anything (no theme)"), Everyone, TimeSpan.FromHours(1)));

        Assert.Empty(ranked); // the only full-length song is a Christmas song, which this theme avoids
        var christmas = PlaylistBuilder.Rank(library, new PlaylistRequest(Theme("Christmas"), Everyone, TimeSpan.FromHours(1)));
        Assert.Single(christmas);
    }

    [Fact]
    public void Regenerating_with_another_seed_gives_a_different_order()
    {
        var library = Library(300);
        var request = new PlaylistRequest(Theme("Anything (no theme)"), Everyone, TimeSpan.FromHours(2));

        var a = PlaylistBuilder.Build(library, request with { Seed = 1 }).Tracks.Select(t => t.Title);
        var b = PlaylistBuilder.Build(library, request with { Seed = 2 }).Tracks.Select(t => t.Title);

        Assert.NotEqual(a, b);
    }

    [Theory]
    [InlineData(@"D:\Now 1-118 (1983-2024)\1984. Now That's What I Call Music! 2 [2019 Reissue]\CD1\01. Song.mp3", 2019u, 1984)]
    [InlineData(@"D:\Now 1-118 (1983-2024)\2011. Now That's What I Call Music! 80\CD1\03. Song.mp3", 2011u, 2011)]
    [InlineData(@"D:\Now 1-118 (1983-2024)\Loose\Song.mp3", 1995u, 1995)]
    [InlineData(@"D:\Now 1-118 (1983-2024)\Loose\Song.mp3", null, null)]
    public void Original_year_is_the_earliest_year_on_the_song_and_its_folders(string path, uint? tagYear, int? expected)
    {
        var track = new TrackFile(path, new TagData { Title = "Song", Year = tagYear }, new ParsedName(null, "Song", null));

        Assert.Equal(expected, PlaylistBuilder.OriginalYear(track, [@"D:\Now 1-118 (1983-2024)"], 2026));
    }

    [Fact]
    public void M3u_has_lengths_names_and_paths()
    {
        var song = Song("Blur", "Song 2", minutes: 2);
        var m3u = PlaylistWriter.ToM3u([new RankedTrack(song, 1, "")]);

        Assert.StartsWith("#EXTM3U", m3u);
        Assert.Contains("#EXTINF:120,Blur - Song 2", m3u);
        Assert.Contains(song.Path, m3u);
    }

    [Fact]
    public void Rekordbox_xml_has_a_collection_and_a_playlist()
    {
        var tracks = new[] { new RankedTrack(Song("Blur", "Song 2"), 1, ""), new RankedTrack(Song("Oasis", "Wonderwall"), 1, "") };
        var doc = XDocument.Parse(PlaylistWriter.ToRekordboxXml("Party", tracks));

        Assert.Equal("DJ_PLAYLISTS", doc.Root!.Name.LocalName);
        Assert.Equal(2, doc.Root.Element("COLLECTION")!.Elements("TRACK").Count());
        var playlist = doc.Root.Element("PLAYLISTS")!.Element("NODE")!.Element("NODE")!;
        Assert.Equal("Party", playlist.Attribute("Name")!.Value);
        Assert.Equal(["1", "2"], playlist.Elements("TRACK").Select(t => t.Attribute("Key")!.Value));
        Assert.StartsWith("file://localhost/D:/Music/", doc.Root.Element("COLLECTION")!.Element("TRACK")!.Attribute("Location")!.Value);
    }

    [Fact]
    public void Locations_are_url_encoded_but_keep_the_drive()
    {
        Assert.Equal("file://localhost/D:/My%20Music/AC%2FDC%20%26%20Co.mp3".Replace("%2F", "/"),
            PlaylistWriter.ToLocation(@"D:\My Music\AC\DC & Co.mp3"));
    }
}
