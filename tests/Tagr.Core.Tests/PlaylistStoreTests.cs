using Tagr.Core.Models;
using Tagr.Core.Playlists;

namespace Tagr.Core.Tests;

public class PlaylistStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tagr-store-" + Guid.NewGuid().ToString("N"));

    public PlaylistStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private TrackFile RealSong(string artist, string title, string? folder = null)
    {
        var path = Path.Combine(folder ?? _dir, $"{artist} - {title}.mp3");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[1000 + title.Length]);
        return new TrackFile(path, new TagData { Artist = artist, Title = title }, new ParsedName(artist, title, null), Duration: TimeSpan.FromMinutes(3));
    }

    [Fact]
    public void Smart_playlist_settings_are_saved_with_it_and_kept_when_it_is_edited()
    {
        var store = new PlaylistStore(Path.Combine(_dir, "lists"));
        var songs = new[] { RealSong("Blur", "Song 2"), RealSong("Oasis", "Wonderwall") };
        var path = store.Save("80s", songs.Select(s => new RankedTrack(s, 1, "")), "Party", "{\"Theme\":3,\"Hours\":2}");

        Assert.Equal("{\"Theme\":3,\"Hours\":2}", PlaylistStore.ReadSettings(path));
        Assert.Equal(songs.Select(s => s.Path), PlaylistReader.ReadM3u(path)); // players skip the comment line
        Assert.Equal("Party", PlaylistStore.ReadDescription(path));

        // Edited later (on the Playlists tab, which knows nothing of the settings): they stay.
        store.Save("80s", songs.Take(1).Select(s => new RankedTrack(s, 1, "")), "Party");
        Assert.Equal("{\"Theme\":3,\"Hours\":2}", PlaylistStore.ReadSettings(path));
        Assert.Null(PlaylistStore.ReadSettings(store.Save("Plain", songs.Select(s => new RankedTrack(s, 1, "")))));
    }

    [Fact]
    public void Save_list_open_rename_and_delete()
    {
        var store = new PlaylistStore(Path.Combine(_dir, "lists"));
        var songs = new[] { RealSong("Blur", "Song 2"), RealSong("Oasis", "Wonderwall") };
        store.Save("Party: Saturday?", songs.Select(s => new RankedTrack(s, 1, "")));

        var saved = Assert.Single(store.List());
        Assert.Equal("Party_ Saturday_", saved.Name);
        Assert.Equal(2, saved.Songs);
        Assert.Equal(songs.Select(s => s.Path), PlaylistReader.ReadM3u(saved.Path));

        store.Rename(saved.Name, "Saturday");
        Assert.Equal("Saturday", Assert.Single(store.List()).Name);
        store.Delete("Saturday");
        Assert.Empty(store.List());
    }

    [Fact]
    public void Resolve_uses_library_tracks_and_skips_missing_files()
    {
        var known = RealSong("Blur", "Song 2");
        var outside = RealSong("Pulp", "Common People", Path.Combine(_dir, "elsewhere"));

        var tracks = PlaylistTracks.Resolve([known.Path, Path.Combine(_dir, "gone.mp3"), outside.Path], [known]);

        Assert.Equal([known.Path, outside.Path], tracks.Select(t => t.Path));
        Assert.Same(known, tracks[0]);
    }

    [Fact]
    public void Combine_keeps_order_and_drops_duplicates_including_the_same_song_on_another_compilation()
    {
        var a = RealSong("Blur", "Song 2");
        var b = RealSong("Oasis", "Wonderwall");
        var c = RealSong("Pulp", "Common People");
        var bAgain = RealSong("Oasis", "Wonderwall", Path.Combine(_dir, "Now 33"));

        var combined = PlaylistTracks.Combine([[a, b], [b, c, bAgain]], t => t);

        Assert.Equal([a, b, c], combined);
    }

    [Fact]
    public async Task Folder_export_numbers_songs_and_writes_a_relative_playlist()
    {
        var songs = new[] { RealSong("Blur", "Song 2"), RealSong("AC/DC", "T.N.T.") }.Select(s => new RankedTrack(s, 1, "")).ToList();
        var usb = Path.Combine(_dir, "usb");

        var result = await FolderExport.ExportAsync(usb, "Party: Saturday", songs);
        var again = await FolderExport.ExportAsync(usb, "Party: Saturday", songs);

        Assert.Equal(Path.Combine(usb, "Party_ Saturday"), result.Folder);
        Assert.True(File.Exists(Path.Combine(result.Folder, "01 - Blur - Song 2.mp3")));
        Assert.True(File.Exists(Path.Combine(result.Folder, "02 - AC_DC - T.N.T.mp3")));
        Assert.Equal(2, result.Copied);
        Assert.Equal(0, again.Copied); // already there
        var m3u = PlaylistReader.ReadM3u(Path.Combine(result.Folder, "Party_ Saturday.m3u8"));
        Assert.Equal(Path.Combine(result.Folder, "01 - Blur - Song 2.mp3"), m3u[0]);
    }

    [Fact]
    public void Description_count_and_length_are_kept()
    {
        var store = new PlaylistStore(Path.Combine(_dir, "lists"));
        var songs = new[] { RealSong("Blur", "Song 2"), RealSong("Oasis", "Wonderwall") };
        const string description = "First line\nSecond line";
        store.Save("Party", songs.Select(s => new RankedTrack(s, 1, "")), description);

        var saved = Assert.Single(store.List());
        Assert.Equal(description, saved.Description);
        Assert.Equal(description, PlaylistStore.ReadDescription(saved.Path));
        Assert.Equal("2 tracks · 6m", saved.Summary);
        Assert.Equal(songs.Select(s => s.Path), PlaylistReader.ReadM3u(saved.Path));
    }
}
