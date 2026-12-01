using System.Buffers.Binary;

namespace Tagr.Core.Rekordbox;

/// <summary>A track already in an export.pdb: what's needed to reuse it.</summary>
public sealed record PdbExistingTrack(uint Id, string FilePath, uint FileSize, string Title, uint ArtistId, uint ArtworkId, string AnalyzePath);

/// <summary>A playlist (or folder) node already in an export.pdb.</summary>
public sealed record PdbExistingPlaylist(uint Id, uint ParentId, uint SortOrder, bool IsFolder, string Name);

/// <summary>
/// Every row of an existing export.pdb, kept byte for byte, so a database rekordbox (or Tagr) wrote can be added to
/// without losing anything Tagr doesn't understand. The rows Tagr needs (tracks, names, playlists) are also decoded.
/// Page layout as in <see cref="PdbWriter"/> (crate-digger / rekordcrate).
/// </summary>
public sealed class PdbDatabase
{
    private readonly Dictionary<PdbTable, List<byte[]>> _rows = Enum.GetValues<PdbTable>().ToDictionary(t => t, _ => new List<byte[]>());

    /// <summary>The raw rows of a table, in the order they were stored.</summary>
    public IReadOnlyList<byte[]> Rows(PdbTable table) => _rows[table];

    public static PdbDatabase Read(byte[] data)
    {
        var db = new PdbDatabase();
        var pageSize = (int)U32(data, 4);
        if (pageSize != PdbWriter.PageSize) throw new InvalidDataException($"Unexpected page size {pageSize}.");
        var tables = (int)U32(data, 8);
        for (var i = 0; i < tables; i++)
        {
            var o = 28 + 16 * i;
            var type = U32(data, o);
            uint first = U32(data, o + 8), last = U32(data, o + 12);
            if (!Enum.IsDefined(typeof(PdbTable), type)) continue; // a table Tagr doesn't know: not kept
            var rows = db._rows[(PdbTable)type];
            var page = first;
            for (var guard = 0; ; guard++)
            {
                if ((long)(page + 1) * pageSize > data.Length || guard > 100_000) throw new InvalidDataException("Broken page chain.");
                ReadPage(data, (int)page * pageSize, rows);
                if (page == last) break;
                page = U32(data, (int)page * pageSize + 12);
            }
        }
        return db;
    }

    /// <summary>Adds the present rows of one page. A row runs to the next row's start (or the end of the used heap).</summary>
    private static void ReadPage(byte[] data, int pageStart, List<byte[]> rows)
    {
        var page = data.AsSpan(pageStart, PdbWriter.PageSize);
        if ((page[27] & 0x40) != 0) return; // index page: no rows
        var n = (page[24] | (page[25] << 8) | (page[26] << 16)) & 0x1FFF;
        var used = BinaryPrimitives.ReadUInt16LittleEndian(page[30..]);
        var offsets = new List<(int Offset, bool Present)>();
        for (var r = 0; r < n; r++)
        {
            var groupBase = PdbWriter.PageSize - r / 16 * 36;
            var present = BinaryPrimitives.ReadUInt16LittleEndian(page[(groupBase - 4)..]);
            var offset = BinaryPrimitives.ReadUInt16LittleEndian(page[(groupBase - 6 - 2 * (r % 16))..]);
            offsets.Add((offset, (present & (1 << (r % 16))) != 0));
        }
        var starts = offsets.Select(x => x.Offset).Append(used).Distinct().OrderBy(x => x).ToList();
        foreach (var (offset, present) in offsets)
        {
            if (!present) continue;
            var end = starts.First(s => s > offset);
            if (PdbWriter.HeapStart + end > PdbWriter.PageSize) end = PdbWriter.PageSize - PdbWriter.HeapStart;
            rows.Add(page.Slice(PdbWriter.HeapStart + offset, end - offset).ToArray());
        }
    }

    public IEnumerable<PdbExistingTrack> Tracks() => _rows[PdbTable.Tracks].Select(r => new PdbExistingTrack(
        U32(r, 72), TrackString(r, 20), U32(r, 16), TrackString(r, 17), U32(r, 68), U32(r, 28), TrackString(r, 14)));

    public IEnumerable<(uint Id, string Name)> Artists() => _rows[PdbTable.Artists].Select(r => (U32(r, 4), NamedString(r, 8, 0x64)));

    public IEnumerable<(uint Id, string Name)> Albums() => _rows[PdbTable.Albums].Select(r => (U32(r, 12), NamedString(r, 20, 0x84)));

    public IEnumerable<(uint Id, string Name)> Genres() => _rows[PdbTable.Genres].Select(r => (U32(r, 0), DeviceSqlString.Decode(r, 4)));

    public IEnumerable<(uint Id, string Name)> Keys() => _rows[PdbTable.Keys].Select(r => (U32(r, 0), DeviceSqlString.Decode(r, 8)));

    public IEnumerable<(uint Id, string Path)> Artwork() => _rows[PdbTable.Artwork].Select(r => (U32(r, 0), DeviceSqlString.Decode(r, 4)));

    public IEnumerable<PdbExistingPlaylist> Playlists() => _rows[PdbTable.PlaylistTree].Select(r =>
        new PdbExistingPlaylist(U32(r, 12), U32(r, 0), U32(r, 8), U32(r, 16) != 0, DeviceSqlString.Decode(r, 20)));

    /// <summary>(position, track id, playlist id) for every playlist entry.</summary>
    public IEnumerable<(uint Position, uint TrackId, uint PlaylistId)> Entries() =>
        _rows[PdbTable.PlaylistEntries].Select(r => (U32(r, 0), U32(r, 4), U32(r, 8)));

    /// <summary>
    /// Rows that carry their position in the page (rekordbox's "index_shift" at byte 2) get it set again for where they
    /// land, as rekordbox writes it. Other rows are kept exactly.
    /// </summary>
    public static Func<int, byte[]> Placed(PdbTable table, byte[] row) => table switch
    {
        PdbTable.Tracks or PdbTable.Artists or PdbTable.Albums or PdbTable.History when row.Length >= 4 => i =>
        {
            var copy = (byte[])row.Clone();
            BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(2), (ushort)(0x20 * i));
            return copy;
        },
        _ => _ => row,
    };

    private static string TrackString(byte[] row, int i)
    {
        var at = BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(94 + 2 * i));
        return at < row.Length ? DeviceSqlString.Decode(row, at) : "";
    }

    /// <summary>Artist and album names: a near one-byte offset after the 0x03 marker, or a far u16 offset for the long subtype.</summary>
    private static string NamedString(byte[] row, int markerAt, ushort farSubtype)
    {
        var far = BinaryPrimitives.ReadUInt16LittleEndian(row) == farSubtype;
        var at = far ? BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(markerAt + 2)) : row[markerAt + 1];
        return at < row.Length ? DeviceSqlString.Decode(row, at) : "";
    }

    private static uint U32(byte[] data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
}
