using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tagr.App.ViewModels;

namespace Tagr.App.Views;

public sealed partial class ReviewPage : Page
{
    public ReviewPage()
    {
        InitializeComponent();
        TrackMenu.Attach(Results, r => (r as MatchRow)?.Track);
        Sections.SelectedItem = Sections.Items[ViewModel.SectionIndex];
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        ViewModel.BrowseForPlaylistRequested += (_, _) => DispatcherQueue.TryEnqueue(async () => await BrowseForPlaylistAsync());
        UpdateResultsSource();
    }

    /// <summary>"Open a playlist file…" was chosen in the Tracks from list.</summary>
    private async Task BrowseForPlaylistAsync()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.MusicLibrary };
        picker.FileTypeFilter.Add(".m3u8");
        picker.FileTypeFilter.Add(".m3u");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));

        var file = await picker.PickSingleFileAsync();
        if (file is not null) ViewModel.AddPlaylistFile(file.Path);
        else ViewModel.RefreshLibraries(); // put the list back on the previous choice
    }

    public AnalysisService Analysis => App.AnalysisService;

    private async void EditTags_Click(object sender, RoutedEventArgs e) => await TrackMenu.EditSelectionAsync(Results, r => (r as MatchRow)?.Track);
    private async void WriteBpm_Click(object sender, RoutedEventArgs e) => await ViewModel.WriteBpmForScopeAsync();
    private async void Analyse_Click(object sender, RoutedEventArgs e) => await ViewModel.AnalyseAsync();
    private void StopAnalysis_Click(object sender, RoutedEventArgs e) => Analysis.Stop();
    private void ResumeAnalysis_Click(object sender, RoutedEventArgs e) => Analysis.Resume();

    public ReviewViewModel ViewModel => App.Review;

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.RefreshLibraries(); // folders may have been added or removed on the Library page
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            // The view model can switch tabs itself (for example to All when a lookup starts).
            case nameof(ReviewViewModel.SectionIndex) when ViewModel.SectionIndex < Sections.Items.Count:
                Sections.SelectedItem = Sections.Items[ViewModel.SectionIndex];
                break;
            case nameof(ReviewViewModel.VisibleRows):
            case nameof(ReviewViewModel.VisibleGroups):
            case nameof(ReviewViewModel.IsGrouped):
                UpdateResultsSource();
                break;
        }
    }

    /// <summary>Shows the grouped view when grouping is on, otherwise the plain list.</summary>
    private void UpdateResultsSource()
    {
        if (ViewModel.IsGrouped)
        {
            GroupedRows.Source = ViewModel.VisibleGroups;
            Results.ItemsSource = GroupedRows.View;
        }
        else
        {
            Results.ItemsSource = ViewModel.VisibleRows;
            GroupedRows.Source = null;
        }
    }

    private void Sections_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var index = sender.Items.IndexOf(sender.SelectedItem);
        if (index >= 0) ViewModel.SetSection(index == 0 ? null : (ReviewSection)(index - 1));
    }

    private void ClearFilter_Click(object sender, RoutedEventArgs e) => ViewModel.ClearFilter();

    /// <summary>Plays the rows shown (after tab and filter), starting at this one, so you can check what a song really is.</summary>
    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is not MatchRow row) return;
        var rows = ViewModel.VisibleRows.ToList();
        var start = rows.IndexOf(row);
        if (start >= 0) App.Player.Play(rows.Select(r => PlayerItem.From(r.Track)).ToList(), start);
    }

    /// <summary>Enter in an edit box saves it and moves to the next cell, like Tab.</summary>
    private void Results_PreviewKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter || e.OriginalSource is not TextBox) return;
        e.Handled = Microsoft.UI.Xaml.Input.FocusManager.TryMoveFocus(
            Microsoft.UI.Xaml.Input.FocusNavigationDirection.Next,
            new Microsoft.UI.Xaml.Input.FindNextElementOptions { SearchRoot = XamlRoot.Content });
    }

    private void GroupHeading_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is string tag && Enum.TryParse<MatchGroupBy>(tag, out var by))
            ViewModel.ToggleGroupBy(by);
    }

    private async void Match_Click(object sender, RoutedEventArgs e)
    {
        if (await AnalysePrompt.AskAsync(XamlRoot)) await ViewModel.StartAnalysisForScopeAsync();
        await ViewModel.MatchAsync();
    }

    private async void Apply_Click(object sender, RoutedEventArgs e) => await ViewModel.ApplyAsync();

    private async void Undo_Click(object sender, RoutedEventArgs e) => await ViewModel.UndoAsync();

    private void Cancel_Click(object sender, RoutedEventArgs e) => ViewModel.Cancel();

    private void AcceptAll_Click(object sender, RoutedEventArgs e) => ViewModel.AcceptAllInSection(true);

    private void ClearAll_Click(object sender, RoutedEventArgs e) => ViewModel.AcceptAllInSection(false);
}
