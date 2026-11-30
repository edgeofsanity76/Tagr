namespace Tagr.Core.Playlists;

/// <summary>
/// What a playlist is for: words to look for in titles and albums, genres that suit it, and optionally a range of
/// release years. All of it can be edited before generating.
/// </summary>
public sealed record PlaylistTheme
{
    public required string Name { get; init; }

    /// <summary>Words that make a song fit, found in its title or album (for example "christmas", "santa").</summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];

    /// <summary>Genres that suit the theme, matched loosely ("dance" matches "Dance" and "Dance/Electronic").</summary>
    public IReadOnlyList<string> Genres { get; init; } = [];

    /// <summary>Words that rule a song out (for example "christmas" for a summer party).</summary>
    public IReadOnlyList<string> Avoid { get; init; } = [];

    /// <summary>Only songs released in these years, when set (for example 1980 to 1989 for an 80s night).</summary>
    public int? FromYear { get; init; }
    public int? ToYear { get; init; }

    /// <summary>When true only songs that match a keyword are used (a Christmas playlist must be Christmas songs).</summary>
    public bool KeywordsRequired { get; init; }

    /// <summary>
    /// Where the strictness slider starts: fully strict for themes that only make sense with their own songs
    /// (Christmas, Halloween, a decade night), halfway for the rest.
    /// </summary>
    public double DefaultStrictness => KeywordsRequired || !UseCrowdEra ? 1.0 : 0.5;

    /// <summary>The theme follows the crowd's era (false for themes with their own years, like an 80s night).</summary>
    public bool UseCrowdEra => FromYear is null && ToYear is null;

    private static readonly string[] Christmassy =
        ["christmas", "xmas", "santa", "santa claus", "sleigh", "reindeer", "mistletoe", "jingle bell", "jingle bells", "noel", "holly jolly",
         "winter wonderland", "rudolph", "frosty", "silent night", "snowman", "let it snow", "white christmas", "feliz navidad", "deck the halls"];

    private static readonly string[] Upbeat = ["Pop", "Dance", "Disco", "Electro", "House", "Hip-Hop", "Rap", "R&B", "Funk", "Soul"];

    /// <summary>Ready-made themes for common events.</summary>
    public static IReadOnlyList<PlaylistTheme> Presets { get; } =
    [
        new()
        {
            Name = "Birthday party",
            Keywords = ["birthday", "party", "celebrate", "celebration", "dance", "tonight", "happy", "good time", "feeling", "fun"],
            Genres = Upbeat,
            Avoid = [.. Christmassy, "funeral", "goodbye", "cry"],
        },
        new()
        {
            Name = "Christmas",
            Keywords = Christmassy,
            KeywordsRequired = true,
        },
        new()
        {
            Name = "Wedding",
            Keywords = ["love", "wedding", "marry", "forever", "heart", "together", "kiss", "baby", "dance", "celebrate"],
            Genres = ["Pop", "Soul", "R&B", "Dance", "Disco", "Funk", "Rock"],
            Avoid = [.. Christmassy, "break up", "breakup", "cheat", "goodbye", "divorce", "alone", "lonely", "losing", "kill", "tears", "cry", "leave me", "without you"],
        },
        new()
        {
            Name = "Halloween",
            Keywords = ["halloween", "ghost", "monster", "witch", "zombie", "thriller", "spooky", "devil", "dead", "fear", "scream", "vampire", "night", "dark", "evil", "bat"],
            KeywordsRequired = true,
        },
        new()
        {
            Name = "80s night",
            Genres = ["Pop", "Rock", "Synth", "New Wave", "Dance", "Disco"],
            Avoid = Christmassy,
            FromYear = 1980,
            ToYear = 1989,
        },
        new()
        {
            Name = "90s night",
            Genres = ["Pop", "Rock", "Dance", "Britpop", "Alternative", "R&B", "Hip-Hop"],
            Avoid = Christmassy,
            FromYear = 1990,
            ToYear = 1999,
        },
        new()
        {
            Name = "Kids' party",
            Keywords = ["party", "dance", "happy", "fun", "song", "kids", "disney", "move", "jump", "shake", "clap", "summer"],
            Genres = ["Pop", "Dance", "Kids", "Children", "Soundtrack", "Films/Games"],
            Avoid = [.. Christmassy, "sex", "drunk", "drug", "kill", "hell"],
        },
        new()
        {
            Name = "Chill / dinner",
            Keywords = ["slow", "easy", "chill", "dream", "sunset", "morning", "home", "sweet"],
            Genres = ["Soul", "Jazz", "Acoustic", "Folk", "Chill", "Lounge", "R&B", "Singer", "Easy"],
            Avoid = Christmassy,
        },
        new()
        {
            Name = "Summer BBQ",
            Keywords = ["summer", "sun", "sunshine", "beach", "holiday", "island", "hot", "party", "good", "feeling"],
            Genres = ["Pop", "Reggae", "Dance", "Latin", "Funk", "Soul"],
            Avoid = Christmassy,
        },
        new()
        {
            Name = "New Year's Eve",
            Keywords = ["new year", "tonight", "party", "celebrate", "midnight", "countdown", "forever", "young", "time", "night"],
            Genres = Upbeat,
        },
        new()
        {
            Name = "Anything (no theme)",
            Avoid = Christmassy,
        },
    ];
}
