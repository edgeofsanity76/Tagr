using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tagr.App.ViewModels;

namespace Tagr.App.Views;

public sealed partial class LibraryPage : Page
{
    public LibraryPage()
    {
        InitializeComponent();
        TrackMenu.Attach(Tracks, r => (r as TrackRow)?.File);
        TrackMenu.Attach(AlbumGrid, r => (r as AlbumItem)?.Files ?? []);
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
        if (folder is not null)
            await ViewModel.AddFolderAsync(folder);
    }

    private async void RemoveFolder_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is string folder)
            await ViewModel.RemoveFolderAsync(folder);
    }

    private async void Rescan_Click(object sender, RoutedEventArgs e) => await ViewModel.RescanAsync();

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

    private void IssuesOnly_Toggled(object sender, RoutedEventArgs e) =>
        ViewModel.SetIssuesOnly(((ToggleSwitch)sender).IsOn);

    private void ViewSwitch_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) =>
        ViewModel.ShowAlbums = sender.SelectedItem == sender.Items[1];

    private void Album_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not AlbumItem album) return;
        ViewModel.Open(album);
        ViewSwitch.SelectedItem = ViewSwitch.Items[0];
    }

    // Back to the album tiles (they keep their scroll position).
    private void BackToAlbums_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.OpenAlbum = null;
        ViewSwitch.SelectedItem = ViewSwitch.Items[1];
    }

    // Remove the album filter and stay on the track list.
    private void ClearAlbum_Click(object sender, RoutedEventArgs e) => ViewModel.OpenAlbum = null;

    private void EstimatedOnly_Toggled(object sender, RoutedEventArgs e) =>
        ViewModel.SetEstimatedOnly(((ToggleSwitch)sender).IsOn);
}
