using Avalonia;

namespace Respect.Avalonia.UI;

/// <summary>Two-child page toolbar: leading tabs or navigation first, trailing tools or search
/// second. Owns the subtle bottom divider and the bottom spacing after it so tab underlines sit
/// directly on the rule without caller chrome.</summary>
public sealed class PageToolbar : PageRowPanel
{
    private const double BottomInset = AdaptiveRowLayout.DividerThickness + AdaptiveRowLayout.ToolbarBottomPadding;

    /// <summary>Creates the page toolbar panel.</summary>
    public PageToolbar()
        : base(new Thickness(0, 0, 0, BottomInset), dividerAtTop: false)
    {
    }
}
