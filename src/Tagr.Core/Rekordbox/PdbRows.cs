using System.Buffers.Binary;

namespace Tagr.Core.Rekordbox;

/// <summary>A track as stored in export.pdb. Ids refer to the artist, album and genre tables (0 = none).</summary>
public sealed record PdbTrack
{
    public required uint Id { get; init; }
    public required string Title { get; init; }
    public uint ArtistId { get; init; }
    public uint AlbumId { get; init; }
    public uint GenreId { get; init; }
    public uint KeyId { get; init; }
    public uint TrackNumber { get; init; }
    public ushort Year { get; init; }
    public ushort DurationSeconds { get; init; }
    public uint SampleRate { get; init; } = 44100;
    public ushort SampleDepth { get; init; } = 16;
    public uint BitrateKbps { get; init; }
    public uint FileSize { get; init; }
    /// <summary>BPM × 100 (0 when unknown).</summary>
    public uint Tempo { get; init; }
    /// <summary>Stars 0–5.</summary>
    public byte Rating { get; init; }
    /// <summary>Row in the artwork table (0 = no cover).</summary>
    public uint ArtworkId { get; init; }
    /// <summary>Path on the USB drive, starting with "/" (for example "/Contents/Blur/Parklife/Parklife.mp3").</summary>
    public required string FilePath { get; init; }
    /// <summary>Path of the analysis file on the drive (for example "/PIONEER/USBANLZ/P016/0000875E/ANLZ0000.DAT"), or empty.</summary>
    public string AnalyzePath { get; init; } = "";
    public string Comment { get; init; } = "";
    public string DateAdded { get; init; } = "";
    public string AnalyzeDate { get; init; } = "";
}

/// <summary>Encodes rows for each export.pdb table (layouts from crate-digger / rekordcrate).</summary>
public static class PdbRows
{
    /// <summary>Rekordbox writes these two values in every track of a database; any constant pair seen in real exports works.</summary>
    private const ushort TrackUnknown3 = 19048, TrackUnknown4 = 30967;

    /// <summary>
    /// Track row: 92 fixed bytes, then the u16 marker 0x0003 and 21 u16 string offsets (relative to the row start),
    /// then the strings. UTF-16 strings are aligned to 4 bytes.
    /// </summary>
    public static byte[] Track(PdbTrack t, int indexInPage)
    {
        var fileName = t.FilePath[(t.FilePath.LastIndexOf('/') + 1)..];
        string[] strings =
        [
            "",            // 0 isrc
            "",            // 1 texter / lyricist
            "2",           // 2 unknown_string_2 (rekordbox writes "2")
            "1",           // 3 unknown_string_3 (rekordbox writes "1")
            "",            // 4 unknown_string_4
            "",            // 5 message
            "ON",          // 6 publish track information (rekordbox writes "ON")
            "ON",          // 7 autoload_hot_cues (rekordbox writes "ON")
            "",            // 8 unknown_string_5
            "",            // 9 unknown_string_6
            t.DateAdded,   // 10 date_added
            "",            // 11 release_date
            "",            // 12 mix_name
            "",            // 13 unknown_string_7
            t.AnalyzePath, // 14 analyze_path
            t.AnalyzeDate, // 15 analyze_date
            t.Comment,     // 16 comment
            t.Title,       // 17 title
            "",            // 18 unknown_string_8
            fileName,      // 19 filename
            t.FilePath,    // 20 file_path
        ];

        const int fixedSize = 92;
        const int offsetsStart = fixedSize + 2;
        var head = new byte[offsetsStart + 2 * strings.Length];
        var s = head.AsSpan();
        U16(s, 0, 0x0024);                    // subtype: 16-bit string offsets
        U16(s, 2, (ushort)(0x20 * indexInPage)); // index_shift
        U32(s, 4, 0x000C0700);                // bitmask (constant in real exports)
        U32(s, 8, t.SampleRate);
        U32(s, 12, 0);                        // composer_id
        U32(s, 16, t.FileSize);
        U32(s, 20, t.Id);                     // unknown id; unique per track
        U16(s, 24, TrackUnknown3);
        U16(s, 26, TrackUnknown4);
        U32(s, 28, t.ArtworkId);              // artwork_id
        U32(s, 32, t.KeyId);
        U32(s, 36, 0);                        // original_artist_id
        U32(s, 40, 0);                        // label_id
        U32(s, 44, 0);                        // remixer_id
        U32(s, 48, t.BitrateKbps);
        U32(s, 52, t.TrackNumber);
        U32(s, 56, t.Tempo);
        U32(s, 60, t.GenreId);
        U32(s, 64, t.AlbumId);
        U32(s, 68, t.ArtistId);
        U32(s, 72, t.Id);
        U16(s, 76, 1);                        // disc_number
        U16(s, 78, 0);                        // play_count
        U16(s, 80, t.Year);
        U16(s, 82, t.SampleDepth);
        U16(s, 84, t.DurationSeconds);
        U16(s, 86, 0x29);                     // always 0x29
        s[88] = 0;                            // color
        s[89] = Math.Min(t.Rating, (byte)5);      // rating (stars)
        U16(s, 90, 1);                        // file type: 1 = MP3
        U16(s, 92, 0x0003);                   // offset-array marker

        var body = new List<byte>(head);
        for (var i = 0; i < strings.Length; i++)
        {
            var encoded = DeviceSqlString.Encode(strings[i]);
            if (DeviceSqlString.IsWide(encoded))
                while (body.Count % 4 != 0) body.Add(0);
            if (body.Count > ushort.MaxValue) throw new InvalidOperationException("Track row is too long.");
            var offset = (ushort)body.Count;
            body[offsetsStart + 2 * i] = (byte)offset;
            body[offsetsStart + 2 * i + 1] = (byte)(offset >> 8);
            body.AddRange(encoded);
        }
        return [.. body];
    }

