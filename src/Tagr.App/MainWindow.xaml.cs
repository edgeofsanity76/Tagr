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
        // Waveforms are drawn for the screen's pixel density.
        ((FrameworkElement)Content).Loaded += (_, _) => ViewModels.WaveformRenderer.Scale = Content.XamlRoot?.RasterizationScale ?? 1;

        // Load the saved library folders once the window has drawn itself, so the window never sits empty while the
        // scan starts (or while a debugger stops on an exception inside the scan).
        if (App.Library.HasFolders)
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _ = App.Library.RescanAsync());
        WatchSplash();
        AppWindow.Closing += OnClosing;
    }

    private bool _closeAnyway;

    /// <summary>Closing during a USB export would leave the drive's playlists unchanged: ask first.</summary>
    private async void OnClosing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (_closeAnyway || App.ExportsRunning == 0) return;
        args.Cancel = true;
        var dialog = new ContentDialog
        {
            Title = "An export is still running",
            Content = new TextBlock
            {
                Text = "The songs are still being copied to the USB drive. Its playlists are only written when the copying finishes, so closing now leaves the drive's playlists as they were.",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "Stop and close",
            CloseButtonText = "Keep exporting",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        _closeAnyway = true;
        Close();
    }

    /// <summary>Hides the splash as soon as there is something to show: songs found, or the scan done (or no folders).</summary>
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _splashTimer; // kept in a field so it isn't collected while running

    private void WatchSplash()
    {
        var timer = _splashTimer = DispatcherQueue.CreateTimer();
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
            hide.Tick += (_, _) => { Splash.Visibility = Visibility.Collapsed; _splashTimer = null; };
            _splashTimer = hide;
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
        ShowHover((FrameworkElement)sender, e.GetCurrentPoint((UIElement)sender).Position.X);
    }

    private void Waveform_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) =>
        HoverLayer.Visibility = Visibility.Collapsed;

    /// <summary>A line and the time under the mouse.</summary>
    private void ShowHover(FrameworkElement area, double x)
    {
        if (area.ActualWidth <= 0 || Player.Duration <= 0) return;
        x = Math.Clamp(x, 0, area.ActualWidth);
        var t = TimeSpan.FromSeconds(x / area.ActualWidth * Player.Duration);
        HoverText.Text = t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        HoverLayer.Visibility = Visibility.Visible;
        HoverLine.Height = area.ActualHeight;
        Canvas.SetLeft(HoverLine, x);
        HoverBadge.UpdateLayout();
        Canvas.SetLeft(HoverBadge, Math.Clamp(x - HoverBadge.ActualWidth / 2, 0, Math.Max(0, area.ActualWidth - HoverBadge.ActualWidth)));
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
        Views.BeatGridQueue.Edit([track]);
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
        Diagnostics.Step($"Page {(args.IsSettingsSelected ? "settings" : tag)}");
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
                "grid" => typeof(BeatGridPage),
                _ => typeof(LibraryPage),
            };
        if (ContentFrame.CurrentSourcePageType != page || args.IsSettingsSelected)
            ContentFrame.Navigate(page);
    }
}
