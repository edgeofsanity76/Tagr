using System.Text.RegularExpressions;
using Tagr.Core.Matching;
using Tagr.Core.Models;

namespace Tagr.Core.Playlists;

public sealed record PlaylistRequest(
    PlaylistTheme Theme,
    Crowd Crowd,
    TimeSpan Target,
    int Seed = 0,
    bool AvoidExplicit = false,
    int? CurrentYear = null)
{
    public int Year => CurrentYear ?? DateTime.Now.Year;

    /// <summary>The library folders. Years in their names are ignored (they describe the whole collection, not a song).</summary>
    public IReadOnlyList<string> LibraryRoots { get; init; } = [];

    /// <summary>
    /// How strictly the theme is applied, 0 to 1. At 1 only songs that fit the theme (its words, genres or years) are
    /// used. Lower values let other songs in as well, scored down less the looser it is. Null uses the theme's default.
    /// </summary>
    public double? Strictness { get; init; }

    public double EffectiveStrictness => Math.Clamp(Strictness ?? Theme.DefaultStrictness, 0, 1);

    /// <summary>
    /// Several age groups at once (for example 18-30 and 45-60 at a mixed party). Each group's era counts the same:
    /// a song fits if it fits any of them. Null or empty uses <see cref="Crowd"/> alone.
    /// </summary>
    public IReadOnlyList<Crowd>? Crowds { get; init; }

    public IReadOnlyList<Crowd> EffectiveCrowds => Crowds is { Count: > 0 } c ? c : [Crowd];

    /// <summary>Every age is welcome: no era is favoured.</summary>
    public bool IsEveryone => EffectiveCrowds.Any(c => c.IsEveryone);

    /// <summary>Stop at <see cref="Target"/> length. False when only the size limit applies.</summary>
    public bool LimitTime { get; init; } = true;

    /// <summary>
    /// Room on the stick, in bytes, or null for no size limit. Songs count with their analysis files and cover
    /// (<see cref="Rekordbox.UsbSize.TrackBytes"/>). The playlist ends at whichever limit comes first.
    /// </summary>
    public long? TargetBytes { get; init; }
}

/// <summary>A library track with how well it suits the request and why.</summary>
public sealed record RankedTrack(TrackFile Track, double Score, string Reason, int? Year = null, bool FitsTheme = true)
{
    public string Artist => Track.Current.Artist ?? Track.ParsedName.Artist ?? "Unknown artist";
    public string Title => Track.Current.Title ?? Track.ParsedName.Title;
    public TimeSpan Duration => Track.Duration ?? TimeSpan.Zero;
}

public sealed record Playlist(IReadOnlyList<RankedTrack> Tracks, TimeSpan Target)
{
    public TimeSpan Total => TimeSpan.FromTicks(Tracks.Sum(t => t.Duration.Ticks));

    /// <summary>Room the songs take on a stick (with analysis files), when a size limit was given.</summary>
    public long Bytes { get; init; }

    /// <summary>The size limit was reached before the length.</summary>
    public bool StoppedBySize { get; init; }

    /// <summary>How many suitable songs the library had to choose from.</summary>
    public int Candidates { get; init; }

    /// <summary>How many of those fit the theme itself (the rest are let in by a looser strictness).</summary>
    public int ThemeMatches { get; init; }
}

/// <summary>Picks songs from the library for a theme, a crowd and a length.</summary>
public static partial class PlaylistBuilder
{
    /// <summary>Songs shorter than this are skipped (intros, jingles, skits).</summary>
    public static readonly TimeSpan MinLength = TimeSpan.FromSeconds(75);

    /// <summary>Songs longer than this are skipped (megamixes, continuous mixes).</summary>
    public static readonly TimeSpan MaxLength = TimeSpan.FromMinutes(12);

    /// <summary>The playlist may end this far over the target, so it isn't left short.</summary>
    public static readonly TimeSpan Overrun = TimeSpan.FromMinutes(3);

    /// <summary>Identifies a song regardless of which file or compilation it is on.</summary>
    public static string SongKey(TrackFile t) =>
        $"{MatchScorer.Normalize(t.Current.Artist ?? t.ParsedName.Artist)}|{MatchScorer.Normalize(t.Current.Title ?? t.ParsedName.Title)}";

