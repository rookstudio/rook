using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace Respect.Avalonia.UI;

/// <summary>Symbols in the Respect 24-unit icon family.</summary>
public enum GlyphKind
{
    /// <summary>Empty navigation slot.</summary>
    None,
    /// <summary>Bound volumes.</summary>
    Library,
    /// <summary>Magnifying lens.</summary>
    Search,
    /// <summary>Previous destination.</summary>
    Back,
    /// <summary>Next destination.</summary>
    Forward,
    /// <summary>Collapsible side rail.</summary>
    Panel,
    /// <summary>Overview.</summary>
    Home,
    /// <summary>Discovery.</summary>
    Compass,
    /// <summary>Landscape tiles.</summary>
    Grid,
    /// <summary>Module assembly.</summary>
    Modules,
    /// <summary>Diagnostics.</summary>
    Activity,
    /// <summary>Transfer to tray.</summary>
    Download,
    /// <summary>Preferences.</summary>
    Settings,
    /// <summary>Appearance.</summary>
    Palette,
    /// <summary>Favorite action.</summary>
    Star,
    /// <summary>Saved favorite.</summary>
    StarFilled,
    /// <summary>Recent history.</summary>
    Clock,
    /// <summary>Elapsed time.</summary>
    Timer,
    /// <summary>Collection.</summary>
    Folder,
    /// <summary>Add.</summary>
    Plus,
    /// <summary>Additional actions.</summary>
    More,
    /// <summary>Pin a shortcut.</summary>
    Pin,
    /// <summary>Detach a shortcut.</summary>
    Unpin,
    /// <summary>Detailed list.</summary>
    List,
    /// <summary>Tabular view.</summary>
    Table,
    /// <summary>Ordered rows.</summary>
    Sort,
    /// <summary>Reload.</summary>
    Refresh,
    /// <summary>Adjustable sliders.</summary>
    Filter,
    /// <summary>Poster and caption.</summary>
    Portrait,
    /// <summary>Highlighted shelf.</summary>
    Shelf,
    /// <summary>Disclosure.</summary>
    ChevronRight,
    /// <summary>Dropdown.</summary>
    ChevronDown,
    /// <summary>Dismiss.</summary>
    Close,
    /// <summary>Selected or ready.</summary>
    Check,
    /// <summary>Game source.</summary>
    Store,
    /// <summary>Remove.</summary>
    Trash,
    /// <summary>Stacked layers.</summary>
    Layers,
    /// <summary>Wireless broadcast.</summary>
    Radio,
    /// <summary>Bound notes.</summary>
    Notebook,
    /// <summary>Filled play triangle.</summary>
    Play,
    /// <summary>Game controller.</summary>
    Gamepad,
}

/// <summary>Two independently animated strokes, drawn in a fixed optical box so changing
/// state never remeasures the host. The owning action drives engagement and pressure.</summary>
public sealed class Glyph : TemplatedControl
{
    /// <summary>Identifies the symbol.</summary>
    public static readonly StyledProperty<GlyphKind> KindProperty = AvaloniaProperty.Register<Glyph, GlyphKind>(nameof(Kind));
    /// <summary>Identifies hover or keyboard engagement.</summary>
    public static readonly StyledProperty<double> EngagementProperty = AvaloniaProperty.Register<Glyph, double>(nameof(Engagement));
    /// <summary>Identifies press depth.</summary>
    public static readonly StyledProperty<double> PressureProperty = AvaloniaProperty.Register<Glyph, double>(nameof(Pressure));
    /// <summary>Identifies custom artwork drawn instead of the built-in symbol.</summary>
    public static readonly StyledProperty<GlyphArtwork?> ArtworkProperty = AvaloniaProperty.Register<Glyph, GlyphArtwork?>(nameof(Artwork));
    /// <summary>Identifies the optical weight and secondary ink treatment.</summary>
    public static readonly StyledProperty<string> VariantProperty = AvaloniaProperty.Register<Glyph, string>(nameof(Variant), "regular");
    /// <summary>Identifies whether interaction moves the symbol.</summary>
    public static readonly StyledProperty<bool> AnimatedProperty = AvaloniaProperty.Register<Glyph, bool>(nameof(Animated), true);
    /// <summary>Identifies the optional second ink for duotone symbols.</summary>
    public static readonly StyledProperty<IBrush?> AccentProperty = AvaloniaProperty.Register<Glyph, IBrush?>(nameof(Accent));

