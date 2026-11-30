using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tagr.App.ViewModels;

namespace Tagr.App.Views;

public sealed partial class PlaylistsPage : Page
{
    public PlaylistsPage()
    {
        InitializeComponent();
    }

    public PlaylistsViewModel ViewModel => App.Playlists;

    private async void Create_Click(object sender, RoutedEventArgs e) => await ViewModel.CreateAsync(reshuffle: false);

    private async void Reshuffle_Click(object sender, RoutedEventArgs e) => await ViewModel.CreateAsync(reshuffle: true);

    private void Cancel_Click(object sender, RoutedEventArgs e) => ViewModel.Cancel();

    private void Clear_Click(object sender, RoutedEventArgs e) => ViewModel.Clear();

    // ---- My playlists menu ----

    /// <summary>Rebuilds the My playlists menu each time it opens, so it lists what is saved right now.</summary>
    private void MyPlaylistsMenu_Opening(object sender, object e)
    {
        var menu = MyPlaylistsMenu.Items;
        menu.Clear();
        menu.Add(Item("Open a playlist file…", "", async (_, _) => await OpenFileAsync(addToCurrent: false)));
        menu.Add(Item("Add a playlist file to this one…", "", async (_, _) => await OpenFileAsync(addToCurrent: true), ViewModel.HasPlaylist));
        menu.Add(Item("Play a playlist file…", "", PlayFile_Click));
        menu.Add(new MenuFlyoutSeparator());

        var saved = ViewModel.SavedPlaylists;
        if (saved.Count == 0)
        {
            menu.Add(new MenuFlyoutItem { Text = "No saved playlists yet (Save / export › Save in My playlists)", IsEnabled = false });
            return;
        }

        foreach (var p in saved)
        {
            var sub = new MenuFlyoutSubItem { Text = $"{p.Name}  ({p.Songs:N0} songs)" };
            sub.Items.Add(Item("Open", "", async (_, _) => await ViewModel.OpenAsync(p.Path, p.Name, addToCurrent: false)));
            sub.Items.Add(Item("Add to this playlist (combine)", "", async (_, _) => await ViewModel.OpenAsync(p.Path, p.Name, addToCurrent: true), ViewModel.HasPlaylist));
            sub.Items.Add(Item("Play", "", async (_, _) => await PlayPathAsync(p.Path, p.Name)));
            sub.Items.Add(new MenuFlyoutSeparator());
            sub.Items.Add(Item("Rename…", "", async (_, _) => await RenameAsync(p.Name)));
            sub.Items.Add(Item("Delete…", "", async (_, _) => await DeleteAsync(p.Name)));
            menu.Add(sub);
        }
    }

