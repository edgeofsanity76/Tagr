using Tagr.Core.Models;
using Tagr.Core.Tagging;

namespace Tagr.Core.Tests;

public class TagEditsTests
{
    private static readonly TagData Matched = new() { Title = "Parklife (2012 Remaster)", Artist = "Blur", Album = "Parklife", Year = 1994 };

    [Fact]
    public void Typed_values_win_over_the_match()
    {
        var edits = new TagEdits();
        Assert.True(edits.Set(TagField.Title, " Parklife ", Matched));

        var result = edits.ApplyTo(Matched);

        Assert.Equal("Parklife", result.Title);
        Assert.Equal("Blur", result.Artist);
    }

    [Fact]
    public void Typing_the_same_value_removes_the_edit()
    {
        var edits = new TagEdits();
        edits.Set(TagField.Artist, "Oasis", Matched);
        edits.Set(TagField.Artist, "Blur", Matched);

        Assert.Equal(0, edits.Count);
    }

    [Fact]
    public void Empty_text_clears_the_tag()
    {
        var edits = new TagEdits();
        edits.Set(TagField.Album, "", Matched);

        Assert.Null(edits.ApplyTo(Matched).Album);
    }

    [Theory]
    [InlineData("1995", true)]
    [InlineData("", true)]
    [InlineData("nineteen", false)]
    [InlineData("0", false)]
    public void Year_must_be_a_number(string text, bool valid)
    {
        var edits = new TagEdits();
        Assert.Equal(valid, edits.Set(TagField.Year, text, Matched));
        if (text == "1995") Assert.Equal(1995u, edits.ApplyTo(Matched).Year);
    }
}
