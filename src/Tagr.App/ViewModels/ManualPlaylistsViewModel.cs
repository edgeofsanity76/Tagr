using Tagr.Core.Models;
using Tagr.Core.Playlists;

namespace Tagr.App.ViewModels;

/// <summary>
/// Hand-made playlists: pick one from the list (or make a new one), add songs from the library, drag to reorder.
/// Changes are saved straight away.
/// </summary>
/// <summary>A saved playlist as shown in the list (an app-side type, so the XAML compiler can bind to it).</summary>
public sealed class SavedPlaylistItem(SavedPlaylist playlist) : ObservableObject
{
    private double _progress;
    private string _progressText = "";
    private bool _exporting;

    public SavedPlaylist Playlist { get; } = playlist;
    public string Name => Playlist.Name;
    public string Summary => Playlist.Summary;
    public string Label => Playlist.Name + Environment.NewLine + Playlist.Summary;
    public override string ToString() => Label;

    /// <summary>How far its export has got (0–100), while one runs.</summary>
    public double Progress { get => _progress; set => SetProperty(ref _progress, value); }

    /// <summary>"Copying 40%", "Exported", "Didn't finish"… Empty when there's nothing to say.</summary>
    public string ProgressText { get => _progressText; set { if (SetProperty(ref _progressText, value)) OnPropertyChanged(nameof(HasProgressText)); } }

    public bool IsExporting { get => _exporting; set => SetProperty(ref _exporting, value); }

    public bool HasProgressText => _progressText.Length > 0;
}

public sealed class ManualPlaylistsViewModel : PlaylistEditorViewModel
{
    /// <summary>Export progress by playlist name, kept while the list is rebuilt.</summary>
    private readonly Dictionary<string, (double Progress, string Text, bool Running)> _exportStates = new(StringComparer.OrdinalIgnoreCase);

