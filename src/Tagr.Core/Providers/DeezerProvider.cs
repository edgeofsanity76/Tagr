using System.Collections.Concurrent;
using System.Text.Json;
using Tagr.Core.Models;

namespace Tagr.Core.Providers;

/// <summary>
/// Deezer public API. No account needed; allows about 50 requests every 5 seconds.
/// Year, genre and album artist come from the album, which is cached so each album is fetched once.
/// </summary>
public sealed class DeezerProvider(HttpClient http) : IMetadataProvider
{
    private const string BaseUrl = "https://api.deezer.com";
    private const int QuotaErrorCode = 4;

    private readonly RequestThrottle _throttle = new(TimeSpan.FromMilliseconds(110));
    private readonly ConcurrentDictionary<long, Task<AlbumInfo?>> _albums = new();

    public string Id => "deezer";
    public string DisplayName => "Deezer";
    public string Description => "Recommended. Fast, no account needed, includes genre and year.";

    public async Task<IReadOnlyList<MatchCandidate>> SearchAsync(TrackQuery query, CancellationToken cancellationToken = default)
    {
        var q = string.IsNullOrWhiteSpace(query.Artist)
            ? query.Title
            : $"artist:\"{Escape(query.Artist)}\" track:\"{Escape(query.Title)}\"";

        using var doc = await Get($"{BaseUrl}/search?q={Uri.EscapeDataString(q)}&limit=10", cancellationToken).ConfigureAwait(false);
        if (doc is null) return [];

        var candidates = new List<MatchCandidate>();
        foreach (var item in doc.RootElement.Items("data"))
        {
            var album = item.Prop("album");
            AlbumInfo? info = null;
            if (album?.Long("id") is long albumId)
            {
                var albumTask = _albums.GetOrAdd(albumId, id => FetchAlbumAsync(id, cancellationToken));
                if (albumTask.IsCanceled)
                {
                    // Left over from a cancelled scan; fetch it again.
                    _albums.TryRemove(albumId, out _);
                    albumTask = _albums.GetOrAdd(albumId, id => FetchAlbumAsync(id, cancellationToken));
                }
                info = await albumTask.ConfigureAwait(false);
            }

            candidates.Add(new MatchCandidate(Id, item.Long("id")?.ToString(), new TagData
            {
                Title = item.Str("title"),
                Artist = item.Prop("artist")?.Str("name"),
                Album = album?.Str("title"),
                AlbumArtist = info?.Artist,
                Year = info?.Year,
                Genre = info?.Genre,
                TrackNumber = item.Long("id") is long trackId && info?.Positions.TryGetValue(trackId, out var position) == true ? position : null,
            }));
        }

        return candidates;
    }

    private async Task<AlbumInfo?> FetchAlbumAsync(long id, CancellationToken ct)
    {
        try
        {
            using var doc = await Get($"{BaseUrl}/album/{id}", ct).ConfigureAwait(false);
            if (doc is null) return null;
            var root = doc.RootElement;
            // The album's track list is in running order, so a track's position is its track number.
            var positions = new Dictionary<long, uint>();
            uint n = 0;
            foreach (var t in root.Prop("tracks")?.Items("data") ?? [])
            {
                n++;
                if (t.Long("id") is long tid) positions.TryAdd(tid, n);
            }
            return new AlbumInfo(
                root.Prop("artist")?.Str("name"),
                JsonExtensions.ParseYear(root.Str("release_date")),
                root.Prop("genres")?.Items("data").Select(g => g.Str("name")).FirstOrDefault(g => !string.IsNullOrWhiteSpace(g)),
                positions);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            _albums.TryRemove(id, out _); // let a later track try again
            return null;
        }
    }

    private Task<JsonDocument?> Get(string url, CancellationToken ct) =>
        HttpJson.GetAsync(http, _throttle, url, ct,
            isRateLimited: d => d.RootElement.Prop("error")?.Long("code") == QuotaErrorCode);

    private static string Escape(string value) => value.Replace("\"", " ");

    private sealed record AlbumInfo(string? Artist, uint? Year, string? Genre, IReadOnlyDictionary<long, uint> Positions);
}
