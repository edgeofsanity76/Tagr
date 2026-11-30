using System.Buffers.Binary;
using System.Text;
using Tagr.Core.Audio;

namespace Tagr.Core.Rekordbox;

/// <summary>
/// Writes the per-track analysis files Pioneer players read (ANLZ0000.DAT and ANLZ0000.EXT), as documented by Deep
/// Symmetry's crate-digger. Big-endian. A "PMAI" header, then tagged sections: four-character code, header length,
/// total length, then the section's own fields and data.
/// .DAT: PPTH (song path), PVBR (seek index), PQTZ (beatgrid, only when the tempo is confident), PWAV and PWV2
/// (preview waveforms), PCOB x2 (empty hot cue and memory cue lists).
/// .EXT: PPTH, PWV3 (detail waveform), PCOB x2, PCO2 x2 (empty extended cue lists), PWV5 (colour detail waveform).
/// </summary>
public static class AnlzWriter
{
    /// <param name="gridShiftSeconds">Moves the beat grid (a correction the user made by ear; 0 for none).</param>
    public static byte[] Dat(string devicePath, TrackAnalysis analysis, double gridShiftSeconds = 0)
    {
        var sections = new List<byte[]>
        {
            Path(devicePath),
            Section("PVBR", Be32(0), analysis.SeekIndex.SelectMany(Be32).ToArray()),
        };
        if (analysis.Tempo is { } tempo)
            sections.Add(BeatGrid(tempo with { FirstBeatSeconds = tempo.FirstBeatSeconds + gridShiftSeconds }, analysis.Duration.TotalSeconds));
        sections.Add(Section("PWAV", [.. Be32((uint)analysis.Preview.Length), .. Be32(0x0001_0000)], Rescale(analysis.Preview, 31, 20, keepColour: true)));
        sections.Add(Section("PWV2", [.. Be32((uint)analysis.TinyPreview.Length), .. Be32(0x0001_0000)], Rescale(analysis.TinyPreview, 15, 13, keepColour: false)));
        sections.Add(CueList(hotCues: true));
        sections.Add(CueList(hotCues: false));
        return File(sections);
    }

    public static byte[] Ext(string devicePath, TrackAnalysis analysis)
    {
        // The detailed waveforms are moved by the same amount as the beat grid, so kicks sit on the grid lines.
        var lead = (int)Math.Round(GridOffsetSeconds * 150);
        var detail = new byte[lead].Concat(analysis.Detail).ToArray();
        var colourDetail = new ushort[lead].Concat(analysis.ColorDetail).ToArray();
        var colour = colourDetail.SelectMany(v => new[] { (byte)(v >> 8), (byte)v }).ToArray();
        return File(
        [
            Path(devicePath),
            Section("PWV3", [.. Be32(1), .. Be32((uint)detail.Length), .. Be32(0x0096_0000)], detail),
            CueList(hotCues: true),
            CueList(hotCues: false),
            ExtendedCueList(hotCues: true),
            ExtendedCueList(hotCues: false),
            Section("PWV5", [.. Be32(2), .. Be32((uint)colourDetail.Length), .. Be32(0x0096_0305)], colour),
            Section("PWV4", [.. Be32(6), .. Be32(ColourPreviewColumns), .. Be32(0)], ColourPreview(analysis.ColorDetail)),
        ]);
    }

    /// <summary>
    /// Rekordbox's previews use less of the height range than Tagr's analysis (its overview peaks around 20 of 31),
    /// and players draw the whole-track strip from them, so the heights are scaled to match. The top three bits of
    /// PWAV (whiteness) are kept.
    /// </summary>
    private static byte[] Rescale(byte[] preview, int fromMax, int toMax, bool keepColour) =>
        preview.Select(v =>
        {
            var height = (int)Math.Round((v & 31) * (double)toMax / fromMax);
            return (byte)((keepColour ? v & 0xE0 : 0) | Math.Min(height, toMax));
        }).ToArray();

    public const int ColourPreviewColumns = 1200;

    /// <summary>
    /// The colour overview of the whole song (PWV4, in the .EXT file), which colour players draw in the strip below the
    /// track info: 1,200 columns of six bytes. Bytes 3–5 are the red, green and blue levels (5 also the height of the
    /// bright front layer); bytes 0–2 hold the overall level and brightness, in the ranges rekordbox uses.
    /// </summary>
    public static byte[] ColourPreview(ushort[] colorDetail)
    {
        var body = new byte[ColourPreviewColumns * 6];
        if (colorDetail.Length == 0) return body;
        for (var c = 0; c < ColourPreviewColumns; c++)
        {
            var from = c * colorDetail.Length / ColourPreviewColumns;
            var to = Math.Max(from + 1, (c + 1) * colorDetail.Length / ColourPreviewColumns);
            double h = 0, r = 0, g = 0, b = 0;
            for (var i = from; i < to && i < colorDetail.Length; i++)
            {
                var v = colorDetail[i];
                var height = (v >> 2) & 31;
                h = Math.Max(h, height);
                r += (v >> 13) & 7;
                g += (v >> 10) & 7;
                b += (v >> 7) & 7;
            }
            var n = Math.Max(1, to - from);
            var level = h / 31.0; // 0–1
            var o = c * 6;
            body[o] = (byte)Math.Round(level * 84);                  // overall level (rekordbox: up to ~84)
            body[o + 1] = (byte)Math.Round(255 - level * 80);        // brightness (rekordbox: ~175–255)
            body[o + 2] = (byte)Math.Round(level * 71);
            body[o + 3] = (byte)Math.Round(r / n / 7 * level * 58);  // red (lows)
            body[o + 4] = (byte)Math.Round(g / n / 7 * level * 77);  // green (mids)
            body[o + 5] = (byte)Math.Round(b / n / 7 * level * 45);  // blue (highs), front height
        }
        return body;
    }

