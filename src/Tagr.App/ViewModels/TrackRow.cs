using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Tagr.Core.Models;

namespace Tagr.App.ViewModels;

/// <summary>One row in the library list.</summary>
public sealed class TrackRow : AnalysedRow
{
    private const string Dash = "—";

    public TrackRow(TrackFile file)
    {
        File = file;
        Rating = file.Current.Rating ?? App.Ratings.Get(file.Path);
        var missing = file.Current.MissingFields();

        Title = file.Current.Title ?? file.ParsedName.Title;
        Artist = file.Current.Artist ?? Dash;
        Album = file.Current.Album ?? Dash;
        Year = file.Current.Year?.ToString() ?? Dash;
        Genre = file.Current.Genre ?? Dash;
        MissingCount = missing.Count;

        (StatusText, StatusTooltip, StatusBrushKey) = file.HasError
            ? ("Unreadable", file.Error!, "SystemFillColorCriticalBrush")
            : missing.Count == 0
                ? ("Complete", "All key tags are present.", "SystemFillColorSuccessBrush")
                : ($"{missing.Count} missing", "Missing: " + string.Join(", ", missing), "SystemFillColorCautionBrush");
    }

    public TrackFile File { get; }
    public string Title { get; }
    public string Artist { get; }
    public string Album { get; }
    public string Year { get; }
    public string Genre { get; }
    public string FileName => File.FileName;
    public string AlbumArtist => File.Current.AlbumArtist ?? Dash;
    public string TrackNo => File.Current.TrackNumber?.ToString() ?? Dash;
    public string Disc => File.Extra?.Disc?.ToString() ?? Dash;
    public string Composer => File.Extra?.Composer ?? Dash;
    public string Comment => File.Extra?.Comment ?? Dash;
    public string DurationText => File.Duration is { } d ? (d.TotalHours >= 1 ? d.ToString(@"h\:mm\:ss") : d.ToString(@"m\:ss")) : Dash;
    public string BitrateText => File.Extra is { Bitrate: > 0 } e ? $"{e.Bitrate} kbps" : Dash;
    public string Folder => System.IO.Path.GetDirectoryName(File.Path) ?? "";
    public string AddedText => File.Extra?.Added.ToString("yyyy-MM-dd") ?? Dash;
    public int MissingCount { get; }
    public bool HasIssues => MissingCount > 0 || File.HasError;
    public string StatusText { get; }
    public string StatusTooltip { get; }
    private string StatusBrushKey { get; }

    public Brush StatusBrush => (Brush)Application.Current.Resources[StatusBrushKey];

    public bool Matches(string filter) =>
        filter.Length == 0
        || Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
        || Artist.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
        || Album.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
        || FileName.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
}
