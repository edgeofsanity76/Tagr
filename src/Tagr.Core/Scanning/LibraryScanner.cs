using System.Collections.Concurrent;
using Tagr.Core.Models;

namespace Tagr.Core.Scanning;

/// <summary>Finds MP3 files under a folder and reads their tags in parallel.</summary>
public sealed class LibraryScanner
{
    private static readonly EnumerationOptions Enumeration = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        MatchCasing = MatchCasing.CaseInsensitive,
        AttributesToSkip = FileAttributes.System | FileAttributes.Hidden,
    };

    public Task<IReadOnlyList<TrackFile>> ScanAsync(
        string rootFolder,
        int maxParallelism,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        ScanAsync([rootFolder], maxParallelism, progress, cancellationToken);

    /// <summary>Scans several library folders. A file under two overlapping folders is only read once.</summary>
    public async Task<IReadOnlyList<TrackFile>> ScanAsync(
        IReadOnlyList<string> rootFolders,
        int maxParallelism,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        progress?.Report(new ScanProgress(0, 0));

        var paths = await Task.Run(
            () => rootFolders
                .Where(Directory.Exists)
                .SelectMany(root => Directory.EnumerateFiles(root, "*.mp3", Enumeration))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            cancellationToken);

        var results = new ConcurrentBag<TrackFile>();
        var processed = 0;
        var reportEvery = Math.Max(1, paths.Count / 200);
        progress?.Report(new ScanProgress(0, paths.Count));

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, maxParallelism),
            CancellationToken = cancellationToken,
        };

        await Parallel.ForEachAsync(paths, options, (path, ct) =>
        {
            results.Add(ReadTrack(path));
            var done = Interlocked.Increment(ref processed);
            if (done % reportEvery == 0 || done == paths.Count)
                progress?.Report(new ScanProgress(done, paths.Count));
            return ValueTask.CompletedTask;
        });

        return results.OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static TrackFile ReadTrack(string path)
    {
        var parsed = FileNameParser.Parse(path);
        try
        {
            // Average reads the audio header too (for the length) without decoding the whole file.
            using var file = TagLib.File.Create(path, TagLib.ReadStyle.Average);
            var tag = file.Tag;
            var tags = new TagData
            {
                Title = Clean(tag.Title),
                Artist = Clean(tag.FirstPerformer),
                AlbumArtist = Clean(tag.FirstAlbumArtist),
                Album = Clean(tag.Album),
                Year = tag.Year == 0 ? null : tag.Year,
                Genre = Clean(tag.FirstGenre),
                TrackNumber = tag.Track == 0 ? null : tag.Track,
                Bpm = tag.BeatsPerMinute == 0 ? null : tag.BeatsPerMinute,
                Rating = ReadRating(file),
            };
            var length = file.Properties?.Duration ?? TimeSpan.Zero;
            var extra = new TrackExtra(tag.Disc == 0 ? null : tag.Disc, Clean(tag.FirstComposer), Clean(tag.Comment),
                file.Properties?.AudioBitrate ?? 0, File.GetCreationTime(path));
            return new TrackFile(path, tags, parsed, Duration: length > TimeSpan.Zero ? length : null, Extra: extra);
        }
        catch (Exception ex) when (ex is TagLib.CorruptFileException or TagLib.UnsupportedFormatException or IOException or UnauthorizedAccessException)
        {
            return new TrackFile(path, TagData.Empty, parsed, ex.Message);
        }
    }

    /// <summary>The star rating from the ID3 POPM frame (any player's), or null.</summary>
    private static byte? ReadRating(TagLib.File file)
    {
        if (file.GetTag(TagLib.TagTypes.Id3v2, create: false) is not TagLib.Id3v2.Tag id3) return null;
        var frame = id3.GetFrames<TagLib.Id3v2.PopularimeterFrame>().OrderByDescending(f => f.User == "Windows Media Player 9 Series").FirstOrDefault();
        return frame is null ? null : Playlists.StarRating.FromPopm(frame.Rating);
    }

    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Trim().TrimEnd('\0');
    }
}
