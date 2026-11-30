using Microsoft.UI.Xaml;

namespace Tagr.App.ViewModels;

/// <summary>A library column: its key (used in settings), heading and whether it is shown by default.</summary>
public sealed record LibraryColumn(string Key, string Header, bool Default);

/// <summary>
/// Which library columns are shown (right-click a column heading to change). Saved in settings.
/// Bound from XAML as static properties, like <see cref="AdaptiveLayout"/>.
/// </summary>
public sealed class LibraryColumns : ObservableObject
{
    public static IReadOnlyList<LibraryColumn> All { get; } =
    [
        new("Title", "Title", true),
        new("Artist", "Artist", true),
        new("Album", "Album", true),
        new("AlbumArtist", "Album artist", false),
        new("Year", "Year", true),
        new("Genre", "Genre", true),
        new("Track", "Track", false),
        new("Disc", "Disc", false),
        new("Composer", "Composer", false),
        new("Comment", "Comment", false),
        new("Bpm", "BPM", true),
        new("Key", "Key", true),
        new("Duration", "Time", false),
        new("Bitrate", "Bitrate", false),
        new("FileName", "File name", false),
        new("Folder", "Folder", false),
        new("Waveform", "Waveform", true),
        new("Added", "Added", false),
        new("Status", "Status", true),
    ];

    // Declared after All: static fields initialise in order and the constructor reads All.
    public static LibraryColumns Current { get; } = new();

    private HashSet<string> _shown;

    private LibraryColumns()
    {
        var saved = App.Settings.LibraryColumns;
        _shown = saved is { Count: > 0 }
            ? new HashSet<string>(saved, StringComparer.Ordinal)
            : All.Where(c => c.Default).Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
    }

    public bool IsShown(string key) => _shown.Contains(key);

    public void Set(string key, bool shown)
    {
        if (key == "Title" && !shown) return; // the song title always shows
        if (!(shown ? _shown.Add(key) : _shown.Remove(key))) return;
        Save();
    }

    public void Reset()
    {
        _shown = All.Where(c => c.Default).Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
        Save();
    }

    private void Save()
    {
        App.Settings.LibraryColumns = All.Where(c => _shown.Contains(c.Key)).Select(c => c.Key).ToList();
        App.SaveSettings();
        OnPropertyChanged(string.Empty);
    }

    public GridLength TitleWidth => IsShown("Title") ? new GridLength(3, GridUnitType.Star) : new GridLength(0);
    public Visibility TitleVisible => IsShown("Title") ? Visibility.Visible : Visibility.Collapsed;
    public GridLength ArtistWidth => IsShown("Artist") ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
    public Visibility ArtistVisible => IsShown("Artist") ? Visibility.Visible : Visibility.Collapsed;
    public GridLength AlbumWidth => IsShown("Album") ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
    public Visibility AlbumVisible => IsShown("Album") ? Visibility.Visible : Visibility.Collapsed;
    public GridLength AlbumArtistWidth => IsShown("AlbumArtist") ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
    public Visibility AlbumArtistVisible => IsShown("AlbumArtist") ? Visibility.Visible : Visibility.Collapsed;
    public GridLength YearWidth => IsShown("Year") ? new GridLength(56) : new GridLength(0);
    public Visibility YearVisible => IsShown("Year") ? Visibility.Visible : Visibility.Collapsed;
    public GridLength GenreWidth => IsShown("Genre") ? new GridLength(1.5, GridUnitType.Star) : new GridLength(0);
    public Visibility GenreVisible => IsShown("Genre") ? Visibility.Visible : Visibility.Collapsed;
    public GridLength TrackWidth => IsShown("Track") ? new GridLength(48) : new GridLength(0);
    public Visibility TrackVisible => IsShown("Track") ? Visibility.Visible : Visibility.Collapsed;
    public GridLength DiscWidth => IsShown("Disc") ? new GridLength(44) : new GridLength(0);
    public Visibility DiscVisible => IsShown("Disc") ? Visibility.Visible : Visibility.Collapsed;
    public GridLength ComposerWidth => IsShown("Composer") ? new GridLength(1.5, GridUnitType.Star) : new GridLength(0);
    public Visibility ComposerVisible => IsShown("Composer") ? Visibility.Visible : Visibility.Collapsed;
    public GridLength CommentWidth => IsShown("Comment") ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
    public Visibility CommentVisible => IsShown("Comment") ? Visibility.Visible : Visibility.Collapsed;
    public GridLength BpmWidth => IsShown("Bpm") ? new GridLength(64) : new GridLength(0);
    public Visibility BpmVisible => IsShown("Bpm") ? Visibility.Visible : Visibility.Collapsed;
    public GridLength KeyWidth => IsShown("Key") ? new GridLength(84) : new GridLength(0);
    public Visibility KeyVisible => IsShown("Key") ? Visibility.Visible : Visibility.Collapsed;
    public GridLength DurationWidth => IsShown("Duration") ? new GridLength(60) : new GridLength(0);
    public Visibility DurationVisible => IsShown("Duration") ? Visibility.Visible : Visibility.Collapsed;
    public GridLength BitrateWidth => IsShown("Bitrate") ? new GridLength(72) : new GridLength(0);
    public Visibility BitrateVisible => IsShown("Bitrate") ? Visibility.Visible : Visibility.Collapsed;
    public GridLength FileNameWidth => IsShown("FileName") ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
    public Visibility FileNameVisible => IsShown("FileName") ? Visibility.Visible : Visibility.Collapsed;
    public GridLength FolderWidth => IsShown("Folder") ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
    public Visibility FolderVisible => IsShown("Folder") ? Visibility.Visible : Visibility.Collapsed;
    public GridLength WaveformWidth => IsShown("Waveform") ? new GridLength(130) : new GridLength(0);
    public Visibility WaveformVisible => IsShown("Waveform") ? Visibility.Visible : Visibility.Collapsed;
    public GridLength AddedWidth => IsShown("Added") ? new GridLength(92) : new GridLength(0);
    public Visibility AddedVisible => IsShown("Added") ? Visibility.Visible : Visibility.Collapsed;
    public GridLength StatusWidth => IsShown("Status") ? new GridLength(120) : new GridLength(0);
    public Visibility StatusVisible => IsShown("Status") ? Visibility.Visible : Visibility.Collapsed;
}