    /// <summary>
    /// Beatgrid: u4 0, u4 0x00080000, u4 beat count, then per beat u2 position in bar (1-4), u2 BPM × 100, u4 time in ms.
    /// </summary>
    /// <summary>
    /// Tagr's beats come out about 43 ms before rekordbox's (decoder delay and onset lag): measured on four songs
    /// against a real rekordbox export, three were 40–46 ms early. The grid is shifted by this so quantize lands on
    /// the beat like rekordbox's.
    /// </summary>
    public const double GridOffsetSeconds = 0.043;

    public static byte[] BeatGrid(TempoResult tempo, double durationSeconds)
    {
        tempo = tempo with { FirstBeatSeconds = tempo.FirstBeatSeconds + GridOffsetSeconds };
        var tempo100 = (ushort)Math.Round(tempo.Bpm * 100);
        var beats = TempoDetector.Grid(tempo, durationSeconds).ToList();
        var body = new byte[beats.Count * 8];
        for (var i = 0; i < beats.Count; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(i * 8), (ushort)beats[i].BeatInBar);
            BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(i * 8 + 2), tempo100);
            BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(i * 8 + 4), (uint)Math.Round(beats[i].Seconds * 1000));
        }
        return Section("PQTZ", [.. Be32(0), .. Be32(0x0008_0000), .. Be32((uint)beats.Count)], body);
    }

    /// <summary>Song path on the drive: u4 length in bytes (including the 2-byte terminator), then UTF-16BE text and 00 00.</summary>
    private static byte[] Path(string devicePath)
    {
        var text = Encoding.BigEndianUnicode.GetBytes(devicePath);
        byte[] body = [.. text, 0, 0];
        return Section("PPTH", Be32((uint)body.Length), body);
    }

    /// <summary>An empty cue list: u4 type (1 hot cues, 0 memory cues), u2 unknown, u2 count 0, u4 FFFFFFFF (as rekordbox writes it).</summary>
    private static byte[] CueList(bool hotCues) =>
        Section("PCOB", [.. Be32(hotCues ? 1u : 0u), 0, 0, 0, 0, .. Be32(0xFFFF_FFFF)], []);

    /// <summary>An empty extended cue list (PCO2), which rekordbox also writes in .EXT: u4 type, u2 count 0, u2 unknown.</summary>
    private static byte[] ExtendedCueList(bool hotCues) => Section("PCO2", [.. Be32(hotCues ? 1u : 0u), 0, 0, 0, 0], []);

    private static byte[] Section(string fourcc, byte[] fields, byte[] body)
    {
        var headerLength = 12 + fields.Length;
        var result = new byte[headerLength + body.Length];
        Encoding.ASCII.GetBytes(fourcc).CopyTo(result, 0);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4), (uint)headerLength);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(8), (uint)result.Length);
        fields.CopyTo(result, 12);
        body.CopyTo(result, headerLength);
        return result;
    }

    /// <summary>"PMAI" header (28 bytes: magic, header length, file length, then the constants rekordbox writes), then the sections.</summary>
    private static byte[] File(IEnumerable<byte[]> sections)
    {
        var body = sections.SelectMany(s => s).ToArray();
        var file = new byte[28 + body.Length];
        Encoding.ASCII.GetBytes("PMAI").CopyTo(file, 0);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(4), 28);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(8), (uint)file.Length);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(16), 0x0001_0000);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(20), 0x0001_0000);
        body.CopyTo(file, 28);
        return file;
    }

    /// <summary>Where the analysis files go: /PIONEER/USBANLZ/Pxxx/xxxxxxxx/ANLZ0000, from a hash of the song's path.</summary>
    /// <summary>
    /// The analysis folder for a song. Players don't read the analysis path from the database: they work it out from the
    /// song's path on the drive (UTF-16 code units, case kept) with this hash, so the folder has to be exactly this.
    /// </summary>
    public static string FolderFor(string devicePath)
    {
        var n = 0u;
        foreach (var unit in devicePath)
            n = unchecked(((n * 0x5BC9u) + unit) * 0x93B5u + unit);
        n %= 200003u;
        var folder = 0u;
        ReadOnlySpan<int> bits = [0, 2, 6, 7, 9, 13, 16];
        for (var i = 0; i < bits.Length; i++)
            folder |= ((n >> bits[i]) & 1u) << i;
        return $"/PIONEER/USBANLZ/P{folder:X3}/{n:X8}";
    }

    private static byte[] Be32(uint value)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, value);
        return b;
    }
}
