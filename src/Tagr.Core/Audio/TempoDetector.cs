namespace Tagr.Core.Audio;

/// <summary>The detected tempo and where the beats fall.</summary>
/// <param name="Bpm">Beats per minute.</param>
/// <param name="FirstBeatSeconds">Time of the first beat (the grid continues at a constant tempo from here).</param>
/// <param name="DownbeatOffset">Which of the first four beats starts a bar (0-3).</param>
/// <param name="Confidence">0 to 1. Below <see cref="TempoDetector.MinConfidence"/> no beatgrid should be written.</param>
public sealed record TempoResult(double Bpm, double FirstBeatSeconds, int DownbeatOffset, double Confidence)
{
    public bool IsConfident => Confidence >= TempoDetector.MinConfidence;

    /// <summary>Good enough for a beatgrid on the player, though the tempo may be shown as approximate.</summary>
    public bool IsUsable => Confidence >= TempoDetector.MinUsableConfidence;

    /// <summary>How clearly the chosen tempo beats its 4/3, 3/4, 3/2 and 2/3 rivals (1 = tied).</summary>
    public double Margin { get; init; }

    /// <summary>How well double the tempo fits, relative to the chosen tempo (without the tempo preference).</summary>
    public double DoubleFit { get; init; }

    /// <summary>On-beat versus off-beat onset contrast (0.5 = none, 1 = only on the beat).</summary>
    public double Contrast { get; init; }

    /// <summary>How much more bass the chosen bar position has than the next best of the four (1 = tied).</summary>
    public double DownbeatMargin { get; init; }

    /// <summary>The bass strength of each of the four bar positions (relative to the chosen one), for checking.</summary>
    public double[] BarStrengths { get; init; } = [];

    /// <summary>The bar position (0-3) of the first strong bass hit after the intro, or -1 if none was found.</summary>
    public int FirstKickOffset { get; init; } = -1;

    /// <summary>
    /// The tempo is sure and the downbeat was obvious (one bar position clearly has the most bass, or the drums come in
    /// clearly on a beat), so bar 1 was set on it. False leaves the bar position as a best guess.
    /// </summary>
    public bool DownbeatAligned { get; init; }
}

/// <summary>
/// Finds a constant tempo and beat positions from an onset curve (how sharply the sound rises at each moment),
/// sampled at a fixed rate. Autocorrelation finds the beat period, a comb over the whole track refines the tempo to
/// 0.01 BPM and finds the phase, and the strongest bass position in each group of four beats is taken as the downbeat.
/// </summary>
public static class TempoDetector
{
    public const double MinBpm = 70, MaxBpm = 180;

    /// <summary>How many of the best peaks of the 0.01-BPM search the detailed search looks at more finely.</summary>
    internal static int RefinePeaks { get; set; } = 16;

    /// <summary>Below this the beat is too unclear to trust, and no grid is written (equals a rival margin of 1.25).</summary>
    public const double MinConfidence = 0.5;

    /// <summary>Below <see cref="MinConfidence"/> but still the best estimate: good enough for a beatgrid.</summary>
    public const double MinUsableConfidence = 0.25;

    /// <summary>
    /// The strongest bar position must have this much more bass than the next to count as the obvious downbeat. Checked
    /// against rekordbox's bars on 5 songs: the 3 with a margin of 1.26 or more matched; at 1.07 it was a beat out
    /// (and the first kick was right).
    /// </summary>
    public const double ClearDownbeatMargin = 1.2;

