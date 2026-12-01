using Tagr.Core.Models;

namespace Tagr.Core.Rekordbox;

/// <summary>A playlist to put on the drive.</summary>
public sealed record UsbPlaylist(string Name, IReadOnlyList<TrackFile> Tracks);

public sealed record UsbExportResult(int Tracks, int Copied, int Playlists, string DatabasePath)
{
    /// <summary>Songs with analysis files (waveforms) written.</summary>
    public int Analysed { get; init; }

    /// <summary>Songs that got a beatgrid and BPM (the rest had no clear enough beat).</summary>
    public int WithBeatgrid { get; init; }

    /// <summary>Different covers written (songs from one album share one).</summary>
    public int Artwork { get; init; }
}

/// <summary>What the database needs from a track's analysis.</summary>
public sealed record UsbTrackAnalysis(string AnalyzePath, double? Bpm, string? Key = null);

/// <summary>
/// Writes a rekordbox-style USB export that Pioneer players read: the songs under /Contents/Artist/Album/, and the
/// device database at /PIONEER/rekordbox/export.pdb with tracks, artists, albums, genres, colours and playlists.
/// </summary>
public static class RekordboxUsbExport
{
    public static async Task<UsbExportResult> ExportAsync(
        string driveRoot,
        IReadOnlyList<UsbPlaylist> playlists,
        IProgress<(int Done, int Total, string Step)>? progress = null,
        CancellationToken cancellationToken = default,
        Audio.AnalysisCache? analysisCache = null,
        int maxParallelism = 4,
        PlayerLayout? layout = null,
        IReadOnlyDictionary<string, double>? gridShifts = null,
        IReadOnlyDictionary<string, Audio.TempoResult>? gridEdits = null,
        Func<byte[], int, byte[]?>? resizeArtwork = null)
    {
        var tracks = playlists.SelectMany(p => p.Tracks)
            .Where(t => !t.HasError)
            .DistinctBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var plan = Plan(tracks);
        var copied = 0;
        for (var i = 0; i < plan.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report((i, plan.Count, "Copying songs"));
            var target = Path.Combine(driveRoot, plan[i].DrivePath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
            var source = new FileInfo(plan[i].Track.Path);
            var existing = new FileInfo(target);
            if (existing.Exists && existing.Length == source.Length) continue; // already there from an earlier export
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await CopyAsync(source.FullName, target, cancellationToken).ConfigureAwait(false);
            copied++;
        }

        progress?.Report((0, plan.Count, "Writing cover art"));
        var art = WriteArtwork(driveRoot, plan, resizeArtwork, cancellationToken);

        // Analysis files: waveforms for every song, and a beatgrid where the beat is clear. Analyses are cached,
        // so songs exported before are quick.
        var analysis = new Dictionary<string, UsbTrackAnalysis>(StringComparer.OrdinalIgnoreCase);
        int analysed = 0, withGrid = 0;
        if (analysisCache is not null)
        {
            var done = 0;
            progress?.Report((0, plan.Count, "Analysing beats and waveforms"));

            // The library on the drive is being replaced, so old analysis files go too.
            var usbAnlz = Path.Combine(driveRoot, "PIONEER", "USBANLZ");
            if (Directory.Exists(usbAnlz)) Directory.Delete(usbAnlz, recursive: true);

            // Two songs whose paths hash to the same folder share it as ANLZ0000 and ANLZ0001, as rekordbox does.
            var files = new Dictionary<string, (string Folder, string Name)>(StringComparer.Ordinal);
            var perFolder = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var p in plan)
            {
                var f = AnlzWriter.FolderFor(p.DrivePath);
                var k = perFolder.GetValueOrDefault(f);
                perFolder[f] = k + 1;
                files[p.DrivePath] = (f, $"ANLZ{k:X4}");
            }
            var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, maxParallelism), CancellationToken = cancellationToken };
            await Parallel.ForEachAsync(plan, options, async (p, ct) =>
            {
                Audio.TrackAnalysis result;
                try
                {
                    result = analysisCache.GetOrAnalyze(p.Track.Path, ct);
                    // A grid set by hand in Tagr replaces the detected one (tempo and beats).
                    if (gridEdits?.GetValueOrDefault(p.Track.Path.ToLowerInvariant()) is { } edited) result = result with { Tempo = edited };
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    progress?.Report((Interlocked.Increment(ref done), plan.Count, "Analysing beats and waveforms"));
                    return; // a file that can't be decoded just gets no analysis
                }

                var (folder, name) = files[p.DrivePath];
                var target = Path.Combine(driveRoot, folder.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(target);
                await File.WriteAllBytesAsync(Path.Combine(target, name + ".DAT"), AnlzWriter.Dat(p.DrivePath, result, gridShifts?.GetValueOrDefault(p.Track.Path.ToLowerInvariant()) ?? 0), ct).ConfigureAwait(false);
                await File.WriteAllBytesAsync(Path.Combine(target, name + ".EXT"), AnlzWriter.Ext(p.DrivePath, result), ct).ConfigureAwait(false);

                var bpm = result.Tempo?.Bpm; // the best estimate, even when the beat isn't clear
                lock (analysis) analysis[p.Track.Path] = new UsbTrackAnalysis($"{folder}/{name}.DAT", bpm, result.Key?.Name);
                Interlocked.Increment(ref analysed);
                if (result.Tempo is not null) Interlocked.Increment(ref withGrid);
                progress?.Report((Interlocked.Increment(ref done), plan.Count, "Analysing beats and waveforms"));
            }).ConfigureAwait(false);
        }

