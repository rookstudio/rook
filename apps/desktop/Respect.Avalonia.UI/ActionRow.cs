using Avalonia;

namespace Respect.Avalonia.UI;

/// <summary>Common action row for build steps and other screen actions: a flexible leading
/// description and a trailing action group on one vertically centered row, with 12px vertical
/// padding, a subtle top divider, and reflow when the row is too narrow.</summary>
public sealed class ActionRow : PageRowPanel
{
    private const double TopInset = AdaptiveRowLayout.DividerThickness + AdaptiveRowLayout.RowVerticalPadding;

    /// <summary>Creates the action row panel.</summary>
    public ActionRow()
        : base(new Thickness(0, TopInset, 0, AdaptiveRowLayout.RowVerticalPadding), dividerAtTop: true)
    {
    }
}
