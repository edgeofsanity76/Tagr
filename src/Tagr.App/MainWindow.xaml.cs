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
        Title = AppInfo.Title;
        VersionText.Text = AppInfo.Version;
        SplashVersion.Text = $"Version {AppInfo.Version}";
        if (File.Exists(AppInfo.IconPath)) AppWindow.SetIcon(AppInfo.IconPath);

        Nav.SelectedItem = LibraryItem;

        // Load the saved library folders once the window has drawn itself, so the window never sits empty while the
        // scan starts (or while a debugger stops on an exception inside the scan).
        if (App.Library.HasFolders)
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _ = App.Library.RescanAsync());
        WatchSplash();
    }

    /// <summary>Hides the splash as soon as there is something to show: songs found, or the scan done (or no folders).</summary>
    private void WatchSplash()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(100);
        var started = false;
        timer.Tick += (_, _) =>
        {
            started |= App.Library.IsScanning;
            var ready = !App.Library.HasFolders || App.Library.AllTracks.Count > 0 || (started && !App.Library.IsScanning);
            if (!ready) return;
            timer.Stop();
            Splash.Opacity = 0;
            Splash.IsHitTestVisible = false;
            var hide = DispatcherQueue.CreateTimer();
            hide.Interval = TimeSpan.FromMilliseconds(400);
            hide.IsRepeating = false;
            hide.Tick += (_, _) => Splash.Visibility = Visibility.Collapsed;
            hide.Start();
        };
        timer.Start();
    }

    public ViewModels.PlayerViewModel Player => App.Player;
    public ViewModels.AnalysisService Analysis => App.AnalysisService;
    public ViewModels.ReviewViewModel Review => App.Review;
    public ViewModels.RatingService Ratings => App.Ratings;

    private bool _seeking;

    private void Waveform_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _seeking = true;
        ((UIElement)sender).CapturePointer(e.Pointer);
        Seek(sender, e);
    }

    private void Waveform_PointerMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (_seeking) Seek(sender, e);
    }

    private void Waveform_PointerReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _seeking = false;
        ((UIElement)sender).ReleasePointerCapture(e.Pointer);
    }

    private void Waveform_DoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
    {
        if (Player.Current is not { } item) return;
        var track = App.Library.AllTracks.FirstOrDefault(t => string.Equals(t.Path, item.Path, StringComparison.OrdinalIgnoreCase))
                    ?? Tagr.Core.Scanning.LibraryScanner.ReadTrack(item.Path);
        new Views.BeatGridWindow(track).Activate();
    }

    private void Seek(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        if (element.ActualWidth > 0) Player.SeekTo(e.GetCurrentPoint(element).Position.X / element.ActualWidth);
    }

    private void StopAnalysis_Click(object sender, RoutedEventArgs e) => Analysis.Stop();
    private void ResumeAnalysis_Click(object sender, RoutedEventArgs e) => Analysis.Resume();
    private void StopLookup_Click(object sender, RoutedEventArgs e) => Review.Cancel();

    /// <summary>Narrow or wide layout, from the width the pages get.</summary>
    public ViewModels.AdaptiveLayout Layout => ViewModels.AdaptiveLayout.Current;

    private void ContentFrame_SizeChanged(object sender, SizeChangedEventArgs e) => Layout.Update(e.NewSize.Width);

    private void PlayPause_Click(object sender, RoutedEventArgs e) => Player.PlayPause();
    private void Previous_Click(object sender, RoutedEventArgs e) => Player.Previous();
    private void Next_Click(object sender, RoutedEventArgs e) => Player.Next();
    private void Stop_Click(object sender, RoutedEventArgs e) => Player.Stop();

    /// <summary>Switches to a page by its nav tag ("library", "review", "manual", "playlists").</summary>
    public void ShowPage(string tag)
    {
        var item = Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag as string == tag);
        if (item is not null) Nav.SelectedItem = item;
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        var tag = (args.SelectedItem as NavigationViewItem)?.Tag as string;
        if (tag == "about")
        {
            ContentFrame.Navigate(typeof(SettingsPage), "about");
            return;
        }
        var page = args.IsSettingsSelected
            ? typeof(SettingsPage)
            : tag switch
            {
                "review" => typeof(ReviewPage),
                "playlists" => typeof(PlaylistsPage),
                "manual" => typeof(ManualPlaylistsPage),
                _ => typeof(LibraryPage),
            };
        if (ContentFrame.CurrentSourcePageType != page || args.IsSettingsSelected)
            ContentFrame.Navigate(page);
    }
}
