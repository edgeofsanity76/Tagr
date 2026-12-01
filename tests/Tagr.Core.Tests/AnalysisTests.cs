using System.Buffers.Binary;
using System.Text;
using Tagr.Core.Audio;
using Tagr.Core.Rekordbox;

namespace Tagr.Core.Tests;

public class AnalysisTests
{
    private const double Rate = TrackAnalyzer.FramesPerSecond;

    /// <summary>An onset curve with a kick every beat, a snare on 2 and 4, and hi-hats on the off-beats.</summary>
    private static float[] Beat(double bpm, double seconds, double firstBeat = 0.3, Func<int, double>? offset = null)
    {
        var env = new float[(int)(seconds * Rate)];
        var period = 60 / bpm;
        for (var k = 0; firstBeat + k * period < seconds; k++)
        {
            var t = firstBeat + k * period + (offset?.Invoke(k) ?? 0);
            Add(env, t, k % 4 == 0 ? 1.0f : 0.7f);          // stronger on the downbeat
            Add(env, t + period / 2, 0.25f);                  // off-beat hi-hat
        }
        return env;
    }

    /// <summary>Adds an onset spread over a few frames, as real attacks are (not a single-frame spike).</summary>
    private static void Add(float[] env, double seconds, float amount)
    {
        var centre = seconds * Rate;
        for (var i = (int)centre - 2; i <= (int)centre + 3; i++)
        {
            var weight = Math.Max(0, 1 - Math.Abs(i - centre) / 2.5);
            if (i >= 0 && i < env.Length) env[i] += (float)(amount * weight);
        }
    }

    [Fact]
    public void Grid_follows_the_kick_when_the_off_beats_are_louder()
    {
        // Loud hi-hats half way between quiet kicks: the overall onsets favour the off-beat, the bass shows the beat.
        var kicks = Beat(120, 120, firstBeat: 0.3);
        var hats = Beat(120, 120, firstBeat: 0.55);
        var all = kicks.Zip(hats, (k, h) => 0.4f * k + h).ToArray();

        var tempo = TempoDetector.Detect(all, Rate, bass: kicks)!;

        var phaseError = Math.Abs(Math.IEEERemainder(tempo.FirstBeatSeconds - 0.3, 0.5));
        Assert.True(phaseError < 0.02, $"beats should be on the kicks (were {phaseError * 1000:0} ms off)");
    }

    [Fact]
    public void Bar_one_is_set_on_the_beat_with_clearly_the_most_bass()
    {
        // Beats every 0.5 s; a big kick on every fourth beat starting with the third.
        var all = Beat(120, 120, firstBeat: 0.3);
        var bass = new float[all.Length];
        for (var k = 0; 0.3 + k * 0.5 < 120; k++) Add(bass, 0.3 + k * 0.5, k % 4 == 2 ? 1f : 0.3f);

        var tempo = TempoDetector.Detect(all, Rate, bass: bass)!;
        var firstBar = TempoDetector.Grid(tempo, 120).First(b => b.BeatInBar == 1).Seconds;

        Assert.True(tempo.DownbeatAligned);
        Assert.True(tempo.DownbeatMargin > TempoDetector.ClearDownbeatMargin);
        Assert.InRange(firstBar, 1.28, 1.32); // 0.3 + 2 beats
    }

    [Fact]
    public void Without_a_clear_bar_the_drums_coming_in_mark_bar_one()
    {
        // Every beat has the same bass, but the drums only start on the second beat (after a quiet pick-up).
        var all = Beat(120, 120, firstBeat: 0.3);
        var bass = new float[all.Length];
        for (var k = 1; 0.3 + k * 0.5 < 120; k++) Add(bass, 0.3 + k * 0.5, 1f);

        var tempo = TempoDetector.Detect(all, Rate, bass: bass)!;
        var firstBar = TempoDetector.Grid(tempo, 120).First(b => b.BeatInBar == 1).Seconds;

        Assert.True(tempo.DownbeatMargin < TempoDetector.ClearDownbeatMargin);
        Assert.True(tempo.DownbeatAligned);
        Assert.InRange(firstBar, 0.78, 0.82); // the first kick, one beat in
    }

    [Theory]
    [InlineData(128.0)]
    [InlineData(97.3)]
    public void Detailed_detection_finds_the_tempo_too(double bpm)
    {
        var tempo = TempoDetector.Detect(Beat(bpm, 120), Rate, detailed: true);

        Assert.NotNull(tempo);
        Assert.InRange(tempo!.Bpm, bpm - 0.05, bpm + 0.05);
    }

