using System.Buffers.Binary;

namespace Tagr.Core.Rekordbox;

/// <summary>Table types in export.pdb, in the order rekordbox writes them.</summary>
public enum PdbTable : uint
{
    Tracks = 0,
    Genres = 1,
    Artists = 2,
    Albums = 3,
    Labels = 4,
    Keys = 5,
    Colors = 6,
    PlaylistTree = 7,
    PlaylistEntries = 8,
    Unknown9 = 9,
    Unknown10 = 10,
    HistoryPlaylists = 11,
    HistoryEntries = 12,
    Artwork = 13,
    Unknown14 = 14,
    Unknown15 = 15,
    Columns = 16,
    Menu = 17,
    Unknown18 = 18,
    History = 19,
}

/// <summary>
/// Writes rekordbox's device database (PIONEER/rekordbox/export.pdb), a paged "DeviceSQL" file. Layout follows Deep
/// Symmetry's crate-digger analysis and the rekordcrate project:
/// page 0 is the file header with one 16-byte entry per table; each table starts with an index page (flags 0x64)
/// followed by data pages (flags 0x24). A data page has a 40-byte header, rows in a heap from byte 40 (each aligned to
/// 4 bytes), and at the very end of the page one 36-byte group per 16 rows: 16 u16 row offsets (row 0 nearest the end),
/// a u16 "present" bitmask and a u16 "last transaction" bitmask.
/// </summary>
public sealed class PdbWriter
{
    public const int PageSize = 4096;
    public const int HeapStart = 40;
    public const int HeapSize = PageSize - HeapStart;
    public const uint ChainEnd = 0x03FFFFFF;
    private const int GroupSize = 36;

    /// <summary>Rows per table. Each row is built from its index within its page (rekordbox's "index_shift").</summary>
    private readonly Dictionary<PdbTable, List<Func<int, byte[]>>> _rows = Enum.GetValues<PdbTable>().ToDictionary(t => t, _ => new List<Func<int, byte[]>>());

    public void Add(PdbTable table, Func<int, byte[]> row) => _rows[table].Add(row);

    public void Add(PdbTable table, byte[] row) => _rows[table].Add(_ => row);

    public int Count(PdbTable table) => _rows[table].Count;

    public byte[] Build()
    {
        var tables = Enum.GetValues<PdbTable>();
        var pages = new List<byte[]> { new byte[PageSize] }; // page 0: file header
        // Reserve an index page and a first data page per table, as rekordbox and rekordcrate do (pages 1+2i and 2+2i).
        for (var i = 0; i < tables.Length * 2; i++) pages.Add(new byte[PageSize]);

        var entries = new List<(PdbTable Type, uint EmptyCandidate, uint First, uint Last)>();
        for (var t = 0; t < tables.Length; t++)
        {
            var type = tables[t];
            var indexPage = (uint)(1 + 2 * t);
            var firstData = (uint)(2 + 2 * t);

            // Fill data pages with as many rows as fit.
            var dataPages = new List<(uint Index, List<byte[]> Rows)>();
            var pending = _rows[type];
            var at = 0;
            var pageIndex = firstData;
            while (at < pending.Count)
            {
                var rows = new List<byte[]>();
                var used = 0;
                while (at < pending.Count)
                {
                    var row = pending[at](rows.Count);
                    var aligned = Align4(row.Length);
                    var groups = (rows.Count + 1 + 15) / 16;
                    if (used + aligned + groups * GroupSize > HeapSize)
                    {
                        if (rows.Count == 0) throw new InvalidOperationException($"A {type} row is too big for a page.");
                        break;
                    }
                    rows.Add(row);
                    used += aligned;
                    at++;
                }
                dataPages.Add((pageIndex, rows));
                if (at < pending.Count)
                {
                    pageIndex = (uint)pages.Count;
                    pages.Add(new byte[PageSize]);
                }
            }

            uint emptyCandidate;
            if (dataPages.Count == 0)
            {
                emptyCandidate = firstData;
                WriteDataPage(pages[(int)firstData], firstData, type, ChainEnd, []);
                // As rekordbox does: the index page of an empty table points at its spare page.
                WriteIndexPage(pages[(int)indexPage], indexPage, type, firstData, indexNext: ChainEnd);
                entries.Add((type, emptyCandidate, indexPage, indexPage));
                continue;
            }

            // A spare empty page for rekordbox to use next (it is not part of the chain).
            emptyCandidate = (uint)pages.Count;
            pages.Add(new byte[PageSize]);
            WriteDataPage(pages[(int)emptyCandidate], emptyCandidate, type, ChainEnd, []);

            WriteIndexPage(pages[(int)indexPage], indexPage, type, dataPages[0].Index, indexNext: dataPages[0].Index);
            for (var p = 0; p < dataPages.Count; p++)
            {
                var next = p + 1 < dataPages.Count ? dataPages[p + 1].Index : emptyCandidate; // the last page points at the spare page, as rekordbox does
                WriteDataPage(pages[(int)dataPages[p].Index], dataPages[p].Index, type, next, dataPages[p].Rows);
            }
            entries.Add((type, emptyCandidate, indexPage, dataPages[^1].Index));
        }

        WriteFileHeader(pages[0], entries, (uint)pages.Count);
        var file = new byte[pages.Count * PageSize];
        for (var i = 0; i < pages.Count; i++) pages[i].CopyTo(file, i * PageSize);
        return file;
    }

