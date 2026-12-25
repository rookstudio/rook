using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Metadata;

namespace Respect.Avalonia.UI;

/// <summary>Shared base for adaptive two-child page rows: leading content and trailing content
/// on one centered row until the available width requires a second line. The row owns its
/// optional divider drawing and exposes direct XAML children.</summary>
public abstract class PageRowPanel : Decorator
{
    /// <summary>Identifies the width threshold below which the trailing child reflows below the
    /// leading child. Zero uses automatic intrinsic measurement.</summary>
    public static readonly StyledProperty<double> BreakpointProperty =
        AvaloniaProperty.Register<PageRowPanel, double>(nameof(Breakpoint));

    /// <summary>Identifies the brush used for the row divider.</summary>
    public static readonly StyledProperty<IBrush?> BorderBrushProperty =
        AvaloniaProperty.Register<PageRowPanel, IBrush?>(nameof(BorderBrush));

    private readonly Thickness _inset;
    private readonly bool _dividerAtTop;
    private readonly AdaptiveRowHost _host;

    /// <summary>Creates the adaptive row host for a derived page row.</summary>
    /// <param name="inset">Fixed vertical insets around the adaptive content.</param>
    /// <param name="dividerAtTop">Whether the divider sits at the top edge instead of the content bottom.</param>
    protected PageRowPanel(Thickness inset, bool dividerAtTop)
    {
        _inset = inset;
        _dividerAtTop = dividerAtTop;
        _host = new AdaptiveRowHost(inset, () => Breakpoint);
        Child = _host;
    }

    static PageRowPanel()
    {
        AffectsMeasure<PageRowPanel>(BreakpointProperty);
        AffectsRender<PageRowPanel>(BorderBrushProperty);
    }

    /// <summary>Direct leading and trailing children hosted by the adaptive row.</summary>
    [Content]
    public Controls Children => _host.Children;

    /// <summary>Width below which the two children stack; zero measures both intrinsically.</summary>
    public double Breakpoint
    {
        get => GetValue(BreakpointProperty);
        set => SetValue(BreakpointProperty, value);
    }

    /// <summary>Divider brush; resolves a theme brush through the shared control styles.</summary>
    public IBrush? BorderBrush
    {
        get => GetValue(BorderBrushProperty);
        set => SetValue(BorderBrushProperty, value);
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        _host.Measure(availableSize);
        return _host.DesiredSize;
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        _host.Arrange(new Rect(finalSize));
        return finalSize;
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BreakpointProperty)
            _host.InvalidateMeasure();
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (BorderBrush is not { } brush || Bounds.Width <= 0)
            return;
        var y = _dividerAtTop ? 0 : Bounds.Height - _inset.Bottom;
        if (y < 0)
            return;
        context.DrawRectangle(brush, null, new Rect(0, y, Bounds.Width, AdaptiveRowLayout.DividerThickness));
    }
}
