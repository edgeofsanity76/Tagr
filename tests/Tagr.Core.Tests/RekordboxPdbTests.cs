using System.Buffers.Binary;
using Tagr.Core.Models;
using Tagr.Core.Rekordbox;

namespace Tagr.Core.Tests;

/// <summary>
/// Reads export.pdb back the way crate-digger's rekordbox_pdb.ksy describes it (independently of the writer's code)
/// and checks the structure and contents.
/// </summary>
public class RekordboxPdbTests
{
    [Fact]
    public void Strings_match_the_published_test_vectors()
    {
        Assert.Equal(new byte[] { 0x03 }, DeviceSqlString.Encode(""));
        Assert.Equal(new byte[] { 0x09, 0x66, 0x6F, 0x6F }, DeviceSqlString.Encode("foo"));

        var long127 = DeviceSqlString.Encode(new string('a', 127));
        Assert.Equal(0x40, long127[0]);
        Assert.Equal(131, BinaryPrimitives.ReadUInt16LittleEndian(long127.AsSpan(1)));
        Assert.Equal(0, long127[3]);

        var wide = DeviceSqlString.Encode("I ❤ Rust");
        Assert.Equal(0x90, wide[0]);
        Assert.Equal(20, BinaryPrimitives.ReadUInt16LittleEndian(wide.AsSpan(1)));
        Assert.Equal("I ❤ Rust", DeviceSqlString.Decode(wide, 0));
    }

    private static TrackFile Song(int i, string artist = "Blur", string album = "Parklife", string? title = null) =>
        new($@"D:\Music\{artist} - Song {i}.mp3",
            new TagData { Title = title ?? $"Song {i}", Artist = artist, Album = album, Genre = "Britpop", Year = 1994, TrackNumber = (uint)i },
            new ParsedName(artist, $"Song {i}", null), Duration: TimeSpan.FromSeconds(200 + i));

    private static byte[] Build(IReadOnlyList<TrackFile> tracks, IReadOnlyList<UsbPlaylist> playlists)
    {
        var plan = tracks.Select((t, i) => new RekordboxUsbExport.PlannedTrack(t, $"/Contents/{t.Current.Artist}/{t.Current.Album}/{Path.GetFileName(t.Path)}", 44100, 320, 16, 1000)).ToList();
        return RekordboxUsbExport.BuildDatabase(plan, playlists, new DateTime(2026, 11, 29));
    }

    [Fact]
    public void Header_lists_all_twenty_tables_with_valid_page_chains()
    {
        var pdb = Build([Song(1), Song(2)], [new UsbPlaylist("Party", [Song(1), Song(2)])]);
        var r = new PdbReader(pdb);

        Assert.Equal(0, pdb.Length % 4096);
        Assert.Equal(4096u, r.U32(0, 4));
        Assert.Equal(20u, r.U32(0, 8));
        Assert.Equal((uint)(pdb.Length / 4096), r.U32(0, 12));
        Assert.Equal(Enumerable.Range(0, 20).Select(i => (uint)i), r.Tables.Select(t => t.Type));
        foreach (var t in r.Tables)
        {
            Assert.Equal(0x64, r.Page(t.First)[27]);            // first page is an index page
            Assert.Equal(t.Type, r.U32((int)t.First, 8));
            Assert.Equal(t.First, r.U32((int)t.First, 4));
            var chain = r.Chain(t);
            Assert.Equal(t.Last, chain[^1]);                    // the chain ends at last_page
        }
    }

