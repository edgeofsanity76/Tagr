using System.Text.RegularExpressions;
using Tagr.Core.Models;

namespace Tagr.Core.Scanning;

/// <summary>
/// Guesses artist, title and track number from file names such as
/// "01 - Artist - Title.mp3", "Artist - Title.mp3" or "03. Title.mp3".
/// </summary>
public static partial class FileNameParser
{
    // A leading track number needs a separator ("1.", "01 -", "7_", "2)") or zero padding ("01 Title"),
    // so names like "50 Cent - In Da Club" are not mistaken for track 50.
    [GeneratedRegex(@"^(?:(?<track>\d{1,3})\s*[-._)]\s*|(?<track>0\d{1,2})\s+)(?<rest>.+)$")]
    private static partial Regex LeadingTrack();

    [GeneratedRegex(@"\s+-\s+|\s+–\s+|\s+—\s+")]
    private static partial Regex Separator();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpace();

    public static ParsedName Parse(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        name = MultiSpace().Replace(name.Replace('_', ' '), " ").Trim();

        uint? track = null;
        var m = LeadingTrack().Match(name);
        if (m.Success && uint.TryParse(m.Groups["track"].Value, out var t))
        {
            track = t;
            name = m.Groups["rest"].Value.Trim();
        }

        var parts = Separator().Split(name).Select(p => p.Trim()).Where(p => p.Length > 0).ToList();

        if (parts.Count == 0)
            return new ParsedName(null, Path.GetFileNameWithoutExtension(path), track);

        if (parts.Count == 1)
            return new ParsedName(null, parts[0], track);

        // "Artist - 03 - Title"
        if (parts.Count >= 3 && uint.TryParse(parts[1], out var midTrack) && parts[1].Length <= 3)
        {
            track ??= midTrack;
            return new ParsedName(parts[0], string.Join(" - ", parts.Skip(2)), track);
        }

        return new ParsedName(parts[0], string.Join(" - ", parts.Skip(1)), track);
    }
}