    private static void WriteFileHeader(byte[] page, List<(PdbTable Type, uint EmptyCandidate, uint First, uint Last)> tables, uint nextUnused)
    {
        var s = page.AsSpan();
        U32(s, 0, 0);
        U32(s, 4, PageSize);
        U32(s, 8, (uint)tables.Count);
        U32(s, 12, nextUnused);
        U32(s, 16, 5);   // unknown; rekordbox writes 5 (players change it to 1 when they update the file)
        U32(s, 20, 2);   // sequence: the next transaction number (pages carry 1)
        U32(s, 24, 0);
        for (var i = 0; i < tables.Count; i++)
        {
            var o = 28 + 16 * i;
            U32(s, o, (uint)tables[i].Type);
            U32(s, o + 4, tables[i].EmptyCandidate);
            U32(s, o + 8, tables[i].First);
            U32(s, o + 12, tables[i].Last);
        }
    }

    /// <summary>The first page of each table: no rows, an index header and empty index entries.</summary>
    private static void WriteIndexPage(byte[] page, uint index, PdbTable type, uint next, uint indexNext)
    {
        var s = page.AsSpan();
        U32(s, 0, 0);
        U32(s, 4, index);
        U32(s, 8, (uint)type);
        U32(s, 12, next);
        U32(s, 16, 1);
        U32(s, 20, 0);
        // packed row counts stay 0
        s[27] = 0x64;
        U16(s, 28, 0);
        U16(s, 30, 0);
        U16(s, 32, 0x1FFF);
        U16(s, 34, 0x1FFF);
        U16(s, 36, 0x03EC);
        U16(s, 38, 0);
        U32(s, 40, index);
        U32(s, 44, indexNext);
        BinaryPrimitives.WriteUInt64LittleEndian(s[48..], 0x0000_0000_03FF_FFFF);
        U16(s, 56, 0);       // num_entries
        U16(s, 58, 0x1FFF);  // first_empty
        var slots = (PageSize - 32 - 28 - 20) / 4;
        for (var i = 0; i < slots; i++) U32(s, 60 + 4 * i, 0x1FFF_FFF8);
        // The last 20 bytes stay zero.
    }

    private static void WriteDataPage(byte[] page, uint index, PdbTable type, uint next, List<byte[]> rows)
    {
        var s = page.AsSpan();
        U32(s, 0, 0);
        U32(s, 4, index);
        U32(s, 8, (uint)type);
        U32(s, 12, next);
        U32(s, 16, 1);
        U32(s, 20, 0);
        var n = rows.Count;
        var packed = (uint)(n & 0x1FFF) | ((uint)(n & 0x7FF) << 13); // offsets allocated | valid rows
        s[24] = (byte)packed;
        s[25] = (byte)(packed >> 8);
        s[26] = (byte)(packed >> 16);
        s[27] = 0x24;

        var used = 0;
        var offsets = new List<int>(n);
        foreach (var row in rows)
        {
            offsets.Add(used);
            row.CopyTo(s[(HeapStart + used)..]);
            used += Align4(row.Length);
        }

        var groups = (n + 15) / 16;
        var free = HeapSize - used - 2 * n - 4 * groups;
        U16(s, 28, (ushort)Math.Max(0, free));
        U16(s, 30, (ushort)used);
        // The rows were all written in one transaction; mark the last one, as rekordbox does.
        U16(s, 32, (ushort)(n > 0 ? 1 : 0));
        U16(s, 34, (ushort)(n > 0 ? n - 1 : 0));
        U16(s, 36, 0);
        U16(s, 38, 0);

        for (var g = 0; g < groups; g++)
        {
            var groupBase = PageSize - g * GroupSize;
            ushort present = 0;
            for (var k = 0; k < 16; k++)
            {
                var row = g * 16 + k;
                if (row >= n) break;
                present |= (ushort)(1 << k);
                U16(s, groupBase - 6 - 2 * k, (ushort)offsets[row]);
            }
            U16(s, groupBase - 4, present);
            var last = n - 1;
            U16(s, groupBase - 2, (ushort)(last / 16 == g ? 1 << (last % 16) : 0));
        }
    }

    internal static int Align4(int n) => (n + 3) & ~3;

    internal static void U32(Span<byte> s, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(s[offset..], value);
    internal static void U16(Span<byte> s, int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(s[offset..], value);
}
