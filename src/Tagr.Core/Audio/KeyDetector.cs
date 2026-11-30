namespace Tagr.Core.Audio;

/// <summary>A musical key, e.g. "Am" (A minor) or "Eb" (E flat major), with its Camelot code for harmonic mixing.</summary>
public sealed record MusicalKey(int Tonic, bool Minor, double Confidence)
{
    private static readonly string[] Major = ["C", "Db", "D", "Eb", "E", "F", "F#", "G", "Ab", "A", "Bb", "B"];
    private static readonly string[] MinorNames = ["Cm", "C#m", "Dm", "Ebm", "Em", "Fm", "F#m", "Gm", "G#m", "Am", "Bbm", "Bm"];

    // Camelot wheel numbers by tonic: major keys are "B", minor keys are "A".
    private static readonly int[] CamelotMajor = [8, 3, 10, 5, 12, 7, 2, 9, 4, 11, 6, 1];
    private static readonly int[] CamelotMinor = [5, 12, 7, 2, 9, 4, 11, 6, 1, 8, 3, 10];

    public string Name => Minor ? MinorNames[Tonic] : Major[Tonic];

    public string Camelot => Minor ? $"{CamelotMinor[Tonic]}A" : $"{CamelotMajor[Tonic]}B";

    public override string ToString() => Name;
}

/// <summary>
/// Estimates the key from how strong each of the 12 notes is over the whole song (a chromagram), compared with the
/// Krumhansl-Kessler major and minor key profiles: the best-correlated of the 24 keys wins.
/// </summary>
public static class KeyDetector
{
    private static readonly double[] MajorProfile = [6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88];
    private static readonly double[] MinorProfile = [6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17];

    /// <summary>Picks the key that best fits a 12-note chroma vector (index 0 = C).</summary>
    public static MusicalKey? FromChroma(double[] chroma)
    {
        if (chroma.Length != 12 || chroma.Sum() <= 0) return null;
        var scores = new List<(int Tonic, bool Minor, double Score)>();
        for (var tonic = 0; tonic < 12; tonic++)
        {
            scores.Add((tonic, false, Correlate(chroma, MajorProfile, tonic)));
            scores.Add((tonic, true, Correlate(chroma, MinorProfile, tonic)));
        }
        var ordered = scores.OrderByDescending(s => s.Score).ToList();
        var best = ordered[0];
        return new MusicalKey(best.Tonic, best.Minor, Math.Round(best.Score - ordered[1].Score, 3));
    }

    /// <summary>Builds a chroma vector from mono audio (any rate): FFT frames, each bin from 55 Hz to 2 kHz added to its note.</summary>
    public sealed class ChromaAccumulator(double sampleRate)
    {
        private const int Size = 8192;
        private const int Hop = 4096;
        private readonly float[] _buffer = new float[Size];
        private readonly double[] _window = Enumerable.Range(0, Size).Select(i => 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Size - 1))).ToArray();
        private readonly int[] _binNote = BinNotes(sampleRate);
        private int _filled;

        public double[] Chroma { get; } = new double[12];

        public void Add(float sample)
        {
            _buffer[_filled++] = sample;
            if (_filled < Size) return;
            Analyse();
            Array.Copy(_buffer, Hop, _buffer, 0, Size - Hop);
            _filled = Size - Hop;
        }

        private void Analyse()
        {
            var re = new double[Size];
            var im = new double[Size];
            for (var i = 0; i < Size; i++) re[i] = _buffer[i] * _window[i];
            Fft(re, im);
            var frame = new double[12];
            for (var b = 1; b < Size / 2; b++)
            {
                var note = _binNote[b];
                if (note < 0) continue;
                frame[note] += Math.Sqrt(re[b] * re[b] + im[b] * im[b]);
            }
            // Normalise each frame so loud passages don't dominate, then add it up.
            var total = frame.Sum();
            if (total <= 1e-9) return;
            for (var n = 0; n < 12; n++) Chroma[n] += frame[n] / total;
        }

        private static int[] BinNotes(double rate)
        {
            var notes = new int[Size / 2];
            for (var b = 0; b < notes.Length; b++)
            {
                var f = b * rate / Size;
                if (f < 55 || f > 2000) { notes[b] = -1; continue; }
                var midi = 69 + 12 * Math.Log2(f / 440);
                notes[b] = ((int)Math.Round(midi) % 12 + 12) % 12;
            }
            return notes;
        }
    }

    private static double Correlate(double[] chroma, double[] profile, int tonic)
    {
        double meanC = chroma.Average(), meanP = profile.Average(), num = 0, dc = 0, dp = 0;
        for (var i = 0; i < 12; i++)
        {
            var c = chroma[(i + tonic) % 12] - meanC;
            var p = profile[i] - meanP;
            num += c * p;
            dc += c * c;
            dp += p * p;
        }
        return num / Math.Sqrt(dc * dp + 1e-12);
    }

    /// <summary>In-place radix-2 FFT (length must be a power of two).</summary>
    internal static void Fft(double[] re, double[] im)
    {
        var n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (var len = 2; len <= n; len <<= 1)
        {
            var angle = -2 * Math.PI / len;
            double wr = Math.Cos(angle), wi = Math.Sin(angle);
            for (var i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (var k = 0; k < len / 2; k++)
                {
                    var a = i + k;
                    var b = a + len / 2;
                    var tr = re[b] * cr - im[b] * ci;
                    var ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                    var next = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr;
                    cr = next;
                }
            }
        }
    }
}
