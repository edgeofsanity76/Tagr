using Microsoft.UI.Xaml.Controls;
using Tagr.Core.Models;

namespace Tagr.App.Views;

public sealed partial class SettingsPage : Page
{
    private readonly bool _loaded;

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter as string == "about")
            Loaded += (_, _) => AboutCard.StartBringIntoView(new Microsoft.UI.Xaml.BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0 });
    }

    public SettingsPage()
    {
        InitializeComponent();
        AboutVersion.Text = $"Version {AppInfo.Version}";
        AboutDescription.Text = AppInfo.Description;
        AboutLink.NavigateUri = new Uri(AppInfo.ProjectUrl);

        var providers = App.Providers.All;
        foreach (var p in providers)
            ProviderButtons.Items.Add(p.DisplayName);

        var current = App.Providers.Get(App.Settings.ProviderId);
        ProviderButtons.SelectedIndex = providers.ToList().IndexOf(current);

        ParallelismBox.Value = App.Settings.MaxParallelism;
        AnalysisButtons.SelectedIndex = (int)App.Settings.AnalysisPriority;
        DetailedBox.IsChecked = App.Settings.DetailedAnalysis;
        PlayedBox.IsChecked = App.Settings.AnalyzeWhenPlayed;
        ScanBox.SelectedIndex = App.Settings.AnalyseWhenScanning switch { "Always" => 1, "Never" => 2, _ => 0 };

        _loaded = true;
    }

    public Tagr.App.ViewModels.PlayerLayoutSettings Player { get; } = new();

    private void ResetPlayer_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => Player.Reset();

    private void Provider_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || ProviderButtons.SelectedIndex < 0) return;
        var provider = App.Providers.All[ProviderButtons.SelectedIndex];
        App.Settings.ProviderId = provider.Id;
        App.SaveSettings();
    }

    private void Analysis_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || AnalysisButtons.SelectedIndex < 0) return;
        App.Settings.AnalysisPriority = (Core.Settings.AnalysisPriority)AnalysisButtons.SelectedIndex;
        App.SaveSettings();
        App.AnalysisService.Restart(); // apply the new priority to work in progress
    }

    private void Scan_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || ScanBox.SelectedIndex < 0) return;
        App.Settings.AnalyseWhenScanning = ScanBox.SelectedIndex switch { 1 => "Always", 2 => "Never", _ => "Ask" };
        App.SaveSettings();
    }

    private void Played_Changed(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (!_loaded) return;
        App.Settings.AnalyzeWhenPlayed = PlayedBox.IsChecked == true;
        App.SaveSettings();
    }

    private void Detailed_Changed(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (!_loaded) return;
        App.Settings.DetailedAnalysis = DetailedBox.IsChecked == true;
        App.SaveSettings();
    }

    private void Parallelism_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (!_loaded || double.IsNaN(sender.Value)) return;
        App.Settings.MaxParallelism = (int)Math.Clamp(sender.Value, 1, 32);
        App.SaveSettings();
    }
}
