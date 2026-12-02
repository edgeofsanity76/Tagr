using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Tagr.Core.Playlists;

/// <summary>Saves playlists as extended M3U (any player) or Rekordbox XML (import into Rekordbox).</summary>
public static class PlaylistWriter
{
    /// <summary>The comment line holding a smart playlist's settings.</summary>
    public const string SettingsPrefix = "#TAGR-SETTINGS:";

    /// <summary>Extended M3U with each song's length and "Artist - Title". Paths are absolute so the file works anywhere on this PC.</summary>
    /// <param name="settings">How a smart playlist was made (one line of JSON), kept as a comment that players ignore.</param>
    public static string ToM3u(IEnumerable<RankedTrack> tracks, string? description = null, string? settings = null)
    {
        var sb = new StringBuilder("#EXTM3U\r\n");
        if (!string.IsNullOrWhiteSpace(description))
            sb.Append("#DESCRIPTION:").Append(description.Trim().Replace("\r", "").Replace("\n", "\\n")).Append("\r\n");
        if (!string.IsNullOrWhiteSpace(settings))
            sb.Append(SettingsPrefix).Append(settings.Replace("\r", "").Replace("\n", " ")).Append("\r\n");
        foreach (var t in tracks)
        {
            sb.Append(CultureInfo.InvariantCulture, $"#EXTINF:{(int)Math.Round(t.Duration.TotalSeconds)},{t.Artist} - {t.Title}\r\n");
            sb.Append(t.Track.Path).Append("\r\n");
        }
        return sb.ToString();
    }

    /// <summary>
    /// Rekordbox's DJ_PLAYLISTS format: a COLLECTION of the tracks and a PLAYLISTS tree with one playlist.
    /// Import it in Rekordbox from the rekordbox xml view (Preferences, Advanced, Database, Imported Library).
    /// </summary>
    public static string ToRekordboxXml(string playlistName, IReadOnlyList<RankedTrack> tracks) =>
        ToRekordboxXml([(playlistName, tracks)]);

    /// <summary>Several playlists in one file; a song in more than one of them is in the collection once.</summary>
    public static string ToRekordboxXml(IReadOnlyList<(string Name, IReadOnlyList<RankedTrack> Tracks)> playlists)
    {
        var collection = new XElement("COLLECTION");
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var nodes = new List<XElement>();
        foreach (var (playlistName, tracks) in playlists)
        {
            var playlist = new XElement("NODE",
                new XAttribute("Name", playlistName), new XAttribute("Type", "1"),
                new XAttribute("KeyType", "0"), new XAttribute("Entries", tracks.Count));
            nodes.Add(playlist);
            foreach (var t in tracks)
            {
                if (!ids.TryGetValue(t.Track.Path, out var id))
                {
                    id = ids[t.Track.Path] = (ids.Count + 1).ToString(CultureInfo.InvariantCulture);
                    collection.Add(Track(t, id));
                }
                playlist.Add(new XElement("TRACK", new XAttribute("Key", id)));
            }
        }
        collection.Add(new XAttribute("Entries", ids.Count));

        var doc = new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XElement("DJ_PLAYLISTS", new XAttribute("Version", "1.0.0"),
                new XElement("PRODUCT", new XAttribute("Name", "Tagr"), new XAttribute("Version", "1.0"), new XAttribute("Company", "")),
                collection,
                new XElement("PLAYLISTS",
                    new XElement("NODE", new XAttribute("Type", "0"), new XAttribute("Name", "ROOT"), new XAttribute("Count", nodes.Count.ToString(CultureInfo.InvariantCulture)),
                        nodes))));

        var sb = new StringBuilder();
        using (var writer = new Utf8StringWriter(sb)) doc.Save(writer);
        return sb.ToString();
    }

    private static XElement Track(RankedTrack t, string id)
    {
        var tags = t.Track.Current;
        return new XElement("TRACK",
                new XAttribute("TrackID", id),
                new XAttribute("Name", t.Title),
                new XAttribute("Artist", t.Artist),
                new XAttribute("Album", tags.Album ?? ""),
                new XAttribute("Genre", tags.Genre ?? ""),
                new XAttribute("Kind", "MP3 File"),
                new XAttribute("TotalTime", ((int)Math.Round(t.Duration.TotalSeconds)).ToString(CultureInfo.InvariantCulture)),
                new XAttribute("Year", tags.Year?.ToString(CultureInfo.InvariantCulture) ?? ""),
                new XAttribute("Location", ToLocation(t.Track.Path)));
    }

    /// <summary>For example D:\Music\A B.mp3 becomes file://localhost/D:/Music/A%20B.mp3.</summary>
    public static string ToLocation(string path)
    {
        var segments = path.Replace('\\', '/').Split('/');
        var encoded = segments.Select((s, i) => i == 0 && s.EndsWith(':') ? s : Uri.EscapeDataString(s));
        return "file://localhost/" + string.Join("/", encoded);
    }

    private sealed class Utf8StringWriter(StringBuilder sb) : StringWriter(sb, CultureInfo.InvariantCulture)
    {
        public override Encoding Encoding => new UTF8Encoding(false);
    }
}
