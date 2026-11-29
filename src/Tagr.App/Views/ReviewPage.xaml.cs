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
        Sections.SelectedItem = Sections.Items[0];
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
    }

    public ReviewViewModel ViewModel => App.Review;

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.RefreshLibraries(); // folders may have been added or removed on the Library page
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // After a lookup the view model picks the most useful list; reflect that in the tabs.
        if (e.PropertyName == nameof(ReviewViewModel.SectionIndex) && ViewModel.SectionIndex < Sections.Items.Count)
            Sections.SelectedItem = Sections.Items[ViewModel.SectionIndex];
    }

    private void Sections_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var index = sender.Items.IndexOf(sender.SelectedItem);
        if (index >= 0) ViewModel.SetSection((ReviewSection)index);
    }

    private async void Match_Click(object sender, RoutedEventArgs e) => await ViewModel.MatchAsync();

    private async void Apply_Click(object sender, RoutedEventArgs e) => await ViewModel.ApplyAsync();

    private async void Undo_Click(object sender, RoutedEventArgs e) => await ViewModel.UndoAsync();

    private void Cancel_Click(object sender, RoutedEventArgs e) => ViewModel.Cancel();

    private void AcceptAll_Click(object sender, RoutedEventArgs e) => ViewModel.AcceptAllInSection(true);

    private void ClearAll_Click(object sender, RoutedEventArgs e) => ViewModel.AcceptAllInSection(false);
}