    [Fact]
    public void Tracks_artists_albums_genres_colours_and_playlists_read_back()
    {
        var tracks = new[] { Song(1), Song(2), Song(3, "Beyoncé", "Dangerously in Love", "Crazy in Love"), Song(4, "Plastic Bertrand", "AN1", "Ça plane pour moi") };
        var pdb = Build(tracks, [new UsbPlaylist("Party", [tracks[2], tracks[0]]), new UsbPlaylist("Chill", [tracks[3]])]);
        var r = new PdbReader(pdb);

        var trackRows = r.Rows(0).ToList();
        Assert.Equal(4, trackRows.Count);
        Assert.Equal(["Song 1", "Song 2", "Crazy in Love", "Ça plane pour moi"], trackRows.Select(row => r.TrackString(row, 17)));
        Assert.Equal("/Contents/Blur/Parklife/Blur - Song 1.mp3", r.TrackString(trackRows[0], 20));
        Assert.Equal("Blur - Song 1.mp3", r.TrackString(trackRows[0], 19));
        Assert.Equal("2026-11-29", r.TrackString(trackRows[0], 10));
        Assert.Equal(0x24, r.U16(trackRows[1], 0));
        Assert.Equal(0x20, r.U16(trackRows[1], 2));        // index_shift = 0x20 * row index
        Assert.Equal(201, r.U16(trackRows[0], 84));        // duration in seconds
        Assert.Equal(1994, r.U16(trackRows[0], 80));
        Assert.Equal(2u, r.U32(trackRows[1], 72));         // track id

        var artists = r.Rows(2).Select(row => (Id: r.U32(row, 4), Name: r.NamedRowString(row, 8))).ToList();
        Assert.Equal(["Blur", "Beyoncé", "Plastic Bertrand"], artists.Select(a => a.Name));
        Assert.Equal(artists[1].Id, r.U32(trackRows[2], 68)); // track → artist

        var albums = r.Rows(3).Select(row => r.NamedRowString(row, 20)).ToList();
        Assert.Equal(["Parklife", "Dangerously in Love", "AN1"], albums);

        var genres = r.Rows(1).Select(row => DeviceSqlString.Decode(r.Data, (int)row + 4)).ToList();
        Assert.Equal(["Britpop"], genres);

        Assert.Equal(8, r.Rows(6).Count());

        // Browse categories and menu (without these the player's browser is empty).
        var columns = r.Rows(16).Select(row => (Id: r.U16(row, 0), Name: DeviceSqlString.Decode(r.Data, (int)row + 4))).ToList();
        Assert.Equal(27, columns.Count);
        Assert.Contains((17, "￺PLAYLIST￻"), columns.Select(c => ((int)c.Id, c.Name)));
        Assert.Equal(0x90, r.Data[r.Rows(16).First() + 4]); // stored as UTF-16 because of the U+FFFA/U+FFFB markers
        var menu = r.Rows(17).Select(row => (Category: r.U16(row, 0), Visible: r.Data[row + 5] == 0, Sort: r.U16(row, 6))).ToList();
        Assert.Equal(22, menu.Count);
        Assert.Contains((17, true, 4), menu.Select(m => ((int)m.Category, m.Visible, (int)m.Sort)));   // PLAYLIST visible, as rekordbox writes it
        Assert.All(menu, m => Assert.Contains(columns, c => c.Id == m.Category));                         // every menu item has a column

        // Table 18 (sort options) and the history row, as in a real rekordbox export.
        Assert.Equal(17, r.Rows(18).Count());
        var history = Assert.Single(r.Rows(19));
        Assert.Equal(0x0280, r.U16(history, 0));
        Assert.Equal(4u, r.U32(history, 4));
        Assert.Equal("2026-11-29", DeviceSqlString.Decode(r.Data, (int)history + 12));

        // Track strings rekordbox always fills in.
        var first = r.Rows(0).First();
        Assert.Equal(["2", "1", "ON", "ON"], new[] { 2, 3, 6, 7 }.Select(i => r.TrackString(first, i)));

        var playlists = r.Rows(7).Select(row => (Id: r.U32(row, 12), Name: DeviceSqlString.Decode(r.Data, (int)row + 20))).ToList();
        Assert.Equal(["Party", "Chill"], playlists.Select(p => p.Name));
        var entries = r.Rows(8).Select(row => (Pos: r.U32(row, 0), Track: r.U32(row, 4), List: r.U32(row, 8))).ToList();
        Assert.Equal([(1u, 3u, 1u), (2u, 1u, 1u), (1u, 4u, 2u)], entries);
    }

