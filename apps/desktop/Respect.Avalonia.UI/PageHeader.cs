using Avalonia;
using Avalonia.Controls;

namespace Respect.Avalonia.UI;

/// <summary>Two-child page heading: leading content such as a title first, trailing actions
/// second. The trailing child stays on the same vertically centered row until the row no longer
/// fits, then moves to a full-width second line below the leading content.</summary>
public sealed class PageHeader : Panel
{
    /// <summary>Identifies the width threshold below which the trailing child reflows below the
    /// leading child. Zero uses automatic intrinsic measurement.</summary>
    public static readonly StyledProperty<double> BreakpointProperty =
        AvaloniaProperty.Register<PageHeader, double>(nameof(Breakpoint));

    private readonly AdaptiveRowLayout _layout;

    /// <summary>Creates the page heading panel.</summary>
    public PageHeader() => _layout = new AdaptiveRowLayout(this, default);

    static PageHeader() => AffectsMeasure<PageHeader>(BreakpointProperty);

    /// <summary>Width below which the two children stack; zero measures both intrinsically.</summary>
    public double Breakpoint
    {
        get => GetValue(BreakpointProperty);
        set => SetValue(BreakpointProperty, value);
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize) => _layout.Measure(availableSize, Breakpoint);

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize) => _layout.Arrange(finalSize);
}