        progress?.Report((plan.Count, plan.Count, "Writing the rekordbox database"));
        var pdb = BuildDatabase(plan, playlists, DateTime.Now, analysis, layout, art);
        var dbPath = Path.Combine(driveRoot, "PIONEER", "rekordbox", "export.pdb");
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        var temp = dbPath + ".tmp";
        await File.WriteAllBytesAsync(temp, pdb, cancellationToken).ConfigureAwait(false);
        File.Move(temp, dbPath, overwrite: true);
        
        // rekordbox adds newer-format copies of the library (exportExt.pdb, exportLibrary.db) when it opens a stick.
        // After replacing export.pdb they would still describe the old playlist, so rekordbox and newer players would
        // show the wrong songs: remove them (rekordbox recreates them from export.pdb next time it opens the stick).
        foreach (var stale in new[] { "exportExt.pdb", "exportLibrary.db" })
        {
            var path = Path.Combine(driveRoot, "PIONEER", "rekordbox", stale);
            if (File.Exists(path)) File.Delete(path);
        }

        return new UsbExportResult(plan.Count, copied, playlists.Count, dbPath) { Analysed = analysed, WithBeatgrid = withGrid, Artwork = art.Rows.Count };
    }

    /// <summary>Covers for the database: the artwork rows, and which row each song uses.</summary>
    public sealed record ArtworkSet(IReadOnlyList<(uint Id, string Path)> Rows, IReadOnlyDictionary<string, uint> ByTrack)
    {
        public static readonly ArtworkSet Empty = new([], new Dictionary<string, uint>());
    }

    /// <summary>
    /// Writes each song's embedded cover as rekordbox does: /PIONEER/Artwork/00001/aN.jpg (80 px) and aN_m.jpg (240 px).
    /// Identical covers (an album's songs) share one. <paramref name="resize"/> makes a JPEG of the given size; without
    /// it the cover is written as it is (when it is already a JPEG).
    /// </summary>
    public static ArtworkSet WriteArtwork(string driveRoot, IReadOnlyList<PlannedTrack> plan, Func<byte[], int, byte[]?>? resize, CancellationToken ct = default)
    {
        var folder = Path.Combine(driveRoot, "PIONEER", "Artwork");
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); // the library on the drive is replaced
        var rows = new List<(uint, string)>();
        var byTrack = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        var byHash = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach (var p in plan)
        {
            ct.ThrowIfCancellationRequested();
            var image = Cover(p.Track.Path);
            if (image is null) continue;
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(image));
            if (!byHash.TryGetValue(hash, out var id))
            {
                byte[]? small, large;
                try
                {
                    small = resize is null ? (IsJpeg(image) ? image : null) : resize(image, 80);
                    large = resize is null ? (IsJpeg(image) ? image : null) : resize(image, 240);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    small = large = null; // a cover that can't be read is left out
                }
                if (small is null || large is null) continue;
                id = (uint)rows.Count + 1;
                var dir = Path.Combine(folder, "00001");
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, $"a{id}.jpg"), small);
                File.WriteAllBytes(Path.Combine(dir, $"a{id}_m.jpg"), large);
                rows.Add((id, $"/PIONEER/Artwork/00001/a{id}.jpg"));
                byHash[hash] = id;
            }
            byTrack[p.Track.Path] = id;
        }
        return new ArtworkSet(rows, byTrack);
    }

    /// <summary>The song's embedded front cover (or its first picture), or null.</summary>
    public static byte[]? Cover(string path)
    {
        try
        {
            using var f = TagLib.File.Create(path, TagLib.ReadStyle.None);
            var pictures = f.Tag.Pictures;
            if (pictures is not { Length: > 0 }) return null;
            var picture = pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? pictures[0];
            return picture.Data?.Data is { Length: > 0 } data ? data : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException)
        {
            return null;
        }
    }

    private static bool IsJpeg(byte[] data) => data.Length > 3 && data[0] == 0xFF && data[1] == 0xD8;

    /// <summary>Where each song goes on the drive, and its audio details.</summary>
    public sealed record PlannedTrack(TrackFile Track, string DrivePath, uint SampleRate, uint BitrateKbps, ushort SampleDepth, uint FileSize);

    public static List<PlannedTrack> Plan(IReadOnlyList<TrackFile> tracks)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plan = new List<PlannedTrack>(tracks.Count);
        foreach (var t in tracks)
        {
            var artist = Segment(t.Current.AlbumArtist ?? t.Current.Artist ?? t.ParsedName.Artist, "Unknown Artist");
            var album = Segment(t.Current.Album, "Unknown Album");
            var name = Path.GetFileNameWithoutExtension(t.Path);
            var ext = Path.GetExtension(t.Path).ToLowerInvariant();
            var file = Segment(name, "Track") + ext;
            var path = $"/Contents/{artist}/{album}/{file}";
            for (var n = 2; !used.Add(path); n++) path = $"/Contents/{artist}/{album}/{Segment(name, "Track")} ({n}){ext}";

            uint sampleRate = 44100, bitrate = 0;
            ushort depth = 16;
            uint size = 0;
            try
            {
                size = (uint)Math.Min(uint.MaxValue, new FileInfo(t.Path).Length);
                using var f = TagLib.File.Create(t.Path, TagLib.ReadStyle.Average);
                if (f.Properties is { } p)
                {
                    if (p.AudioSampleRate > 0) sampleRate = (uint)p.AudioSampleRate;
                    if (p.AudioBitrate > 0) bitrate = (uint)p.AudioBitrate;
                    if (p.BitsPerSample > 0) depth = (ushort)p.BitsPerSample;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException)
            {
                // Keep the defaults; the player reads the real values from the file.
            }
            plan.Add(new PlannedTrack(t, path, sampleRate, bitrate, depth, size));
        }
        return plan;
    }

    /// <summary>Builds export.pdb for the planned tracks and playlists.</summary>
    /// <summary>
    /// Menu rows (table 17) for the chosen categories: hidden ones first (visibility 1, sort 0), then the shown ones in
    /// order (visibility 0, sort 1, 2, …), as rekordbox writes them. MATCHING keeps rekordbox's own setting.
    /// </summary>
    public static IEnumerable<byte[]> MenuRows(PlayerLayout layout)
    {
        var shown = layout.Categories.Select(PlayerLayout.Id).ToList();
        var all = PdbRows.RekordboxMenu;
        foreach (var r in all.Where(r => !shown.Contains(r.Category)))
            yield return PdbRows.Menu(r.Category, r.Content, r.Kind, r.Category == 27 ? r.Visibility : (byte)1, 0);
        for (var i = 0; i < shown.Count; i++)
            if (all.FirstOrDefault(r => r.Category == shown[i]) is { Content: > 0 } r)
                yield return PdbRows.Menu(r.Category, r.Content, r.Kind, 0, (ushort)(i + 1));
    }

    /// <summary>
    /// Sort rows (table 18): u16 category, u16 content, u8 visibility (0 shown, 1 hidden; rekordbox uses 2 for ARTIST),
    /// u8 order, u16 0. Hidden ones first, then the shown ones in order.
    /// </summary>
    public static IEnumerable<byte[]> SortRows(PlayerLayout layout)
    {
        var reference = PdbRows.RekordboxTable18
            .Select(b => (Category: (ushort)(b[0] | b[1] << 8), Content: (ushort)(b[2] | b[3] << 8), Flag: b[4]))
            .ToList();
        var shown = layout.Sorts.Select(PlayerLayout.Id).ToList();
        byte[] Row(ushort category, ushort content, byte flag, byte order) =>
            [(byte)category, (byte)(category >> 8), (byte)content, (byte)(content >> 8), flag, order, 0, 0];
        foreach (var r in reference.Where(r => !shown.Contains(r.Category)))
            yield return Row(r.Category, r.Content, 1, 0);
        for (var i = 0; i < shown.Count; i++)
            if (reference.FirstOrDefault(r => r.Category == shown[i]) is { Category: > 0 } r)
                yield return Row(r.Category, r.Content, r.Category == 2 ? (byte)2 : (byte)0, (byte)(i + 1));
    }

    public static byte[] BuildDatabase(IReadOnlyList<PlannedTrack> plan, IReadOnlyList<UsbPlaylist> playlists, DateTime now,
        IReadOnlyDictionary<string, UsbTrackAnalysis>? analysis = null, PlayerLayout? layout = null, ArtworkSet? artwork = null)
    {
        var db = new PdbWriter();
        artwork ??= ArtworkSet.Empty;
        foreach (var (id, path) in artwork.Rows)
            db.Add(PdbTable.Artwork, PdbRows.Artwork(id, path));
        var artists = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        var albums = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        var genres = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        var keys = new Dictionary<string, uint>(StringComparer.Ordinal);
        
        uint Key(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return 0;
            if (keys.TryGetValue(name, out var id)) return id;
            id = (uint)keys.Count + 1;
            keys[name] = id;
            db.Add(PdbTable.Keys, PdbRows.Key(id, name));
            return id;
        }

        uint Artist(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return 0;
            name = name.Trim();
            if (artists.TryGetValue(name, out var id)) return id;
            id = (uint)artists.Count + 1;
            artists[name] = id;
            var captured = name;
            db.Add(PdbTable.Artists, i => PdbRows.Artist(id, captured, i));
            return id;
        }

        uint Album(string? name, string? albumArtist)
        {
            if (string.IsNullOrWhiteSpace(name)) return 0;
            name = name.Trim();
            if (albums.TryGetValue(name, out var id)) return id;
            id = (uint)albums.Count + 1;
            albums[name] = id;
            var artistId = Artist(albumArtist);
            var captured = name;
            db.Add(PdbTable.Albums, i => PdbRows.Album(id, captured, artistId, i));
            return id;
        }

        uint Genre(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return 0;
            name = name.Trim();
            if (genres.TryGetValue(name, out var id)) return id;
            id = (uint)genres.Count + 1;
            genres[name] = id;
            db.Add(PdbTable.Genres, PdbRows.IdName(id, name));
            return id;
        }

        var trackIds = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        var date = now.ToString("yyyy-MM-dd");
        foreach (var p in plan)
        {
            var tags = p.Track.Current;
            var row = new PdbTrack
            {
                Id = (uint)trackIds.Count + 1,
                Title = tags.Title ?? p.Track.ParsedName.Title,
                ArtistId = Artist(tags.Artist ?? p.Track.ParsedName.Artist),
                AlbumId = Album(tags.Album, tags.AlbumArtist),
                GenreId = Genre(tags.Genre),
                TrackNumber = tags.TrackNumber ?? p.Track.ParsedName.TrackNumber ?? 0, // from the file name ("01. ...") when the tag has none
                Year = (ushort)Math.Min(tags.Year ?? 0, 9999),
                DurationSeconds = (ushort)Math.Min(ushort.MaxValue, Math.Round(p.Track.Duration?.TotalSeconds ?? 0)),
                SampleRate = p.SampleRate,
                SampleDepth = p.SampleDepth,
                BitrateKbps = p.BitrateKbps,
                FileSize = p.FileSize,
                FilePath = p.DrivePath,
                DateAdded = date,
                AnalyzePath = analysis?.GetValueOrDefault(p.Track.Path)?.AnalyzePath ?? "",
                AnalyzeDate = analysis?.ContainsKey(p.Track.Path) == true ? date : "",
                Tempo = analysis?.GetValueOrDefault(p.Track.Path)?.Bpm is { } bpm ? (uint)Math.Round(bpm * 100) : 0,
                KeyId = Key(analysis?.GetValueOrDefault(p.Track.Path)?.Key),
                Rating = tags.Rating ?? 0,
                ArtworkId = artwork.ByTrack.GetValueOrDefault(p.Track.Path),
            };
            trackIds[p.Track.Path] = row.Id;
            db.Add(PdbTable.Tracks, i => PdbRows.Track(row, i));
        }

        for (var c = 0; c < PdbRows.StandardColors.Length; c++)
            db.Add(PdbTable.Colors, PdbRows.Color((ushort)(c + 1), PdbRows.StandardColors[c]));

        // The player's browser is built from these two tables; without them it shows an empty list.
        foreach (var (id, unknown, name) in PdbRows.DefaultColumns)
            db.Add(PdbTable.Columns, PdbRows.Column(id, unknown, name));
        foreach (var row in MenuRows(layout ?? PlayerLayout.Default))
            db.Add(PdbTable.Menu, row);

        // Table 18 (sort options) and a history row, laid out as rekordbox writes them.
        foreach (var row in SortRows(layout ?? PlayerLayout.Default))
            db.Add(PdbTable.Unknown18, row);
        var trackCount = (uint)trackIds.Count;
        db.Add(PdbTable.History, i => PdbRows.History(trackCount, date, i));

        for (var p = 0; p < playlists.Count; p++)
        {
            var playlistId = (uint)p + 1;
            db.Add(PdbTable.PlaylistTree, PdbRows.PlaylistTreeNode(playlistId, 0, (uint)p, isFolder: false, playlists[p].Name));
            var position = 1u;
            foreach (var t in playlists[p].Tracks)
                if (trackIds.TryGetValue(t.Path, out var trackId))
                    db.Add(PdbTable.PlaylistEntries, PdbRows.PlaylistEntry(position++, trackId, playlistId));
        }

        return db.Build();
    }

    /// <summary>A safe folder or file name for FAT32/exFAT drives.</summary>
    private static string Segment(string? value, string fallback)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var cleaned = new string((value ?? "").Select(c => invalid.Contains(c) || c < 32 ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (cleaned.Length > 80) cleaned = cleaned[..80].TrimEnd('.', ' ');
        return cleaned.Length == 0 ? fallback : cleaned;
    }

    private static async Task CopyAsync(string source, string target, CancellationToken ct)
    {
        var temp = target + ".part";
        await using (var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true))
        await using (var to = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            await from.CopyToAsync(to, ct).ConfigureAwait(false);
        File.Move(temp, target, overwrite: true);
    }
}