    private static List<RekordboxUsbExport.PlannedTrack> PlanOf(IEnumerable<TrackFile> tracks) =>
        tracks.Select(t => new RekordboxUsbExport.PlannedTrack(t, $"/Contents/{t.Current.Artist}/{t.Current.Album}/{Path.GetFileName(t.Path)}", 44100, 320, 16, 1000)).ToList();

    [Fact]
    public void Reading_a_database_gives_back_every_row_and_its_tracks_and_playlists()
    {
        var tracks = new[] { Song(1), Song(2), Song(3, "Beyoncé", "Dangerously in Love", "Crazy in Love") };
        var bytes = Build(tracks, [new UsbPlaylist("Party", [tracks[2], tracks[0]]), new UsbPlaylist("Chill", [tracks[1]])]);
        var db = PdbDatabase.Read(bytes);

        Assert.Equal(["Song 1", "Song 2", "Crazy in Love"], db.Tracks().Select(t => t.Title));
        Assert.Equal("/Contents/Blur/Parklife/Blur - Song 1.mp3", db.Tracks().First().FilePath);
        Assert.Equal(["Blur", "Beyoncé"], db.Artists().Select(a => a.Name));
        Assert.Equal(["Parklife", "Dangerously in Love"], db.Albums().Select(a => a.Name));
        Assert.Equal(["Party", "Chill"], db.Playlists().Select(p => p.Name));
        Assert.Equal([(1u, 3u, 1u), (2u, 1u, 1u), (1u, 2u, 2u)], db.Entries());
        Assert.Equal(27, db.Rows(PdbTable.Columns).Count);

        // Written again unchanged, it reads back the same rows.
        var again = PdbDatabase.Read(RekordboxUsbExport.BuildDatabase([], [], new DateTime(2026, 11, 29), existing: db));
        foreach (var table in Enum.GetValues<PdbTable>())
            Assert.Equal(db.Rows(table).Select(Convert.ToHexString), again.Rows(table).Select(Convert.ToHexString));
    }

    [Fact]
    public void Appending_keeps_the_drive_library_and_adds_new_songs_and_playlists()
    {
        var old = new[] { Song(1), Song(2) };
        var drive = PdbDatabase.Read(Build(old, [new UsbPlaylist("Party", old)]));
        var fresh = new[] { Song(3, "Pulp", "Different Class", "Common People"), Song(4, "Blur", "Parklife", "Girls & Boys") };
        // Song 2 is already on the drive (track id 2); the new playlist uses it and a new song.
        var reused = new Dictionary<string, uint> { [old[1].Path] = 2 };
        var bytes = RekordboxUsbExport.BuildDatabase(PlanOf(fresh), [new UsbPlaylist("Britpop", [old[1], fresh[0], fresh[1]])],
            new DateTime(2026, 12, 1), existing: drive, existingTrackIds: reused);
        var db = PdbDatabase.Read(bytes);

        Assert.Equal([1u, 2u, 3u, 4u], db.Tracks().Select(t => t.Id));
        Assert.Equal(["Blur", "Pulp"], db.Artists().Select(a => a.Name)); // Blur reused, not added twice
        Assert.Equal(db.Artists().First().Id, db.Tracks().Last().ArtistId);
        Assert.Equal(["Party", "Britpop"], db.Playlists().Select(p => p.Name));
        Assert.Equal([1u, 2u], db.Playlists().Select(p => p.SortOrder - db.Playlists().First().SortOrder + 1));
        Assert.Equal([(1u, 1u, 1u), (2u, 2u, 1u), (1u, 2u, 2u), (2u, 3u, 2u), (3u, 4u, 2u)], db.Entries());
        Assert.Single(db.Rows(PdbTable.History)); // the drive's own, not a second one
        Assert.Equal(8, db.Rows(PdbTable.Colors).Count);
    }

