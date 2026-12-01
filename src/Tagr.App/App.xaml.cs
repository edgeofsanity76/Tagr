using Microsoft.UI.Xaml;
using Tagr.App.ViewModels;
using Tagr.Core.Playlists;
using Tagr.Core.Providers;
using Tagr.Core.Settings;

namespace Tagr.App;

public partial class App : Application
{
    private static readonly SettingsStore Store = new();

    public App()
    {
        Diagnostics.Start();
        InitializeComponent();

        // Show unexpected errors instead of silently leaving a blank or frozen window.
        UnhandledException += (_, e) =>
        {
            Diagnostics.Log("Unhandled UI error", e.Exception);
            e.Handled = true;
            ShowError(e.Exception);
        };
    }

    /// <summary>Shows an error in the main window (or just logs it if the window can't show anything).</summary>
    private static async void ShowError(Exception ex)
    {
        try
        {
            if (MainWindow?.Content?.XamlRoot is not { } root) return;
            await new Microsoft.UI.Xaml.Controls.ContentDialog
            {
                Title = "Something went wrong",
                Content = $"{ex.Message}\n\nDetails were saved to {Diagnostics.LogPath}.",
                CloseButtonText = "OK",
                XamlRoot = root,
            }.ShowAsync();
        }
        catch (Exception dialogError)
        {
            Diagnostics.Log("Couldn't show the error dialog", dialogError);
        }
    }

    /// <summary>Stops playback and background work, then ends the process (nothing keeps running after the window closes).</summary>
    public static void Shutdown()
    {
        try
        {
            _analysisService?.Cancel();
            _player?.Dispose();
            Library.Cancel();
            Review.Cancel();
            Playlists.Cancel();
            ManualPlaylists.Cancel();
            Http.Dispose();
        }
        catch (Exception ex)
        {
            Diagnostics.Log("Error while closing", ex);
        }
        Current.Exit();
        Environment.Exit(0); // in case a background thread would otherwise keep the process alive
    }

    public static AppSettings Settings { get; } = Store.Load();

    private static readonly HttpClient Http = ProviderRegistry.CreateHttpClient();

    public static ProviderRegistry Providers { get; } = new(Http);


    /// <summary>Beat and waveform analyses, cached in %LocalAppData%\Tagr\analysis.</summary>
    public static Tagr.Core.Audio.AnalysisCache Analysis { get; } = new();

    /// <summary>Song popularity (Deezer rank), cached in %LocalAppData%\Tagr\popularity.json.</summary>
    public static DeezerPopularity Popularity { get; } = new(Http);

    private static RatingService? _ratings;

    /// <summary>Star ratings from popularity (created on the UI thread when first used).</summary>
    public static RatingService Ratings => _ratings ??= new();

    public static LibraryViewModel Library { get; } = new();

    public static ReviewViewModel Review { get; } = new();

    public static PlaylistsViewModel Playlists { get; } = new();

    public static ManualPlaylistsViewModel ManualPlaylists { get; } = new();

    private static AnalysisService? _analysisService;

    /// <summary>Background analysis of library songs (tempo, key, waveforms). Created on first use, on the UI thread.</summary>
    public static AnalysisService AnalysisService => _analysisService ??= new();

    private static PlayerViewModel? _player;

    /// <summary>The music player (bottom bar). Created on first use, on the UI thread.</summary>
    public static PlayerViewModel Player => _player ??= new();

    public static MainWindow? MainWindow { get; private set; }

    /// <summary>USB exports in progress (closing Tagr asks first, as the drive's database is written at the end).</summary>
    public static int ExportsRunning { get; set; }

    public static void SaveSettings() => Store.Save(Settings);

    /// <summary>Shows the window again when Tagr is started a second time (called from any thread).</summary>
    public static void BringToFront()
    {
        var window = MainWindow;
        window?.DispatcherQueue.TryEnqueue(() =>
        {
            if (window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized } p)
                p.Restore();
            window.Activate();
            SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(window));
        });
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Diagnostics.Log($"Starting {AppInfo.Title} on {Environment.OSVersion}", null);
        MainWindow = new MainWindow();
        MainWindow.Closed += (_, _) => Shutdown();
        MainWindow.Activate();
    }
}
