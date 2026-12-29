using Avalonia;
using Avalonia.Controls;

namespace GoodPing;

/// <summary>Gives its child a share of the width: the filled part of a bar.</summary>
public sealed class Share : Decorator
{
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<Share, double>(nameof(Value));

    static Share()
    {
        AffectsArrange<Share>(ValueProperty);
    }

    /// <summary>From 0 to 100.</summary>
    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Child?.Arrange(new Rect(0, 0, finalSize.Width * Math.Clamp(Value, 0, 100) / 100, finalSize.Height));
        return finalSize;
    }
}
