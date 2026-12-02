using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tagr.App.ViewModels;

namespace Tagr.App.Views;

public sealed partial class LibraryPage : Page
{
    public LibraryPage()
    {
        InitializeComponent();
        TrackMenu.Attach(Tracks, r => (r as TrackRow)?.File, showInLibrary: false);
        TrackMenu.Attach(AlbumGrid, r => (r as AlbumItem)?.Files ?? [], showInLibrary: false);
        ViewModel.RevealRequested += (_, rows) => DispatcherQueue.TryEnqueue(() => Reveal(rows));
    }

    public LibraryViewModel ViewModel => App.Library;

    private void Header_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is string key) ViewModel.SortBy(key);
    }

    // Right-click a column heading: choose which columns show.
    private void Header_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        foreach (var column in LibraryColumns.All)
        {
            var item = new ToggleMenuFlyoutItem { Text = column.Header, IsChecked = LibraryColumns.Current.IsShown(column.Key), IsEnabled = column.Key != "Title" };
            item.Click += (_, _) => LibraryColumns.Current.Set(column.Key, item.IsChecked);
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var reset = new MenuFlyoutItem { Text = "Reset columns" };
        reset.Click += (_, _) => LibraryColumns.Current.Reset();
        menu.Items.Add(reset);
        menu.ShowAt((FrameworkElement)sender, e.GetPosition((FrameworkElement)sender));
        e.Handled = true;
    }

    private async void EditTags_Click(object sender, RoutedEventArgs e) => await TrackMenu.EditSelectionAsync(Tracks, r => (r as TrackRow)?.File);

    /// <summary>Background analysis progress (tempo, key, waveforms).</summary>
    

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = await FolderPickerHelper.PickAsync();
        if (folder is null) return;
        var analyse = await AnalysePrompt.AskAsync(XamlRoot);
        await ViewModel.AddFolderAsync(folder);
        if (analyse) ViewModel.AnalyseAll();
    }

    private async void RemoveFolder_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is string folder)
            await ViewModel.RemoveFolderAsync(folder);
    }

    private async void Rescan_Click(object sender, RoutedEventArgs e)
    {
        var analyse = await AnalysePrompt.AskAsync(XamlRoot);
        await ViewModel.RescanAsync();
        if (analyse) ViewModel.AnalyseAll();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => ViewModel.Cancel();

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is TrackRow row) PlayFrom(row);
    }

    private void Tracks_DoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is TrackRow row) PlayFrom(row);
    }

    /// <summary>Plays the list as shown (after filters), starting at <paramref name="row"/>.</summary>
    private void PlayFrom(TrackRow row)
    {
        var rows = ViewModel.VisibleTracks.Where(r => !r.File.HasError).ToList();
        var start = rows.IndexOf(row);
        if (start < 0) return;
        App.Player.Play(rows.Select(r => PlayerItem.From(r.File)).ToList(), start);
    }

    private void Filter_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) =>
        ViewModel.SetFilter(sender.Text);


    // Show in library: select the songs and scroll to the first.
    private void Reveal(IReadOnlyList<TrackRow> rows)
    {
        if (SearchBox.Text.Length > 0) SearchBox.Text = "";
        ViewSwitch.SelectedItem = ViewSwitch.Items[0];
        Tracks.SelectedItems.Clear();
        foreach (var row in rows) Tracks.SelectedItems.Add(row);
        Tracks.ScrollIntoView(rows[0], ScrollIntoViewAlignment.Leading);
    }

    private void AddToPlaylistMenu_Opening(object sender, object e)
    {
        var tracks = (ViewModel.ShowAlbums
                ? AlbumGrid.SelectedItems.OfType<AlbumItem>().SelectMany(a => a.Files)
                : Tracks.SelectedItems.OfType<TrackRow>().Select(r => r.File))
            .ToList();
        TrackMenu.FillAddToPlaylist(AddToPlaylistMenu.Items, XamlRoot, tracks);
    }

    private void ClearFilters_Click(object sender, RoutedEventArgs e) => ViewModel.Filter.Clear();

    private void Chip_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is FilterChip chip) chip.Remove();
    }

    // Key filter: 12 rows (1–12) of minor (A) and major (B) keys, like the Camelot wheel.
    private void KeyFlyout_Opening(object sender, object e)
    {
        if (KeyGrid.Children.Count == 0)
        {
            KeyGrid.ColumnDefinitions.Add(new ColumnDefinition());
            KeyGrid.ColumnDefinitions.Add(new ColumnDefinition());
            for (var n = 0; n < 12; n++) KeyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            foreach (var code in ViewModel.Filter.KeyCodes)
            {
                var box = new CheckBox { Content = code, Tag = code, MinWidth = 70 };
                box.Checked += (_, _) => ViewModel.Filter.SetKey(code, true);
                box.Unchecked += (_, _) => ViewModel.Filter.SetKey(code, false);
                Grid.SetRow(box, int.Parse(code[..^1]) - 1);
                Grid.SetColumn(box, code[^1] == 'A' ? 0 : 1);
                KeyGrid.Children.Add(box);
            }
        }
        foreach (var box in KeyGrid.Children.OfType<CheckBox>())
            box.IsChecked = ViewModel.Filter.IsKeySelected((string)box.Tag);
    }

    private void ViewSwitch_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        ViewModel.ShowAlbums = sender.SelectedItem == sender.Items[1];
        Diagnostics.Step(ViewModel.ShowAlbums ? "Library albums" : "Library tracks");
    }

    private void Album_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not AlbumItem album) return;
        Diagnostics.Step($"Open album {album.Title}");
        ViewModel.Open(album);
        ViewSwitch.SelectedItem = ViewSwitch.Items[0];
    }

    // Back to the album tiles (they keep their scroll position).
    private void BackToAlbums_Click(object sender, RoutedEventArgs e)
    {
        Diagnostics.Step("Back to albums");
        ViewModel.OpenAlbum = null;
        ViewSwitch.SelectedItem = ViewSwitch.Items[1];
    }

    // Remove the album filter and stay on the track list.
    private void ClearAlbum_Click(object sender, RoutedEventArgs e) { Diagnostics.Step("Clear album"); ViewModel.OpenAlbum = null; }

}
