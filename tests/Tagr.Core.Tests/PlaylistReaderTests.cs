using System.Text;
using Tagr.Core.Playlists;

namespace Tagr.Core.Tests;

public class PlaylistReaderTests
{
    [Fact]
    public void Reads_absolute_relative_and_file_url_entries_and_skips_comments_and_streams()
    {
        var text = "#EXTM3U\r\n#EXTINF:120,Blur - Song 2\r\nD:\\Music\\Blur - Song 2.mp3\r\n\r\nSub\\Oasis - Wonderwall.mp3\n" +
                   "file://localhost/D:/My%20Music/Pulp%20-%20Common%20People.mp3\nhttp://radio.example/stream\n";

        var paths = PlaylistReader.ParseM3u(text, @"C:\Lists");

        Assert.Equal(
        [
            @"D:\Music\Blur - Song 2.mp3",
            @"C:\Lists\Sub\Oasis - Wonderwall.mp3",
            @"D:\My Music\Pulp - Common People.mp3",
        ], paths);
    }

    [Fact]
    public void Reads_what_tagr_writes_and_old_latin1_files()
    {
        var folder = Path.Combine(Path.GetTempPath(), "tagr-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var song = new Models.TrackFile(@"D:\Music\Beyoncé - Halo.mp3", new Models.TagData { Artist = "Beyoncé", Title = "Halo" },
                new Models.ParsedName(null, "Halo", null), Duration: TimeSpan.FromMinutes(4));
            var m3u8 = Path.Combine(folder, "a.m3u8");
            File.WriteAllText(m3u8, PlaylistWriter.ToM3u([new RankedTrack(song, 1, "")]), new UTF8Encoding(false));
            Assert.Equal([song.Path], PlaylistReader.ReadM3u(m3u8));

            var m3u = Path.Combine(folder, "b.m3u");
            File.WriteAllBytes(m3u, Encoding.Latin1.GetBytes("D:\\Music\\Beyoncé - Halo.mp3\r\n"));
            Assert.Equal([song.Path], PlaylistReader.ReadM3u(m3u));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
