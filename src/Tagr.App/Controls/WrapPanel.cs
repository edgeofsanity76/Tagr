using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Tagr.App.Controls;

/// <summary>
/// Lays children out left to right and wraps onto a new line when the row is full, so toolbars and option rows stay
/// usable in a narrow window or at high display scaling instead of being cut off.
/// </summary>
public sealed partial class WrapPanel : Panel
{
    public static readonly DependencyProperty HorizontalSpacingProperty =
        DependencyProperty.Register(nameof(HorizontalSpacing), typeof(double), typeof(WrapPanel), new PropertyMetadata(8.0, (d, _) => ((WrapPanel)d).InvalidateMeasure()));

    public static readonly DependencyProperty VerticalSpacingProperty =
        DependencyProperty.Register(nameof(VerticalSpacing), typeof(double), typeof(WrapPanel), new PropertyMetadata(8.0, (d, _) => ((WrapPanel)d).InvalidateMeasure()));

    public double HorizontalSpacing { get => (double)GetValue(HorizontalSpacingProperty); set => SetValue(HorizontalSpacingProperty, value); }
    public double VerticalSpacing { get => (double)GetValue(VerticalSpacingProperty); set => SetValue(VerticalSpacingProperty, value); }

    protected override Size MeasureOverride(Size availableSize)
    {
        var maxWidth = availableSize.Width;
        double lineWidth = 0, lineHeight = 0, totalHeight = 0, widest = 0;
        var first = true;
        foreach (var child in Children)
        {
            child.Measure(new Size(maxWidth, double.PositiveInfinity));
            if (child.Visibility == Visibility.Collapsed) continue;
            var size = child.DesiredSize;
            var needed = first ? size.Width : lineWidth + HorizontalSpacing + size.Width;
            if (!first && needed > maxWidth)
            {
                totalHeight += lineHeight + VerticalSpacing;
                widest = Math.Max(widest, lineWidth);
                lineWidth = size.Width;
                lineHeight = size.Height;
            }
            else
            {
                lineWidth = needed;
                lineHeight = Math.Max(lineHeight, size.Height);
            }
            first = false;
        }
        totalHeight += lineHeight;
        widest = Math.Max(widest, lineWidth);
        return new Size(double.IsInfinity(maxWidth) ? widest : Math.Min(widest, maxWidth), totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var lines = new List<List<UIElement>>();
        var current = new List<UIElement>();
        double lineWidth = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            var w = child.DesiredSize.Width;
            var needed = current.Count == 0 ? w : lineWidth + HorizontalSpacing + w;
            if (current.Count > 0 && needed > finalSize.Width)
            {
                lines.Add(current);
                current = [];
                needed = w;
            }
            current.Add(child);
            lineWidth = needed;
        }
        if (current.Count > 0) lines.Add(current);

        double y = 0;
        foreach (var line in lines)
        {
            var height = line.Max(c => c.DesiredSize.Height);
            double x = 0;
            foreach (var child in line)
            {
                var size = child.DesiredSize;
                // Centre each control vertically within its line.
                child.Arrange(new Rect(x, y + (height - size.Height) / 2, size.Width, size.Height));
                x += size.Width + HorizontalSpacing;
            }
            y += height + VerticalSpacing;
        }
        return finalSize;
    }
}