    protected override void OnPlaylistProgress(string name, double progress, string text, bool running)
    {
        _exportStates[name] = (progress, text, running);
        if (Items.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)) is { } item) Apply(item);
    }

    private void Apply(SavedPlaylistItem item)
    {
        if (!_exportStates.TryGetValue(item.Name, out var s)) return;
        item.Progress = s.Progress;
        item.ProgressText = s.Text;
        item.IsExporting = s.Running;
    }

    private List<SavedPlaylistItem>? _items;

    /// <summary>The saved playlists for the list on the left.</summary>
    public IReadOnlyList<SavedPlaylistItem> Items => _items ??= Sorted(SavedPlaylists.Where(Matches))
        .Select(p => { var i = new SavedPlaylistItem(p); Apply(i); return i; }).ToList();

    private string _search = "";

    /// <summary>A playlist matches the search by its name, or by a song in it (artist, title or file name).</summary>
    private bool Matches(SavedPlaylist p) =>
        _search.Length == 0
        || p.Name.Contains(_search, StringComparison.CurrentCultureIgnoreCase)
        || SongText(p).Contains(_search, StringComparison.CurrentCultureIgnoreCase);

    private readonly Dictionary<string, (DateTime Modified, string Text)> _songText = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The playlist file's text ("Artist - Title" lines and paths), read once per change of the file.</summary>
    private string SongText(SavedPlaylist p)
    {
        if (_songText.TryGetValue(p.Path, out var known) && known.Modified == p.Modified) return known.Text;
        string text;
        try { text = File.ReadAllText(p.Path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { text = ""; }
        _songText[p.Path] = (p.Modified, text);
        return text;
    }
    private int _sortIndex;

    /// <summary>Only playlists whose name, or one of whose songs, contains this.</summary>
    public string Search { get => _search; set { if (SetProperty(ref _search, (value ?? "").Trim())) Refresh(selectName: _selected?.Name); } }

    /// <summary>0 recent first, 1 by name, 2 most tracks, 3 longest.</summary>
    public int SortIndex { get => _sortIndex; set { if (value >= 0 && SetProperty(ref _sortIndex, value)) Refresh(selectName: _selected?.Name); } }

    private IEnumerable<SavedPlaylist> Sorted(IEnumerable<SavedPlaylist> lists) => _sortIndex switch
    {
        1 => lists.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase),
        2 => lists.OrderByDescending(p => p.Songs),
        3 => lists.OrderByDescending(p => p.Length),
        _ => lists.OrderByDescending(p => p.Modified),
    };

    /// <summary>The list's selection.</summary>
    public SavedPlaylistItem? SelectedItem
    {
        get => _selected is null ? null : Items.FirstOrDefault(i => i.Playlist.Name == _selected.Name);
        set { if (value is not null) Selected = value.Playlist; }
    }

    private SavedPlaylist? _selected;
    private string? _savedAs;

    /// <summary>The playlist being edited, from the list on the left.</summary>
    public SavedPlaylist? Selected
    {
        get => _selected;
        set
        {
            if (Equals(_selected, value) || value is null) return;
            // The same playlist with fresh counts (after it was just saved): keep what's open instead of reloading it,
            // which would undo a sort and lose the place in the list.
            var same = _selected is not null && _selected.Name == value.Name && _savedAs == value.Name;
            _selected = value;
            if (same) return;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedItem));
            _ = OpenAsync(value.Path, value.Name, addToCurrent: false);
        }
    }

    public bool HasSelection => _savedAs is not null;

    /// <summary>Starts a new, empty playlist with a name that isn't taken.</summary>
    public void New(string? baseName = null, string description = "")
    {
        var first = string.IsNullOrWhiteSpace(baseName) ? "New playlist" : PlaylistStore.SafeName(baseName.Trim());
        var name = first;
        for (var n = 2; Store.Exists(name); n++) name = $"{first} {n}";
        Loading = true;
        Rows.Clear();
        PlaylistName = name;
        Description = description;
        Loading = false;
        Store.Save(name, Array.Empty<RankedTrack>(), description);
        _savedAs = name;
        Refresh(selectName: name);
    }

    public override async Task OpenAsync(string path, string name, bool addToCurrent)
    {
        await base.OpenAsync(path, name, addToCurrent);
        if (!addToCurrent) _savedAs = name;
        OnPropertyChanged(nameof(HasSelection));
    }

    /// <summary>Adds library songs to the playlist being edited.</summary>
    public void Add(IEnumerable<TrackFile> tracks)
    {
        if (_savedAs is null) New();
        var added = AddTracks(tracks);
        StatusText = added == 0 ? "Already in the playlist" : $"Added {added:N0}";
    }

    /// <summary>Adds songs to a saved playlist (from a right-click), whether or not it is the one open.</summary>
    public async Task AddToSavedAsync(SavedPlaylist playlist, IReadOnlyList<TrackFile> tracks)
    {
        if (string.Equals(_savedAs, playlist.Name, StringComparison.Ordinal))
        {
            Add(tracks);
            return;
        }
        var library = App.Library.AllTracks;
        var existing = await Task.Run(() => PlaylistTracks.Resolve(PlaylistReader.ReadM3u(playlist.Path), library));
        var paths = existing.Select(t => t.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = tracks.Where(t => paths.Add(t.Path)).ToList();
        var year = DateTime.Now.Year;
        var all = existing.Concat(added).Select(t => new RankedTrack(t, 0, "", PlaylistBuilder.OriginalYear(t, App.Settings.LibraryFolders, year)));
        try
        {
            Store.Save(playlist.Name, all, PlaylistStore.ReadDescription(playlist.Path));
            StatusText = $"Added {added.Count:N0} to {playlist.Name}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Couldn't save: {ex.Message}";
        }
        Refresh(selectName: _savedAs);
    }

    /// <summary>Re-reads the list's counts and times after the open playlist was saved, keeping the selection.</summary>
    private void RefreshItems()
    {
        _items = null;
        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(SelectedItem));
    }

    public override void RenameSaved(string oldName, string newName)
    {
        base.RenameSaved(oldName, newName);
        if (string.Equals(_savedAs, oldName, StringComparison.Ordinal)) _savedAs = PlaylistStore.SafeName(newName);
        Refresh(selectName: _savedAs);
    }

    public override void DeleteSaved(string name)
    {
        base.DeleteSaved(name);
        if (string.Equals(_savedAs, name, StringComparison.Ordinal))
        {
            _savedAs = null;
            Loading = true;
            Rows.Clear();
            PlaylistName = "";
            Loading = false;
        }
        Refresh(selectName: null);
    }

    /// <summary>Re-reads the saved playlists (e.g. after the Smart playlist page saved one).</summary>
    /// <summary>Saves songs as a new playlist (with a name not in use) and opens it.</summary>
    public void CreateFrom(string name, IReadOnlyList<TrackFile> tracks, string description)
    {
        var first = PlaylistStore.SafeName(string.IsNullOrWhiteSpace(name) ? "New playlist" : name.Trim());
        var unique = first;
        for (var n = 2; Store.Exists(unique); n++) unique = $"{first} {n}";
        Store.Save(unique, tracks.Select(t => new RankedTrack(t, 0, "")), description);
        Refresh();
        if (SavedPlaylists.FirstOrDefault(p => p.Name == unique) is { } saved) Selected = saved;
        StatusText = $"Made \"{unique}\" with {tracks.Count:N0} songs";
    }

    public void Refresh(string? selectName = null)
    {
        _items = null;
        OnPropertyChanged(nameof(SavedPlaylists));
        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(HasSelection));
        if (selectName is not null)
        {
            _selected = SavedPlaylists.FirstOrDefault(p => p.Name == PlaylistStore.SafeName(selectName));
            OnPropertyChanged(nameof(Selected));
            OnPropertyChanged(nameof(SelectedItem));
        }
    }

    // Typing a new name renames the saved playlist.
    protected override void OnNameChanged()
    {
        if (Loading || _savedAs is null || string.IsNullOrWhiteSpace(PlaylistName)) return;
        var safe = PlaylistStore.SafeName(PlaylistName);
        if (safe == _savedAs || Store.Exists(safe)) return;
        try
        {
            Store.Rename(_savedAs, safe);
            _savedAs = safe;
            Refresh(selectName: safe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Couldn't rename: {ex.Message}";
        }
    }

    // Every change (add, remove, reorder) is saved straight away.
    protected override void OnRowsEdited()
    {
        if (_savedAs is null) return;
        try
        {
            Store.Save(_savedAs, Rows.Select(r => r.Track), Description);
            OnPropertyChanged(nameof(SavedPlaylists));
            RefreshItems();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Couldn't save: {ex.Message}";
        }
    }
}
