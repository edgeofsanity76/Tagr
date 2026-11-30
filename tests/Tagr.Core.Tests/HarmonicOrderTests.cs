using Tagr.Core.Playlists;

namespace Tagr.Core.Tests;

public class HarmonicOrderTests
{
    [Theory]
    [InlineData("8A", "8A", true)]
    [InlineData("8A", "9A", true)]
    [InlineData("8A", "7A", true)]
    [InlineData("12B", "1B", true)]
    [InlineData("8A", "8B", true)]
    [InlineData("8A", "9B", false)]
    [InlineData("8A", "10A", false)]
    [InlineData("8A", null, false)]
    public void Compatible_follows_the_camelot_wheel(string? a, string? b, bool expected) =>
        Assert.Equal(expected, HarmonicOrder.Compatible(a, b));

    [Fact]
    public void Order_walks_through_compatible_keys()
    {
        var songs = new[] { ("a", "8A"), ("b", "3B"), ("c", "9A"), ("d", "10A"), ("e", "3A") };

        var ordered = HarmonicOrder.Order(songs, s => s.Item2, _ => null).Select(s => s.Item1);

        Assert.Equal(new[] { "a", "c", "d", "b", "e" }, ordered);
    }

    [Fact]
    public void Order_prefers_the_closest_tempo_among_compatible_keys()
    {
        var songs = new[] { ("a", "8A", 120.0), ("b", "8A", 140.0), ("c", "9A", 121.0) };

        var ordered = HarmonicOrder.Order(songs, s => s.Item2, s => s.Item3).Select(s => s.Item1);

        Assert.Equal(new[] { "a", "c", "b" }, ordered);
    }
}
