using Tagr.Core.Models;

namespace Tagr.Core.Rekordbox;

/// <summary>How much room songs take on a USB stick once exported (the song plus its analysis files and cover).</summary>
public static class UsbSize
{
    /// <summary>Stick sizes offered as presets, in GB as printed on the stick.</summary>
    public static readonly int[] PresetGigabytes = [8, 16, 32, 64, 128];

    /// <summary>Kept free for the database, the file system and anything else on the stick.</summary>
    public const long Reserve = 64L * 1024 * 1024;

    /// <summary>
    /// What a stick sold as <paramref name="marketedGigabytes"/> GB holds once formatted FAT32, in GB (10⁹ bytes): makers'
    /// sizes are a little generous and the file system takes its share. Measured on two "32 GB" sticks: 30.75 GB (96 %);
    /// 95.5 % leaves a small margin for others.
    /// </summary>
    public static double Formatted(double marketedGigabytes) => Math.Round(marketedGigabytes * 0.955, 1);

    /// <summary>The room for songs on a stick whose formatted capacity is <paramref name="formattedGigabytes"/> GB, minus <see cref="Reserve"/>.</summary>
    public static long Usable(double formattedGigabytes) => (long)(formattedGigabytes * 1e9) - Reserve;

    /// <summary>
    /// The analysis files (about 450 bytes per second of waveforms and beats), the cover, and the space lost to the
    /// last cluster of each file (up to 32 KB on exFAT, so about half that on average for each of four files).
    /// </summary>
    public static long Overhead(TimeSpan duration) => (long)(450 * duration.TotalSeconds) + 64 * 1024;

    /// <summary>The song's file size, or 0 when it can't be read.</summary>
    public static long FileBytes(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return 0; }
    }

    /// <summary>The room one song takes on the stick.</summary>
    public static long TrackBytes(TrackFile t) => FileBytes(t.Path) + Overhead(t.Duration ?? TimeSpan.Zero);

    /// <summary>"31.2 GB", "850 MB".</summary>
    public static string Format(long bytes) =>
        bytes >= 1e9 ? $"{bytes / 1e9:0.0} GB" : $"{Math.Max(0, bytes) / 1e6:0} MB";
}
