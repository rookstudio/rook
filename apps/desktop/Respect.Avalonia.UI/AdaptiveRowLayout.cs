using Avalonia;
using Avalonia.Controls;

namespace Respect.Avalonia.UI;

/// <summary>Shared measure and arrange logic for two-child page rows that keep their leading
/// content beside the trailing content until the available width requires a second line.
/// Leading content normally takes the extra width; trailing content may take it when its own
/// intrinsic measurement shows that it stretches (for example a search tool group).</summary>
internal sealed class AdaptiveRowLayout
{
    internal const double HorizontalGap = 16;
    internal const double VerticalGap = 10;
    internal const double DividerThickness = 1;
    internal const double ToolbarBottomPadding = 12;
    internal const double RowVerticalPadding = 12;

    private readonly Panel _owner;
    private readonly Thickness _inset;
    private bool _stacked;
    private bool _trailingAbsorbs;
    private double _leadingWidth;
    private double _trailingWidth;

    internal AdaptiveRowLayout(Panel owner, Thickness inset)
    {
        _owner = owner;
        _inset = inset;
    }

    internal Size Measure(Size availableSize, double breakpoint)
    {
        var leading = Child(0);
        var trailing = Child(1);
        var hasLeading = leading is { IsVisible: true };
        var hasTrailing = trailing is { IsVisible: true };

        _stacked = false;
        _trailingAbsorbs = false;
        _leadingWidth = 0;
        _trailingWidth = 0;

        var finite = double.IsFinite(availableSize.Width);
        var innerWidth = finite
            ? Math.Max(0, availableSize.Width - _inset.Left - _inset.Right)
            : double.PositiveInfinity;
        var innerHeight = double.IsFinite(availableSize.Height)
            ? Math.Max(0, availableSize.Height - _inset.Top - _inset.Bottom)
            : double.PositiveInfinity;
        var inner = new Size(innerWidth, innerHeight);

        if (!hasLeading && !hasTrailing)
            return Inset(default);

        if (!hasTrailing)
        {
            leading!.Measure(inner);
            _leadingWidth = leading.DesiredSize.Width;
            return Inset(new Size(finite ? Math.Min(_leadingWidth, innerWidth) : _leadingWidth,
                leading.DesiredSize.Height));
        }

        if (!hasLeading)
        {
            trailing!.Measure(inner);
            _trailingWidth = trailing.DesiredSize.Width;
            return Inset(new Size(finite ? Math.Min(_trailingWidth, innerWidth) : _trailingWidth,
                trailing.DesiredSize.Height));
        }

        var explicitBreakpoint = breakpoint > 0;
        if (finite && explicitBreakpoint && innerWidth < breakpoint)
            return MeasureStacked(leading!, trailing!, inner, finite);

        if (!finite)
        {
            leading!.Measure(inner);
            trailing!.Measure(inner);
            _leadingWidth = leading.DesiredSize.Width;
            _trailingWidth = trailing.DesiredSize.Width;
            var naturalWidth = _leadingWidth + HorizontalGap + _trailingWidth;
            var naturalHeight = Math.Max(leading.DesiredSize.Height, trailing.DesiredSize.Height);
            return Inset(new Size(naturalWidth, naturalHeight));
        }

        leading!.Measure(new Size(double.PositiveInfinity, inner.Height));
        var leadingIntrinsic = leading.DesiredSize.Width;
        trailing!.Measure(new Size(double.PositiveInfinity, inner.Height));
        var trailingIntrinsic = trailing.DesiredSize.Width;
        var totalIntrinsic = leadingIntrinsic + HorizontalGap + trailingIntrinsic;

        if (!explicitBreakpoint && totalIntrinsic > inner.Width + 0.5)
            return MeasureStacked(leading, trailing, inner, finite);

        if (trailingIntrinsic > inner.Width - HorizontalGap)
            return MeasureStacked(leading, trailing, inner, finite);

        var trailingAvailable = inner.Width - leadingIntrinsic - HorizontalGap;
        if (totalIntrinsic > inner.Width + 0.5)
        {
            // An explicit breakpoint keeps the row inline: fixed leading content keeps its
            // intrinsic width while trailing tools adapt to the remainder, or a wrapping
            // leading child (for example ActionRow text) takes the remainder instead.
            if (trailingAvailable > 0.5)
            {
                trailing.Measure(new Size(trailingAvailable, inner.Height));
                _trailingAbsorbs = true;
                _leadingWidth = Math.Min(leadingIntrinsic, inner.Width);
                _trailingWidth = trailingAvailable;
                var adaptedHeight = Math.Max(leading.DesiredSize.Height, trailing.DesiredSize.Height);
                var adaptedWidth = Math.Min(_leadingWidth + HorizontalGap + _trailingWidth, inner.Width);
                return Inset(new Size(adaptedWidth, adaptedHeight));
            }

            var remainingLead = inner.Width - trailingIntrinsic - HorizontalGap;
            if (remainingLead <= 0.5)
                return MeasureStacked(leading, trailing, inner, finite);
            _trailingWidth = trailingIntrinsic;
            _leadingWidth = remainingLead;
            leading.Measure(new Size(remainingLead, inner.Height));
            var fittedHeight = Math.Max(leading.DesiredSize.Height, trailing.DesiredSize.Height);
            var fittedWidth = Math.Min(_leadingWidth + HorizontalGap + _trailingWidth, inner.Width);
            return Inset(new Size(fittedWidth, fittedHeight));
        }

        if (trailingAvailable > 0.5)
        {
            trailing.Measure(new Size(trailingAvailable, inner.Height));
            if (trailing.DesiredSize.Width > trailingIntrinsic + 0.5)
            {
                _trailingAbsorbs = true;
                _leadingWidth = Math.Min(leadingIntrinsic, inner.Width);
                _trailingWidth = Math.Min(trailing.DesiredSize.Width, trailingAvailable);
                var stretchedWidth = Math.Min(_leadingWidth + HorizontalGap + _trailingWidth, inner.Width);
                var stretchedHeight = Math.Max(leading.DesiredSize.Height, trailing.DesiredSize.Height);
                return Inset(new Size(stretchedWidth, stretchedHeight));
            }
        }

        _trailingWidth = trailingIntrinsic;
        _leadingWidth = Math.Max(0, inner.Width - trailingIntrinsic - HorizontalGap);
        var width = Math.Min(_leadingWidth + HorizontalGap + _trailingWidth, inner.Width);
        var height = Math.Max(leading.DesiredSize.Height, trailing.DesiredSize.Height);
        return Inset(new Size(width, height));
    }

