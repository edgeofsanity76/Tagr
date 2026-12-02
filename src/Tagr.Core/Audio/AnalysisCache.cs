namespace Tagr.Core.Audio;

/// <summary>
/// Keeps track analyses in %LocalAppData%\Tagr\analysis so a song is only analysed once. Entries are kept per file
/// path, so writing tags (which changes the file's size and date but not its audio) keeps the analysis.
/// Analyse again replaces an entry.
/// </summary>
public sealed class AnalysisCache(string? folder = null)
{
    private const int Version = 3;

    public string Folder { get; } = folder ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tagr", "analysis");

    /// <param name="detailed">
    /// Use the slower, more thorough tempo detection. A saved result is used if it was made that way too (a quick one
    /// is replaced), so turning on detailed analysis doesn't analyse the whole library again on every run.
    /// </param>
    public TrackAnalysis GetOrAnalyze(string audioPath, CancellationToken cancellationToken = default, Action<double>? progress = null, bool detailed = false)
    {
        var file = Resolve(audioPath);
        if (TryRead(file) is { } cached && (cached.Detailed || !detailed)) return cached;

        var analysis = TrackAnalyzer.Analyze(audioPath, cancellationToken, progress, detailed);
        try
        {
            Directory.CreateDirectory(Folder);
            Write(file, analysis);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The cache only saves time.
        }
        return analysis;
    }

    /// <summary>The saved analysis of a song, or null if it hasn't been analysed (never analyses).</summary>
    public TrackAnalysis? TryGet(string audioPath)
    {
        try
        {
            return TryRead(Resolve(audioPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Whether a song has a saved analysis (only checks the file is there, so it is quick).</summary>
    public bool Has(string audioPath)
    {
        try { return File.Exists(Resolve(audioPath)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <summary>Deletes the saved analysis of a song, so it is analysed again next time.</summary>
    public void Forget(string audioPath)
    {
        try
        {
            File.Delete(Resolve(audioPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// The cache file for a song. Entries saved by earlier versions (keyed by path, size and date) are moved to the
    /// path-only name the first time they are looked up.
    /// </summary>
    private string Resolve(string audioPath)
    {
        var file = Path.Combine(Folder, PathKey(audioPath) + ".bin");
        if (File.Exists(file)) return file;
        try
        {
            var old = Path.Combine(Folder, Key(new FileInfo(audioPath)) + ".bin");
            if (File.Exists(old)) File.Move(old, file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
        return file;
    }

    private static string PathKey(string audioPath)
    {
        var text = $"{Path.GetFullPath(audioPath).ToLowerInvariant()}|v{Version}";
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash, 0, 16);
    }

    private static string Key(FileInfo info)
    {
        var text = $"{info.FullName.ToLowerInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{Version}";
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash, 0, 16);
    }

    private static void Write(string file, TrackAnalysis a)
    {
        using var w = new BinaryWriter(File.Create(file));
        w.Write(Version);
        w.Write(a.Duration.Ticks);
        w.Write(a.Tempo is not null);
        if (a.Tempo is { } t)
        {
            w.Write(t.Bpm); w.Write(t.FirstBeatSeconds); w.Write(t.DownbeatOffset); w.Write(t.Confidence);
            w.Write(t.Margin); w.Write(t.DoubleFit); w.Write(t.Contrast);
        }
        w.Write(a.Key is not null);
        if (a.Key is { } k) { w.Write(k.Tonic); w.Write(k.Minor); w.Write(k.Confidence); }
        Bytes(w, a.Detail);
        w.Write(a.ColorDetail.Length);
        foreach (var v in a.ColorDetail) w.Write(v);
        Bytes(w, a.Preview);
        Bytes(w, a.TinyPreview);
        w.Write(a.SeekIndex.Length);
        foreach (var v in a.SeekIndex) w.Write(v);
        // Added later, at the end so older entries still read: how clear the downbeat was.
        if (a.Tempo is { } d) { w.Write(d.DownbeatMargin); w.Write(d.FirstKickOffset); w.Write(d.DownbeatAligned); }
        w.Write(a.Detailed ? (byte)2 : (byte)1);
    }

    private static TrackAnalysis? TryRead(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var r = new BinaryReader(File.OpenRead(file));
            if (r.ReadInt32() != Version) return null;
            var duration = TimeSpan.FromTicks(r.ReadInt64());
            TempoResult? tempo = null;
            if (r.ReadBoolean())
                tempo = new TempoResult(r.ReadDouble(), r.ReadDouble(), r.ReadInt32(), r.ReadDouble())
                {
                    Margin = r.ReadDouble(), DoubleFit = r.ReadDouble(), Contrast = r.ReadDouble(),
                };
            MusicalKey? key = r.ReadBoolean() ? new MusicalKey(r.ReadInt32(), r.ReadBoolean(), r.ReadDouble()) : null;
            var detail = Bytes(r);
            var color = new ushort[r.ReadInt32()];
            for (var i = 0; i < color.Length; i++) color[i] = r.ReadUInt16();
            var preview = Bytes(r);
            var tiny = Bytes(r);
            var seek = new uint[r.ReadInt32()];
            for (var i = 0; i < seek.Length; i++) seek[i] = r.ReadUInt32();
            if (tempo is not null && r.BaseStream.Position + 13 <= r.BaseStream.Length)
                tempo = tempo with { DownbeatMargin = r.ReadDouble(), FirstKickOffset = r.ReadInt32(), DownbeatAligned = r.ReadBoolean() };
            // How it was made. Entries saved before this was recorded were made with the default (detailed) setting.
            var detailed = r.BaseStream.Position < r.BaseStream.Length ? r.ReadByte() == 2 : true;
            return new TrackAnalysis
            {
                Detailed = detailed, Duration = duration, Tempo = tempo, Key = key, Detail = detail, ColorDetail = color, Preview = preview, TinyPreview = tiny, SeekIndex = seek,
            };
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or UnauthorizedAccessException)
        {
            return null; // unreadable entry: analyse again
        }
    }

    private static void Bytes(BinaryWriter w, byte[] b) { w.Write(b.Length); w.Write(b); }
    private static byte[] Bytes(BinaryReader r) => r.ReadBytes(r.ReadInt32());
}
