using Avalonia;
using Avalonia.Controls;

namespace Respect.Avalonia.UI;

/// <summary>Command button for an expanded or icon-only rail. The host owns the current route;
/// activating this item does not optimistically change its selection.</summary>
public sealed class NavigationItem : Button
{
    /// <summary>Identifies the animated rail glyph.</summary>
    public static readonly StyledProperty<GlyphKind> IconProperty =
        AvaloniaProperty.Register<NavigationItem, GlyphKind>(nameof(Icon));

    /// <summary>Identifies the current destination, independent of keyboard focus.</summary>
    public static readonly StyledProperty<bool> IsCurrentProperty =
        AvaloniaProperty.Register<NavigationItem, bool>(nameof(IsCurrent));

    /// <summary>Identifies optional custom artwork for the animated rail glyph.</summary>
    public static readonly StyledProperty<GlyphArtwork?> ArtworkProperty =
        AvaloniaProperty.Register<NavigationItem, GlyphArtwork?>(nameof(Artwork));

    /// <summary>Identifies the icon-only presentation.</summary>
    public static readonly StyledProperty<bool> IsCompactProperty =
        AvaloniaProperty.Register<NavigationItem, bool>(nameof(IsCompact));

    /// <summary>Identifies ongoing activity for this destination.</summary>
    public static readonly StyledProperty<bool> IsBusyProperty =
        AvaloniaProperty.Register<NavigationItem, bool>(nameof(IsBusy));

    /// <summary>Identifies optional badge text or Avalonia content beside the label.</summary>
    public static readonly StyledProperty<object?> BadgeProperty =
        AvaloniaProperty.Register<NavigationItem, object?>(nameof(Badge));

    /// <summary>Glyph to show next to the button's content.</summary>
    public GlyphKind Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    /// <summary>Custom artwork drawn instead of the built-in icon.</summary>
    public GlyphArtwork? Artwork
    {
        get => GetValue(ArtworkProperty);
        set => SetValue(ArtworkProperty, value);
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

    /// <summary>Whether this destination is performing work; the host renders activity.</summary>
    public bool IsBusy
    {
        get => GetValue(IsBusyProperty);
        set => SetValue(IsBusyProperty, value);
    }

    /// <summary>Optional short badge text or Avalonia content shown next to the label.</summary>
    public object? Badge
    {
        get => GetValue(BadgeProperty);
        set => SetValue(BadgeProperty, value);
    }
}
