using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Tagr.App.ViewModels;
using Tagr.Core.Models;

namespace Tagr.App.Views;

/// <summary>Hand-made playlists: create, add songs, drag to reorder, play and export.</summary>
public sealed partial class ManualPlaylistsPage : Page
{
    private readonly SongSearch _songSearch;

    /// <summary>Click a column heading: sort the playlist by it (again to reverse).</summary>
    private void SongHeader_SortTapped(string key)
    {
        ViewModel.SortBy(key);
    }

    private void MarkSort(object? sender, EventArgs e) => SortHeaders.Mark(SongHeader, ViewModel.SortKey, ViewModel.SortDescending);

    private void SortHeader_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is string key) SongHeader_SortTapped(key);
    }

    private void SongSearch_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => _songSearch.Search(sender.Text);

    private readonly PlaylistCommands _commands;

    public ManualPlaylistsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => { ViewModel.SortChanged += MarkSort; MarkSort(null, EventArgs.Empty); };
        Unloaded += (_, _) => ViewModel.SortChanged -= MarkSort;
        _songSearch = new SongSearch(Songs, ViewModel, SongSearchCount);
        _commands = new PlaylistCommands(ViewModel, () => XamlRoot);
        TrackMenu.Attach(Songs, r => (r as PlaylistRow)?.Track.Track, rows => { foreach (var r in rows.OfType<PlaylistRow>()) ViewModel.Remove(r); });
        Loaded += (_, _) => ViewModel.Refresh(ViewModel.Selected?.Name);
    }

    public ManualPlaylistsViewModel ViewModel => App.ManualPlaylists;

    private async void New_Click(object sender, RoutedEventArgs e)
    {
        if (await PlaylistDialog.AskAsync(XamlRoot, "Create playlist", "Create", "New playlist", "") is { } answer)
            ViewModel.New(answer.Name, answer.Description);
    }
    // Rename, and edit the description.
    private async void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Selected is not { } p) return;
        if (await PlaylistDialog.AskAsync(XamlRoot, "Edit playlist", "Save", p.Name, ViewModel.Description) is not { } answer) return;
        ViewModel.Description = answer.Description;
        if (answer.Name != p.Name) await _commands.RenameToAsync(p.Name, answer.Name);
    }
    /// <summary>Deletes the selected playlists (one, or several at once after one question). The songs are kept.</summary>
    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        var names = SavedList.SelectedItems.OfType<SavedPlaylistItem>().Select(i => i.Name).ToList();
        if (names.Count == 0 && ViewModel.Selected is { } p) names.Add(p.Name);
        if (names.Count == 0) return;
        if (names.Count == 1) { await _commands.DeleteAsync(names[0]); return; }
        var list = string.Join(", ", names.Take(8)) + (names.Count > 8 ? $" and {names.Count - 8} more" : "");
        if (!await _commands.ConfirmAsync($"Delete {names.Count} playlists?", $"{list}\n\nThe songs themselves are not deleted.", $"Delete {names.Count}")) return;
        foreach (var name in names) ViewModel.DeleteSaved(name);
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) => ViewModel.Cancel();
    private void StopExport_Click(object sender, RoutedEventArgs e) => ViewModel.Cancel();
    private void Clear_Click(object sender, RoutedEventArgs e) => ViewModel.Clear();
    private void PlayAll_Click(object sender, RoutedEventArgs e) => _commands.PlayFrom(0);
    private void OpenMenu_Opening(object sender, object e) => _commands.FillOpenMenu(OpenMenu);
    private async void ExportFolder_Click(object sender, RoutedEventArgs e) => await _commands.ExportFolderAsync();
    private async void ExportUsb_Click(object sender, RoutedEventArgs e) => await _commands.ExportUsbAsync();
    private async void SaveM3u_Click(object sender, RoutedEventArgs e) => await _commands.SaveM3uAsync();
    private async void SaveRekordbox_Click(object sender, RoutedEventArgs e) => await _commands.SaveRekordboxXmlAsync();

    /// <summary>The playlists selected in the list (several with Ctrl- or Shift-click), with their songs.</summary>
    private async Task<IReadOnlyList<ExportPlaylist>?> SelectedForExportAsync()
    {
        var saved = SavedList.SelectedItems.OfType<SavedPlaylistItem>().Select(i => i.Playlist).ToList();
        if (saved.Count == 0)
        {
            await _commands.ConfirmAsync("Nothing selected", "Select one or more playlists in the list (Ctrl- or Shift-click for several).", null);
            return null;
        }
        // Save the playlist being edited first, so the export has its latest songs.
        if (ViewModel.CanSave) ViewModel.SaveCurrent();
        var lists = await ViewModel.LoadForExportAsync(saved);
        return lists.Any(l => l.Tracks.Count > 0) ? lists : null;
    }

    /// <summary>Several playlists selected: show what's selected instead of one playlist's songs.</summary>
    private int _summaryVersion;

    private void SavedList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var selected = SavedList.SelectedItems.OfType<SavedPlaylistItem>().Select(i => i.Playlist).ToList();
        var many = selected.Count > 1;
        MultiPanel.Visibility = many ? Visibility.Visible : Visibility.Collapsed;
        PlaylistPane.Visibility = many ? Visibility.Collapsed : Visibility.Visible;
        // Rename works on one playlist; Delete on all the selected ones.
        RenameButton.Visibility = many ? Visibility.Collapsed : Visibility.Visible;
        var version = ++_summaryVersion;
        if (!many) return;
        var heading = $"{selected.Count} playlists";
        MultiTitle.Text = heading;
        MultiSize.Text = "Working out the size…";
        MultiList.Items.Clear();
        var sizeLines = new List<TextBlock>();
        foreach (var p in selected)
        {
            var size = new TextBlock { Text = p.Summary, Opacity = 0.6 };
            sizeLines.Add(size);
            MultiList.Items.Add(new StackPanel
            {
                Padding = new Thickness(0, 4, 0, 4),
                Children =
                {
                    new TextBlock { Text = p.Name, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] },
                    size,
                },
            });
        }
        _ = ShowSizesAsync(selected, sizeLines, heading, version);
    }

    /// <summary>
    /// Adds the file sizes: each playlist's, the total of the songs (a song in several playlists counts once), and
    /// roughly what a USB export needs with waveforms and covers.
    /// </summary>
    private async Task ShowSizesAsync(IReadOnlyList<Tagr.Core.Playlists.SavedPlaylist> selected, IReadOnlyList<TextBlock> lines, string heading, int version)
    {
        var (each, total, onStick, listed, songs, length) = await Task.Run(() =>
        {
            var perPlaylist = new List<long>();
            var listed = 0;
            var unique = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in selected)
            {
                IReadOnlyList<string> paths;
                try { paths = Tagr.Core.Playlists.PlaylistReader.ReadM3u(p.Path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { paths = []; }
                long sum = 0;
                listed += paths.Count;
                foreach (var path in paths)
                {
                    if (!unique.TryGetValue(path, out var bytes)) unique[path] = bytes = Tagr.Core.Rekordbox.UsbSize.FileBytes(path);
                    sum += bytes;
                }
                perPlaylist.Add(sum);
            }
            var library = App.Library.AllTracks.GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var stick = unique.Sum(kv => kv.Value + Tagr.Core.Rekordbox.UsbSize.Overhead(library.GetValueOrDefault(kv.Key)?.Duration ?? TimeSpan.FromMinutes(3.5)));
            var length = TimeSpan.FromTicks(unique.Keys.Sum(k => (library.GetValueOrDefault(k)?.Duration ?? TimeSpan.Zero).Ticks));
            return (perPlaylist, unique.Values.Sum(), stick, listed, unique.Count, length);
        });
        if (version != _summaryVersion) return; // the selection changed meanwhile
        // A song in several playlists counts once: the totals are what the selection holds, not the sum of the playlists.
        MultiTitle.Text = $"{heading} · {songs:N0} tracks · {(int)length.TotalHours}h {length.Minutes:00}m · {Tagr.Core.Rekordbox.UsbSize.Format(total)}";
        var shared = listed > songs ? $"Some tracks are in more than one playlist: {listed:N0} entries, {songs:N0} different tracks. " : "";
        MultiSize.Text = $"{shared}About {Tagr.Core.Rekordbox.UsbSize.Format(onStick)} on a USB stick with waveforms and covers (each track copied once).";
        for (var i = 0; i < lines.Count && i < each.Count; i++)
            lines[i].Text = $"{selected[i].Summary} · {Tagr.Core.Rekordbox.UsbSize.Format(each[i])}";
    }

    /// <summary>Right-click: the export menu for the selection (right-clicking an unselected playlist selects just it).</summary>
    private void SavedList_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is SavedPlaylistItem item && !SavedList.SelectedItems.Contains(item))
        {
            SavedList.SelectedItems.Clear();
            SavedList.SelectedItem = item;
        }
        if (SavedList.SelectedItems.Count == 0) return;
        var count = SavedList.SelectedItems.Count;
        var menu = new MenuFlyout();
        MenuFlyoutItem Item(string text, string glyph, RoutedEventHandler click)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += click;
            return item;
        }
        var what = count == 1 ? "" : $" ({count} playlists)";
        menu.Items.Add(Item($"Export to Rekordbox USB…{what}", "", BulkUsb_Click));
        menu.Items.Add(Item("Copy to folder…", "", BulkFolder_Click));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item(count == 1 ? "Save as M3U…" : "Save as M3U files…", "", BulkM3u_Click));
        menu.Items.Add(Item("Save as Rekordbox XML…", "", BulkXml_Click));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item(count == 1 ? "New playlist from this…" : "New playlist from these…", "", NewFrom_Click));
        menu.Items.Add(new MenuFlyoutSeparator());
        if (count == 1) menu.Items.Add(Item("Rename…", "", Rename_Click));
        menu.Items.Add(Item(count == 1 ? "Delete…" : $"Delete {count} playlists…", "", Delete_Click));
        menu.ShowAt(SavedList, e.GetPosition(SavedList));
        e.Handled = true;
    }

    /// <summary>A new playlist from the selected playlists' songs that pass a filter (years, genre, BPM, stars, artist).</summary>
    private async void NewFrom_Click(object sender, RoutedEventArgs e)
    {
        if (await SelectedForExportAsync() is not { } lists) return;
        var sources = lists.Select(l => (l.Name, (IReadOnlyList<TrackFile>)l.Tracks.Select(t => t.Track).ToList())).ToList();
        if (await PlaylistFromDialog.AskAsync(XamlRoot, sources) is not { } made) return;
        ViewModel.CreateFrom(made.Name, made.Tracks, made.Description);
        SavedList.SelectedItem = ViewModel.SelectedItem;
    }

    private async void BulkUsb_Click(object sender, RoutedEventArgs e) { if (await SelectedForExportAsync() is { } l) await _commands.ExportUsbAsync(l); }
    private async void BulkFolder_Click(object sender, RoutedEventArgs e) { if (await SelectedForExportAsync() is { } l) await _commands.ExportFolderAsync(l); }
    private async void BulkM3u_Click(object sender, RoutedEventArgs e) { if (await SelectedForExportAsync() is { } l) await _commands.SaveM3uAsync(l); }
    private async void BulkXml_Click(object sender, RoutedEventArgs e) { if (await SelectedForExportAsync() is { } l) await _commands.SaveRekordboxXmlAsync(l); }

    private void PlayRow_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is PlaylistRow row) _commands.PlayFrom(ViewModel.Rows.IndexOf(row));
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is PlaylistRow row) ViewModel.Remove(row);
    }

    /// <summary>Search the library and pick songs to add.</summary>
    private async void AddSongs_Click(object sender, RoutedEventArgs e)
    {
        var library = App.Library.AllTracks
            .OrderBy(t => t.Current.Artist ?? "", StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(t => t.Current.Title ?? t.FileName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var search = new TextBox { PlaceholderText = "Search" };
        var list = new ListView { SelectionMode = ListViewSelectionMode.Multiple, Height = 420, Width = 520 };
        void Filter()
        {
            var words = search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            list.ItemsSource = library
                .Where(t => words.All(w => Label(t).Contains(w, StringComparison.CurrentCultureIgnoreCase)))
                .Take(500)
                .Select(t => new ListViewItem { Content = Label(t), Tag = t })
                .ToList();
        }
        search.TextChanged += (_, _) => Filter();
        Filter();

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(search);
        panel.Children.Add(list);
        var dialog = new ContentDialog
        {
            Title = "Add songs",
            Content = panel,
            PrimaryButtonText = "Add",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var picked = list.SelectedItems.OfType<ListViewItem>().Select(i => (TrackFile)i.Tag).ToList();
        if (picked.Count > 0) ViewModel.Add(picked);
    }

    private static string Label(TrackFile t)
    {
        var title = string.IsNullOrWhiteSpace(t.Current.Title) ? t.FileName : t.Current.Title;
        return string.IsNullOrWhiteSpace(t.Current.Artist) ? title : $"{t.Current.Artist} – {title}";
    }
}