    /// <summary>Artist row: subtype 0x60, index_shift, id, 0x03, one-byte name offset, name.</summary>
    public static byte[] Artist(uint id, string name, int indexInPage) => NamedRow(0x60, indexInPage, [.. U32Bytes(id)], name);

    /// <summary>Album row: subtype 0x80, index_shift, unknown u32, artist id, id, unknown u32, 0x03, one-byte name offset, name.</summary>
    public static byte[] Album(uint id, string name, uint artistId, int indexInPage) =>
        NamedRow(0x80, indexInPage, [.. U32Bytes(0), .. U32Bytes(artistId), .. U32Bytes(id), .. U32Bytes(0)], name);

    /// <summary>Artwork row: id, then the path of the small cover ("/PIONEER/Artwork/00001/a1.jpg"; the large one adds "_m").</summary>
    public static byte[] Artwork(uint id, string path) => [.. U32Bytes(id), .. DeviceSqlString.Encode(path)];

    /// <summary>Genre (and label) row: id, name.</summary>
    public static byte[] IdName(uint id, string name) => [.. U32Bytes(id), .. DeviceSqlString.Encode(name)];

    /// <summary>Key row: id, id again, name.</summary>
    public static byte[] Key(uint id, string name) => [.. U32Bytes(id), .. U32Bytes(id), .. DeviceSqlString.Encode(name)];

    /// <summary>Color row: 5 unknown bytes, u16 id, 1 unknown byte, name.</summary>
    public static byte[] Color(ushort id, string name)
    {
        var head = new byte[8];
        U16(head, 5, id);
        return [.. head, .. DeviceSqlString.Encode(name)];
    }

    /// <summary>Playlist tree row: parent id (0 = top level), 4 unknown bytes, sort order, id, is-folder, name.</summary>
    public static byte[] PlaylistTreeNode(uint id, uint parentId, uint sortOrder, bool isFolder, string name) =>
        [.. U32Bytes(parentId), .. U32Bytes(0), .. U32Bytes(sortOrder), .. U32Bytes(id), .. U32Bytes(isFolder ? 1u : 0u), .. DeviceSqlString.Encode(name)];

