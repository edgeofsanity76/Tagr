using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tagr.App.ViewModels;
using Tagr.Core.Models;

namespace Tagr.App.Views;

/// <summary>Hand-made playlists: create, add songs, drag to reorder, play and export.</summary>
public sealed partial class ManualPlaylistsPage : Page
{
    private readonly PlaylistCommands _commands;

    public ManualPlaylistsPage()
    {
        InitializeComponent();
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
    private async void Delete_Click(object sender, RoutedEventArgs e) { if (ViewModel.Selected is { } p) await _commands.DeleteAsync(p.Name); }
    private void Cancel_Click(object sender, RoutedEventArgs e) => ViewModel.Cancel();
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
