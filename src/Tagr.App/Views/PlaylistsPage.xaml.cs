using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tagr.App.ViewModels;

namespace Tagr.App.Views;

/// <summary>Smart playlist: generated from a theme, a crowd and a play time.</summary>
public sealed partial class PlaylistsPage : Page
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

    public PlaylistsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => { ViewModel.SortChanged += MarkSort; MarkSort(null, EventArgs.Empty); };
        Unloaded += (_, _) => ViewModel.SortChanged -= MarkSort;
        _songSearch = new SongSearch(Songs, ViewModel, SongSearchCount);
        _commands = new PlaylistCommands(ViewModel, () => XamlRoot);
        TrackMenu.Attach(Songs, r => (r as PlaylistRow)?.Track.Track, rows => { foreach (var r in rows.OfType<PlaylistRow>()) ViewModel.Remove(r); });
    }

    public PlaylistsViewModel ViewModel => App.Playlists;

    private async void Create_Click(object sender, RoutedEventArgs e) => await ViewModel.CreateAsync(reshuffle: false);
    private async void Reshuffle_Click(object sender, RoutedEventArgs e) => await ViewModel.CreateAsync(reshuffle: true);
    private void Cancel_Click(object sender, RoutedEventArgs e) => ViewModel.Cancel();

    /// <summary>A stick size as sold (8, 16, 32 GB…): its formatted FAT32 capacity is used.</summary>
    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        FillStickButtons();
    }

    private void SizePreset_Click(object sender, RoutedEventArgs e)
    {
        if (double.TryParse((string)((FrameworkElement)sender).Tag, System.Globalization.CultureInfo.InvariantCulture, out var gb))
            ViewModel.SizeGb = Tagr.Core.Rekordbox.UsbSize.Formatted(gb);
    }

    /// <summary>Buttons for the USB sticks plugged in now, with their real formatted size.</summary>
    private void FillStickButtons()
    {
        StickButtons.Children.Clear();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Removable && d.IsReady))
        {
            var gb = Math.Floor(d.TotalSize / 1e8) / 10;
            var button = new Button { Content = $"{d.Name.TrimEnd('\\')} {gb:0.0} GB", Padding = new Thickness(8, 2, 8, 2) };
            ToolTipService.SetToolTip(button, $"Use the size of {d.Name} ({d.DriveFormat}, {d.AvailableFreeSpace / 1e9:0.0} GB free now)");
            button.Click += (_, _) => ViewModel.SizeGb = gb;
            StickButtons.Children.Add(button);
        }
        StickButtons.Visibility = StickButtons.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    private void Clear_Click(object sender, RoutedEventArgs e) => ViewModel.Clear();
    private void PlayAll_Click(object sender, RoutedEventArgs e) => _commands.PlayFrom(0);
    private void MyPlaylistsMenu_Opening(object sender, object e) => _commands.FillOpenMenu(MyPlaylistsMenu);
    private async void SaveInTagr_Click(object sender, RoutedEventArgs e) => await _commands.SaveAsync();
    private async void ExportFolder_Click(object sender, RoutedEventArgs e) => await _commands.ExportFolderAsync();
    private async void ExportUsb_Click(object sender, RoutedEventArgs e) => await _commands.ExportUsbAsync();
    private async void SaveM3u_Click(object sender, RoutedEventArgs e) => await _commands.SaveM3uAsync();
    private async void SaveRekordbox_Click(object sender, RoutedEventArgs e) => await _commands.SaveRekordboxXmlAsync();

    private void GenreMenu_Opening(object sender, object e)
    {
        GenreMenu.Items.Clear();
        foreach (var g in ViewModel.LibraryGenres)
        {
            var item = new MenuFlyoutItem { Text = g };
            item.Click += (_, _) => ViewModel.AddGenre(g);
            GenreMenu.Items.Add(item);
        }
        if (GenreMenu.Items.Count == 0) GenreMenu.Items.Add(new MenuFlyoutItem { Text = "No genres", IsEnabled = false });
    }

    // 12 rows (1–12) of minor (A) and major (B) keys, like the Camelot wheel.
    private void KeyFlyout_Opening(object sender, object e)
    {
        if (KeyGrid.Children.Count == 0)
        {
            KeyGrid.ColumnDefinitions.Add(new ColumnDefinition());
            KeyGrid.ColumnDefinitions.Add(new ColumnDefinition());
            for (var n = 0; n < 12; n++) KeyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            foreach (var code in ViewModel.KeyCodes)
            {
                var box = new CheckBox { Content = code, Tag = code, MinWidth = 70 };
                box.Checked += (_, _) => ViewModel.SetKey(code, true);
                box.Unchecked += (_, _) => ViewModel.SetKey(code, false);
                Grid.SetRow(box, int.Parse(code[..^1]) - 1);
                Grid.SetColumn(box, code[^1] == 'A' ? 0 : 1);
                KeyGrid.Children.Add(box);
            }
        }
        foreach (var box in KeyGrid.Children.OfType<CheckBox>())
            box.IsChecked = ViewModel.IsKeySelected((string)box.Tag);
    }

    // Age groups: tick several; none ticked means everyone.
    private void AgeFlyout_Opening(object sender, object e)
    {
        if (AgePanel.Children.Count == 0)
            foreach (var crowd in ViewModel.AgeGroups)
            {
                var box = new CheckBox { Content = crowd.Name, Tag = crowd.Name };
                box.Checked += (_, _) => ViewModel.SetAge(crowd.Name, true);
                box.Unchecked += (_, _) => ViewModel.SetAge(crowd.Name, false);
                AgePanel.Children.Add(box);
            }
        foreach (var box in AgePanel.Children.OfType<CheckBox>())
            box.IsChecked = ViewModel.IsAgeSelected((string)box.Tag);
    }

    private void PlayRow_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is PlaylistRow row) _commands.PlayFrom(ViewModel.Rows.IndexOf(row));
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is PlaylistRow row) ViewModel.Remove(row);
    }
}
