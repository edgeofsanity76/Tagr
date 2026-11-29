using Microsoft.UI.Xaml.Controls;
using Tagr.Core.Models;

namespace Tagr.App.Views;

public sealed partial class SettingsPage : Page
{
    private readonly bool _loaded;

    public SettingsPage()
    {
        InitializeComponent();

        var providers = App.Providers.All;
        foreach (var p in providers)
            ProviderButtons.Items.Add(p.Id == Core.Providers.ProviderRegistry.DefaultProviderId ? $"{p.DisplayName} (recommended)" : p.DisplayName);

        var current = App.Providers.Get(App.Settings.ProviderId);
        ProviderButtons.SelectedIndex = providers.ToList().IndexOf(current);
        ProviderDescription.Text = current.Description;

        WriteModeButtons.SelectedIndex = App.Settings.WriteMode == WriteMode.Overwrite ? 1 : 0;
        ParallelismBox.Value = App.Settings.MaxParallelism;

        _loaded = true;
    }

    private void Provider_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || ProviderButtons.SelectedIndex < 0) return;
        var provider = App.Providers.All[ProviderButtons.SelectedIndex];
        ProviderDescription.Text = provider.Description;
        App.Settings.ProviderId = provider.Id;
        App.SaveSettings();
    }

    private void WriteMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || WriteModeButtons.SelectedIndex < 0) return;
        App.Settings.WriteMode = WriteModeButtons.SelectedIndex == 1 ? WriteMode.Overwrite : WriteMode.FillIn;
        App.SaveSettings();
    }

    private void Parallelism_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (!_loaded || double.IsNaN(sender.Value)) return;
        App.Settings.MaxParallelism = (int)Math.Clamp(sender.Value, 1, 32);
        App.SaveSettings();
    }
}
