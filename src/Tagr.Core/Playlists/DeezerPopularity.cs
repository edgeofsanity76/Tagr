using System.Collections.Concurrent;
using System.Text.Json;
using Tagr.Core.Providers;

namespace Tagr.Core.Playlists;

/// <summary>
/// Looks up each song's Deezer rank and explicit-lyrics flag. Results (including "not found") are cached in
/// %LocalAppData%\Tagr\popularity.json, so each song is only looked up once.
/// </summary>
public sealed class DeezerPopularity(HttpClient http, string? cachePath = null) : IPopularitySource
{
    private readonly RequestThrottle _throttle = new(TimeSpan.FromMilliseconds(120));
    private readonly string _cachePath = cachePath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tagr", "popularity.json");
    private ConcurrentDictionary<string, Popularity>? _cache;

    /// <summary>What is already known, without going online.</summary>
    public IReadOnlyDictionary<string, Popularity> Cached(IEnumerable<string> keys)
    {
        var cache = _cache ??= Load();
        return keys.Distinct().Where(cache.ContainsKey).ToDictionary(k => k, k => cache[k]);
    }

    public async Task<IReadOnlyDictionary<string, Popularity>> GetAsync(
        IReadOnlyList<(string Key, string? Artist, string Title)> songs,
        IProgress<(int Done, int Total)>? progress,
        CancellationToken cancellationToken)
    {
        var cache = _cache ??= Load();
        var missing = songs.Where(s => !cache.ContainsKey(s.Key)).DistinctBy(s => s.Key).ToList();
        var done = 0;
        progress?.Report((0, missing.Count));

        try
        {
            var options = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken };
            await Parallel.ForEachAsync(missing, options, async (song, ct) =>
            {
                var found = await LookUpAsync(song.Artist, song.Title, ct).ConfigureAwait(false);
                if (found is not null) cache[song.Key] = found;
                progress?.Report((Interlocked.Increment(ref done), missing.Count));
            }).ConfigureAwait(false);
        }
        finally
        {
            if (missing.Count > 0) Save(cache); // keep what was found, even if cancelled
        }

        return songs.Where(s => cache.ContainsKey(s.Key)).DistinctBy(s => s.Key).ToDictionary(s => s.Key, s => cache[s.Key]);
    }

    /// <summary>Returns null when the lookup failed (so it is tried again next time), or Rank 0 when Deezer doesn't have the song.</summary>
    private async Task<Popularity?> LookUpAsync(string? artist, string title, CancellationToken ct)
    {
        var q = string.IsNullOrWhiteSpace(artist) ? title : $"artist:\"{artist.Replace("\"", " ")}\" track:\"{title.Replace("\"", " ")}\"";
        try
        {
            using var doc = await HttpJson.GetAsync(http, _throttle, $"https://api.deezer.com/search?q={Uri.EscapeDataString(q)}&limit=1", ct,
                isRateLimited: d => d.RootElement.Prop("error")?.Long("code") == 4).ConfigureAwait(false);
            if (doc is null) return null;
            var first = doc.RootElement.Items("data").FirstOrDefault();
            if (first.ValueKind != JsonValueKind.Object) return new Popularity(0, false);
            var isExplicit = first.Prop("explicit_lyrics") is { ValueKind: JsonValueKind.True };
            return new Popularity((int)(first.Long("rank") ?? 0), isExplicit);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private ConcurrentDictionary<string, Popularity> Load()
    {
        try
        {
            if (File.Exists(_cachePath))
                return new(JsonSerializer.Deserialize<Dictionary<string, Popularity>>(File.ReadAllText(_cachePath)) ?? []);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Start a fresh cache if the file is unreadable.
        }
        return new();
    }

    private void Save(ConcurrentDictionary<string, Popularity> cache)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
            File.WriteAllText(_cachePath, JsonSerializer.Serialize(cache));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The cache is only a speed-up.
        }
    }
}
