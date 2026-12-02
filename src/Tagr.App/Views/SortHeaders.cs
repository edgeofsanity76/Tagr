using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Tagr.App.Views;

/// <summary>Shows which column a list is sorted by: a ▲ or ▼ after that column heading's text.</summary>
internal static class SortHeaders
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, string> Labels = new();

    /// <summary>Marks the heading whose Tag is <paramref name="key"/> among the headings inside <paramref name="headings"/>.</summary>
    public static void Mark(Panel headings, string? key, bool descending)
    {
        foreach (var child in headings.Children.OfType<FrameworkElement>())
        {
            if (child.Tag is not string tag) continue;
            var label = Labels.GetValue(child, c => c switch { TextBlock t => t.Text, ContentControl b => b.Content as string ?? "", _ => "" });
            var text = tag == key ? $"{label} {(descending ? "▼" : "▲")}" : label;
            switch (child)
            {
                case TextBlock t: t.Text = text; break;
                case ContentControl b: b.Content = text; break;
            }
        }
    }
}
