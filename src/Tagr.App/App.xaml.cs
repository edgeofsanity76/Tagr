using Microsoft.UI.Xaml;
using Tagr.App.ViewModels;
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

    public static ProviderRegistry Providers { get; } = new(ProviderRegistry.CreateHttpClient());

    public static LibraryViewModel Library { get; } = new();

    public static ReviewViewModel Review { get; } = new();

    public static MainWindow? MainWindow { get; private set; }

    public static void SaveSettings() => Store.Save(Settings);

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        MainWindow = new MainWindow();
        MainWindow.Activate();
    }
}
