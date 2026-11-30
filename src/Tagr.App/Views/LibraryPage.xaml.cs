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
    }

    public LibraryViewModel ViewModel => App.Library;

    /// <summary>Background analysis progress (tempo, key, waveforms).</summary>
    public AnalysisService Analysis => App.AnalysisService;
    
    private void StopAnalysis_Click(object sender, RoutedEventArgs e) => Analysis.Stop();
    private void ResumeAnalysis_Click(object sender, RoutedEventArgs e) => Analysis.Resume();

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
}