    [Theory]
    [InlineData(128.0)]
    [InlineData(100.0)]
    [InlineData(124.5)]
    [InlineData(90.0)]
    public void Finds_the_tempo_and_phase_of_a_steady_beat(double bpm)
    {
        var tempo = TempoDetector.Detect(Beat(bpm, 120), Rate);

        Assert.NotNull(tempo);
        Assert.InRange(tempo!.Bpm, bpm - 0.1, bpm + 0.1);
        var period = 60 / bpm;
        var phaseError = Math.Abs(Math.IEEERemainder(tempo.FirstBeatSeconds - 0.3, period));
        Assert.True(phaseError < 0.015, $"beats should line up within 15 ms (was {phaseError * 1000:0} ms)");
        Assert.True(tempo.IsConfident);
    }

    [Fact]
    public void Downbeat_is_the_strongest_beat_of_the_bar()
    {
        var tempo = TempoDetector.Detect(Beat(120, 60, firstBeat: 0.5), Rate, Beat(120, 60, firstBeat: 0.5))!;
        var first = TempoDetector.Grid(tempo, 60).First(b => b.Seconds > 0.45);

        Assert.Equal(1, first.BeatInBar); // the beat at 0.5 s is a downbeat in the test pattern
    }

    [Fact]
    public void Random_noise_is_not_trusted()
    {
        var random = new Random(1);
        var noise = Enumerable.Range(0, (int)(120 * Rate)).Select(_ => (float)random.NextDouble()).ToArray();

        var tempo = TempoDetector.Detect(noise, Rate);

        Assert.True(tempo is null || !tempo.IsConfident);
    }

    [Fact]
    public void Grid_counts_one_to_four_and_covers_the_track()
    {
        var grid = TempoDetector.Grid(new TempoResult(120, 0.25, 0, 1), 10).ToList();

        Assert.Equal(20, grid.Count);
        Assert.Equal([1, 2, 3, 4, 1], grid.Take(5).Select(b => b.BeatInBar));
        Assert.Equal(0.25, grid[0].Seconds, 3);
        Assert.Equal(0.75, grid[1].Seconds, 3);
    }

    private static TrackAnalysis SampleAnalysis(TempoResult? tempo) => new()
    {
        Duration = TimeSpan.FromSeconds(30),
        Tempo = tempo,
        Detail = Enumerable.Range(0, 30 * 150).Select(i => (byte)(i % 32)).ToArray(),
        ColorDetail = Enumerable.Range(0, 30 * 150).Select(i => (ushort)i).ToArray(),
        Preview = new byte[400],
        TinyPreview = new byte[100],
        SeekIndex = Enumerable.Range(0, 401).Select(i => (uint)(1000 + i * 100)).ToArray(),
    };

