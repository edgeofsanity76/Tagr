using System.Text;
using Tagr.Core.Matching;
using Tagr.Core.Models;

namespace Tagr.Core.Playlists;

/// <summary>A playlist saved in Tagr's own folder.</summary>
public sealed record SavedPlaylist(string Name, string Path, DateTime Modified, int Songs, TimeSpan Length = default, string Description = "")
{
    /// <summary>For example "42 tracks · 2h 51m".</summary>
    public string Summary
    {
        get
        {
            var tracks = Songs == 1 ? "1 track" : $"{Songs:N0} tracks";
            if (Length <= TimeSpan.Zero) return tracks;
            var time = Length.TotalHours >= 1 ? $"{(int)Length.TotalHours}h {Length.Minutes:00}m" : $"{Length.Minutes}m";
            return $"{tracks} · {time}";
        }
    }
}

/// <summary>
/// Keeps playlists as UTF-8 M3U files in %LocalAppData%\Tagr\playlists, so they can be reopened, renamed, deleted,
/// combined, and also used by any other player.
/// </summary>
public sealed class PlaylistStore(string? folder = null)
{
    public string Folder { get; } = folder ?? System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tagr", "playlists");

    public IReadOnlyList<SavedPlaylist> List()
    {
        if (!Directory.Exists(Folder)) return [];
        return Directory.EnumerateFiles(Folder, "*.m3u8")
            .Select(Read)
            .OrderByDescending(p => p.Modified)
            .ToList();
    }

    /// <summary>Saves (or replaces) a playlist under <paramref name="name"/>. Returns the file path.</summary>
    /// <param name="settings">A smart playlist's settings; when null, settings already saved with the playlist are kept.</param>
    public string Save(string name, IEnumerable<RankedTrack> tracks, string? description = null, string? settings = null)
    {
        Directory.CreateDirectory(Folder);
        var path = PathFor(name);
        settings ??= ReadSettings(path);
        File.WriteAllText(path, PlaylistWriter.ToM3u(tracks, description, settings), new UTF8Encoding(false));
        return path;
    }

    /// <summary>The smart-playlist settings saved with a playlist file, or null if it has none.</summary>
    public static string? ReadSettings(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var line = File.ReadLines(path).Take(4).FirstOrDefault(l => l.StartsWith(PlaylistWriter.SettingsPrefix, StringComparison.Ordinal));
            return line?[PlaylistWriter.SettingsPrefix.Length..];
        }
        catch (IOException) { return null; }
    }

    /// <summary>The description saved with a playlist file ("" if none).</summary>
    public static string ReadDescription(string path)
    {
        try
        {
            var line = File.ReadLines(path).Take(3).FirstOrDefault(l => l.StartsWith("#DESCRIPTION:", StringComparison.Ordinal));
            return line is null ? "" : line["#DESCRIPTION:".Length..].Replace("\\n", "\n");
        }
        catch (IOException) { return ""; }
    }

    public bool Exists(string name) => File.Exists(PathFor(name));

    public void Rename(string oldName, string newName)
    {
        if (string.Equals(SafeName(oldName), SafeName(newName), StringComparison.Ordinal)) return;
        File.Move(PathFor(oldName), PathFor(newName), overwrite: false);
    }

    public void Delete(string name)
    {
        var path = PathFor(name);
        if (File.Exists(path)) File.Delete(path);
    }

    public string PathFor(string name) => System.IO.Path.Combine(Folder, SafeName(name) + ".m3u8");

    /// <summary>A name usable as a file name (invalid characters become "_").</summary>
    public static string SafeName(string name)
    {
        var cleaned = new string((name ?? "").Trim().Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim('.', ' ');
        return cleaned.Length == 0 ? "Playlist" : cleaned;
    }

    /// <summary>Name, number of songs, total time (from the #EXTINF lengths) and description of a playlist file.</summary>
    private static SavedPlaylist Read(string path)
    {
        int songs = 0, seconds = 0;
        var description = "";
        try
        {
            foreach (var line in File.ReadLines(path))
            {
                if (line.StartsWith("#EXTINF:", StringComparison.Ordinal))
                {
                    var comma = line.IndexOf(',');
                    if (int.TryParse(line.AsSpan(8, (comma < 0 ? line.Length : comma) - 8), out var s) && s > 0) seconds += s;
                }
                else if (line.StartsWith("#DESCRIPTION:", StringComparison.Ordinal))
                    description = line["#DESCRIPTION:".Length..].Replace("\\n", "\n");
                else if (line.Length > 0 && !line.StartsWith('#'))
                    songs++;
            }
        }
        catch (IOException)
        {
        }
        return new SavedPlaylist(System.IO.Path.GetFileNameWithoutExtension(path), path, File.GetLastWriteTime(path), songs,
            TimeSpan.FromSeconds(seconds), description);
    }
}

