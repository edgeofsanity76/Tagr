using Tagr.Core.Scanning;

namespace Tagr.Core.Tests;

public class FileNameParserTests
{
    [Theory]
    [InlineData(@"C:\Music\01 - Oasis - Wonderwall.mp3", "Oasis", "Wonderwall", 1u)]
    [InlineData("Oasis - Wonderwall.mp3", "Oasis", "Wonderwall", null)]
    [InlineData("03. Wonderwall.mp3", null, "Wonderwall", 3u)]
    [InlineData("07 Wonderwall.mp3", null, "Wonderwall", 7u)]
    [InlineData("Oasis_-_Wonderwall.mp3", "Oasis", "Wonderwall", null)]
    [InlineData("Oasis - 04 - Wonderwall.mp3", "Oasis", "Wonderwall", 4u)]
    [InlineData("50 Cent - In Da Club.mp3", "50 Cent", "In Da Club", null)]
    [InlineData("Wonderwall.mp3", null, "Wonderwall", null)]
    [InlineData("Oasis - Wonderwall - Remastered.mp3", "Oasis", "Wonderwall - Remastered", null)]
    public void Parses_common_file_name_patterns(string path, string? artist, string title, uint? track)
    {
        var parsed = FileNameParser.Parse(path);

        Assert.Equal(artist, parsed.Artist);
        Assert.Equal(title, parsed.Title);
        Assert.Equal(track, parsed.TrackNumber);
    }
}