    /// <summary>Walks the tagged sections of an ANLZ file (big-endian), as crate-digger describes.</summary>
    private static Dictionary<string, byte[]> Sections(byte[] file)
    {
        Assert.Equal("PMAI", Encoding.ASCII.GetString(file, 0, 4));
        var headerLength = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(4));
        Assert.Equal((uint)file.Length, BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(8)));
        var result = new Dictionary<string, byte[]>();
        for (var pos = headerLength; pos < file.Length;)
        {
            var tag = Encoding.ASCII.GetString(file, pos, 4);
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(pos + 8));
            Assert.True(length >= 12 && pos + length <= file.Length, $"{tag} length");
            result.TryAdd(tag, file.AsSpan(pos, length).ToArray());
            pos += length;
        }
        return result;
    }

    [Fact]
    public void Dat_file_has_path_seek_index_beatgrid_and_previews()
    {
        var tempo = new TempoResult(128, 0.1, 0, 1);
        var dat = AnlzWriter.Dat("/Contents/Blur/Parklife/Song 2.mp3", SampleAnalysis(tempo));
        var s = Sections(dat);

        Assert.Equal(["PPTH", "PVBR", "PQTZ", "PWAV", "PWV2", "PCOB"], s.Keys);

        var ppth = s["PPTH"];
        var pathLength = (int)BinaryPrimitives.ReadUInt32BigEndian(ppth.AsSpan(12));
        Assert.Equal("/Contents/Blur/Parklife/Song 2.mp3", Encoding.BigEndianUnicode.GetString(ppth, 16, pathLength - 2));

        var pqtz = s["PQTZ"];
        Assert.Equal(0x18u, BinaryPrimitives.ReadUInt32BigEndian(pqtz.AsSpan(4)));
        var beats = (int)BinaryPrimitives.ReadUInt32BigEndian(pqtz.AsSpan(20));
        Assert.Equal(64, beats); // 30 s at 128 BPM from 0.1 s
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(pqtz.AsSpan(24)));
        Assert.Equal(12800, BinaryPrimitives.ReadUInt16BigEndian(pqtz.AsSpan(26)));
        Assert.Equal(143u, BinaryPrimitives.ReadUInt32BigEndian(pqtz.AsSpan(28))); // 0.1 s + the 43 ms grid offset
        Assert.Equal(2, BinaryPrimitives.ReadUInt16BigEndian(pqtz.AsSpan(32)));

        Assert.Equal(12 + 4 + 1604, s["PVBR"].Length); // 400 entries + audio length, as rekordbox writes
        Assert.Equal(400u, BinaryPrimitives.ReadUInt32BigEndian(s["PWAV"].AsSpan(12)));
        Assert.Equal(20 + 400, s["PWAV"].Length);
        Assert.Equal(20 + 100, s["PWV2"].Length);
    }

    [Fact]
    public void A_grid_moved_by_ear_is_exported_moved()
    {
        var analysis = SampleAnalysis(new TempoResult(120, 0.1, 0, 0.9));

        var moved = Sections(AnlzWriter.Dat("/Contents/x.mp3", analysis, gridShiftSeconds: 0.25))["PQTZ"];

        Assert.Equal(393u, BinaryPrimitives.ReadUInt32BigEndian(moved.AsSpan(28))); // 0.1 + 0.043 + 0.25 s
    }

    [Fact]
    public void Every_track_with_a_tempo_gets_a_beatgrid_so_quantize_works()
    {
        var dat = AnlzWriter.Dat("/Contents/x.mp3", SampleAnalysis(new TempoResult(120, 0, 0, 0.1)));

        Assert.Contains("PQTZ", Sections(dat).Keys);
    }

    [Fact]
    public void Ext_file_has_detail_waveforms()
    {
        var a = SampleAnalysis(null);
        var s = Sections(AnlzWriter.Ext("/Contents/x.mp3", a));

        Assert.Equal(["PPTH", "PWV3", "PCOB", "PCO2", "PWV5", "PWV4"], s.Keys);
        Assert.Equal(12 + 12 + 1200 * 6, s["PWV4"].Length); // 1,200 columns of 6 bytes, as rekordbox writes
        var lead = (int)Math.Round(AnlzWriter.GridOffsetSeconds * 150); // moved with the grid, so kicks sit on it
        Assert.Equal((uint)(a.Detail.Length + lead), BinaryPrimitives.ReadUInt32BigEndian(s["PWV3"].AsSpan(16)));
        Assert.Equal(0x00960000u, BinaryPrimitives.ReadUInt32BigEndian(s["PWV3"].AsSpan(20)));
        Assert.Equal(24 + a.Detail.Length + lead, s["PWV3"].Length);
        Assert.Equal(24 + 2 * (a.ColorDetail.Length + lead), s["PWV5"].Length);
    }

    [Fact]
    public void Analysis_folder_is_stable_and_looks_like_rekordbox()
    {
        var folder = AnlzWriter.FolderFor("/Contents/Blur/Parklife/Song 2.mp3");

        Assert.Matches(@"^/PIONEER/USBANLZ/P[0-9A-F]{3}/[0-9A-F]{8}$", folder);
        Assert.Equal(folder, AnlzWriter.FolderFor("/Contents/Blur/Parklife/Song 2.mp3"));
        Assert.NotEqual(folder, AnlzWriter.FolderFor("/Contents/Blur/Parklife/Girls & Boys.mp3"));
    }

    // Folders from a real rekordbox export: players work the folder out from the song's path, so it must match exactly.
    [Theory]
    [InlineData("/Contents/t.A.T.u_/Now That's What I Call Music! 54/01. t.A.T.u. - All The Things She Said.mp3", "/PIONEER/USBANLZ/P03B/00002AAD")]
    [InlineData("/Contents/Justin Timberlake/Now That's What I Call Music! 54/02. Justin Timberlake - Like I Love You.mp3", "/PIONEER/USBANLZ/P004/00009C72")]
    [InlineData("/Contents/Nelly Feat. Kelly Rowland/Now That's What I Call Music! 54/03. Nelly Feat. Kelly Rowland - Dilemma.mp3", "/PIONEER/USBANLZ/P032/0002A734")]
    [InlineData("/Contents/Richard X Vs Liberty X/Now That's What I Call Music! 54/04. Richard X Vs Liberty X - Being Nobody.mp3", "/PIONEER/USBANLZ/P079/000166AB")]
    [InlineData("/Contents/[a]pendics.shuffle/Framed And Defamed/04 B2 - In Charge (Stavöstranos Peep Mix).mp3", "/PIONEER/USBANLZ/P06D/000161C3")]
    public void Analysis_folder_matches_rekordbox(string path, string expected) =>
        Assert.Equal(expected, AnlzWriter.FolderFor(path));
}
