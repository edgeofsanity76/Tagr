namespace Tagr.Core.Audio;

/// <summary>Everything a Pioneer player shows for a track: tempo and beats, and the waveforms.</summary>
public sealed record TrackAnalysis
{
    public required TimeSpan Duration { get; init; }

    /// <summary>Null when no clear beat was found (then no beatgrid is written).</summary>
    public TempoResult? Tempo { get; init; }

    /// <summary>The musical key, or null if it couldn't be worked out.</summary>
    public MusicalKey? Key { get; init; }

    /// <summary>150 entries per second: low 5 bits height (0-31), high 3 bits whiteness (more treble = whiter).</summary>
    public required byte[] Detail { get; init; }

    /// <summary>150 entries per second, colour: 3 bits each of red (bass), green (mids), blue (treble), then 5 bits height.</summary>
    public required ushort[] ColorDetail { get; init; }

    /// <summary>400 columns for the whole track, same format as <see cref="Detail"/>.</summary>
    public required byte[] Preview { get; init; }

    /// <summary>100 columns for the whole track, height 0-15.</summary>
    public required byte[] TinyPreview { get; init; }

    /// <summary>
    /// Seek index as rekordbox writes it: 400 entries evenly spaced in time (byte offsets for variable-bitrate files,
    /// all zero for constant bitrate, where the player can work positions out), then the audio length in bytes.
    /// </summary>
    public required uint[] SeekIndex { get; init; }

    /// <summary>Made with the detailed (slower, more thorough) tempo detection.</summary>
    public bool Detailed { get; init; }
}

/// <summary>
/// Decodes an MP3 once and measures, 150 times a second, the loudness and the share of bass (below about 200 Hz),
/// mids and treble (above about 2.5 kHz). Those give the waveforms; the rise in each band gives the onset curve that
/// <see cref="TempoDetector"/> uses to find the beat.
/// </summary>
public static class TrackAnalyzer
{
    public const int FramesPerSecond = 150;

