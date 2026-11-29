namespace Tagr.Core.Playlists;

/// <summary>
/// Who the playlist is for. People tend to love the songs that were around when they were roughly 12 to 25, so each
/// crowd gets a "nostalgia window" of release years worked out from its ages and the current year.
/// </summary>
public sealed record Crowd(string Name, int MinAge, int MaxAge, bool FamilyFriendly = false)
{
    public const int NostalgiaFromAge = 12;
    public const int NostalgiaToAge = 25;

    /// <summary>A crowd of every age: no era is favoured.</summary>
    public bool IsEveryone => MinAge <= 0 && MaxAge >= 100;

    /// <summary>The release years this crowd is most likely to know and love.</summary>
    public (int From, int To) Window(int currentYear)
    {
        if (IsEveryone) return (1900, currentYear);
        var from = currentYear - MaxAge + NostalgiaFromAge;
        var to = currentYear - MinAge + NostalgiaToAge;
        // Children haven't had a nostalgia window yet; they know what's popular now.
        if (MaxAge < NostalgiaFromAge + 6) from = Math.Min(from, currentYear - 8);
        return (Math.Min(from, currentYear), Math.Min(to, currentYear));
    }

    public static IReadOnlyList<Crowd> Presets { get; } =
    [
        new("Everyone (mixed ages)", 0, 100),
        new("Kids (5-12)", 5, 12, FamilyFriendly: true),
        new("Teens (13-17)", 13, 17, FamilyFriendly: true),
        new("18-30", 18, 30),
        new("30-45", 30, 45),
        new("45-60", 45, 60),
        new("60+", 60, 85),
    ];
}