    /// <summary>Playlist entry row: position (from 1), track id, playlist id.</summary>
    public static byte[] PlaylistEntry(uint position, uint trackId, uint playlistId) =>
        [.. U32Bytes(position), .. U32Bytes(trackId), .. U32Bytes(playlistId)];

    /// <summary>
    /// Column row (table 16): u16 id, u16 unknown, then the category name wrapped in U+FFFA … U+FFFB (so always stored
    /// as UTF-16). Players build their browse categories from these.
    /// </summary>
    public static byte[] Column(ushort id, ushort unknown, string name)
    {
        var head = new byte[4];
        U16(head, 0, id);
        U16(head, 2, unknown);
        return [.. head, .. DeviceSqlString.Encode("￺" + name + "￻")];
    }

    /// <summary>
    /// Menu row (table 17): u16 category id (a column id), u16 content (which list it opens), u8 kind,
    /// u8 visibility (0 visible, 1 hidden), u16 sort order. These decide which categories the player's browser shows.
    /// </summary>
    public static byte[] Menu(ushort categoryId, ushort content, byte kind, byte visibility, ushort sortOrder)
    {
        var row = new byte[8];
        U16(row, 0, categoryId);
        U16(row, 2, content);
        row[4] = kind;
        row[5] = visibility;
        U16(row, 6, sortOrder);
        return row;
    }

    /// <summary>The browse categories rekordbox writes in a new export (rekordcrate's defaults): id, unknown, name.</summary>
    public static readonly (ushort Id, ushort Unknown, string Name)[] DefaultColumns =
    [
        (1, 128, "GENRE"), (2, 129, "ARTIST"), (3, 130, "ALBUM"), (4, 131, "TRACK"), (5, 133, "BPM"), (6, 134, "RATING"),
        (7, 135, "YEAR"), (8, 136, "REMIXER"), (9, 137, "LABEL"), (10, 138, "ORIGINAL ARTIST"), (11, 139, "KEY"), (12, 141, "CUE"),
        (13, 142, "COLOR"), (14, 146, "TIME"), (15, 147, "BITRATE"), (16, 148, "FILE NAME"), (17, 132, "PLAYLIST"),
        (18, 152, "HOT CUE BANK"), (19, 149, "HISTORY"), (20, 145, "SEARCH"), (21, 150, "COMMENTS"), (22, 140, "DATE ADDED"),
        (23, 151, "DJ PLAY COUNT"), (24, 144, "FOLDER"), (25, 161, "DEFAULT"), (26, 162, "ALPHABET"), (27, 170, "MATCHING"),
    ];

    /// <summary>
    /// The browse menu rekordbox writes in a new export (rekordcrate's defaults): category, content, kind, visibility,
    /// sort order. Visible: ARTIST, ALBUM, TRACK, KEY, PLAYLIST, HISTORY, SEARCH, FOLDER, DATE ADDED (and MATCHING).
    /// </summary>
    public static readonly (ushort Category, ushort Content, byte Kind, byte Visibility, ushort Sort)[] DefaultMenu =
    [
        (1, 1, 99, 1, 0), (5, 6, 5, 1, 0), (6, 7, 99, 1, 0), (7, 8, 99, 1, 0), (8, 9, 99, 1, 0), (9, 10, 99, 1, 0),
        (10, 11, 99, 1, 0), (13, 15, 99, 1, 0), (14, 19, 4, 1, 0), (15, 20, 6, 1, 0), (16, 21, 99, 1, 0), (18, 23, 99, 1, 0),
        (2, 2, 2, 0, 1), (3, 3, 3, 0, 2), (4, 4, 1, 0, 3), (11, 12, 99, 0, 4), (17, 5, 99, 0, 5), (19, 22, 99, 0, 6),
        (20, 18, 99, 0, 7), (27, 26, 99, 2, 8), (24, 17, 99, 0, 9), (22, 27, 99, 0, 10),
    ];