    /// <param name="progress">Called now and then with how much of the song has been decoded (0 to 1).</param>
    /// <param name="detailed">
    /// Slower, more thorough tempo detection: a finer search, tried on several onset curves (all bands, bass only,
    /// mids and treble, treble only), keeping the clearest result.
    /// </param>
    /// <param name="timings">When given, filled with the seconds each stage took (decode, dsp, waveforms, tempo, detailed, key, seek).</param>
    public static TrackAnalysis Analyze(string path, CancellationToken cancellationToken = default, Action<double>? progress = null, bool detailed = false,
        IDictionary<string, double>? timings = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double decodeSeconds = 0;
        void Lap(string stage) { if (timings is null) return; timings[stage] = timings.TryGetValue(stage, out var t) ? t + clock.Elapsed.TotalSeconds : clock.Elapsed.TotalSeconds; clock.Restart(); }
        using var mp3 = Mp3Decoder.Open(path);
        var rate = mp3.SampleRate;
        var channels = mp3.Channels;
        var samplesPerFrame = rate / (double)FramesPerSecond;

        // One-pole filters split the signal into bass, mids and treble.
        var lowAlpha = OnePole(200, rate);
        var highAlpha = OnePole(2500, rate);
        double low = 0, lowForHigh = 0;

        // The key is worked out from a lighter copy of the audio (about 11 kHz is plenty for notes up to 2 kHz).

        var decimate = Math.Max(1, (int)Math.Round(rate / 11025.0));

        var chroma = new KeyDetector.ChromaAccumulator(rate / (double)decimate);

        double keySum = 0;

        var keyCount = 0;

        

        var peaks = new List<float>();
        var lows = new List<float>();
        var mids = new List<float>();
        var highs = new List<float>();
        double framePeak = 0, eLow = 0, eMid = 0, eHigh = 0, frameFill = 0;

        var buffer = new float[8192 * channels];
        int read;
        var chunks = 0;
        while (true)
        {
            var before = clock.Elapsed.TotalSeconds;
            read = mp3.Read(buffer);
            decodeSeconds += clock.Elapsed.TotalSeconds - before;
            if (read <= 0) break;
            cancellationToken.ThrowIfCancellationRequested();
            if (progress is not null && ++chunks % 16 == 0) progress(mp3.Fraction);
            for (var i = 0; i + channels - 1 < read; i += channels)
            {
                double s = 0;
                for (var c = 0; c < channels; c++) s += buffer[i + c];
                s /= channels;

                keySum += s;

                if (++keyCount == decimate) { chroma.Add((float)(keySum / decimate)); keySum = 0; keyCount = 0; }

                

                low += lowAlpha * (s - low);
                lowForHigh += highAlpha * (s - lowForHigh);
                var high = s - lowForHigh;
                var mid = lowForHigh - low;

                framePeak = Math.Max(framePeak, Math.Abs(s));
                eLow += low * low;
                eMid += mid * mid;
                eHigh += high * high;

                if (++frameFill >= samplesPerFrame)
                {
                    frameFill -= samplesPerFrame;
                    peaks.Add((float)framePeak);
                    lows.Add((float)eLow);
                    mids.Add((float)eMid);
                    highs.Add((float)eHigh);
                    framePeak = eLow = eMid = eHigh = 0;
                }
            }
        }

        Lap("decode+dsp");
        if (timings is not null) { timings["decode"] = decodeSeconds; timings["dsp"] = timings["decode+dsp"] - decodeSeconds; timings.Remove("decode+dsp"); }
        var frames = peaks.Count;
        var duration = TimeSpan.FromSeconds(frames / (double)FramesPerSecond);

        // Heights relative to the loud parts of this track (99th percentile), like rekordbox's display.
        var reference = Percentile(peaks, 0.99);
        if (reference <= 0) reference = 1;
        var detail = new byte[frames];
        var color = new ushort[frames];
        for (var f = 0; f < frames; f++)
        {
            var height = Math.Clamp((int)Math.Round(31 * peaks[f] / reference), 0, 31);
            var total = lows[f] + mids[f] + highs[f] + 1e-12;
            var whiteness = Math.Clamp((int)Math.Round(7 * Math.Sqrt(highs[f] / total) * 1.6), 0, 7);
            detail[f] = (byte)(height | (whiteness << 5));

            // Colour: each band's share, scaled so the strongest band is full brightness.
            var max = Math.Max(lows[f], Math.Max(mids[f], highs[f])) + 1e-12;
            var r = (int)Math.Round(7 * Math.Sqrt(lows[f] / max));
            var g = (int)Math.Round(7 * Math.Sqrt(mids[f] / max));
            var b = (int)Math.Round(7 * Math.Sqrt(highs[f] / max));
            color[f] = (ushort)((r << 13) | (g << 10) | (b << 7) | (height << 2));
        }

        Lap("waveforms");
        // Onset curve: how much each band's level jumps up (log scale), with the bass counting double for the beat.
        var onset = new float[frames];
        var bassOnset = new float[frames];
        for (var f = 1; f < frames; f++)
        {
            var dl = Rise(lows[f], lows[f - 1]);
            var dm = Rise(mids[f], mids[f - 1]);
            var dh = Rise(highs[f], highs[f - 1]);
            onset[f] = (float)(2 * dl + dm + dh);
            bassOnset[f] = (float)dl;
        }
        var tempo = TempoDetector.Detect(onset, FramesPerSecond, bassOnset, detailed);
        Lap("tempo");
        // The other curves only replace a result they beat, and confidence tops out at 1: a sure result can't be beaten.
        if (detailed && tempo is not { Confidence: >= 1 })
        {
            var upper = new float[frames];
            var treble = new float[frames];
            for (var f = 1; f < frames; f++)
            {
                upper[f] = (float)(Rise(mids[f], mids[f - 1]) + Rise(highs[f], highs[f - 1]));
                treble[f] = (float)Rise(highs[f], highs[f - 1]);
            }
            foreach (var curve in new[] { bassOnset, upper, treble })
                if (TempoDetector.Detect(curve, FramesPerSecond, bassOnset, detailed: true) is { } t
                    && (tempo is null || t.Confidence > tempo.Confidence))
                    tempo = t;
            Lap("detailed");
        }
        var key = KeyDetector.FromChroma(chroma.Chroma);
        var seek = Mp3FrameIndex.SeekIndex(path, 400);
        Lap("seek+key");

        return new TrackAnalysis
        {
            Duration = duration,
            Tempo = tempo,
            Key = key,
            Detail = detail,
            ColorDetail = color,
            Preview = Columns(detail, 400, 31),
            TinyPreview = Columns(detail, 100, 15),
            SeekIndex = seek,
            Detailed = detailed,
        };
    }

    /// <summary>Shrinks the detail waveform to a fixed number of columns: the tallest height and average whiteness.</summary>
    private static byte[] Columns(byte[] detail, int columns, int maxHeight)
    {
        var result = new byte[columns];
        if (detail.Length == 0) return result;
        for (var c = 0; c < columns; c++)
        {
            var from = (int)((long)c * detail.Length / columns);
            var to = Math.Max(from + 1, (int)((long)(c + 1) * detail.Length / columns));
            int height = 0, white = 0;
            for (var i = from; i < to && i < detail.Length; i++)
            {
                height = Math.Max(height, detail[i] & 31);
                white += detail[i] >> 5;
            }
            var h = (int)Math.Round(height * maxHeight / 31.0);
            result[c] = maxHeight == 15 ? (byte)h : (byte)(h | ((white / (to - from)) << 5));
        }
        return result;
    }