    internal Size Arrange(Size finalSize)
    {
        var leading = Child(0);
        var trailing = Child(1);
        var hasLeading = leading is { IsVisible: true };
        var hasTrailing = trailing is { IsVisible: true };
        var innerWidth = Math.Max(0, finalSize.Width - _inset.Left - _inset.Right);

        if (!hasLeading && !hasTrailing)
            return finalSize;

        if (!hasTrailing)
        {
            leading!.Arrange(new Rect(_inset.Left, _inset.Top, innerWidth, leading.DesiredSize.Height));
            return finalSize;
        }

        if (!hasLeading)
        {
            var width = Math.Min(trailing!.DesiredSize.Width, innerWidth);
            trailing.Arrange(new Rect(_inset.Left + innerWidth - width, _inset.Top,
                width, trailing.DesiredSize.Height));
            return finalSize;
        }

        if (_stacked)
        {
            var leadingHeight = leading!.DesiredSize.Height;
            leading.Arrange(new Rect(_inset.Left, _inset.Top, innerWidth, leadingHeight));
            trailing!.Arrange(new Rect(_inset.Left, _inset.Top + leadingHeight + VerticalGap,
                innerWidth, trailing.DesiredSize.Height));
            return finalSize;
        }

        var leadingDesiredHeight = leading!.DesiredSize.Height;
        var trailingDesiredHeight = trailing!.DesiredSize.Height;
        var rowHeight = Math.Max(leadingDesiredHeight, trailingDesiredHeight);
        var leadingY = _inset.Top + (rowHeight - leadingDesiredHeight) / 2;
        var trailingY = _inset.Top + (rowHeight - trailingDesiredHeight) / 2;

        if (_trailingAbsorbs)
        {
            var leadingWidth = Math.Min(_leadingWidth, innerWidth);
            var trailingWidth = Math.Max(0, innerWidth - leadingWidth - HorizontalGap);
            leading.Arrange(new Rect(_inset.Left, leadingY, leadingWidth, leadingDesiredHeight));
            trailing.Arrange(new Rect(_inset.Left + leadingWidth + HorizontalGap, trailingY,
                trailingWidth, trailingDesiredHeight));
        }
        else
        {
            var trailingWidth = Math.Min(_trailingWidth, innerWidth);
            var leadingWidth = Math.Max(0, innerWidth - trailingWidth - HorizontalGap);
            leading.Arrange(new Rect(_inset.Left, leadingY, leadingWidth, leadingDesiredHeight));
            trailing.Arrange(new Rect(_inset.Left + innerWidth - trailingWidth, trailingY,
                trailingWidth, trailingDesiredHeight));
        }
        return finalSize;
    }

    private Size MeasureStacked(Control leading, Control trailing, Size inner, bool finite)
    {
        _stacked = true;
        leading.Measure(inner);
        trailing.Measure(inner);
        var width = Math.Max(leading.DesiredSize.Width, trailing.DesiredSize.Width);
        if (finite)
            width = Math.Min(width, inner.Width);
        var height = leading.DesiredSize.Height + VerticalGap + trailing.DesiredSize.Height;
        return Inset(new Size(width, height));
    }

    private Size Inset(Size content) => new(
        content.Width + _inset.Left + _inset.Right,
        content.Height + _inset.Top + _inset.Bottom);

    private Control? Child(int index) => index < _owner.Children.Count ? _owner.Children[index] : null;
}

/// <summary>Internal panel hosted by decorated page rows; runs the shared adaptive layout.
/// It exists because Avalonia 12 seals Panel.Render while the hosting controls need to draw their
/// own divider.</summary>
internal sealed class AdaptiveRowHost : Panel
{
    private readonly AdaptiveRowLayout _layout;
    private readonly Func<double> _breakpoint;

    internal AdaptiveRowHost(Thickness inset, Func<double> breakpoint)
    {
        _layout = new AdaptiveRowLayout(this, inset);
        _breakpoint = breakpoint;
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize) => _layout.Measure(availableSize, _breakpoint());

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize) => _layout.Arrange(finalSize);
}