    /// <summary>
    /// The browse menu exactly as rekordbox wrote it in a real export (category, content, kind, visibility, sort):
    /// visible ARTIST, YEAR, TRACK, PLAYLIST, HISTORY, SEARCH, FOLDER; the rest hidden.
    /// </summary>
    public static readonly (ushort Category, ushort Content, byte Kind, byte Visibility, ushort Sort)[] RekordboxMenu =
    [
        (1, 1, 99, 1, 0), (3, 3, 3, 1, 0), (5, 6, 5, 1, 0), (6, 7, 99, 1, 0), (8, 9, 99, 1, 0), (9, 10, 99, 1, 0),
        (10, 11, 99, 1, 0), (11, 12, 99, 1, 0), (13, 15, 99, 1, 0), (14, 19, 4, 1, 0), (15, 20, 6, 1, 0), (16, 21, 99, 1, 0),
        (18, 23, 99, 1, 0), (27, 26, 99, 3, 0), (22, 27, 99, 1, 0),
        (2, 2, 2, 0, 1), (7, 8, 99, 0, 2), (4, 4, 1, 0, 3), (17, 5, 99, 0, 4), (19, 22, 99, 0, 5), (20, 18, 99, 0, 6), (24, 17, 99, 0, 7),
    ];

    /// <summary>
    /// Table 18 exactly as rekordbox wrote it in a real export: 17 eight-byte rows (u16, u16, u8, u8, u16) that appear to
    /// set up the players' sort options. Undocumented; written as-is because players expect it.
    /// </summary>
    public static readonly byte[][] RekordboxTable18 =
    [
        .. new[]
        {
            "0300030001000000", "0600050001000000", "1500070001000000", "0E00080001000000", "0800090001000000",
            "09000A0001000000", "0A000B0001000000", "0B000C0001000000", "0F000D0001000000", "0D000F0001000000",
            "1700100001000000", "1600110001000000", "1900000000010000", "1A00010000020000", "0200020002030000",
            "0500040000040000", "0100060000050000",
        }.Select(Convert.FromHexString),
    ];

    /// <summary>
    /// History row (table 19), which rekordbox writes on every export: subtype 0x0280, index_shift, u4 number of tracks,
    /// u4 0, the date, u2 0x1E19, the version "1000", and an empty label.
    /// </summary>
    public static byte[] History(uint tracks, string date, int indexInPage) =>
    [
        .. U16Bytes(0x0280), .. U16Bytes((ushort)(0x20 * indexInPage)), .. U32Bytes(tracks), .. U32Bytes(0),
        .. DeviceSqlString.Encode(date), .. U16Bytes(0x1E19), .. DeviceSqlString.Encode("1000"), .. DeviceSqlString.Encode(""),
    ];

    /// <summary>The eight track colours rekordbox puts in every export.</summary>
    public static readonly string[] StandardColors = ["Pink", "Red", "Orange", "Yellow", "Green", "Aqua", "Blue", "Purple"];

    private static byte[] NamedRow(ushort subtype, int indexInPage, byte[] fields, string name)
    {
        var encoded = DeviceSqlString.Encode(name);
        var head = new List<byte>(4 + fields.Length + 2);
        head.AddRange(U16Bytes(subtype));
        head.AddRange(U16Bytes((ushort)(0x20 * indexInPage)));
        head.AddRange(fields);
        head.Add(0x03); // one-byte offset array marker
        var nameAt = head.Count + 1;
        if (DeviceSqlString.IsWide(encoded)) nameAt = (nameAt + 3) & ~3;
        head.Add((byte)nameAt);
        while (head.Count < nameAt) head.Add(0);
        head.AddRange(encoded);
        return [.. head];
    }

    private static byte[] U32Bytes(uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); return b; }
    private static byte[] U16Bytes(ushort v) { var b = new byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, v); return b; }
    private static void U32(Span<byte> s, int o, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(s[o..], v);
    private static void U16(Span<byte> s, int o, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(s[o..], v);
}
