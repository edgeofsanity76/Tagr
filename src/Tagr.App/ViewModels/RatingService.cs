using Microsoft.UI.Dispatching;
using Tagr.Core.Models;
using Tagr.Core.Playlists;

namespace Tagr.App.ViewModels;

/// <summary>
/// Star ratings (1–5) from each song's popularity on Deezer. Looked up after analyzing and scanning (cached in
/// popularity.json, so each song is only looked up once); a failed lookup just leaves the rating blank.
/// </summary>
public sealed class RatingService : ObservableObject
{
    private readonly DispatcherQueue _ui = DispatcherQueue.GetForCurrentThread();
    private readonly Dictionary<string, byte> _stars = new(StringComparer.OrdinalIgnoreCase);
    private string _statusText = "";
    private int _running;

    /// <summary>Raised on the UI thread with the songs whose rating is now known.</summary>
    public event EventHandler<IReadOnlyDictionary<string, byte>>? Changed;

    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

    /// <summary>The popularity rating of a song, if known.</summary>
    public byte? Get(string path) => _stars.TryGetValue(path, out var s) ? s : null;

    /// <summary>Fills in ratings already looked up before (no network).</summary>
    public void LoadCached(IReadOnlyList<TrackFile> tracks)
    {
        var byKey = tracks.GroupBy(PlaylistBuilder.SongKey).ToDictionary(g => g.Key, g => g.ToList());
        Apply(App.Popularity.Cached(byKey.Keys), byKey);
    }

    /// <summary>Looks up the ratings of these songs online (those not looked up before).</summary>
    public async Task FetchAsync(IReadOnlyList<TrackFile> tracks, CancellationToken ct = default)
    {
        tracks = tracks.Where(t => !t.HasError).ToList();
        if (tracks.Count == 0) return;
        var byKey = tracks.GroupBy(PlaylistBuilder.SongKey).ToDictionary(g => g.Key, g => g.ToList());
        var songs = byKey.Select(kv =>
        {
            var t = kv.Value[0];
            return (kv.Key, t.Current.Artist ?? t.ParsedName.Artist, t.Current.Title ?? t.ParsedName.Title);
        }).ToList();

        Interlocked.Increment(ref _running);
        var progress = new Progress<(int Done, int Total)>(p =>
            StatusText = p.Total == 0 || p.Done >= p.Total ? "" : $"Getting ratings {p.Done:N0} of {p.Total:N0}");
        try
        {
            var found = await App.Popularity.GetAsync(songs, progress, ct);
            Apply(found, byKey);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            // Offline or stopped: ratings stay blank.
        }
        finally
        {
            if (Interlocked.Decrement(ref _running) == 0) StatusText = "";
        }
    }

    private void Apply(IReadOnlyDictionary<string, Popularity> found, Dictionary<string, List<TrackFile>> byKey)
    {
        var changed = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, pop) in found)
        {
            if (pop.Stars is not { } stars || !byKey.TryGetValue(key, out var files)) continue;
            foreach (var f in files)
            {
                _stars[f.Path] = stars;
                changed[f.Path] = stars;
            }
        }
        if (changed.Count > 0) _ui.TryEnqueue(() => Changed?.Invoke(this, changed));
    }
}
