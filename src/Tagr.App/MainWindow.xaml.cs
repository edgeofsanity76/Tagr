using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tagr.App.Views;

namespace Tagr.App;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 820));

        Nav.SelectedItem = LibraryItem;

        // Load the saved library folders straight away.
        if (App.Library.HasFolders)
            _ = App.Library.RescanAsync();
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        var page = args.IsSettingsSelected
            ? typeof(SettingsPage)
            : ((args.SelectedItem as NavigationViewItem)?.Tag as string) switch
            {
                "review" => typeof(ReviewPage),
                "playlists" => typeof(PlaylistsPage),
                _ => typeof(LibraryPage),
            };
        if (ContentFrame.CurrentSourcePageType != page)
            ContentFrame.Navigate(page);
    }
}