    [Theory]
    [InlineData(PlaylistConflict.Replace, new[] { "Party" }, 1)]
    [InlineData(PlaylistConflict.KeepBoth, new[] { "Party", "party 2" }, 3)]
    [InlineData(PlaylistConflict.Skip, new[] { "Party" }, 2)]
    public void A_playlist_name_already_on_the_drive_is_replaced_kept_twice_or_skipped(PlaylistConflict choice, string[] names, int entries)
    {
        var old = new[] { Song(1), Song(2) };
        var drive = PdbDatabase.Read(Build(old, [new UsbPlaylist("Party", old)]));
        var bytes = RekordboxUsbExport.BuildDatabase([], [new UsbPlaylist("party", [old[0]])], new DateTime(2026, 12, 1), existing: drive,
            existingTrackIds: new Dictionary<string, uint> { [old[0].Path] = 1 },
            conflicts: new Dictionary<string, PlaylistConflict> { ["Party"] = choice });
        var db = PdbDatabase.Read(bytes);

        Assert.Equal(names, db.Playlists().Select(p => p.Name));
        Assert.Equal(entries, db.Entries().Count());
    }

    [Fact]
    public void A_song_in_several_playlists_is_copied_once()
    {
        TrackFile Copy(string file, string artist, string title, double seconds) =>
            new($@"D:\Music\{file}.mp3", new TagData { Artist = artist, Title = title }, new ParsedName(artist, title, null), Duration: TimeSpan.FromSeconds(seconds));
        var a = Copy("Now 34 - 11 Livin Joy", "Livin' Joy", "Don't Stop Movin'", 214);
        var b = Copy("Definitive - 0042 Livin Joy", "Livin' Joy", "Don't Stop Movin'", 216);   // same song, other album
        var remix = Copy("Club - Livin Joy 12inch", "Livin' Joy", "Don't Stop Movin'", 412); // another version
        var other = Copy("Blur", "Blur", "Song 2", 122);

        var lists = RekordboxUsbExport.OneCopyPerSong([new UsbPlaylist("Party", [a, other]), new UsbPlaylist("90s", [b, remix, other, other])]);

        Assert.Equal([a.Path, other.Path], lists[0].Tracks.Select(t => t.Path));
        Assert.Equal([a.Path, remix.Path, other.Path], lists[1].Tracks.Select(t => t.Path)); // b → a; remix kept; Blur once
    }

    [Fact]
    public void Artwork_rows_and_track_artwork_ids_are_written()
    {
        var tracks = new[] { Song(1), Song(2), Song(3, "Beyoncé", "Dangerously in Love") };
        var plan = tracks.Select(t => new RekordboxUsbExport.PlannedTrack(t, "/Contents/" + Path.GetFileName(t.Path), 44100, 320, 16, 1000)).ToList();
        var art = new RekordboxUsbExport.ArtworkSet(
            [(1u, "/PIONEER/Artwork/00001/a1.jpg"), (2u, "/PIONEER/Artwork/00001/a2.jpg")],
            new Dictionary<string, uint> { [tracks[0].Path] = 1, [tracks[1].Path] = 1, [tracks[2].Path] = 2 });
        var r = new PdbReader(RekordboxUsbExport.BuildDatabase(plan, [new UsbPlaylist("P", tracks)], new DateTime(2026, 11, 29), artwork: art));

        var rows = r.Rows(13).Select(row => (Id: r.U32(row, 0), Path: DeviceSqlString.Decode(r.Data, (int)row + 4))).ToList();
        Assert.Equal([(1u, "/PIONEER/Artwork/00001/a1.jpg"), (2u, "/PIONEER/Artwork/00001/a2.jpg")], rows);
        Assert.Equal([1u, 1u, 2u], r.Rows(0).Select(row => r.U32(row, 28)));
    }

