namespace Tagr.Core.Playlists;

/// <summary>Orders songs so each one is in a key that mixes well with the one before (Camelot wheel).</summary>
public static class HarmonicOrder
{
    /// <summary>Same key, one step round the wheel, or the relative major/minor (e.g. 8A → 8A, 7A, 9A, 8B).</summary>
    public static bool Compatible(string? a, string? b)
    {
        if (Parse(a) is not { } x || Parse(b) is not { } y) return false;
        if (x.Letter == y.Letter)
        {
            var d = Math.Abs(x.Number - y.Number);
            return d is 0 or 1 or 11;
        }
        return x.Number == y.Number;
    }

    /// <summary>
    /// Greedy walk: starts with the first song, then repeatedly takes the next compatible song (closest tempo first).
    /// When nothing compatible is left it takes the next song in the original order. Songs keep their original
    /// order wherever the keys allow.
    /// </summary>
    public static List<T> Order<T>(IReadOnlyList<T> songs, Func<T, string?> camelot, Func<T, double?> bpm)
    {
        var left = songs.ToList();
        var result = new List<T>(songs.Count);
        if (left.Count == 0) return result;
        var current = left[0];
        left.RemoveAt(0);
        result.Add(current);
        while (left.Count > 0)
        {
            var key = camelot(current);
            var tempo = bpm(current);
            var next = left
                .Select((s, i) => (Song: s, Index: i))
                .Where(t => Compatible(key, camelot(t.Song)))
                .OrderBy(t => tempo is { } b && bpm(t.Song) is { } c ? Math.Abs(b - c) : 1000)
                .ThenBy(t => t.Index)
                .Select(t => (int?)t.Index)
                .FirstOrDefault() ?? 0;
            current = left[next];
            left.RemoveAt(next);
            result.Add(current);
        }
        return result;
    }

    /// <summary>"8A" → (8, 'A'); null if not a Camelot code.</summary>
    public static (int Number, char Letter)? Parse(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        code = code.Trim().ToUpperInvariant();
        var letter = code[^1];
        if (letter is not ('A' or 'B') || !int.TryParse(code[..^1], out var n) || n is < 1 or > 12) return null;
        return (n, letter);
    }

    /// <summary>All 24 codes: 1A, 1B, 2A … 12B.</summary>
    public static IReadOnlyList<string> AllCodes { get; } =
        Enumerable.Range(1, 12).SelectMany(n => new[] { $"{n}A", $"{n}B" }).ToList();
}
