using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tagr.App.ViewModels;
using Windows.Storage.Pickers;

namespace Tagr.App.Views;

public sealed partial class LibraryPage : Page
{
    public LibraryPage()
    {
        InitializeComponent();
    }

    public LibraryViewModel ViewModel => App.Library;

    private async void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
        picker.FileTypeFilter.Add("*");

        // Unpackaged WinUI apps must tell the picker which window owns it.
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;

        App.Settings.LastFolder = folder.Path;
        App.SaveSettings();
        await ViewModel.ScanAsync(folder.Path);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => ViewModel.Cancel();

    private void Filter_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) =>
        ViewModel.SetFilter(sender.Text);

    private void IssuesOnly_Toggled(object sender, RoutedEventArgs e) =>
        ViewModel.SetIssuesOnly(((ToggleSwitch)sender).IsOn);
}
