using System.Text;

namespace Tagr.Core.Playlists;

/// <summary>Reads the song paths from M3U / M3U8 playlists (as saved by Tagr, players and most DJ software).</summary>
public static class PlaylistReader
{
    /// <summary>Paths in playlist order. Relative paths are resolved against the playlist's folder; file:// URLs are converted.</summary>
    public static IReadOnlyList<string> ReadM3u(string playlistPath)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(playlistPath)) ?? "";
        return ParseM3u(ReadText(playlistPath), folder);
    }

    public static IReadOnlyList<string> ParseM3u(string text, string baseFolder)
    {
        var paths = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0 || line.StartsWith('#')) continue;
            try
            {
                if (line.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                    line = new Uri(line.Replace("file://localhost/", "file:///", StringComparison.OrdinalIgnoreCase)).LocalPath;
                else if (line.Contains("://", StringComparison.Ordinal))
                    continue; // a stream URL, not a file
                paths.Add(Path.GetFullPath(Path.IsPathRooted(line) ? line : Path.Combine(baseFolder, line)));
            }
            catch (Exception ex) when (ex is UriFormatException or ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Skip lines that aren't usable paths.
            }
        }
        return paths;
    }

    /// <summary>.m3u8 is UTF-8; old .m3u files are often in the Windows code page, so fall back to Latin-1 if UTF-8 doesn't fit.</summary>
    private static string ReadText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }
}