    private static MenuFlyoutItem Item(string text, string glyph, RoutedEventHandler click, bool enabled = true)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
        item.Click += click;
        return item;
    }

    private async Task OpenFileAsync(bool addToCurrent)
    {
        var path = await PickPlaylistFileAsync();
        if (path is not null) await ViewModel.OpenAsync(path, Path.GetFileNameWithoutExtension(path), addToCurrent);
    }

    private static async Task<string?> PickPlaylistFileAsync()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.MusicLibrary };
        picker.FileTypeFilter.Add(".m3u8");
        picker.FileTypeFilter.Add(".m3u");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        return (await picker.PickSingleFileAsync())?.Path;
    }

    private async void SaveInTagr_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsSaved(ViewModel.PlaylistName) &&
            !await ConfirmAsync("Replace the saved playlist?", $"\"{ViewModel.PlaylistName}\" is already in My playlists. Replace it with this one?", "Replace"))
            return;
        ViewModel.SaveCurrent();
    }

    private async Task RenameAsync(string name)
    {
        var box = new TextBox { Text = name, SelectionStart = 0, SelectionLength = name.Length };
        var dialog = new ContentDialog
        {
            Title = "Rename playlist",
            Content = box,
            PrimaryButtonText = "Rename",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(box.Text)) return;
        if (ViewModel.IsSaved(box.Text) && !string.Equals(box.Text.Trim(), name, StringComparison.Ordinal))
        {
            await ConfirmAsync("Name already used", $"There is already a saved playlist called \"{box.Text.Trim()}\".", null);
            return;
        }
        ViewModel.RenameSaved(name, box.Text.Trim());
    }

    private async Task DeleteAsync(string name)
    {
        if (await ConfirmAsync("Delete saved playlist?", $"Delete \"{name}\" from My playlists? The songs themselves are not deleted.", "Delete"))
            ViewModel.DeleteSaved(name);
    }

    private async Task<bool> ConfirmAsync(string title, string text, string? confirm)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = confirm ?? "",
            CloseButtonText = confirm is null ? "OK" : "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>Copies the songs as plain files into a folder named after the playlist.</summary>
    private async void ExportFolder_Click(object sender, RoutedEventArgs e)
    {
        var root = await FolderPickerHelper.PickAsync();
        if (root is null) return;
        var folder = Path.Combine(root, Tagr.Core.Playlists.PlaylistStore.SafeName(ViewModel.PlaylistName));
        var size = ViewModel.TotalBytes / (1024.0 * 1024.0);
        var text = $"Tagr will copy {ViewModel.Rows.Count:N0} songs (about {size:N0} MB) into\n{folder}\n\n" +
                   "They are numbered in playlist order (01 - Artist - Title.mp3), with a playlist file in the same folder." +
                   (Directory.Exists(folder) ? "\n\nThat folder already exists: songs already there are kept, new ones are added." : "");
        if (await ConfirmAsync("Copy songs to a folder", text, "Copy")) await ViewModel.ExportToFolderAsync(root);
    }

    private void PlayAll_Click(object sender, RoutedEventArgs e) => PlayRows(0);

    private void PlayRow_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is PlaylistRow row) PlayRows(ViewModel.Rows.IndexOf(row));
    }

    private void PlayRows(int start)
    {
        if (start < 0 || ViewModel.Rows.Count == 0) return;
        App.Player.Play(ViewModel.Rows.Select(r => PlayerItem.From(r.Track.Track)).ToList(), start);
    }

    /// <summary>Plays any M3U / M3U8 file. Songs that can't be found are skipped.</summary>
    private async void PlayFile_Click(object sender, RoutedEventArgs e)
    {
        var path = await PickPlaylistFileAsync();
        if (path is not null) await PlayPathAsync(path, Path.GetFileName(path));
    }

    private async Task PlayPathAsync(string path, string name)
    {
        var known = App.Library.AllTracks.GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var items = await Task.Run(() => Tagr.Core.Playlists.PlaylistReader.ReadM3u(path)
            .Where(File.Exists)
            .Select(p => known.TryGetValue(p, out var t) ? PlayerItem.From(t) : new PlayerItem(p, Path.GetFileNameWithoutExtension(p), ""))
            .ToList());
        if (items.Count == 0)
        {
            await ConfirmAsync("Nothing to play", $"None of the songs in {name} could be found on this PC.", null);
            return;
        }
        App.Player.Play(items);
    }
    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is PlaylistRow row) ViewModel.Remove(row);
    }

    private async void SaveM3u_Click(object sender, RoutedEventArgs e)
    {
        // .m3u8 is UTF-8, so names with accents survive; most DJ software reads it.
        var path = await SavePickerHelper.PickAsync(ViewModel.SafeName, "M3U playlist", ".m3u8", ".m3u");
        if (path is null) return;
        await Save(path, ViewModel.ToM3u());
    }

    /// <summary>Exports the playlist to a USB drive in the format Pioneer DJ players read.</summary>
    private async void ExportUsb_Click(object sender, RoutedEventArgs e)
    {
        var root = await FolderPickerHelper.PickAsync();
        if (root is null) return;

        var existing = File.Exists(Path.Combine(root, "PIONEER", "rekordbox", "export.pdb"));
        var size = ViewModel.TotalBytes / (1024.0 * 1024.0);
        var dialog = new ContentDialog
        {
            Title = "Export to USB for Pioneer players",
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = $"Tagr will copy {ViewModel.Rows.Count:N0} songs (about {size:N0} MB) to {root}Contents and write the playlist \"{ViewModel.SafeName}\" " +
                       $"to {root}PIONEER\\rekordbox\\export.pdb.\n\n" +
                       (existing
                           ? "⚠ This drive already has a rekordbox export. It will be REPLACED by this playlist (songs already in Contents are kept), and the newer-format copies rekordbox adds (exportExt.pdb, exportLibrary.db) are removed because they would still list the old playlist. Use a spare drive if you want to keep it.\n\n"
                           : "") +
                       "Each song is analysed for waveforms, and gets a beatgrid and BPM when its beat is clear (songs analysed before are quick). Try it on a spare drive first.",
            },
            PrimaryButtonText = existing ? "Replace and export" : "Export",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await ViewModel.ExportToUsbAsync(root);
    }

    private async void SaveRekordbox_Click(object sender, RoutedEventArgs e)
    {
        var path = await SavePickerHelper.PickAsync(ViewModel.SafeName, "Rekordbox XML", ".xml");
        if (path is null) return;
        await Save(path, ViewModel.ToRekordboxXml());
    }

    private async Task Save(string path, string text)
    {
        try
        {
            await File.WriteAllTextAsync(path, text, new UTF8Encoding(false));
            ViewModel.ReportSaved(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await new ContentDialog
            {
                Title = "Couldn't save the playlist",
                Content = ex.Message,
                CloseButtonText = "OK",
                XamlRoot = XamlRoot,
            }.ShowAsync();
        }
    }
}
