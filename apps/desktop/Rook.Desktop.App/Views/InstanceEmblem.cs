using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Re.Product;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

/// <summary>Stable target and package emblems in the provider's chosen silhouette.</summary>
public sealed class InstanceEmblem : Control
{
    public static readonly StyledProperty<GameEmblemStyle> EmblemProperty =
        AvaloniaProperty.Register<InstanceEmblem, GameEmblemStyle>(nameof(Emblem));
    public GameEmblemStyle Emblem { get => GetValue(EmblemProperty); set => SetValue(EmblemProperty, value); }
    static InstanceEmblem() => AffectsRender<InstanceEmblem>(EmblemProperty);

    private static readonly StreamGeometry Layer = StreamGeometry.Parse(
        "M5 13 L22 4 Q24 3 26 4 L43 13 Q46 15 43 17 L26 26 Q24 27 22 26 L5 17 Q2 15 5 13 Z");
    private static readonly StreamGeometry Fold = StreamGeometry.Parse("M24 15 L43 13 Q46 15 43 17 L26 26 Q25 26.5 24 26.5 Z");
    private static readonly (IBrush Top, IBrush Left, IBrush Right)[] Palettes =
    [
        Palette("#8EEBBD", "#41BB95", "#237578"), Palette("#FFD9A2", "#EB9154", "#A35448"),
        Palette("#A9DDFF", "#599DE8", "#4053A3"), Palette("#E3C0FF", "#A77AED", "#6546B4"),
        Palette("#FFBCCD", "#EA7296", "#9E486E"), Palette("#F4EF99", "#B1CD59", "#458465"),
        Palette("#88F0F6", "#31B6D7", "#296896"), Palette("#F6C1A1", "#E87865", "#9E434C"),
    ];
    private static (IBrush, IBrush, IBrush) Palette(string top, string left, string right) =>
        (Brush.Parse(top), Brush.Parse(left), Brush.Parse(right));
    private static readonly StreamGeometry TopFace = StreamGeometry.Parse("M0 0 L6 3.2 0 6.4 -6 3.2 Z");
    private static readonly StreamGeometry LeftFace = StreamGeometry.Parse("M-6 3 L0 6 0 12 -6 9 Z");
    private static readonly StreamGeometry RightFace = StreamGeometry.Parse("M0 6 L6 3 6 9 0 12 Z");
    private static readonly IBrush Shadow = Brush.Parse("#350C1222");
    private static readonly IBrush Glint = Brush.Parse("#55FFFFFF");
    private uint _seed;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        var key = DataContext switch
        {
            WorkspaceTargetViewModel t => t.Id,
            WorkspaceContentEntryViewModel item => item.Id,
            Re.Product.ContentPackage package => package.Id,
            DesktopTargetHit hit => hit.Id,
            _ => string.Empty,
        };
        uint seed = 2166136261;
        foreach (var c in key) seed = unchecked((seed ^ c) * 16777619);
        _seed = seed ^ (seed >> 16);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0) return;
        using var scale = context.PushTransform(Matrix.CreateScale(size / 48, size / 48));
        var p = Palettes[_seed % (uint)Palettes.Length];
        context.DrawEllipse(Shadow, null, new Point(24, 40), 16, 5);
        if (((DataContext as WorkspaceTargetViewModel)?.Layout?.Emblem ?? Emblem) != GameEmblemStyle.Terrain)
        {
            using (context.PushTransform(Matrix.CreateTranslation(0, 17))) context.DrawGeometry(p.Right, null, Layer);
            using (context.PushTransform(Matrix.CreateTranslation(0, 8.5))) context.DrawGeometry(p.Left, null, Layer);
            context.DrawGeometry(p.Top, null, Layer);
            context.DrawGeometry(Glint, null, Fold);
            return;
        }
        // Back to front; topography is deliberately independent of selection and sorting.
        for (var row = 0; row < 3; row++)
        for (var col = 0; col < 3; col++)
        {
            var bits = _seed >> ((row * 3 + col) * 2);
            var height = 1 + (int)(bits & 1) + (row + col < 3 ? 1 : 0);
            for (var level = 0; level < height; level++)
            {
                using var offset = context.PushTransform(Matrix.CreateTranslation(
                    24 + (col - row) * 6, 21 + (row + col) * 3 - level * 6));
                context.DrawGeometry(p.Left, null, LeftFace);
                context.DrawGeometry(p.Right, null, RightFace);
                context.DrawGeometry(p.Top, null, TopFace);
                if (level == 0) context.DrawGeometry(Shadow, null, LeftFace);
                if ((bits & 2) != 0) context.DrawGeometry(Glint, null, TopFace);
            }
        }
    }
}

/// <summary>Fill the available row with equally sized tiles, including the incomplete last row.</summary>
public sealed class ShelfPanel : Panel
{
    public double MinimumTileWidth { get; set; } = 144;
    public double TileHeight { get; set; } = 124;
    private int Columns(double width) => double.IsFinite(width) ? Math.Max(1, (int)(width / MinimumTileWidth)) : 1;

    protected override Size MeasureOverride(Size availableSize)
    {
        var columns = Columns(availableSize.Width);
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : MinimumTileWidth;
        var tile = new Size(width / columns, TileHeight);
        foreach (var child in Children) child.Measure(tile);
        return new Size(width, Math.Ceiling(Children.Count / (double)columns) * TileHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var columns = Columns(finalSize.Width);
        var width = finalSize.Width / columns;
        for (var i = 0; i < Children.Count; i++)
            Children[i].Arrange(new Rect(i % columns * width, i / columns * TileHeight, width, TileHeight));
        return finalSize;
    }
}
