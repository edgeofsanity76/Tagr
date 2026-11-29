using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Tagr.Core.Models;

namespace Tagr.Core.Matching;

/// <summary>Scores how well a provider's candidate matches the song we searched for (0 to 1).</summary>
public static partial class MatchScorer
{
    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]")]
    private static partial Regex Bracketed();

    [GeneratedRegex(@"\s(feat\.?|ft\.?|featuring)\s.*$")]
    private static partial Regex Featuring();

    [GeneratedRegex(@"\s-\s.*(remaster|version|edit|mix|live|mono|stereo).*$")]
    private static partial Regex VersionSuffix();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NonAlphaNum();

    public static double Score(TrackQuery query, TagData candidate)
    {
        var title = Similarity(query.Title, candidate.Title);
        if (string.IsNullOrWhiteSpace(query.Artist))
            return title * 0.85; // without an artist we can never be fully sure

        var artist = Similarity(query.Artist, candidate.Artist);
        return 0.65 * title + 0.35 * artist;
    }

    /// <summary>
    /// How literally a candidate matches the song, used to choose between candidates that <see cref="Score"/> rates equally.
    /// Unlike <see cref="Score"/> it keeps bracketed text and version suffixes, so "Song 2" is closer to "Song 2" than to
    /// "Song 2 (2012 Remaster)". The album only counts when the file already has one.
    /// </summary>
    public static double Closeness(TrackQuery query, TagData candidate)
    {
        var title = LiteralSimilarity(query.Title, candidate.Title);
        var artist = string.IsNullOrWhiteSpace(query.Artist) ? title : LiteralSimilarity(query.Artist, candidate.Artist);
        if (string.IsNullOrWhiteSpace(query.Album))
            return 0.7 * title + 0.3 * artist;
        var album = LiteralSimilarity(query.Album, candidate.Album);
        return 0.55 * title + 0.25 * artist + 0.2 * album;
    }

    private static double LiteralSimilarity(string? a, string? b)
    {
        var x = Literal(a);
        var y = Literal(b);
        if (x.Length == 0 || y.Length == 0) return 0;
        return x == y ? 1 : Dice(x, y);
    }

    /// <summary>Lower-case, no accents or punctuation, but every word kept (including bracketed ones).</summary>
    private static string Literal(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var s = RemoveDiacritics(value.ToLowerInvariant().Replace("&", " and "));
        return NonAlphaNum().Replace(s, " ").Trim();
    }

    /// <summary>Lower-cases, strips accents, brackets, "feat." credits, remaster suffixes and punctuation.</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var s = value.ToLowerInvariant();
        s = Bracketed().Replace(s, " ");
        s = VersionSuffix().Replace(s, " ");
        s = Featuring().Replace(" " + s, " ");
        s = s.Replace("&", " and ");
        s = RemoveDiacritics(s);
        s = NonAlphaNum().Replace(s, " ").Trim();
        if (s.StartsWith("the ", StringComparison.Ordinal)) s = s[4..];
        return s;
    }

    public static double Similarity(string? a, string? b)
    {
        var x = Normalize(a);
        var y = Normalize(b);
        if (x.Length == 0 || y.Length == 0) return 0;
        if (x == y) return 1;

        var dice = Dice(x, y);
        if (x.Contains(y, StringComparison.Ordinal) || y.Contains(x, StringComparison.Ordinal))
            dice = Math.Max(dice, 0.85);
        return dice;
    }

    /// <summary>Dice coefficient over character bigrams; tolerant of small spelling differences.</summary>
    private static double Dice(string a, string b)
    {
        if (a.Length < 2 || b.Length < 2) return 0;
        var bigrams = new Dictionary<int, int>();
        for (var i = 0; i < a.Length - 1; i++)
        {
            var key = a[i] << 16 | a[i + 1];
            bigrams[key] = bigrams.GetValueOrDefault(key) + 1;
        }

        var overlap = 0;
        for (var i = 0; i < b.Length - 1; i++)
        {
            var key = b[i] << 16 | b[i + 1];
            if (bigrams.TryGetValue(key, out var count) && count > 0)
            {
                overlap++;
                bigrams[key] = count - 1;
            }
        }

        return 2.0 * overlap / (a.Length - 1 + b.Length - 1);
    }

    private static string RemoveDiacritics(string s)
    {
        var decomposed = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
