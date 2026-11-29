using Tagr.Core.Models;
using Tagr.Core.Providers;

namespace Tagr.Core.Settings;

public sealed class AppSettings
{
    public string ProviderId { get; set; } = ProviderRegistry.DefaultProviderId;

    public WriteMode WriteMode { get; set; } = WriteMode.FillIn;

    /// <summary>How many files are read or matched at the same time.</summary>
    public int MaxParallelism { get; set; } = Math.Clamp(Environment.ProcessorCount, 2, 16);

    /// <summary>The music folders that make up the library.</summary>
    public List<string> LibraryFolders { get; set; } = [];

    /// <summary>The library folder last chosen on Match &amp; update, or null for all folders.</summary>
    public string? MatchFolder { get; set; }

    /// <summary>Look up only tracks with missing tags. Off by default so every track is checked.</summary>
    public bool LookupOnlyIncomplete { get; set; }
}
