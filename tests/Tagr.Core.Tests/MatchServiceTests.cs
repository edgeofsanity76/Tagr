using System.Collections.Concurrent;
using Tagr.Core.Matching;
using Tagr.Core.Models;
using Tagr.Core.Providers;

namespace Tagr.Core.Tests;

public class MatchServiceTests
{
    private sealed class FakeProvider : IMetadataProvider
    {
        public string Id => "fake";
        public string DisplayName => "Fake";
        public string Description => "";

        public async Task<IReadOnlyList<MatchCandidate>> SearchAsync(TrackQuery query, CancellationToken cancellationToken = default)
        {
            await Task.Delay(5, cancellationToken);
            return [new MatchCandidate("fake", null, new TagData { Artist = query.Artist, Title = query.Title, Album = "Album", Year = 2000 })];
        }
    }

    private static TrackFile Track(int i) =>
        new($"t{i}.mp3", new TagData { Artist = $"Artist {i}", Title = $"Song {i}" }, new ParsedName(null, $"t{i}", null));

    [Fact]
    public async Task Each_result_is_reported_as_it_completes()
    {
        var tracks = Enumerable.Range(0, 20).Select(Track).ToList();
        var reported = new ConcurrentBag<MatchResult>();

        var results = await new MatchService(new FakeProvider()).MatchAsync(tracks, 4, onResult: reported.Add);

        Assert.Equal(20, results.Count);
        Assert.Equal(20, reported.Count);
        Assert.Equal(tracks.Select(t => t.Path).Order(), reported.Select(r => r.Track.Path).Order());
    }
}
