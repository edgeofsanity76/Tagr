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
            "",            // 2 unknown_string_2
            "",            // 3 unknown_string_3
            "",            // 4 unknown_string_4
            "",            // 5 message
            "",            // 6 kuvo_public
            "",            // 7 autoload_hot_cues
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
        U32(s, 28, 0);                        // artwork_id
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
        s[89] = 0;                            // rating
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