    /// <summary>
    /// Every suitable song, best first. Duplicates (the same song on several compilations) appear once.
    /// Songs ruled out by the theme, the theme's years, explicit lyrics or their length are left out.
    /// </summary>
    public static IReadOnlyList<RankedTrack> Rank(
        IEnumerable<TrackFile> library, PlaylistRequest request, IReadOnlyDictionary<string, Popularity>? popularity = null)
    {
        var theme = request.Theme;
        var keywords = Matcher(theme.Keywords);
        var avoid = Matcher(theme.Avoid);
        var eras = request.EffectiveCrowds.Select(c => c.Window(request.Year)).ToList();
        var strictness = request.EffectiveStrictness;
        var onlyMatches = strictness >= 0.95;

        var ranked = new List<RankedTrack>();
        foreach (var group in library
                     .Where(t => !t.HasError && t.Duration is { } d && d >= MinLength && d <= MaxLength)
                     .GroupBy(SongKey))
        {
            // Of several copies, keep the one with the most complete tags.
            var track = group.OrderBy(t => t.Current.MissingFields().Count).First();
            var tags = track.Current;
            var title = tags.Title ?? track.ParsedName.Title;
            var text = $"{title} {tags.Album}";
            var year = OriginalYear(track, request.LibraryRoots, request.Year);

            if (avoid?.IsMatch(text) == true) continue; // avoided words always rule a song out

            var pop = popularity?.GetValueOrDefault(group.Key);
            if (request.AvoidExplicit && pop?.Explicit == true) continue;

            // Theme: a keyword in the title counts most, in the album name a little less.
            var keywordFit = keywords is null ? 0 : keywords.IsMatch(title) ? 1 : keywords.IsMatch(tags.Album ?? "") ? 0.7 : 0;
            var genreFit = GenreFit(tags.Genre, theme.Genres);
            var themeFit = theme.Genres.Count == 0
                ? (keywords is null ? 0.5 : keywordFit)
                : Math.Min(1, 0.7 * genreFit + 0.6 * keywordFit);

            // Does the song fit the theme itself? Its years (for themes like "80s night") and its words or genres.
            var inThemeYears = theme.UseCrowdEra
                || (year is not null && year >= (theme.FromYear ?? int.MinValue) && year <= (theme.ToYear ?? int.MaxValue));
            var hasWordsOrGenres = theme.Keywords.Count > 0 || theme.Genres.Count > 0;
            var wordsOrGenresFit = !hasWordsOrGenres || keywordFit > 0 || genreFit >= 1;
            var fits = inThemeYears && (theme.KeywordsRequired ? keywordFit > 0 : wordsOrGenresFit);
            if (!fits && onlyMatches) continue;

            // Era: the theme's own years if it has them (fading out either side when the theme is loose),
            // otherwise the crowd's nostalgia window.
            var eraFit = !theme.UseCrowdEra
                ? (year is null ? 0.2 : Fade(year.Value, theme.FromYear ?? int.MinValue, theme.ToYear ?? int.MaxValue, 3.0))
                : request.IsEveryone ? 1
                : year is null ? 0.35
                : eras.Max(e => Fade(year.Value, e.From, e.To, 4.0)); // the best fit among the chosen age groups

            var popFit = pop?.Score ?? 0.5; // unknown: neither helps nor hurts
            var score = 0.40 * themeFit + 0.35 * eraFit + 0.25 * popFit;
            if (!fits) score *= 1 - strictness; // the looser the theme, the more other songs get mixed in

            var reason = Reason(keywordFit, genreFit, tags.Genre, year, eraFit, theme, request.Crowd, pop);
            if (!fits) reason = "Outside the theme · " + reason;
            ranked.Add(new RankedTrack(track, score, reason, year, fits));
        }

        return ranked.OrderByDescending(r => r.Score).ToList();
    }

    /// <summary>
    /// Builds a playlist close to the target length: good matches first (with some variety from the seed), a limit per
    /// artist, and never the same artist twice in a row.
    /// </summary>
    public static Playlist Build(
        IEnumerable<TrackFile> library, PlaylistRequest request, IReadOnlyDictionary<string, Popularity>? popularity = null)
    {
        var ranked = Rank(library, request, popularity);
        var random = new Random(request.Seed);
        var sizes = new Dictionary<RankedTrack, long>();
        var sizeOf = request.TargetBytes is null ? null : new Func<RankedTrack, long>(r =>
            sizes.TryGetValue(r, out var b) ? b : sizes[r] = Rekordbox.UsbSize.TrackBytes(r.Track));

        // Without a time limit, judge the length from the size, using the room the best matches take per hour.
        var hours = request.Target.TotalHours;
        if (!request.LimitTime && sizeOf is not null)
        {
            var sample = ranked.Take(100).ToList();
            var perHour = sample.Sum(sizeOf) / Math.Max(1e-6, sample.Sum(r => r.Duration.TotalHours));
            hours = perHour > 0 ? request.TargetBytes!.Value / perHour : 0;
        }
        var maxPerArtist = Math.Max(2, (int)Math.Ceiling(hours * 1.5));

        // Shake the order a little so "Regenerate" gives a different playlist, while good matches still come first.
        var order = ranked.OrderByDescending(r => r.Score * (0.8 + 0.4 * random.NextDouble())).ToList();

        var chosen = new List<RankedTrack>();
        var perArtist = new Dictionary<string, int>();
        var total = TimeSpan.Zero;
        long bytes = 0;
        var full = false;
        foreach (var r in order)
        {
            if (request.LimitTime && total >= request.Target) break;
            if (request.LimitTime && total + r.Duration > request.Target + Overrun) continue;
            var artist = ArtistKey(r);
            if (perArtist.GetValueOrDefault(artist) >= maxPerArtist) continue;
            if (sizeOf is not null)
            {
                // Never over the size: a stick that's too small fails the export. Smaller songs may still fit.
                var size = sizeOf(r);
                if (bytes + size > request.TargetBytes) { full = true; continue; }
                bytes += size;
            }
            perArtist[artist] = perArtist.GetValueOrDefault(artist) + 1;
            chosen.Add(r);
            total += r.Duration;
        }

        return new Playlist(SpreadArtists(chosen), request.Target)
        {
            Candidates = ranked.Count,
            ThemeMatches = ranked.Count(r => r.FitsTheme),
            Bytes = bytes,
            StoppedBySize = full && (!request.LimitTime || total < request.Target),
        };
    }