/// <summary>Turns playlist files into tracks and combines playlists.</summary>
public static class PlaylistTracks
{
    /// <summary>
    /// The songs at <paramref name="paths"/>, in order: library tracks where known, otherwise read from disk.
    /// Missing files are skipped.
    /// </summary>
    public static List<TrackFile> Resolve(IEnumerable<string> paths, IReadOnlyList<TrackFile> library)
    {
        var byPath = library.GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        return paths
            .Select(p => byPath.TryGetValue(p, out var t) ? t : File.Exists(p) ? Scanning.LibraryScanner.ReadTrack(p) : null)
            .OfType<TrackFile>()
            .ToList();
    }

    /// <summary>
    /// Joins playlists in order, keeping the first copy of each song: the same file, or the same artist and title on
    /// another compilation, only appears once.
    /// </summary>
    public static List<T> Combine<T>(IEnumerable<IEnumerable<T>> playlists, Func<T, TrackFile> track)
    {
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenSongs = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<T>();
        foreach (var item in playlists.SelectMany(p => p))
        {
            var t = track(item);
            var song = PlaylistBuilder.SongKey(t);
            if (!seenPaths.Add(t.Path)) continue;
            if (song != "|" && !seenSongs.Add(song)) continue;
            result.Add(item);
        }
        return result;
    }
}

/// <summary>
/// Copies a playlist's songs into a folder named after the playlist (for a USB stick, a car, a phone...), numbered in
/// playlist order, with an M3U8 playlist file inside that uses relative paths.
/// </summary>
public static class FolderExport
{
    public sealed record Result(string Folder, int Songs, int Copied);

    public static async Task<Result> ExportAsync(
        string destinationRoot, string playlistName, IReadOnlyList<RankedTrack> tracks,
        IProgress<(int Done, int Total)>? progress = null, CancellationToken cancellationToken = default)
    {
        var folder = System.IO.Path.Combine(destinationRoot, PlaylistStore.SafeName(playlistName));
        Directory.CreateDirectory(folder);
        var width = Math.Max(2, tracks.Count.ToString().Length);
        var names = new List<(RankedTrack Track, string FileName)>();
        var copied = 0;

        for (var i = 0; i < tracks.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report((i, tracks.Count));
            var t = tracks[i];
            var ext = System.IO.Path.GetExtension(t.Track.Path).ToLowerInvariant();
            var fileName = FileSafe($"{(i + 1).ToString().PadLeft(width, '0')} - {t.Artist} - {t.Title}", 120) + ext;
            names.Add((t, fileName));

            var target = System.IO.Path.Combine(folder, fileName);
            var source = new FileInfo(t.Track.Path);
            if (File.Exists(target) && new FileInfo(target).Length == source.Length) continue;
            var temp = target + ".part";
            await using (var from = new FileStream(source.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true))
            await using (var to = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                await from.CopyToAsync(to, cancellationToken).ConfigureAwait(false);
            File.Move(temp, target, overwrite: true);
            copied++;
        }

        // A playlist file next to the songs, with paths relative to the folder so it works on any device.
        var m3u = new StringBuilder("#EXTM3U\r\n");
        foreach (var (t, fileName) in names)
            m3u.Append($"#EXTINF:{(int)Math.Round(t.Duration.TotalSeconds)},{t.Artist} - {t.Title}\r\n{fileName}\r\n");
        await File.WriteAllTextAsync(System.IO.Path.Combine(folder, PlaylistStore.SafeName(playlistName) + ".m3u8"), m3u.ToString(),
            new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);

        progress?.Report((tracks.Count, tracks.Count));
        return new Result(folder, tracks.Count, copied);
    }

    /// <summary>A file name safe on FAT32/exFAT/NTFS, trimmed to <paramref name="max"/> characters.</summary>
    public static string FileSafe(string name, int max)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var cleaned = new string(name.Select(c => invalid.Contains(c) || c < 32 ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (cleaned.Length > max) cleaned = cleaned[..max].TrimEnd('.', ' ');
        return cleaned.Length == 0 ? "Track" : cleaned;
    }
}
