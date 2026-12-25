using Avalonia;
using Avalonia.Controls;

namespace Respect.Avalonia.UI;

/// <summary>Page tab button with optional trailing count text and a host-controlled active state.
/// Its template and shared presentation live in the Respect control styles.</summary>
public sealed class PageTab : Button
{
    /// <summary>Identifies the optional count text shown next to the label.</summary>
    public static readonly StyledProperty<string?> CountProperty =
        AvaloniaProperty.Register<PageTab, string?>(nameof(Count));

    /// <summary>Identifies whether this tab is the current page.</summary>
    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<PageTab, bool>(nameof(IsActive));

    /// <summary>Optional count text displayed after the label.</summary>
    public string? Count
    {
        get => GetValue(CountProperty);
        set => SetValue(CountProperty, value);
    }

    /// <summary>Whether the host marks this tab as the active page.</summary>
    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }
}