    /// <summary>Symbol to draw.</summary>
    public GlyphKind Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
    /// <summary>Travel from idle (0) to engaged (1).</summary>
    public double Engagement { get => GetValue(EngagementProperty); set => SetValue(EngagementProperty, value); }
    /// <summary>Travel from released (0) to pressed (1).</summary>
    public double Pressure { get => GetValue(PressureProperty); set => SetValue(PressureProperty, value); }
    /// <summary>Custom artwork to draw instead of the built-in symbol.</summary>
    public GlyphArtwork? Artwork { get => GetValue(ArtworkProperty); set => SetValue(ArtworkProperty, value); }
    /// <summary>Line, regular or duo. Unrecognized styles use regular weight.</summary>
    public string Variant { get => GetValue(VariantProperty); set => SetValue(VariantProperty, value); }
    /// <summary>False keeps all strokes in their resting position.</summary>
    public bool Animated { get => GetValue(AnimatedProperty); set => SetValue(AnimatedProperty, value); }
    /// <summary>Secondary ink; omit on a colored plate to preserve contrast.</summary>
    public IBrush? Accent { get => GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

    private sealed class Parts(string outline, string? detail = null, bool tint = false)
    {
        internal readonly Geometry Outline = StreamGeometry.Parse(outline);
        internal readonly Geometry? Detail = detail is null ? null : StreamGeometry.Parse(detail);
        internal readonly bool Tint = tint;
    }

    private const string Star = "M11 3Q12 1 13 3L15.4 8 21 8.9Q23 9.2 21.4 10.8L17.4 14.8 18.3 20.4Q18.6 22 17 21.2L12 18.5 7 21.2Q5.4 22 5.7 20.4L6.6 14.8 2.6 10.8Q1 9.2 3 8.9L8.6 8Z";
    private const string Dial = "M12 2.5A9.5 9.5 0 1 1 11.99 2.5Z";
    private const string Frame = "M6 3.5H18Q22 3.5 22 7.5V16.5Q22 20.5 18 20.5H6Q2 20.5 2 16.5V7.5Q2 3.5 6 3.5Z";
    private const string Tack = "M13.6 2.5L21.5 10.4M15 4L9.7 9.2Q6 8.8 4 11L13 20Q15.2 18 14.8 14.3L20 9M8.5 15.5L2.7 21.3";
    private static readonly Dictionary<GlyphKind, Parts> Shapes = new()
    {
        [GlyphKind.Play] = new("M5.5 4.5Q5.5 2 8 3.4L20 10.5Q22.5 12 20 13.5L8 20.6Q5.5 22 5.5 19.5Z"),
        [GlyphKind.Gamepad] = new("M7 5.5H17Q20 5.5 21 10L22 16Q22.6 21.8 18.8 19.2L15.6 16.4H8.4L5.2 19.2Q1.4 21.8 2 16L3 10Q4 5.5 7 5.5Z", "M5.8 11H10.2M8 8.8V13.2M14.8 12H15M17.7 9.7H17.9", true),
        [GlyphKind.Layers] = new("M2 12L12 17 22 12M2 17L12 22 22 17", "M2 7L12 2 22 7 12 12Z"),
        [GlyphKind.Radio] = new("M5.4 4.5A10 10 0 0 0 5.4 19.5M18.6 4.5A10 10 0 0 1 18.6 19.5M8.2 7.6A5.8 5.8 0 0 0 8.2 16.4M15.8 7.6A5.8 5.8 0 0 1 15.8 16.4", "M12 10.4A1.6 1.6 0 1 1 11.99 10.4Z"),
        [GlyphKind.Notebook] = new("M7 3H18Q20 3 20 5V19Q20 21 18 21H7Q5 21 5 19V5Q5 3 7 3ZM3 7H7M3 12H7M3 17H7", "M11 8H16M11 12H15"),
        [GlyphKind.Library] = new("M4 3.5H7Q8 3.5 8 4.5V19.5Q8 20.5 7 20.5H4Q3 20.5 3 19.5V4.5Q3 3.5 4 3.5ZM3 8H8M3 16.5H8", "M11.5 5.4Q11.2 4.5 12.1 4.2L15.6 3.1Q16.5 2.8 16.8 3.7L21.4 18.4Q21.7 19.3 20.8 19.6L17.3 20.7Q16.4 21 16.1 20.1ZM15.1 16.7L20.3 15", true),
        [GlyphKind.Search] = new("M10.5 3A7.5 7.5 0 1 1 10.49 3Z", "M16 16L21 21", true),
        [GlyphKind.Back] = new("M21 12H3.5L11 4.5M3.5 12L11 19.5"),
        [GlyphKind.Forward] = new("M3 12H20.5L13 4.5M20.5 12L13 19.5"),
        [GlyphKind.Panel] = new(Frame, "M9 4V20M5.5 8H6M5.5 12H6", true),
        [GlyphKind.Home] = new("M2 10.5L10 3.5Q12 2 14 3.5L22 10.5M4.5 9V18Q4.5 21 7.5 21H16.5Q19.5 21 19.5 18V9", "M9 16H15"),
        [GlyphKind.Compass] = new(Dial, "M16.7 7.3L13.7 13.7 7.3 16.7 10.3 10.3Z", true),
        [GlyphKind.Grid] = new("M4 3H8.5Q10 3 10 4.5V9Q10 10 8.5 10H4Q2.5 10 2.5 9V4.5Q2.5 3 4 3ZM15.5 14H20Q21.5 14 21.5 15.5V19.5Q21.5 21 20 21H15.5Q14 21 14 19.5V15.5Q14 14 15.5 14Z", "M14 4.5Q14 3 15.5 3H20Q21.5 3 21.5 4.5V8.5Q21.5 10 20 10H15.5Q14 10 14 8.5ZM2.5 15.5Q2.5 14 4 14H8.5Q10 14 10 15.5V19.5Q10 21 8.5 21H4Q2.5 21 2.5 19.5Z", true),
        [GlyphKind.Modules] = new("M4 3H9Q10 3 10 4V9Q10 10 9 10H4Q3 10 3 9V4Q3 3 4 3ZM4 14H9Q10 14 10 15V20Q10 21 9 21H4Q3 21 3 20V15Q3 14 4 14ZM15 14H20Q21 14 21 15V20Q21 21 20 21H15Q14 21 14 20V15Q14 14 15 14Z", "M17.5 2L22 6.5 17.5 11 13 6.5Z", true),
        [GlyphKind.Activity] = new("M2 12H6L10 3 14 21 18 12H22"),
        [GlyphKind.Download] = new("M3 15V18Q3 21 6 21H18Q21 21 21 18V15", "M12 2.5V15M7 10L12 15 17 10"),
        [GlyphKind.Settings] = new("M10 2H14L15 4.8 17 6 20 5.7 22 9.2 20 11V13L22 14.8 20 18.3 17 18 15 19.2 14 22H10L9 19.2 7 18 4 18.3 2 14.8 4 13V11L2 9.2 4 5.7 7 6 9 4.8Z", "M12 8.6A3.4 3.4 0 1 1 11.99 8.6Z", true),
        [GlyphKind.Palette] = new("M12 2.5C.4 2.5 -1.1 19.3 10.6 21.4C14 22 14.5 19.3 13.3 17.7C12 15.5 13.4 14 15.5 14.5C24 16.1 24 2.5 12 2.5Z", "M6.3 12.8H6.6M8.4 8H8.7M13.3 6.6H13.6M17.3 9.3H17.6", true),
        [GlyphKind.Star] = new(Star, tint: true), [GlyphKind.StarFilled] = new(Star),
        [GlyphKind.Clock] = new(Dial, "M12 6.3V12L16 14.4", true),
        [GlyphKind.Timer] = new("M12 5A8.3 8.3 0 1 1 11.99 5ZM9.5 2H14.5M18 7L20.5 4.5", "M12 13L16 9", true),
        [GlyphKind.Folder] = new("M2.5 17V6Q2.5 4 4.5 4H9L12 7H19Q21 7 21 9", "M2.5 18L4.5 11H22L20 18Q19.5 20 17.5 20H4.5Q2 20 2.5 18Z"),
        [GlyphKind.Plus] = new("M3.5 12H20.5M12 3.5V20.5"),
        [GlyphKind.Pin] = new(Tack), [GlyphKind.Unpin] = new("M13.6 2.5L21.5 10.4M15 4L12 7M20 9L17 12M6.7 9.5Q5 10 4 11L13 20Q14 19 14.5 17.3M8.5 15.5L2.7 21.3", "M3 3L21 21"),
        [GlyphKind.List] = new("M3 5.5H5M3 12H5M3 18.5H5", "M9 5.5H21M9 12H18M9 18.5H21"),
        [GlyphKind.Table] = new(Frame, "M2 9.5H22M2 15H22M10 9.5V20", true),
        [GlyphKind.Sort] = new("M3 5H13M3 11H10M3 17H7", "M17 5V19L12 14M17 19L22 14"),
        [GlyphKind.Refresh] = new("M20 9A8.5 8.5 0 0 0 4.1 8.7M20.4 3.5V9H14.9", "M4 15A8.5 8.5 0 0 0 19.9 15.3M3.6 20.5V15H9.1"),
        [GlyphKind.Portrait] = new("M7 2.5H17Q20 2.5 20 5.5V18.5Q20 21.5 17 21.5H7Q4 21.5 4 18.5V5.5Q4 2.5 7 2.5Z", "M4 16H20M8 12L11 9 14 12", true),
        [GlyphKind.Shelf] = new("M3 15V7Q3 5 5 5H13Q15 5 15 7V15Q15 17 13 17H5Q3 17 3 15Z M2 21H22", "M19 5H22V17H19", true),
        [GlyphKind.ChevronRight] = new("M8.5 5L15.5 12 8.5 19"),
        [GlyphKind.ChevronDown] = new("M5 8.5L12 15.5 19 8.5"),
        [GlyphKind.Close] = new("M5 5L19 19M19 5L5 19"),
        [GlyphKind.Check] = new("M3.5 12L9 17.5 20.5 6"),
        [GlyphKind.Store] = new("M4 12V19Q4 21 6 21H18Q20 21 20 19V12M9 21V15H15V21", "M2 9L5 3H19L22 9Q21 14 16 10Q12 14 8 10Q3 14 2 9Z"),
        [GlyphKind.Trash] = new("M5 9L6 19Q6 21 8 21H16Q18 21 18 19L19 9M10 11V17M14 11V17", "M3 6H21M9 6V3H15V6"),
    };

    private readonly Pen _pen = new() { Thickness = 1.95, LineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
    private Pen? _detailPen;

    private Pen DetailPen(IBrush ink)
    {
        // Retained draw operations share their pen until composition. Recoloring the
        // outline pen for the detail would also repaint the outline.
        if (ReferenceEquals(ink, _pen.Brush)) return _pen;
        _detailPen ??= new Pen { LineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        _detailPen.Brush = ink;
        _detailPen.Thickness = _pen.Thickness;
        return _detailPen;
    }

    static Glyph() => AffectsRender<Glyph>(KindProperty, ForegroundProperty, EngagementProperty, PressureProperty,
        ArtworkProperty, VariantProperty, AnimatedProperty, AccentProperty);

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0 || Foreground is not { } ink)
            return;
        var t = Animated ? Engagement : 0;
        var scale = size / 24 * (Animated ? 1 - 0.10 * Pressure : 1);
        var duo = Variant == "duo";
        var washOpacity = Variant switch { "line" => 0, "duo" => 0.19 + 0.10 * t, _ => 0.06 + 0.11 * t };
        var secondary = duo ? Accent ?? ink : ink;
        using var box = context.PushTransform(Matrix.CreateTranslation(-12, -12) * Matrix.CreateScale(scale, scale)
            * Matrix.CreateTranslation(Bounds.Width / 2, Bounds.Height / 2));
        _pen.Brush = ink;
        _pen.Thickness = Variant switch { "line" => 1.55, "duo" => 2.15, _ => 1.95 };
        if (Artwork is { } artwork)
        {
            using var clip = context.PushClip(new Rect(0, 0, 24, 24));
            using var body = context.PushTransform(
                Turn(artwork.Rotation * t) * Matrix.CreateTranslation(0, -artwork.Lift * t));
            if (washOpacity > 0)
            {
                using var wash = context.PushOpacity(washOpacity);
                context.DrawGeometry(secondary, null, artwork.Outline);
            }
            context.DrawGeometry(null, _pen, artwork.Outline);
            if (artwork.Detail is { } detail)
            {
                using var detailTurn = context.PushTransform(Turn(artwork.DetailRotation * t));
                context.DrawGeometry(null, DetailPen(secondary), detail);
            }
            return;
        }
        if (Kind == GlyphKind.None)
            return;
        if (Kind == GlyphKind.More)
        {
            for (var i = 0; i < 3; i++)
                context.DrawEllipse(i == 1 ? secondary : ink, null, new Point(4 + i * 8, 12 - 2.6 * Math.Sin(Math.Clamp(1.35 * t - i * 0.175, 0, 1) * Math.PI)), _pen.Thickness, _pen.Thickness);
            return;
        }
        if (Kind == GlyphKind.Filter)
        {
            var knobs = DetailPen(secondary);
            for (var i = 0; i < 3; i++)
            {
                var x = i == 1 ? 16 - 7 * t : 7 + i + 6 * t;
                var y = 5 + i * 7;
                context.DrawLine(_pen, new Point(2, y), new Point(x - 2.3, y));
                context.DrawLine(_pen, new Point(x + 2.3, y), new Point(22, y));
                context.DrawEllipse(null, knobs, new Point(x, y), 2.3, 2.3);
            }
            return;
        }
        var parts = Shapes[Kind];
        using var motion = context.PushTransform(Body(Kind, t));
        if (parts.Tint && washOpacity > 0)
        {
            using var wash = context.PushOpacity(washOpacity);
            context.DrawGeometry(secondary, null, parts.Outline);
        }
        context.DrawGeometry(Kind is GlyphKind.StarFilled or GlyphKind.Play ? ink : null, _pen, parts.Outline);
        if (parts.Detail is not null)
        {
            using var detail = context.PushTransform(Detail(Kind, t));
            context.DrawGeometry(Kind == GlyphKind.Radio ? secondary : null, DetailPen(secondary), parts.Detail);
        }
    }

    private static Matrix Turn(double degrees, double x = 12, double y = 12) =>
        Matrix.CreateRotation(degrees * Math.PI / 180, new Point(x, y));

    private static Matrix Body(GlyphKind kind, double t) => kind switch
    {
        GlyphKind.Radio => Scale(1 + 0.06 * t, 1 + 0.06 * t),
        GlyphKind.Gamepad => Turn(-7 * t),
        GlyphKind.Search => Scale(1 + 0.07 * t, 1 + 0.07 * t),
        GlyphKind.Notebook => Turn(-8 * t),
        GlyphKind.Layers => Matrix.CreateTranslation(0, -1.5 * t),
        GlyphKind.Refresh => Turn(180 * t),
        GlyphKind.Settings => Turn(40 * t),
        GlyphKind.Plus or GlyphKind.Close => Turn(90 * t),
        GlyphKind.Star or GlyphKind.StarFilled => Turn(13 * t),
        GlyphKind.Palette => Turn(-12 * t),
        GlyphKind.Pin or GlyphKind.Unpin => Turn(-18 * t, 8, 16),
        GlyphKind.Back => Matrix.CreateTranslation(-1.7 * t, 0),
        GlyphKind.Forward or GlyphKind.ChevronRight => Matrix.CreateTranslation(1.7 * t, 0),
        GlyphKind.ChevronDown => Matrix.CreateTranslation(0, 2 * t),
        GlyphKind.Activity or GlyphKind.Check => Scale(1, 1 + 0.12 * t),
        _ => Matrix.Identity,
    };

    private static Matrix Scale(double x, double y, double centerY = 12) =>
        Matrix.CreateScale(x, y) * Matrix.CreateTranslation(12 * (1 - x), centerY * (1 - y));

    private static Matrix Detail(GlyphKind kind, double t) => kind switch
    {
        GlyphKind.Clock => Turn(80 * t),
        GlyphKind.Timer => Turn(65 * t, 12, 13),
        GlyphKind.Compass => Turn(-40 * t),
        GlyphKind.Modules => Turn(45 * t, 17.5, 6.5),
        GlyphKind.Library => Turn(10 * t, 18, 20),
        GlyphKind.Folder => Scale(1, 1 - 0.28 * t, 20),
        GlyphKind.Trash => Turn(-10 * t, 3, 6),
        GlyphKind.Panel or GlyphKind.List => Matrix.CreateTranslation(-2 * t, 0),
        GlyphKind.Grid => Scale(1 - 0.12 * t, 1 - 0.12 * t),
        GlyphKind.Download or GlyphKind.Sort => Matrix.CreateTranslation(0, 2 * t),
        GlyphKind.Search => Matrix.CreateTranslation(-0.4 * t, -0.4 * t),
        GlyphKind.Settings or GlyphKind.Palette or GlyphKind.Radio or GlyphKind.Refresh or GlyphKind.Gamepad
            or GlyphKind.Table or GlyphKind.Portrait or GlyphKind.Unpin => Matrix.Identity,
        _ => Matrix.CreateTranslation(0, -1.5 * t),
    };
}
