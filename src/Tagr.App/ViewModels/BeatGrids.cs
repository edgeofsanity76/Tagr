using Tagr.Core.Audio;
using Tagr.Core.Rekordbox;

namespace Tagr.App.ViewModels;

/// <summary>Corrections to a song's beat grid made by ear (saved in settings and used by the USB export).</summary>
public static class BeatGrids
{
    public static double Shift(string path) =>
        Edit(path) is null ? App.Settings.GridShifts.GetValueOrDefault(path.ToLowerInvariant()) : 0;

    /// <summary>The grid set by hand in the grid editor, if any.</summary>
    public static Tagr.Core.Settings.GridEdit? Edit(string path) => App.Settings.GridEdits.GetValueOrDefault(path.ToLowerInvariant());

    /// <summary>Saves a hand-set grid (it replaces the detected grid and any nudges).</summary>
    public static void Save(string path, double bpm, double firstBeatSeconds)
    {
        var key = path.ToLowerInvariant();
        App.Settings.GridEdits[key] = new Tagr.Core.Settings.GridEdit { Bpm = bpm, FirstBeatSeconds = Math.Round(firstBeatSeconds, 4) };
        App.Settings.GridShifts.Remove(key);
        App.SaveSettings();
        App.AnalysisService.Refresh(path);
        App.Player.RefreshWaveform();
    }

    /// <summary>Hand-set grids for the export, by lower-case path.</summary>
    public static IReadOnlyDictionary<string, TempoResult> EditsForExport() =>
        App.Settings.GridEdits.ToDictionary(kv => kv.Key, kv => kv.Value.ToTempo());

    /// <summary>Nudges for the export (songs with a hand-set grid have none).</summary>
    public static IReadOnlyDictionary<string, double> ShiftsForExport() =>
        App.Settings.GridShifts.Where(kv => !App.Settings.GridEdits.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);

    /// <summary>Moves the grid of these songs by <paramref name="seconds"/> (or half a beat when null).</summary>
    public static void Nudge(IEnumerable<string> paths, double? seconds)
    {
        foreach (var path in paths)
        {
            var key = path.ToLowerInvariant();
            var by = seconds ?? (App.AnalysisService.Get(path)?.Bpm is { } bpm ? 30 / bpm : 0);
            var shift = App.Settings.GridShifts.GetValueOrDefault(key) + by;
            if (Math.Abs(shift) < 0.0005) App.Settings.GridShifts.Remove(key);
            else App.Settings.GridShifts[key] = Math.Round(shift, 4);
        }
        App.SaveSettings();
        App.Player.RefreshWaveform();
    }

    /// <summary>
    /// Moves the grid by whole beats: the beats stay where they are, but which one starts the bar (the red marker on
    /// players) changes.
    /// </summary>
    public static void NudgeBeats(IEnumerable<string> paths, int beats)
    {
        foreach (var path in paths)
            if (App.AnalysisService.Get(path)?.Bpm is { } bpm) Nudge([path], beats * 60 / bpm);
    }

    public static void Reset(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            App.Settings.GridShifts.Remove(path.ToLowerInvariant());
            if (App.Settings.GridEdits.Remove(path.ToLowerInvariant())) App.AnalysisService.Refresh(path);
        }
        App.SaveSettings();
        App.Player.RefreshWaveform();
    }

    /// <summary>Beat positions (0–1 of the song) and whether each starts a bar, as the export will write them.</summary>
    public static IEnumerable<(double Fraction, bool Bar)> Ticks(AnalysisSummary a, string path)
    {
        if (a.Tempo is not { } tempo || a.DurationSeconds <= 0) yield break;
        var shifted = tempo with { FirstBeatSeconds = tempo.FirstBeatSeconds + AnlzWriter.GridOffsetSeconds + Shift(path) };
        foreach (var (seconds, beat) in TempoDetector.Grid(shifted, a.DurationSeconds))
            yield return (seconds / a.DurationSeconds, beat == 1);
    }
}
