using Tagr.Core.Matching;
using Tagr.Core.Models;

namespace Tagr.Core.Tests;

public class MatchingTests
{
    private static readonly TrackFile Track = new("x.mp3", new TagData { Title = "Wonderwall", Artist = "Oasis" }, new ParsedName(null, "x", null));
    private static readonly TrackQuery Query = Track.ToQuery();

    private static MatchCandidate Candidate(string artist, string title, string? album = null, uint? year = null, string? genre = null) =>
        new("test", null, new TagData { Artist = artist, Title = title, Album = album, Year = year, Genre = genre });

    [Theory]
    [InlineData("Wonderwall (Remastered)", "wonderwall")]
    [InlineData("Wonderwall - 2014 Remaster", "wonderwall")]
    [InlineData("The Beatles", "beatles")]
    [InlineData("Beyoncé", "beyonce")]
    [InlineData("Simon & Garfunkel", "simon and garfunkel")]
    [InlineData("Crazy in Love feat. Jay-Z", "crazy in love")]
    public void Normalize_ignores_noise(string input, string expected) =>
        Assert.Equal(expected, MatchScorer.Normalize(input));

    [Fact]
    public void Exact_match_is_confident()
    {
        var result = MatchClassifier.Classify(Track, Query, [Candidate("Oasis", "Wonderwall", "(What's the Story) Morning Glory?", 1995, "Rock")]);

        Assert.Equal(MatchStatus.Confident, result.Status);
        Assert.Equal(1995u, result.Suggested!.Tags.Year);
    }

    [Fact]
    public void Same_song_with_different_years_needs_a_decision_and_suggests_the_earliest()
    {
        var result = MatchClassifier.Classify(Track, Query,
        [
            Candidate("Oasis", "Wonderwall", "Stop the Clocks", 2006, "Rock"),
            Candidate("Oasis", "Wonderwall", "(What's the Story) Morning Glory?", 1995, "Rock"),
        ]);

        Assert.Equal(MatchStatus.NeedsDecision, result.Status);
        Assert.Equal(1995u, result.Suggested!.Tags.Year);
    }

    [Fact]
    public void Unrelated_results_are_no_match()
    {
        var result = MatchClassifier.Classify(Track, Query, [Candidate("Metallica", "Enter Sandman")]);

        Assert.Equal(MatchStatus.NoMatch, result.Status);
        Assert.Null(result.Suggested);
    }

    [Fact]
    public void Wrong_artist_is_not_confident()
    {
        var result = MatchClassifier.Classify(Track, Query, [Candidate("Ryan Adams", "Wonderwall", "Love Is Hell", 2004)]);

        Assert.NotEqual(MatchStatus.Confident, result.Status);
    }
}
