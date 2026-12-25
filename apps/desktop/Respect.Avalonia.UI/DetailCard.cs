using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Data;

namespace Respect.Avalonia.UI;

/// <summary>Expandable detail card with arbitrary header content and body. The header is the
/// accessible stretch toggle; the template owns the chevron and the body reveal.</summary>
public sealed class DetailCard : HeaderedContentControl
{
    /// <summary>Identifies the accessible name announced for the header toggle.</summary>
    public static readonly StyledProperty<string?> HeaderLabelProperty =
        AvaloniaProperty.Register<DetailCard, string?>(nameof(HeaderLabel));

    /// <summary>Identifies the expanded state; two-way by default so the header toggle drives the
    /// host view model directly.</summary>
    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<DetailCard, bool>(nameof(IsExpanded), defaultBindingMode: BindingMode.TwoWay);

    /// <summary>Accessible name for the expand or collapse header.</summary>
    public string? HeaderLabel
    {
        get => GetValue(HeaderLabelProperty);
        set => SetValue(HeaderLabelProperty, value);
    }

    /// <summary>Whether the body is expanded.</summary>
    public bool IsExpanded
    {
        get => GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }
}
