using System.Windows;
using System.Windows.Controls;

namespace FavGCalSchedulerClone.App.Controls;

/// <summary>Keep navigation centered in the window until it would overlap either command group.</summary>
public sealed class CalendarHeaderPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0, height = 0;
        foreach (UIElement group in InternalChildren)
        {
            group.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            width += group.DesiredSize.Width;
            height = Math.Max(height, group.DesiredSize.Height);
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var views = InternalChildren[0];
        var period = InternalChildren[1];
        var actions = InternalChildren[2];
        var left = views.DesiredSize.Width;
        var width = period.DesiredSize.Width;
        var right = Math.Max(left + width, finalSize.Width - actions.DesiredSize.Width);
        var x = Math.Clamp((finalSize.Width - width) / 2, left, Math.Max(left, right - width));
        views.Arrange(new Rect(0, 0, left, finalSize.Height));
        period.Arrange(new Rect(x, 0, width, finalSize.Height));
        actions.Arrange(new Rect(right, 0, actions.DesiredSize.Width, finalSize.Height));
        return finalSize;
    }
}
