using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Tagr.App.Views;

/// <summary>Asks whether to analyse tracks too when scanning or looking up (unless the answer was remembered).</summary>
internal static class AnalysePrompt
{
    public static async Task<bool> AskAsync(XamlRoot root)
    {
        switch (App.Settings.AnalyseWhenScanning)
        {
            case "Always": return true;
            case "Never": return false;
        }
        var remember = new CheckBox { Content = "Remember my choice" };
        var dialog = new ContentDialog
        {
            Title = "Also analyze tracks?",
            Content = new StackPanel
            {
                Spacing = 12,
                Children = { new TextBlock { Text = "BPM, key and waveform.", Opacity = 0.8 }, remember },
            },
            PrimaryButtonText = "Yes",
            CloseButtonText = "No",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = root,
        };
        var yes = await dialog.ShowAsync() == ContentDialogResult.Primary;
        if (remember.IsChecked == true)
        {
            App.Settings.AnalyseWhenScanning = yes ? "Always" : "Never";
            App.SaveSettings();
        }
        return yes;
    }
}
