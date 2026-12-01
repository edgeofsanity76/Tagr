using System.Reflection;

namespace Tagr.App;

/// <summary>Tagr's name and version (the version comes from the build: a release tag, or the base version plus "-dev").</summary>
public static class AppInfo
{
    public const string Name = "Tagr";

    public const string Description = "Tidies the tags of an MP3 library, analyzes beats and waveforms, builds playlists and exports them to USB sticks for DJ players.";

    public const string ProjectUrl = "https://github.com/edgeofsanity76/Tagr";

    /// <summary>"0.9.0", "1.2.0", or "0.9.0-dev+1a2b3c4" for a local build.</summary>
    public static string Version { get; } = ReadVersion();

    public static string Title => $"{Name} {Version}";

    /// <summary>The icon file next to the program, for windows and the About page.</summary>
    public static string IconPath { get; } = Path.Combine(AppContext.BaseDirectory, "Assets", "Tagr.ico");

    private static string ReadVersion()
    {
        var info = typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                   ?? typeof(AppInfo).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        // The build adds the full commit hash after "+": keep the first 7 characters, like git does.
        var plus = info.IndexOf('+');
        if (plus < 0) return info;
        var hash = info[(plus + 1)..];
        return info[..plus].Contains("-dev") ? $"{info[..plus]}+{hash[..Math.Min(7, hash.Length)]}" : info[..plus];
    }
}
