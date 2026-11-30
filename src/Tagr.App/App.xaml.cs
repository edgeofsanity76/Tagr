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
        InitializeComponent();
    }

    public static AppSettings Settings { get; } = Store.Load();

    private static readonly HttpClient Http = ProviderRegistry.CreateHttpClient();

    public static ProviderRegistry Providers { get; } = new(Http);

    /// <summary>Song popularity for playlists, cached in %LocalAppData%\Tagr\popularity.json.</summary>
    public static DeezerPopularity Popularity { get; } = new(Http);

    /// <summary>Beat and waveform analyses, cached in %LocalAppData%\Tagr\analysis.</summary>
    public static Tagr.Core.Audio.AnalysisCache Analysis { get; } = new();

    public static LibraryViewModel Library { get; } = new();

    public static ReviewViewModel Review { get; } = new();

    public static PlaylistsViewModel Playlists { get; } = new();

    private static PlayerViewModel? _player;

    /// <summary>The music player (bottom bar). Created on first use, on the UI thread.</summary>
    public static PlayerViewModel Player => _player ??= new();

    public static MainWindow? MainWindow { get; private set; }

    public static void SaveSettings() => Store.Save(Settings);

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        MainWindow = new MainWindow();
        MainWindow.Activate();
    }
}
