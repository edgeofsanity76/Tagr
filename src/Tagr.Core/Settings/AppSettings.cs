using Tagr.Core.Models;
using Tagr.Core.Providers;

namespace Tagr.Core.Settings;

public enum AnalysisPriority { Low, Normal, High }

public sealed class AppSettings
{
    public string ProviderId { get; set; } = ProviderRegistry.DefaultProviderId;

    public WriteMode WriteMode { get; set; } = WriteMode.Overwrite;

    /// <summary>Write confident matches as soon as the lookup finishes, without Apply.</summary>
    public bool AutoUpdate { get; set; }

    /// <summary>Use the slower, more thorough tempo detection for every analysis.</summary>
    public bool DetailedAnalysis { get; set; } = true;

    /// <summary>Analyze a song when it is played and has no waveform yet.</summary>
    public bool AnalyzeWhenPlayed { get; set; } = true;

    /// <summary>Beat-grid corrections made by ear, in seconds, by lower-case file path.</summary>
    public Dictionary<string, double> GridShifts { get; set; } = [];

    /// <summary>Beat grids set by hand in the grid editor, by lower-case file path (they replace the detected grid).</summary>
    public Dictionary<string, GridEdit> GridEdits { get; set; } = [];

    /// <summary>When scanning or looking up: "Ask", "Always" (also analyse) or "Never".</summary>
    public string AnalyseWhenScanning { get; set; } = "Ask";

    /// <summary>Library columns shown, by key (empty = the defaults).</summary>
    public List<string> LibraryColumns { get; set; } = [];

    /// <summary>Browse categories the player shows for a Tagr USB export, in order (empty = rekordbox's defaults).</summary>
    public List<string> PlayerCategories { get; set; } = [];

    /// <summary>Sort options the player offers, in order (empty = rekordbox's defaults).</summary>
    public List<string> PlayerSorts { get; set; } = [];

    /// <summary>The library's last filters.</summary>
    public Dictionary<string, string> LibraryFilter { get; set; } = [];

    /// <summary>How many files are read or matched at the same time.</summary>
    public int MaxParallelism { get; set; } = Math.Clamp(Environment.ProcessorCount, 2, 16);

    /// <summary>The music folders that make up the library.</summary>
    public List<string> LibraryFolders { get; set; } = [];

    /// <summary>The library folder last chosen on Match &amp; update, or null for all folders.</summary>
    public string? MatchFolder { get; set; }

    /// <summary>The playlist file last chosen on Match &amp; update instead of a folder, if any.</summary>
    public string? MatchPlaylistFile { get; set; }

    /// <summary>Playlist files opened on Match &amp; update, most recent first (up to 5).</summary>
    public List<string> RecentPlaylistFiles { get; set; } = [];

    /// <summary>Look up only tracks with missing tags. Off by default so every track is checked.</summary>
    public bool LookupOnlyIncomplete { get; set; }
    
    /// <summary>How hard background analysis works: fewer threads at lower priority keeps the PC responsive.</summary>
    public AnalysisPriority AnalysisPriority { get; set; } = AnalysisPriority.Low;
}

/// <summary>
/// A beat grid set by hand: the tempo and the time of a bar's first beat, on the same timeline as the analysis
/// (the export moves it by the same amount as a detected grid).
/// </summary>
public sealed class GridEdit
{
    public double Bpm { get; set; }
    public double FirstBeatSeconds { get; set; }

    public Audio.TempoResult ToTempo() => new(Bpm, FirstBeatSeconds, 0, 1);
}
