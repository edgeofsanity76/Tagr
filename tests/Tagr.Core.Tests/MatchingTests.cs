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
    public void Same_song_with_different_years_picks_the_earliest_release()
    {
        var result = MatchClassifier.Classify(Track, Query,
        [
            Candidate("Oasis", "Wonderwall", "Stop the Clocks", 2006, "Rock"),
            Candidate("Oasis", "Wonderwall", "(What's the Story) Morning Glory?", 1995, "Rock"),
        ]);

        Assert.Equal(MatchStatus.Confident, result.Status);
        Assert.Equal(1995u, result.Suggested!.Tags.Year);
    }

    [Fact]
    public void Exact_title_beats_a_remaster_and_is_picked_automatically()
    {
        var track = new TrackFile("Blur - Song 2.mp3", TagData.Empty, new ParsedName("Blur", "Song 2", null));
        var result = MatchClassifier.Classify(track, track.ToQuery(),
        [
            Candidate("Blur", "Song 2 (2012 Remaster)", "Blur (Special Edition)", 1997, "Rock"),
            Candidate("Blur", "Song 2", "Blur", 1997, "Alternative"),
        ]);

        Assert.Equal(MatchStatus.Confident, result.Status);
        Assert.Equal("Song 2", result.Suggested!.Tags.Title);
    }

    [Fact]
    public void Exact_title_beats_an_earlier_remaster()
    {
        var track = new TrackFile("x.mp3", new TagData { Title = "Wonderwall", Artist = "Oasis" }, new ParsedName(null, "x", null));
        var result = MatchClassifier.Classify(track, track.ToQuery(),
        [
            Candidate("Oasis", "Wonderwall - Remastered", "(What's the Story) Morning Glory?", 1995, "Rock"),
            Candidate("Oasis", "Wonderwall", "Stop the Clocks", 2006, "Rock"),
        ]);

        Assert.Equal("Wonderwall", result.Suggested!.Tags.Title);
    }

    [Fact]
    public void Earliest_release_wins_over_the_album_on_the_file()
    {
        var track = new TrackFile("x.mp3", new TagData { Title = "Wonderwall", Artist = "Oasis", Album = "Stop the Clocks" }, new ParsedName(null, "x", null));
        var result = MatchClassifier.Classify(track, track.ToQuery(),
        [
            Candidate("Oasis", "Wonderwall", "(What's the Story) Morning Glory?", 1995, "Rock"),
            Candidate("Oasis", "Wonderwall", "Stop the Clocks", 2006, "Britpop"),
        ]);

        Assert.Equal(MatchStatus.Confident, result.Status);
        Assert.Equal("(What's the Story) Morning Glory?", result.Suggested!.Tags.Album);
    }

    [Fact]
    public void Unrelated_results_are_no_match()
    {
        var result = MatchClassifier.Classify(Track, Query, [Candidate("Metallica", "Enter Sandman")]);

        Assert.Equal(MatchStatus.NoMatch, result.Status);
        Assert.Null(result.Suggested);
    }

    [Fact]
    public void A_cover_by_another_artist_is_never_picked()
    {
        var result = MatchClassifier.Classify(Track, Query, [Candidate("Ryan Adams", "Wonderwall", "Love Is Hell", 2004)]);

        Assert.Equal(MatchStatus.NoMatch, result.Status);
        Assert.Null(result.Suggested);
    }

    [Fact]
    public void Any_artist_may_be_picked_when_the_file_has_none()
    {
        var track = new TrackFile("Wonderwall.mp3", new TagData { Title = "Wonderwall" }, new ParsedName(null, "Wonderwall", null));
        var result = MatchClassifier.Classify(track, track.ToQuery(),
        [
            Candidate("Ryan Adams", "Wonderwall", "Love Is Hell", 2004),
            Candidate("Oasis", "Wonderwall", "(What's the Story) Morning Glory?", 1995),
        ]);

        Assert.Equal(MatchStatus.Confident, result.Status);
        Assert.Equal(1995u, result.Suggested!.Tags.Year);
    }

    [Theory]
    [InlineData("Nelly Feat. Kelly Rowland", "Nelly", true)]
    [InlineData("Simon & Garfunkel", "Simon and Garfunkel", true)]
    [InlineData("The Beatles", "Beatles", true)]
    [InlineData("Oasis", "Ryan Adams", false)]
    public void Artists_are_compared_loosely(string file, string result, bool same) =>
        Assert.Equal(same, MatchClassifier.SameArtist(file, result));
    [Fact]
    public void Never_asks_when_the_song_was_found()
    {
        var result = MatchClassifier.Classify(Track, Query,
        [
            Candidate("Oasis", "Wonderwall", "Stop the Clocks", 2006, "Rock"),
            Candidate("Oasis", "Wonderwall (Live)", "Familiar to Millions", 2000, "Britpop"),
            Candidate("Oasis", "Wonderwall", "(What's the Story) Morning Glory?", 1995, "Rock"),
        ]);

        Assert.Equal(MatchStatus.Confident, result.Status);
        Assert.Equal(1995u, result.Suggested!.Tags.Year);
    }

    [Fact]
    public void Year_is_the_earliest_release_even_when_a_later_version_is_picked()
    {
        // Only the remaster is titled exactly as the file, but the song first came out in 1995.
        var track = new TrackFile("x.mp3", new TagData { Title = "Wonderwall - Remastered", Artist = "Oasis" }, new ParsedName(null, "x", null));
        var result = MatchClassifier.Classify(track, track.ToQuery(),
        [
            Candidate("Oasis", "Wonderwall", "(What's the Story) Morning Glory?", 1995, "Rock"),
            Candidate("Oasis", "Wonderwall - Remastered", "(What's the Story) Morning Glory? (Remastered)", 2014, "Rock"),
        ]);

        Assert.Equal("Wonderwall - Remastered", result.Suggested!.Tags.Title);
        Assert.Equal(1995u, result.Suggested.Tags.Year);
    }

    [Fact]
    public void An_acoustic_or_live_version_is_not_picked_for_the_original()
    {
        var track = new TrackFile("x.mp3", new TagData { Title = "Take on Me", Artist = "a-ha" }, new ParsedName(null, "x", null));
        var result = MatchClassifier.Classify(track, track.ToQuery(),
        [
            Candidate("a-ha", "Take On Me (2017 Acoustic)", "Take On Me (2017 Acoustic)", 2017, "Pop"),
            Candidate("a-ha", "Take on Me - Live", "Live in South America", 2020, "Pop"),
        ]);

        Assert.Equal(MatchStatus.NoMatch, result.Status);
    }

    [Fact]
    public void A_different_song_by_the_same_artist_is_never_picked()
    {
        var track = new TrackFile("x.mp3", new TagData { Title = "Take on Me", Artist = "a-ha" }, new ParsedName(null, "x", null));
        var result = MatchClassifier.Classify(track, track.ToQuery(), [Candidate("a-ha", "The Sun Always Shines on T.V.", "Hunting High and Low", 1985)]);

        Assert.Equal(MatchStatus.NoMatch, result.Status);
    }

    [Theory]
    [InlineData("Take On Me (2017 Acoustic)", true)]
    [InlineData("Wonderwall - Live", true)]
    [InlineData("Blue Monday [Remix]", true)]
    [InlineData("Wonderwall - Remastered", false)]
    [InlineData("Song 2 (2012 Remaster)", false)]
    [InlineData("Take on Me", false)]
    public void Versions_are_recognised(string title, bool variant) =>
        Assert.Equal(variant, MatchClassifier.IsVariant(title));
}
