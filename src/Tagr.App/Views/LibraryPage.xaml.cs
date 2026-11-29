using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tagr.App.ViewModels;

namespace Tagr.App.Views;

public sealed partial class LibraryPage : Page
{
    public LibraryPage()
    {
        InitializeComponent();
    }

    public LibraryViewModel ViewModel => App.Library;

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

    private void Filter_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) =>
        ViewModel.SetFilter(sender.Text);

    private void IssuesOnly_Toggled(object sender, RoutedEventArgs e) =>
        ViewModel.SetIssuesOnly(((ToggleSwitch)sender).IsOn);
}
