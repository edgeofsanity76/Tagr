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
        var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.MusicLibrary };
        picker.FileTypeFilter.Add(".m3u8");
        picker.FileTypeFilter.Add(".m3u");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        var known = App.Library.AllTracks.GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var items = await Task.Run(() => Tagr.Core.Playlists.PlaylistReader.ReadM3u(file.Path)
            .Where(File.Exists)
            .Select(p => known.TryGetValue(p, out var t) ? PlayerItem.From(t) : new PlayerItem(p, Path.GetFileNameWithoutExtension(p), ""))
            .ToList());
        if (items.Count == 0)
        {
            await new ContentDialog
            {
                Title = "Nothing to play",
                Content = $"None of the songs in {file.Name} could be found on this PC.",
                CloseButtonText = "OK",
                XamlRoot = XamlRoot,
            }.ShowAsync();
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

    /// <summary>Exports the playlist to a USB drive in the format Pioneer players (XDJ, CDJ) read.</summary>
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
                           ? "⚠ This drive already has a rekordbox export. It will be REPLACED by this playlist (songs already in Contents are kept). Use a spare drive if you want to keep it.\n\n"
                           : "") +
                       "This is an early version: there are no waveforms or beatgrids yet. Try it on a spare drive first.",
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
