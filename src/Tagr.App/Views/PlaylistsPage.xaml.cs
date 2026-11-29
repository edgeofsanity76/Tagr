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
