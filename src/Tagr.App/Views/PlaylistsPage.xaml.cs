using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tagr.App.ViewModels;

namespace Tagr.App.Views;

/// <summary>Smart playlist: generated from a theme, a crowd and a play time.</summary>
public sealed partial class PlaylistsPage : Page
{
    private readonly PlaylistCommands _commands;

    public PlaylistsPage()
    {
        InitializeComponent();
        _commands = new PlaylistCommands(ViewModel, () => XamlRoot);
        TrackMenu.Attach(Songs, r => (r as PlaylistRow)?.Track.Track, rows => { foreach (var r in rows.OfType<PlaylistRow>()) ViewModel.Remove(r); });
    }

    public PlaylistsViewModel ViewModel => App.Playlists;

    private async void Create_Click(object sender, RoutedEventArgs e) => await ViewModel.CreateAsync(reshuffle: false);
    private async void Reshuffle_Click(object sender, RoutedEventArgs e) => await ViewModel.CreateAsync(reshuffle: true);
    private void Cancel_Click(object sender, RoutedEventArgs e) => ViewModel.Cancel();
    private void Clear_Click(object sender, RoutedEventArgs e) => ViewModel.Clear();
    private void PlayAll_Click(object sender, RoutedEventArgs e) => _commands.PlayFrom(0);
    private void MyPlaylistsMenu_Opening(object sender, object e) => _commands.FillOpenMenu(MyPlaylistsMenu);
    private async void SaveInTagr_Click(object sender, RoutedEventArgs e) => await _commands.SaveAsync();
    private async void ExportFolder_Click(object sender, RoutedEventArgs e) => await _commands.ExportFolderAsync();
    private async void ExportUsb_Click(object sender, RoutedEventArgs e) => await _commands.ExportUsbAsync();
    private async void SaveM3u_Click(object sender, RoutedEventArgs e) => await _commands.SaveM3uAsync();
    private async void SaveRekordbox_Click(object sender, RoutedEventArgs e) => await _commands.SaveRekordboxXmlAsync();

    private void PlayRow_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is PlaylistRow row) _commands.PlayFrom(ViewModel.Rows.IndexOf(row));
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is PlaylistRow row) ViewModel.Remove(row);
    }
}
