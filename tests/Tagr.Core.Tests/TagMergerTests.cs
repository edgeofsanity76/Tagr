using Tagr.Core.Models;
using Tagr.Core.Tagging;

namespace Tagr.Core.Tests;

public class TagMergerTests
{
    private static readonly TagData Current = new() { Title = "wonderwall", Artist = "Oasis", Genre = null, Year = null };
    private static readonly TagData Proposed = new() { Title = "Wonderwall", Artist = null, Genre = "Britpop", Year = 1995 };

    [Fact]
    public void FillIn_keeps_existing_values_and_fills_gaps()
    {
        var merged = TagMerger.Merge(Current, Proposed, WriteMode.FillIn);

        Assert.Equal("wonderwall", merged.Title);
        Assert.Equal("Oasis", merged.Artist);
        Assert.Equal("Britpop", merged.Genre);
        Assert.Equal(1995u, merged.Year);
    }

    [Fact]
    public void Overwrite_replaces_values_but_never_blanks_them()
    {
        var merged = TagMerger.Merge(Current, Proposed, WriteMode.Overwrite);

        Assert.Equal("Wonderwall", merged.Title);
        Assert.Equal("Oasis", merged.Artist);
        Assert.Equal("Britpop", merged.Genre);
        Assert.Equal(1995u, merged.Year);
    }

    [Fact]
    public void MissingFields_lists_empty_tags()
    {
        Assert.Equal(new[] { "Album", "Year", "Genre" }, Current.MissingFields());
    }
}
