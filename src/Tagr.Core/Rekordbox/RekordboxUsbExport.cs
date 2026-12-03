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

/// <summary>Whether an export adds to the library already on the drive or replaces it.</summary>
public enum UsbExportMode
{
    /// <summary>Keep everything on the drive (rekordbox's or an earlier export's) and add the new playlists and songs.</summary>
    Append,

    /// <summary>Replace the whole library on the drive.</summary>
    Replace,
}

/// <summary>What to do with a new playlist whose name is already on the drive.</summary>
public enum PlaylistConflict
{
    /// <summary>The drive's playlist gets the new songs instead.</summary>
    Replace,

    /// <summary>Keep the drive's playlist and add the new one as "Name 2".</summary>
    KeepBoth,

    /// <summary>Leave the drive's playlist alone and don't add the new one.</summary>
    Skip,
}

public sealed record UsbExportOptions
{
    public UsbExportMode Mode { get; init; } = UsbExportMode.Append;

    /// <summary>Choices for playlist names already on the drive (case-insensitive). Unlisted names keep both.</summary>
    public IReadOnlyDictionary<string, PlaylistConflict>? Conflicts { get; init; }
}

/// <summary>A song finished a step of the export: copied to the drive (or already there), then analysed.</summary>
public sealed record UsbTrackStep(string Path, bool Analysed);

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
        Func<byte[], int, byte[]?>? resizeArtwork = null,
        UsbExportOptions? options = null,
        IProgress<UsbTrackStep>? trackProgress = null)
    {
        options ??= new UsbExportOptions();
        playlists = OneCopyPerSong(playlists);
        var tracks = playlists.SelectMany(p => p.Tracks)
            .Where(t => !t.HasError)
            .DistinctBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Adding to the drive's library: read what is there. Songs already on the drive keep their rows and files.
        var dbPath = Path.Combine(driveRoot, "PIONEER", "rekordbox", "export.pdb");
        var existing = options.Mode == UsbExportMode.Append && File.Exists(dbPath)
            ? PdbDatabase.Read(await File.ReadAllBytesAsync(dbPath, cancellationToken).ConfigureAwait(false))
            : null;
        var all = Plan(tracks, readAudio: false);
        var reused = existing is null ? new Dictionary<string, PdbExistingTrack>() : MatchExisting(all, existing);
        // Only songs that get a new database row need their audio details read from the file.
        var plan = all.Where(p => !reused.ContainsKey(p.Track.Path)).Select(WithAudio).ToList();
        // Songs already in the drive's library are done straight away.
        foreach (var path in reused.Keys)
        {
            trackProgress?.Report(new UsbTrackStep(path, false));
            trackProgress?.Report(new UsbTrackStep(path, true));
        }
        var copied = 0;
        for (var i = 0; i < plan.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report((i, plan.Count, "Copying songs"));
            var target = Path.Combine(driveRoot, plan[i].DrivePath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
            var source = new FileInfo(plan[i].Track.Path);
            var onDrive = new FileInfo(target);
            // Already on the stick (from an earlier export): never copied again, even if its tags have changed since,
            // as players take the song details from the database, not the file.
            if (onDrive.Exists && onDrive.Length > 0)
            {
                trackProgress?.Report(new UsbTrackStep(plan[i].Track.Path, false));
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await CopyAsync(source.FullName, target, cancellationToken).ConfigureAwait(false);
            copied++;
            trackProgress?.Report(new UsbTrackStep(plan[i].Track.Path, false));
        }

        progress?.Report((0, plan.Count, "Writing cover art"));
        var art = WriteArtwork(driveRoot, plan, resizeArtwork, cancellationToken,
            replace: existing is null, firstId: existing?.Artwork().Select(a => a.Id).DefaultIfEmpty().Max() + 1 ?? 1);

        // Analysis files: waveforms for every song, and a beatgrid where the beat is clear. Analyses are cached,
        // so songs exported before are quick.
        var analysis = new Dictionary<string, UsbTrackAnalysis>(StringComparer.OrdinalIgnoreCase);
        int analysed = 0, withGrid = 0;
        if (analysisCache is not null)
        {
            var done = 0;
            progress?.Report((0, plan.Count, "Analysing beats and waveforms"));

            // When the library on the drive is replaced, old analysis files go too; when adding, they stay.
            var usbAnlz = Path.Combine(driveRoot, "PIONEER", "USBANLZ");
            if (existing is null && Directory.Exists(usbAnlz)) Directory.Delete(usbAnlz, recursive: true);

            // Two songs whose paths hash to the same folder share it as ANLZ0000 and ANLZ0001, as rekordbox does.
            var files = new Dictionary<string, (string Folder, string Name)>(StringComparer.Ordinal);
            var perFolder = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var p in plan)
            {
                var f = AnlzWriter.FolderFor(p.DrivePath);
                if (!perFolder.ContainsKey(f)) perFolder[f] = NextAnlzNumber(driveRoot, f); // after files already there
                var k = perFolder[f];
                perFolder[f] = k + 1;
                files[p.DrivePath] = (f, $"ANLZ{k:X4}");
            }
            var parallel = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, maxParallelism), CancellationToken = cancellationToken };
            await Parallel.ForEachAsync(plan, parallel, async (p, ct) =>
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
                    trackProgress?.Report(new UsbTrackStep(p.Track.Path, true));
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
                trackProgress?.Report(new UsbTrackStep(p.Track.Path, true));
                progress?.Report((Interlocked.Increment(ref done), plan.Count, "Analysing beats and waveforms"));
            }).ConfigureAwait(false);
        }

        progress?.Report((plan.Count, plan.Count, "Writing the rekordbox database"));
        var pdb = BuildDatabase(plan, playlists, DateTime.Now, analysis, layout, art, existing,
            reused.ToDictionary(kv => kv.Key, kv => kv.Value.Id, StringComparer.OrdinalIgnoreCase), options.Conflicts);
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

        return new UsbExportResult(all.Count, copied, playlists.Count, dbPath) { Analysed = analysed, WithBeatgrid = withGrid, Artwork = art.Rows.Count };
    }

    /// <summary>
    /// Songs already in the drive's database: the same path on the drive, the same file name and artist (a song
    /// rekordbox or an earlier export put in another folder, even if its tags have changed since), or the same file
    /// size, title and artist. Keyed by the song's path on this computer.
    /// </summary>
    public static Dictionary<string, PdbExistingTrack> MatchExisting(IReadOnlyList<PlannedTrack> plan, PdbDatabase existing)
    {
        var artists = existing.Artists().GroupBy(a => a.Id).ToDictionary(g => g.Key, g => g.First().Name);
        var tracks = existing.Tracks().ToList();
        var byPath = tracks.GroupBy(t => t.FilePath, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        string Norm(string? x) => (x ?? "").Trim().ToLowerInvariant();
        var bySong = tracks.GroupBy(t => (t.FileSize, Norm(t.Title), Norm(artists.GetValueOrDefault(t.ArtistId))))
            .ToDictionary(g => g.Key, g => g.First());
        static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..].ToLowerInvariant();
        var byName = tracks.GroupBy(t => (FileName(t.FilePath), Norm(artists.GetValueOrDefault(t.ArtistId))))
            .ToDictionary(g => g.Key, g => g.First());
        var result = new Dictionary<string, PdbExistingTrack>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in plan)
        {
            var tags = p.Track.Current;
            var artist = Norm(tags.Artist ?? p.Track.ParsedName.Artist);
            if (byPath.TryGetValue(p.DrivePath, out var same)
                || byName.TryGetValue((FileName(p.DrivePath), artist), out same)
                || bySong.TryGetValue((p.FileSize, Norm(tags.Title ?? p.Track.ParsedName.Title), artist), out same))
                result[p.Track.Path] = same;
        }
        return result;
    }

    /// <summary>
    /// The same song in several playlists (the same file, or the same artist and title from another album, about the
    /// same length) is copied once: every playlist uses the first copy found. A song is also listed only once per playlist.
    /// </summary>
    public static IReadOnlyList<UsbPlaylist> OneCopyPerSong(IReadOnlyList<UsbPlaylist> playlists)
    {
        var chosen = new Dictionary<string, List<TrackFile>>(StringComparer.Ordinal);
        TrackFile Pick(TrackFile t)
        {
            var key = Playlists.PlaylistBuilder.SongKey(t);
            if (!chosen.TryGetValue(key, out var copies)) chosen[key] = copies = [];
            var length = t.Duration ?? TimeSpan.Zero;
            var same = copies.FirstOrDefault(c => string.Equals(c.Path, t.Path, StringComparison.OrdinalIgnoreCase)
                                                  || Math.Abs(((c.Duration ?? TimeSpan.Zero) - length).TotalSeconds) <= 10);
            if (same is not null) return same;
            copies.Add(t); // a different version (a remix or live take of another length) stays separate
            return t;
        }
        return playlists.Select(p => new UsbPlaylist(p.Name,
            p.Tracks.Where(t => !t.HasError).Select(Pick).DistinctBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList())).ToList();
    }

    /// <summary>What an export will do before it starts: songs, how many are already on the stick, and what is left to copy.</summary>
    public sealed record CopyPreview(int Songs, int OnStick, int ToCopy, long BytesToCopy, int SharedOrDuplicate);

    public static CopyPreview Preview(string driveRoot, IReadOnlyList<UsbPlaylist> playlists, UsbExportMode mode)
    {
        var before = playlists.SelectMany(p => p.Tracks).Count();
        var unique = OneCopyPerSong(playlists);
        var tracks = unique.SelectMany(p => p.Tracks).DistinctBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();
        var plan = Plan(tracks, readAudio: false); // paths and sizes only: quick
        var dbPath = Path.Combine(driveRoot, "PIONEER", "rekordbox", "export.pdb");
        PdbDatabase? existing = null;
        if (mode == UsbExportMode.Append && File.Exists(dbPath))
        {
            try { existing = PdbDatabase.Read(File.ReadAllBytes(dbPath)); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
        }
        var reused = existing is null ? [] : MatchExisting(plan, existing);
        int onStick = 0, toCopy = 0;
        long bytes = 0;
        foreach (var p in plan)
        {
            var target = Path.Combine(driveRoot, p.DrivePath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
            if (reused.ContainsKey(p.Track.Path) || UsbSize.FileBytes(target) > 0) { onStick++; continue; }
            toCopy++;
            bytes += UsbSize.TrackBytes(p.Track);
        }
        return new CopyPreview(plan.Count, onStick, toCopy, bytes, before - plan.Count);
    }

    /// <summary>The playlists already on a drive (empty when it has no rekordbox library or it can't be read).</summary>
    public static IReadOnlyList<PdbExistingPlaylist> ExistingPlaylists(string driveRoot)
    {
        var path = Path.Combine(driveRoot, "PIONEER", "rekordbox", "export.pdb");
        try
        {
            return File.Exists(path) ? PdbDatabase.Read(File.ReadAllBytes(path)).Playlists().ToList() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return [];
        }
    }

    /// <summary>The next free ANLZ number in an analysis folder (0 for a new folder).</summary>
    private static int NextAnlzNumber(string driveRoot, string folder)
    {
        var dir = Path.Combine(driveRoot, folder.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
        if (!Directory.Exists(dir)) return 0;
        var used = Directory.EnumerateFiles(dir, "ANLZ*.*")
            .Select(f => Path.GetFileNameWithoutExtension(f)[4..])
            .Select(h => int.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out var n) ? n : -1)
            .DefaultIfEmpty(-1).Max();
        return used + 1;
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
    /// <param name="replace">The library on the drive is being replaced: old covers go. Otherwise they stay and new
    /// covers are numbered from <paramref name="firstId"/>.</param>
    public static ArtworkSet WriteArtwork(string driveRoot, IReadOnlyList<PlannedTrack> plan, Func<byte[], int, byte[]?>? resize, CancellationToken ct = default,
        bool replace = true, uint firstId = 1)
    {
        var folder = Path.Combine(driveRoot, "PIONEER", "Artwork");
        if (replace && Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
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
                id = firstId + (uint)rows.Count;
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

    /// <param name="readAudio">Also read each file's sample rate and bitrate (opens every file, so it's slow for big
    /// exports); without it only the path and size are filled in, and <see cref="WithAudio"/> adds the rest later.</param>
    public static List<PlannedTrack> Plan(IReadOnlyList<TrackFile> tracks, bool readAudio = true)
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

            var size = (uint)Math.Min(uint.MaxValue, UsbSize.FileBytes(t.Path));
            var planned = new PlannedTrack(t, path, 44100, 0, 16, size);
            plan.Add(readAudio ? WithAudio(planned) : planned);
        }
        return plan;
    }

    /// <summary>The planned song with its sample rate, bitrate and bit depth read from the file (defaults if it can't be read).</summary>
    public static PlannedTrack WithAudio(PlannedTrack p)
    {
        try
        {
            using var f = TagLib.File.Create(p.Track.Path, TagLib.ReadStyle.Average);
            if (f.Properties is not { } a) return p;
            return p with
            {
                SampleRate = a.AudioSampleRate > 0 ? (uint)a.AudioSampleRate : p.SampleRate,
                BitrateKbps = a.AudioBitrate > 0 ? (uint)a.AudioBitrate : p.BitrateKbps,
                SampleDepth = a.BitsPerSample > 0 ? (ushort)a.BitsPerSample : p.SampleDepth,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException)
        {
            return p; // keep the defaults; the player reads the real values from the file
        }
    }

    /// <summary>Builds export.pdb for the planned tracks and playlists.</summary>
    /// <summary>
    /// Menu rows (table 17) for the chosen categories: hidden ones first (visibility 1, sort 0), then the shown ones in
    /// order (visibility 0, sort 1, 2, …), as rekordbox writes them. MATCHING keeps rekordbox's own setting.
    /// </summary>
    public static IEnumerable<byte[]> MenuRows(PlayerLayout layout)
    {
        var shown = layout.ExportedCategories.Select(PlayerLayout.Id).ToList();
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

    /// <summary>
    /// A stick's own menu rows (table 17) with SEARCH shown, last, if it was hidden: players grey out their search button
    /// without it. Rows are u16 category, u16 content, u8 kind, u8 visibility (0 shown), u16 sort.
    /// </summary>
    public static IEnumerable<byte[]> WithSearch(IEnumerable<byte[]> menu)
    {
        var rows = menu.Select(r => r.ToArray()).ToList();
        var search = PlayerLayout.Id("SEARCH");
        if (rows.FirstOrDefault(r => r.Length >= 8 && (r[0] | r[1] << 8) == search) is { } row && row[5] != 0)
        {
            var last = rows.Where(r => r.Length >= 8 && r[5] == 0).Select(r => r[6] | r[7] << 8).DefaultIfEmpty(0).Max();
            row[5] = 0;
            row[6] = (byte)(last + 1);
            row[7] = (byte)((last + 1) >> 8);
        }
        return rows;
    }

    public static byte[] BuildDatabase(IReadOnlyList<PlannedTrack> plan, IReadOnlyList<UsbPlaylist> playlists, DateTime now,
        IReadOnlyDictionary<string, UsbTrackAnalysis>? analysis = null, PlayerLayout? layout = null, ArtworkSet? artwork = null,
        PdbDatabase? existing = null, IReadOnlyDictionary<string, uint>? existingTrackIds = null,
        IReadOnlyDictionary<string, PlaylistConflict>? conflicts = null)
    {
        var db = new PdbWriter();

        // Adding to a library: every row already there is kept as it is (playlists are handled below), and new rows
        // get ids after the ones in use. Names already there (artists, albums, genres, keys) are reused.
        if (existing is not null)
            foreach (var table in Enum.GetValues<PdbTable>().Where(t => t is not PdbTable.PlaylistTree and not PdbTable.PlaylistEntries))
                foreach (var row in table == PdbTable.Menu ? WithSearch(existing.Rows(table)) : existing.Rows(table))
                    db.Add(table, PdbDatabase.Placed(table, row));
        static Dictionary<string, uint> Names(IEnumerable<(uint Id, string Name)>? rows, StringComparer comparer)
        {
            var map = new Dictionary<string, uint>(comparer);
            foreach (var (id, name) in rows ?? []) map.TryAdd(name.Trim(), id);
            return map;
        }
        static uint After(IEnumerable<uint>? ids) => (ids ?? []).DefaultIfEmpty().Max();

        artwork ??= ArtworkSet.Empty;
        foreach (var (id, path) in artwork.Rows)
            db.Add(PdbTable.Artwork, PdbRows.Artwork(id, path));
        var artists = Names(existing?.Artists(), StringComparer.OrdinalIgnoreCase);
        var albums = Names(existing?.Albums(), StringComparer.OrdinalIgnoreCase);
        var genres = Names(existing?.Genres(), StringComparer.OrdinalIgnoreCase);
        var keys = Names(existing?.Keys(), StringComparer.Ordinal);
        uint lastArtist = After(existing?.Artists().Select(a => a.Id)), lastAlbum = After(existing?.Albums().Select(a => a.Id));
        uint lastGenre = After(existing?.Genres().Select(a => a.Id)), lastKey = After(existing?.Keys().Select(a => a.Id));
        var lastTrack = After(existing?.Tracks().Select(t => t.Id));
        
        uint Key(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return 0;
            if (keys.TryGetValue(name, out var id)) return id;
            id = ++lastKey;
            keys[name] = id;
            db.Add(PdbTable.Keys, PdbRows.Key(id, name));
            return id;
        }

        uint Artist(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return 0;
            name = name.Trim();
            if (artists.TryGetValue(name, out var id)) return id;
            id = ++lastArtist;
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
            id = ++lastAlbum;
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
            id = ++lastGenre;
            genres[name] = id;
            db.Add(PdbTable.Genres, PdbRows.IdName(id, name));
            return id;
        }

        var trackIds = new Dictionary<string, uint>(existingTrackIds ?? new Dictionary<string, uint>(), StringComparer.OrdinalIgnoreCase);
        var date = now.ToString("yyyy-MM-dd");
        foreach (var p in plan)
        {
            var tags = p.Track.Current;
            var row = new PdbTrack
            {
                Id = ++lastTrack,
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

        // A new library gets rekordbox's standard colours, browse menu and history row; a library being added to keeps its own.
        if (existing is null)
        {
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
        }

        AddPlaylists(db, playlists, trackIds, existing, conflicts);

        return db.Build();
    }

    /// <summary>
    /// The playlist tree and entries: the drive's own playlists (if adding) and the new ones. A new playlist whose name
    /// is already there replaces it, is added as "Name 2", or is skipped, as <paramref name="conflicts"/> says.
    /// </summary>
    private static void AddPlaylists(PdbWriter db, IReadOnlyList<UsbPlaylist> playlists, IReadOnlyDictionary<string, uint> trackIds,
        PdbDatabase? existing, IReadOnlyDictionary<string, PlaylistConflict>? conflicts)
    {
        var nodes = existing?.Playlists().ToList() ?? [];
        var entries = existing?.Entries().ToList() ?? [];
        var names = new HashSet<string>(nodes.Select(n => n.Name), StringComparer.OrdinalIgnoreCase);
        var replaced = new Dictionary<uint, List<TrackFile>>();
        var added = new List<(uint Id, string Name, IReadOnlyList<TrackFile> Tracks)>();
        var lastId = nodes.Select(n => n.Id).DefaultIfEmpty().Max();
        var lastSort = nodes.Where(n => n.ParentId == 0).Select(n => n.SortOrder + 1).DefaultIfEmpty().Max();

        foreach (var playlist in playlists)
        {
            var name = playlist.Name;
            var clash = nodes.FirstOrDefault(n => !n.IsFolder && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));
            if (clash is not null)
            {
                var choice = conflicts?.FirstOrDefault(c => string.Equals(c.Key, name, StringComparison.OrdinalIgnoreCase)).Value ?? PlaylistConflict.KeepBoth;
                if (conflicts is null || !conflicts.Keys.Any(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase))) choice = PlaylistConflict.KeepBoth;
                if (choice == PlaylistConflict.Skip) continue;
                if (choice == PlaylistConflict.Replace) { replaced[clash.Id] = [.. playlist.Tracks]; continue; }
                for (var n = 2; !names.Add(name); n++) name = $"{playlist.Name} {n}";
            }
            else names.Add(name);
            added.Add((++lastId, name, playlist.Tracks));
        }

        // The drive's nodes as they were, then the new ones at the end of the top level.
        foreach (var row in existing?.Rows(PdbTable.PlaylistTree) ?? []) db.Add(PdbTable.PlaylistTree, row);
        foreach (var (id, name, _) in added) db.Add(PdbTable.PlaylistTree, PdbRows.PlaylistTreeNode(id, 0, lastSort++, isFolder: false, name));

        var existingRows = existing?.Rows(PdbTable.PlaylistEntries) ?? [];
        for (var i = 0; i < existingRows.Count; i++)
            if (!replaced.ContainsKey(entries[i].PlaylistId)) db.Add(PdbTable.PlaylistEntries, existingRows[i]);
        foreach (var (id, songs) in replaced.Select(kv => (kv.Key, (IReadOnlyList<TrackFile>)kv.Value)).Concat(added.Select(a => (a.Id, a.Tracks))))
        {
            var position = 1u;
            foreach (var t in songs)
                if (trackIds.TryGetValue(t.Path, out var trackId))
                    db.Add(PdbTable.PlaylistEntries, PdbRows.PlaylistEntry(position++, trackId, id));
        }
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
