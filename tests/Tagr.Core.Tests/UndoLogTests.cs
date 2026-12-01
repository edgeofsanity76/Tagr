using Tagr.Core.Models;
using Tagr.Core.Tagging;

namespace Tagr.Core.Tests;

public class UndoLogTests
{
    [Fact]
    public void Saves_and_loads_the_latest_batch()
    {
        var folder = Path.Combine(Path.GetTempPath(), "tagr-tests-" + Guid.NewGuid());
        try
        {
            var log = new UndoLog(folder);
            var entry = new UndoEntry(@"C:\Music\a.mp3", new TagData { Year = null }, new TagData { Year = 1995, Genre = "Rock" });
            log.Save([entry]);

            var latest = log.LoadLatest();

            Assert.NotNull(latest);
            Assert.Equal(entry, Assert.Single(latest.Value.Entries));

            log.Remove(latest.Value.File);
            Assert.Null(log.LoadLatest());
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Same_treats_blank_and_zero_as_missing()
    {
        Assert.True(TagWriter.Same(new TagData { Title = "", Year = 0 }, new TagData()));
        Assert.False(TagWriter.Same(new TagData { Year = 1995 }, new TagData()));
    }

    [Fact]
    public void Bpm_counts_as_a_change()
    {
        Assert.False(TagWriter.Same(new TagData { Bpm = 124 }, new TagData()));
        Assert.True(TagWriter.Same(new TagData { Bpm = 0 }, new TagData()));
    }
}
