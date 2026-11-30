using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Tagr.App.Views;

/// <summary>Asks for a playlist's name and an optional description.</summary>
internal static class PlaylistDialog
{
    public static async Task<(string Name, string Description)?> AskAsync(XamlRoot root, string title, string button, string name, string description)
    {
        var nameBox = new TextBox { Header = "Name", Text = name, SelectionStart = 0, SelectionLength = name.Length };
        var descriptionBox = new TextBox
        {
            Header = "Description",
            PlaceholderText = "Optional",
            Text = description,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 96,
        };
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new StackPanel { Spacing = 12, MinWidth = 380, Children = { nameBox, descriptionBox } },
            PrimaryButtonText = button,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = root,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(nameBox.Text)) return null;
        return (nameBox.Text.Trim(), descriptionBox.Text.Trim());
    }
}