    /// <param name="detailed">Slower: searches the tempo in finer steps.</param>
    public static TempoResult? Detect(float[] onset, double rate, float[]? bass = null, bool detailed = false)
    {
        var n = onset.Length;
        if (n < rate * 10) return null; // under ten seconds: not enough to go on

        var env = Normalize(onset, rate);
        var bassEnv = bass is null ? env : Normalize(bass, rate);

        // 1. Autocorrelation up to eight beats at the slowest tempo. A real beat period lines up with the bar: the
        //    music also repeats at 2, 4 and 8 beats. Syncopated rhythms (afrobeat, dancehall) repeat every 3/4 of a
        //    beat as well, but that period doesn't line up with the bar, so this meter check rules it out.
        var minLag = rate * 60 / MaxBpm;
        var maxLag = rate * 60 / MinBpm;
        var longest = Math.Min(n - 1, (int)Math.Ceiling(maxLag * 8) + 2);
        var ac = new double[longest + 1];
        for (var lag = 1; lag <= longest; lag++)
        {
            double sum = 0;
            for (var t = 0; t + lag < n; t++) sum += env[t] * env[t + lag];
            ac[lag] = sum / (n - lag);
        }
        double Ac(double lag) => lag >= longest ? 0 : Sample(ac, lag);

        double Meter(double lag) => Ac(lag) + Ac(2 * lag) + 0.8 * Ac(4 * lag) + 0.6 * Ac(8 * lag);
        double Prior(double bpm) => Math.Exp(-0.5 * Math.Pow(Math.Log2(bpm / 115) / 1.0, 2));

        double bestLag = minLag, bestScore = double.MinValue;
        for (var lag = minLag; lag <= maxLag; lag += detailed ? 0.05 : 0.25)
        {
            var score = Meter(lag) * Prior(rate * 60 / lag);
            if (score > bestScore) { bestScore = score; bestLag = lag; }
        }

        // How clearly it beats the rhythmic look-alikes (a beat and a half, three quarters of a beat...).
        var rivals = new[] { 4 / 3.0, 3 / 4.0, 3 / 2.0, 2 / 3.0 }
            .Select(r => bestLag / r)
            .Where(l => l >= minLag && l <= maxLag)
            .Select(l => Meter(l) * Prior(rate * 60 / l))
            .DefaultIfEmpty(0)
            .Max();
        var margin = bestScore / (rivals + 1e-12);
        var doubleFit = bestLag / 2 >= minLag ? Meter(bestLag / 2) / (Meter(bestLag) + 1e-12) : 0;
        var coarseBpm = rate * 60 / bestLag;

        // 2. Refine tempo and phase with a comb across the whole track (handles tempos between whole frames).
        double bestBpm = coarseBpm, bestPhase = 0, bestComb = double.MinValue;
        var steps = new List<(double Bpm, double Comb)>();
        for (var bpm = coarseBpm * 0.97; bpm <= coarseBpm * 1.03; bpm += 0.01)
        {
            var (phase, comb) = BestPhase(env, rate, bpm);
            steps.Add((bpm, comb));
            if (comb > bestComb) { bestComb = comb; bestBpm = bpm; bestPhase = phase; }
        }
        if (detailed)
        {
            // Finer steps (0.002 BPM), but only around the best peaks of the 0.01 search rather than across the whole
            // range: the same answer in a fifth of the time.
            var peaks = Enumerable.Range(0, steps.Count)
                .Where(i => (i == 0 || steps[i].Comb >= steps[i - 1].Comb) && (i == steps.Count - 1 || steps[i].Comb >= steps[i + 1].Comb))
                .OrderByDescending(i => steps[i].Comb).Take(RefinePeaks);
            foreach (var i in peaks)
                for (var bpm = steps[i].Bpm - 0.01; bpm <= steps[i].Bpm + 0.01 + 1e-9; bpm += 0.002)
                {
                    var (phase, comb) = BestPhase(env, rate, bpm);
                    if (comb > bestComb) { bestComb = comb; bestBpm = bpm; bestPhase = phase; }
                }
        }

        // Songs are usually made at a whole-number tempo; use it if it fits the music just as well.
        var rounded = Math.Round(bestBpm);
        var (roundedPhase, roundedComb) = BestPhase(env, rate, rounded);
        if (Math.Abs(rounded - bestBpm) < 0.15 && roundedComb >= bestComb * 0.995)
        {
            bestBpm = rounded;
            bestPhase = roundedPhase;
            bestComb = roundedComb;
        }
        if (bestBpm < MinBpm - 1 || bestBpm > MaxBpm + 1) return null;

        // 2b. The comb can lock on to the off-beat (hi-hats and snares between the kicks). The kick drum marks the beat,
        //     so if the bass hits land half a beat later, move the grid there.
        if (bass is not null)
        {
            var beat = rate * 60 / bestBpm;
            double BassAt(double phase)
            {
                double sum = 0;
                for (var t = phase; t < n - 1; t += beat) sum += Sample(bassEnv, t);
                return sum;
            }
            var half = bestPhase + beat / 2 >= beat ? bestPhase - beat / 2 : bestPhase + beat / 2;
            if (BassAt(half) > BassAt(bestPhase) * 1.15) bestPhase = half;
        }

        // 3. Confidence: how much stronger the onsets are on the beats than off them (half-way between beats).
        var period = rate * 60 / bestBpm;
        double on = 0, off = 0;
        var count = 0;
        for (var k = 0; bestPhase + k * period < n - 1; k++)
        {
            on += Sample(env, bestPhase + k * period);
            off += Sample(env, bestPhase + (k + 0.5) * period);
            count++;
        }
        on /= Math.Max(1, count);
        off /= Math.Max(1, count);
        var contrast = on / (on + off + 1e-9);            // 0.5 = no beat, 1 = beats only

        // Confidence comes from how clearly this tempo beats its rhythmic look-alikes. Checked against 27 songs with
        // known tempos: every result with a margin of 1.25 or more was exactly right, while half-tempo picks of fast
        // songs and 2/3 mistakes all sat between 1.1 and 1.2. With no real beat (contrast near 0.5) nothing is trusted.
        var confidence = contrast < 0.52 ? 0 : Math.Clamp((margin - 1.0) / 0.5, 0, 1);

        // 4. Downbeat: the bar position with the most bass.
        var bars = new double[4];
        for (var k = 0; bestPhase + k * period < n - 1; k++) bars[k % 4] += Sample(bassEnv, bestPhase + k * period);
        var downbeat = Array.IndexOf(bars, bars.Max());
        var ordered = bars.OrderByDescending(b => b).ToArray();

        // The first strong bass hit on a beat (where the drums come in after an intro or silence).
        var beatBass = new List<double>();
        for (var k = 0; bestPhase + k * period < n - 1; k++) beatBass.Add(Sample(bassEnv, bestPhase + k * period));
        var firstKick = -1;
        if (beatBass.Count > 8)
        {
            var strong = 0.5 * beatBass.OrderBy(b => b).ElementAt((int)(beatBass.Count * 0.75));
            firstKick = beatBass.FindIndex(b => b >= strong);
        }
        var downbeatMargin = ordered[0] / (ordered[1] + 1e-9);

        // Auto-align bar 1 only when the tempo is sure: on the bar position with clearly the most bass, otherwise where
        // the drums first come in. When the tempo isn't sure, the bar position stays a best guess (the most bass).
        var aligned = false;
        if (confidence >= MinConfidence)
        {
            if (downbeatMargin >= ClearDownbeatMargin) aligned = true;
            else if (firstKick >= 0) { downbeat = firstKick % 4; aligned = true; }
        }

        return new TempoResult(Math.Round(bestBpm, 2), bestPhase / rate, downbeat, Math.Round(confidence, 3))
        {
            Margin = Math.Round(margin, 3),
            DoubleFit = Math.Round(doubleFit, 3),
            Contrast = Math.Round(contrast, 3),
            DownbeatMargin = Math.Round(downbeatMargin, 3),
            FirstKickOffset = firstKick < 0 ? -1 : firstKick % 4,
            DownbeatAligned = aligned,
            BarStrengths = bars.Select(b => Math.Round(b / (bars.Max() + 1e-9), 3)).ToArray(),
        };
    }