    [Fact]
    public void Large_tables_span_several_pages_and_every_row_is_found()
    {
        var tracks = Enumerable.Range(1, 600).Select(i => Song(i, $"Artist {i % 50}", $"Album {i % 80}")).ToList();
        var pdb = Build(tracks, [new UsbPlaylist("All", tracks)]);
        var r = new PdbReader(pdb);

        Assert.True(r.Chain(r.Tables[0]).Count > 3, "tracks should need several pages");
        var titles = r.Rows(0).Select(row => r.TrackString(row, 17)).ToList();
        Assert.Equal(tracks.Select(t => t.Current.Title), titles);
        Assert.Equal(600, r.Rows(8).Count());
        Assert.Equal(50, r.Rows(2).Count());

        // Every data page: rows plus their group index fit, and row offsets point inside the heap.
        foreach (var t in r.Tables)
            foreach (var page in r.Chain(t).Skip(1))
            {
                var p = r.Page(page);
                Assert.Equal(0x24, p[27]);
                var used = BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(30));
                var rows = r.RowCount(page);
                Assert.True(40 + used + ((rows + 15) / 16) * 36 <= 4096);
            }
    }

    /// <summary>A minimal reader following crate-digger's description of the format.</summary>
    private sealed class PdbReader(byte[] data)
    {
        public byte[] Data { get; } = data;

        public uint U32(int page, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(Data.AsSpan(page * 4096 + offset));
        public uint U32(int absolute) => BinaryPrimitives.ReadUInt32LittleEndian(Data.AsSpan(absolute));
        public uint U32(long rowStart, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(Data.AsSpan((int)rowStart + offset));
        public ushort U16(long rowStart, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(Data.AsSpan((int)rowStart + offset));
        public byte[] Page(uint index) => Data.AsSpan((int)index * 4096, 4096).ToArray();

        public List<(uint Type, uint Empty, uint First, uint Last)> Tables =>
            Enumerable.Range(0, (int)U32(0, 8)).Select(i =>
            {
                var o = 28 + 16 * i;
                return (U32(o), U32(o + 4), U32(o + 8), U32(o + 12));
            }).ToList();

        public List<uint> Chain((uint Type, uint Empty, uint First, uint Last) t)
        {
            var pages = new List<uint>();
            var page = t.First;
            while (true)
            {
                pages.Add(page);
                if (page == t.Last) return pages;
                page = U32((int)page, 12);
                if (pages.Count > 10000 || page * 4096 >= Data.Length) throw new InvalidDataException("broken page chain");
            }
        }

        public int RowCount(uint page)
        {
            var b = Data.AsSpan((int)page * 4096 + 24, 3);
            var packed = b[0] | (b[1] << 8) | (b[2] << 16);
            return packed & 0x1FFF;
        }

        /// <summary>Absolute file offsets of every present row in the table, in order.</summary>
        public IEnumerable<long> Rows(uint type)
        {
            var t = Tables.Single(x => x.Type == type);
            foreach (var page in Chain(t))
            {
                var p = Page(page);
                if ((p[27] & 0x40) != 0) continue; // index ("strange") page
                var n = RowCount(page);
                for (var g = 0; g < (n + 15) / 16; g++)
                {
                    var groupBase = 4096 - g * 36;
                    var present = BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(groupBase - 4));
                    for (var k = 0; k < 16 && g * 16 + k < n; k++)
                    {
                        if ((present & (1 << k)) == 0) continue;
                        var ofs = BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(groupBase - 6 - 2 * k));
                        yield return (long)page * 4096 + 40 + ofs;
                    }
                }
            }
        }

        /// <summary>Track string i, via the 21 u16 offsets at row + 94.</summary>
        public string TrackString(long row, int i) => DeviceSqlString.Decode(Data, (int)row + U16(row, 94 + 2 * i));

        /// <summary>Artist/album name: marker 0x03 at <paramref name="markerAt"/>, then a one-byte offset.</summary>
        public string NamedRowString(long row, int markerAt)
        {
            Assert.Equal(0x03, Data[row + markerAt]);
            return DeviceSqlString.Decode(Data, (int)row + Data[row + markerAt + 1]);
        }
    }
}
