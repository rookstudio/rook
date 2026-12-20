using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Respect.Avalonia.UI;

/// <summary>Command button for an expanded or icon-only rail. The host owns the current route;
/// activating this item does not optimistically change its selection.</summary>
public sealed class NavigationItem : Button
{
    /// <summary>Identifies the filled vector glyph displayed alongside the label.</summary>
    public static readonly StyledProperty<Geometry?> IconProperty =
        AvaloniaProperty.Register<NavigationItem, Geometry?>(nameof(Icon));

    /// <summary>Identifies the current destination, independent of keyboard focus.</summary>
    public static readonly StyledProperty<bool> IsCurrentProperty =
        AvaloniaProperty.Register<NavigationItem, bool>(nameof(IsCurrent));

    /// <summary>Identifies the icon-only presentation.</summary>
    public static readonly StyledProperty<bool> IsCompactProperty =
        AvaloniaProperty.Register<NavigationItem, bool>(nameof(IsCompact));

    /// <summary>Filled glyph to show next to the button's content.</summary>
    public Geometry? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    /// <summary>Whether this item represents the active destination.</summary>
    public bool IsCurrent
    {
        get => GetValue(IsCurrentProperty);
        set => SetValue(IsCurrentProperty, value);
    }

    /// <summary>Hide the visible label without losing the accessible name or tooltip.</summary>
    public bool IsCompact
    {
        get => GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }
}