    /// <summary>Reorders songs so the same artist never plays twice in a row, keeping the order otherwise.</summary>
    public static IReadOnlyList<RankedTrack> SpreadArtists(IReadOnlyList<RankedTrack> tracks)
    {
        var pool = tracks.ToList();
        var result = new List<RankedTrack>(pool.Count);
        while (pool.Count > 0)
        {
            var last = result.Count > 0 ? ArtistKey(result[^1]) : null;
            var next = pool.FindIndex(t => ArtistKey(t) != last);
            if (next < 0) next = 0; // only that artist is left
            result.Add(pool[next]);
            pool.RemoveAt(next);
        }
        return result;
    }

    private static string ArtistKey(RankedTrack t) => MatchScorer.Normalize(t.Artist);

    /// <summary>1 inside the range, fading out over a few years either side.</summary>
    private static double Fade(int year, int from, int to, double years) =>
        year < from ? Math.Exp(-(from - year) / years) : year > to ? Math.Exp(-(year - to) / years) : 1;

    [GeneratedRegex(@"(?<![\d-])(19[5-9]\d|20\d\d)(?![\d-])")]
    private static partial Regex YearInName();

    /// <summary>
    /// When the song was out. Year tags are often a reissue or remaster date, but a song on "1984. Now That's What I Call
    /// Music! 2 [2019 Reissue]" was a hit in 1984, so the earliest year found in the tag, the album name and the song's
    /// own folders (up to two levels, never the library folder itself) wins. Ranges like "1983-2024" are ignored.
    /// </summary>
    public static int? OriginalYear(TrackFile track, IReadOnlyList<string> libraryRoots, int currentYear)
    {
        var years = new List<int>();
        if (track.Current.Year is { } tagYear and > 0) years.Add((int)tagYear);

        var names = new List<string?> { track.Current.Album };
        var folder = Path.GetDirectoryName(track.Path);
        for (var level = 0; level < 2 && !string.IsNullOrEmpty(folder); level++)
        {
            if (libraryRoots.Any(r => string.Equals(Path.TrimEndingDirectorySeparator(r), Path.TrimEndingDirectorySeparator(folder), StringComparison.OrdinalIgnoreCase)))
                break;
            names.Add(Path.GetFileName(folder));
            folder = Path.GetDirectoryName(folder);
        }

        foreach (var name in names.Where(n => !string.IsNullOrEmpty(n)))
            foreach (Match m in YearInName().Matches(name!))
                years.Add(int.Parse(m.Value));

        var plausible = years.Where(y => y >= 1950 && y <= currentYear).ToList();
        return plausible.Count == 0 ? null : plausible.Min();
    }

    private static double GenreFit(string? genre, IReadOnlyList<string> wanted)
    {
        if (wanted.Count == 0) return 0;
        if (string.IsNullOrWhiteSpace(genre)) return 0.4; // unknown genre: maybe
        return wanted.Any(w => genre.Contains(w, StringComparison.OrdinalIgnoreCase) || w.Contains(genre, StringComparison.OrdinalIgnoreCase)) ? 1 : 0;
    }

    /// <summary>Whole-word, case-insensitive match for any of the phrases ("bat" doesn't match "acrobat").</summary>
    private static Regex? Matcher(IReadOnlyList<string> phrases)
    {
        var parts = phrases.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => Regex.Escape(p.Trim())).ToList();
        return parts.Count == 0 ? null : new Regex($@"\b({string.Join("|", parts)})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static string Reason(double keywordFit, double genreFit, string? genre, int? year, double eraFit,
                                 PlaylistTheme theme, Crowd crowd, Popularity? pop)
    {
        var parts = new List<string>();
        if (keywordFit >= 1) parts.Add($"{theme.Name} title");
        else if (keywordFit > 0) parts.Add($"{theme.Name} album");
        if (genreFit >= 1) parts.Add(genre!);
        if (year is not null && !theme.UseCrowdEra) parts.Add(year.Value.ToString());
        else if (year is not null && !crowd.IsEveryone && eraFit >= 1) parts.Add($"{year} suits {crowd.Name}");
        if (pop is { Score: >= 0.85 }) parts.Add("very popular");
        else if (pop is { Score: >= 0.75 }) parts.Add("popular");
        return parts.Count == 0 ? "Fills the time" : string.Join(" · ", parts);
    }
}
