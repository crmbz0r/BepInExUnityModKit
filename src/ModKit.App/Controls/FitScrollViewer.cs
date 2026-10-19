using System.Windows;
using System.Windows.Controls;

namespace ModKit.App.Controls;

/// <summary>
/// Vertical ScrollViewer for whole pages. While the viewport is tall enough, the content is sized exactly to the
/// viewport, so star rows, log boxes and virtualized lists keep stretching and scrolling on their own. When the window
/// becomes shorter than <see cref="ContentMinHeight"/>, the content keeps that height and a scrollbar appears.
/// </summary>
public class FitScrollViewer : ScrollViewer
{
    public static readonly DependencyProperty ContentMinHeightProperty = DependencyProperty.Register(
        nameof(ContentMinHeight), typeof(double), typeof(FitScrollViewer),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>Height below which the page stops shrinking and starts scrolling.</summary>
    public double ContentMinHeight
    {
        get => (double)GetValue(ContentMinHeightProperty);
        set => SetValue(ContentMinHeightProperty, value);
    }

    public FitScrollViewer()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Focusable = false;   // keep keyboard focus on the actual controls
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (Content is FrameworkElement fe)
        {
            // Infinite height (e.g. nested in an auto-sized parent): fall back to the minimum.
            // Height excludes the element's margin and our padding/border, so subtract them to avoid a permanent scrollbar.
            double chrome = fe.Margin.Top + fe.Margin.Bottom + Padding.Top + Padding.Bottom + BorderThickness.Top + BorderThickness.Bottom;
            double target = double.IsInfinity(constraint.Height)
                ? ContentMinHeight
                : Math.Max(ContentMinHeight, Math.Max(0, constraint.Height - chrome));
            if (!fe.Height.Equals(target)) fe.Height = target;
        }
        return base.MeasureOverride(constraint);
    }
}
