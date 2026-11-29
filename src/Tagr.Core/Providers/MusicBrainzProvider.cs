using System.Text.Json;
using Tagr.Core.Models;

namespace Tagr.Core.Providers;

/// <summary>
/// MusicBrainz web service. Very accurate for artist, album, year and track number,
/// but limited to one request per second and often has no genre.
/// </summary>
public sealed class MusicBrainzProvider(HttpClient http) : IMetadataProvider
{
    private readonly RequestThrottle _throttle = new(TimeSpan.FromMilliseconds(1100));

    public string Id => "musicbrainz";
    public string DisplayName => "MusicBrainz";
    public string Description => "Most accurate for albums and years, but slower (one lookup per second) and genre is often missing.";

    public async Task<IReadOnlyList<MatchCandidate>> SearchAsync(TrackQuery query, CancellationToken cancellationToken = default)
    {
        var lucene = $"recording:\"{Escape(query.Title)}\"";
        if (!string.IsNullOrWhiteSpace(query.Artist))
            lucene += $" AND artist:\"{Escape(query.Artist)}\"";

        var url = $"https://musicbrainz.org/ws/2/recording?query={Uri.EscapeDataString(lucene)}&fmt=json&limit=5";
        using var doc = await HttpJson.GetAsync(http, _throttle, url, cancellationToken).ConfigureAwait(false);
        if (doc is null) return [];

        var candidates = new List<MatchCandidate>();
        foreach (var rec in doc.RootElement.Items("recordings"))
        {
            // Prefer the earliest release so the year is the song's original release year.
            var release = rec.Items("releases")
                .OrderBy(r => r.Str("date") is { Length: >= 4 } d ? d : "9999")
                .Cast<JsonElement?>()
                .FirstOrDefault();

            uint? track = null;
            if (release is { } r)
            {
                var number = r.Items("media").SelectMany(m => m.Items("track")).Select(t => t.Str("number")).FirstOrDefault();
                if (uint.TryParse(number, out var n)) track = n;
            }

            candidates.Add(new MatchCandidate(Id, rec.Str("id"), new TagData
            {
                Title = rec.Str("title"),
                Artist = ArtistCredit(rec),
                Album = release?.Str("title"),
                AlbumArtist = release is { } rel ? ArtistCredit(rel) : null,
                Year = JsonExtensions.ParseYear(release?.Str("date") ?? rec.Str("first-release-date")),
                Genre = rec.Items("tags").OrderByDescending(t => t.Long("count") ?? 0).Select(t => t.Str("name")).FirstOrDefault(),
                TrackNumber = track,
            }));
        }

        return candidates;
    }

    private static string? ArtistCredit(JsonElement e)
    {
        var parts = e.Items("artist-credit").Select(c => (c.Str("name") ?? "") + (c.Str("joinphrase") ?? "")).ToList();
        var joined = string.Concat(parts).Trim();
        return joined.Length == 0 ? null : joined;
    }

    private static string Escape(string value) =>
        value.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
