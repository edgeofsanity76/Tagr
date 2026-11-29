namespace Tagr.Core.Models;

/// <summary>An MP3 file found during a scan, with its current tags and (when it could be read) its length.</summary>
public sealed record TrackFile(string Path, TagData Current, ParsedName ParsedName, string? Error = null, TimeSpan? Duration = null)
{
    public string FileName => System.IO.Path.GetFileName(Path);

    public bool HasError => Error is not null;

    /// <summary>
    /// The query used to look this song up: existing tags win, and the file name fills the gaps.
    /// </summary>
    public TrackQuery ToQuery() => new(
        Artist: TagData.IsBlank(Current.Artist) ? ParsedName.Artist : Current.Artist,
        Title: TagData.IsBlank(Current.Title) ? ParsedName.Title : Current.Title!,
        Album: Current.Album);
}

/// <summary>Artist, title and track number guessed from a file name.</summary>
public sealed record ParsedName(string? Artist, string Title, uint? TrackNumber);

/// <summary>What we search a metadata provider for.</summary>
public sealed record TrackQuery(string? Artist, string Title, string? Album);
