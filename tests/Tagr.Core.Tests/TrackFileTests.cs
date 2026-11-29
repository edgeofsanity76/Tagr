using Tagr.Core.Models;

namespace Tagr.Core.Tests;

public class TrackFileTests
{
    [Fact]
    public void Query_prefers_tags_and_falls_back_to_file_name()
    {
        var track = new TrackFile("x.mp3", new TagData { Title = "Wonderwall" }, new ParsedName("Oasis", "Wonderwall (Live)", null));

        var query = track.ToQuery();

        Assert.Equal("Oasis", query.Artist);
        Assert.Equal("Wonderwall", query.Title);
    }
}