    private static double Rise(double now, double before) => Math.Max(0, Math.Log10(now + 1e-9) - Math.Log10(before + 1e-9));

    private static double OnePole(double cutoffHz, int rate) => 1 - Math.Exp(-2 * Math.PI * cutoffHz / rate);

    private static double Percentile(List<float> values, double p)
    {
        if (values.Count == 0) return 0;
        var sorted = values.ToArray();
        Array.Sort(sorted);
        return sorted[(int)Math.Min(sorted.Length - 1, Math.Round(p * (sorted.Length - 1)))];
    }
}

/// <summary>Reads MP3 frame headers to find where each frame starts, for the players' seek index.</summary>
public static class Mp3FrameIndex
{
    private static readonly int[] Mpeg1Layer3Bitrates = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0];
    private static readonly int[] Mpeg2Layer3Bitrates = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0];
    private static readonly int[] Mpeg1Rates = [44100, 48000, 32000, 0];

    /// <summary>Byte offsets of every MP3 frame and the samples in each, skipping an ID3v2 tag at the start.</summary>
    public static List<(long Offset, int Samples, int Rate, int Length)> Frames(string path)
    {
        var data = File.ReadAllBytes(path);
        var frames = new List<(long, int, int, int)>();
        long pos = 0;
        if (data.Length > 10 && data[0] == 'I' && data[1] == 'D' && data[2] == '3')
            pos = 10 + ((data[6] & 0x7F) << 21 | (data[7] & 0x7F) << 14 | (data[8] & 0x7F) << 7 | (data[9] & 0x7F));

        while (pos + 4 <= data.Length)
        {
            if (data[pos] != 0xFF || (data[pos + 1] & 0xE0) != 0xE0) { pos++; continue; }
            var version = (data[pos + 1] >> 3) & 3;          // 3 = MPEG-1, 2 = MPEG-2, 0 = MPEG-2.5
            var layer = (data[pos + 1] >> 1) & 3;            // 1 = Layer III
            var bitrateIndex = data[pos + 2] >> 4;
            var rateIndex = (data[pos + 2] >> 2) & 3;
            var padding = (data[pos + 2] >> 1) & 1;
            if (version == 1 || layer != 1 || bitrateIndex is 0 or 15 || rateIndex == 3) { pos++; continue; }

            var mpeg1 = version == 3;
            var rate = Mpeg1Rates[rateIndex] / (mpeg1 ? 1 : version == 2 ? 2 : 4);
            var bitrate = (mpeg1 ? Mpeg1Layer3Bitrates : Mpeg2Layer3Bitrates)[bitrateIndex] * 1000;
            var samples = mpeg1 ? 1152 : 576;
            var length = samples / 8 * bitrate / rate + padding;
            if (length < 4) { pos++; continue; }

            frames.Add((pos, samples, rate, length));
            pos += length;
        }
        return frames;
    }

    /// <summary>Every frame is the same size, give or take the one padding byte.</summary>
    private static bool IsConstantBitrate(List<(long Offset, int Samples, int Rate, int Length)> frames) =>
        frames.Max(f => f.Length) - frames.Min(f => f.Length) <= 1;

    /// <summary>
    /// <paramref name="points"/> entries evenly spaced in time, then the audio length in bytes (as rekordbox does).
    /// For constant-bitrate files rekordbox leaves the entries at zero; for variable bitrate they are byte offsets.
    /// </summary>
    public static uint[] SeekIndex(string path, int points)
    {
        var frames = Frames(path);
        var index = new uint[points + 1];
        if (frames.Count == 0) return index;
        var audioBytes = frames[^1].Offset + frames[^1].Length - frames[0].Offset;
        index[points] = (uint)Math.Min(uint.MaxValue, audioBytes);
        if (IsConstantBitrate(frames)) return index;
        var times = new double[frames.Count];
        double t = 0;
        for (var i = 0; i < frames.Count; i++) { times[i] = t; t += frames[i].Samples / (double)frames[i].Rate; }
        var f = 0;
        for (var p = 0; p < points; p++)
        {
            var target = t * p / points;
            while (f + 1 < frames.Count && times[f + 1] <= target) f++;
            index[p] = (uint)Math.Min(uint.MaxValue, frames[f].Offset);
        }
        return index;
    }
}
