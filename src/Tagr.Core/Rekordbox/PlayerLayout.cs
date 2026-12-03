namespace Tagr.Core.Rekordbox;

/// <summary>
/// What a player's browser shows for an export: the browse categories (in order) and the sort options (in order).
/// Rekordbox sets these under Preferences &gt; Devices; they are stored in the menu table (17) and table 18 of export.pdb.
/// </summary>
public sealed record PlayerLayout(IReadOnlyList<string> Categories, IReadOnlyList<string> Sorts)
{
    /// <summary>Browse categories that can be shown, by name (as rekordbox lists them).</summary>
    public static IReadOnlyList<string> AllCategories { get; } =
        ["ARTIST", "ALBUM", "TRACK", "GENRE", "BPM", "KEY", "YEAR", "RATING", "TIME", "BITRATE", "PLAYLIST", "HISTORY",
         "SEARCH", "FOLDER", "DATE ADDED", "REMIXER", "LABEL", "ORIGINAL ARTIST", "COLOR", "FILE NAME", "HOT CUE BANK"];

    /// <summary>Sort options that can be offered, by name.</summary>
    public static IReadOnlyList<string> AllSorts { get; } =
        ["DEFAULT", "ALPHABET", "ARTIST", "ALBUM", "BPM", "GENRE", "KEY", "RATING", "TIME", "BITRATE", "COMMENTS",
         "REMIXER", "LABEL", "ORIGINAL ARTIST", "COLOR", "DJ PLAY COUNT", "DATE ADDED"];

    /// <summary>What rekordbox wrote in the reference export.</summary>
    public static PlayerLayout Default { get; } = new(
        ["ARTIST", "YEAR", "TRACK", "PLAYLIST", "HISTORY", "SEARCH", "FOLDER"],
        ["DEFAULT", "ALPHABET", "ARTIST", "BPM", "GENRE"]);

    /// <summary>
    /// Categories every export includes: players grey out their search button when SEARCH isn't one of the categories.
    /// </summary>
    public static IReadOnlyList<string> Required { get; } = ["SEARCH"];

    /// <summary>The categories to export: the chosen ones, then any required one that wasn't chosen.</summary>
    public IReadOnlyList<string> ExportedCategories => [.. Categories, .. Required.Where(r => !Categories.Contains(r))];

    internal static ushort Id(string name) =>
        PdbRows.DefaultColumns.First(c => c.Name == name).Id;
}