    /// <summary>Beat times (seconds) and their position in the bar (1-4) for a constant-tempo grid.</summary>
    public static IEnumerable<(double Seconds, int BeatInBar)> Grid(TempoResult tempo, double durationSeconds)
    {
        var period = 60 / tempo.Bpm;
        // Start from the earliest beat at or after zero, keeping bar positions aligned with the detected downbeat.
        var first = tempo.FirstBeatSeconds;
        var index = 0;
        while (first - period >= 0) { first -= period; index--; }
        for (var t = first; t < durationSeconds; t += period, index++)
            yield return (t, ((index - tempo.DownbeatOffset) % 4 + 4) % 4 + 1);
    }

    private static (double Phase, double Score) BestPhase(float[] env, double rate, double bpm)
    {
        var period = rate * 60 / bpm;
        double best = double.MinValue, bestPhase = 0;
        for (var phase = 0.0; phase < period; phase += 0.5)
        {
            double sum = 0;
            var count = 0;
            for (var t = phase; t < env.Length - 1; t += period) { sum += Sample(env, t); count++; }
            var score = sum / Math.Max(1, count);
            if (score > best) { best = score; bestPhase = phase; }
        }
        return (bestPhase, best);
    }

    private static double Sample(double[] values, double t)
    {
        var i = (int)t;
        if (i < 0 || i + 1 >= values.Length) return 0;
        var f = t - i;
        return values[i] * (1 - f) + values[i + 1] * f;
    }

    private static double Sample(float[] env, double t)
    {
        var i = (int)t;
        if (i < 0 || i + 1 >= env.Length) return 0;
        var f = t - i;
        return env[i] * (1 - f) + env[i + 1] * f;
    }

    /// <summary>Removes the slow-moving level (about one second) so only the peaks above it count.</summary>
    private static float[] Normalize(float[] x, double rate)
    {
        var window = Math.Max(1, (int)rate);
        var result = new float[x.Length];
        double sum = 0;
        var q = new Queue<float>();
        for (var i = 0; i < x.Length; i++)
        {
            q.Enqueue(x[i]);
            sum += x[i];
            if (q.Count > window) sum -= q.Dequeue();
            result[i] = (float)Math.Max(0, x[i] - sum / q.Count);
        }
        return result;
    }
}
