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

    /// <summary>Symbol to draw.</summary>
    public GlyphKind Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
    /// <summary>Travel from idle (0) to engaged (1).</summary>
    public double Engagement { get => GetValue(EngagementProperty); set => SetValue(EngagementProperty, value); }
    /// <summary>Travel from released (0) to pressed (1).</summary>
    public double Pressure { get => GetValue(PressureProperty); set => SetValue(PressureProperty, value); }
    /// <summary>Custom artwork to draw instead of the built-in symbol.</summary>
    public GlyphArtwork? Artwork { get => GetValue(ArtworkProperty); set => SetValue(ArtworkProperty, value); }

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
        [GlyphKind.Gamepad] = new("M7 5H17Q20 5 21 9L22.5 17Q22.5 21 19 19L16 16H8L5 19Q1.5 21 1.5 17L3 9Q4 5 7 5Z", "M6 10.5H10M8 8.5V12.5M15 11.5H15.2M18 9.5H18.2"),
        [GlyphKind.Layers] = new("M2 12L12 17 22 12M2 17L12 22 22 17", "M2 7L12 2 22 7 12 12Z"),
        [GlyphKind.Radio] = new("M5 5Q-1 12 5 19M19 5Q25 12 19 19M8 8Q4.5 12 8 16M16 8Q19.5 12 16 16", "M12 10A2 2 0 1 1 11.99 10Z"),
        [GlyphKind.Notebook] = new("M7 3H18Q20 3 20 5V19Q20 21 18 21H7Q5 21 5 19V5Q5 3 7 3ZM3 7H7M3 12H7M3 17H7", "M11 8H16M11 12H15"),
        [GlyphKind.Library] = new("M3 4V20M7.5 4V20M3 8H7.5M3 17H7.5", "M11.2 5L16.8 3 22 19 16.4 21Z M14.8 16.2L20.2 14.4"),
        [GlyphKind.Search] = new("M15.8 15.8L21.4 21.4", "M10.2 2.8A7.4 7.4 0 1 1 10.19 2.8Z M6.6 9.6Q7 7 9.5 6.5"),
        [GlyphKind.Back] = new("M21 12H3.5L11 4.5M3.5 12L11 19.5"),
        [GlyphKind.Forward] = new("M3 12H20.5L13 4.5M20.5 12L13 19.5"),
        [GlyphKind.Panel] = new(Frame, "M9 4V20M5.5 8H6M5.5 12H6", true),
        [GlyphKind.Home] = new("M2 10.5L10 3.5Q12 2 14 3.5L22 10.5M4.5 9V18Q4.5 21 7.5 21H16.5Q19.5 21 19.5 18V9", "M9 16H15"),
        [GlyphKind.Compass] = new(Dial, "M16.7 7.3L13.7 13.7 7.3 16.7 10.3 10.3Z", true),
        [GlyphKind.Grid] = new("M4 3H8.5Q10 3 10 4.5V9Q10 10 8.5 10H4Q2.5 10 2.5 9V4.5Q2.5 3 4 3ZM15.5 14H20Q21.5 14 21.5 15.5V19.5Q21.5 21 20 21H15.5Q14 21 14 19.5V15.5Q14 14 15.5 14Z", "M14 4.5Q14 3 15.5 3H20Q21.5 3 21.5 4.5V8.5Q21.5 10 20 10H15.5Q14 10 14 8.5ZM2.5 15.5Q2.5 14 4 14H8.5Q10 14 10 15.5V19.5Q10 21 8.5 21H4Q2.5 21 2.5 19.5Z", true),
        [GlyphKind.Modules] = new("M3 4H10V11H3ZM3 15H10V22H3ZM14 15H21V22H14Z", "M17.5 1.8L22.2 6.5 17.5 11.2 12.8 6.5Z", true),
        [GlyphKind.Activity] = new("M2 12H6L10 3 14 21 18 12H22"),
        [GlyphKind.Download] = new("M3 15V18Q3 21 6 21H18Q21 21 21 18V15", "M12 2.5V15M7 10L12 15 17 10"),
        [GlyphKind.Settings] = new("M10 2H14L15 4.8 17 6 20 5.7 22 9.2 20 11V13L22 14.8 20 18.3 17 18 15 19.2 14 22H10L9 19.2 7 18 4 18.3 2 14.8 4 13V11L2 9.2 4 5.7 7 6 9 4.8Z", "M12 8.6A3.4 3.4 0 1 1 11.99 8.6Z", true),
        [GlyphKind.Palette] = new("M12 2.5C-.5 2.5 -1 20 10 21.4Q14 22 13 18Q12 14.4 16 15C25 16.5 24 2.5 12 2.5Z", "M6.5 12H7M9 7.8H9.5M14.3 7H14.8M17.5 10.5H18", true),
        [GlyphKind.Star] = new(Star, tint: true), [GlyphKind.StarFilled] = new(Star),
        [GlyphKind.Clock] = new(Dial, "M12 6.3V12L16 14.4", true),
        [GlyphKind.Timer] = new("M12 5A8.3 8.3 0 1 1 11.99 5ZM9.5 2H14.5M18 7L20.5 4.5", "M12 13L16 9", true),
        [GlyphKind.Folder] = new("M2.5 17V6Q2.5 4 4.5 4H9L12 7H19Q21 7 21 9", "M2.5 18L4.5 11H22L20 18Q19.5 20 17.5 20H4.5Q2 20 2.5 18Z"),
        [GlyphKind.Plus] = new("M3.5 12H20.5M12 3.5V20.5"),
        [GlyphKind.Pin] = new(Tack), [GlyphKind.Unpin] = new("M13.6 2.5L21.5 10.4M15 4L12 7M20 9L17 12M6.7 9.5Q5 10 4 11L13 20Q14 19 14.5 17.3M8.5 15.5L2.7 21.3", "M3 3L21 21"),
        [GlyphKind.List] = new("M3 5.5H5M3 12H5M3 18.5H5", "M9 5.5H21M9 12H18M9 18.5H21"),
        [GlyphKind.Table] = new(Frame, "M2 9.5H22M2 15H22M10 9.5V20", true),
        [GlyphKind.Sort] = new("M3 5H13M3 11H10M3 17H7", "M17 5V19L12 14M17 19L22 14"),
        [GlyphKind.Refresh] = new("M20.6 9A9 9 0 1 0 20.6 15M20.6 3V9H14.6"),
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

    static Glyph() => AffectsRender<Glyph>(KindProperty, ForegroundProperty, EngagementProperty, PressureProperty, ArtworkProperty);

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0 || Foreground is not { } ink)
            return;
        var t = Engagement;
        var scale = size / 24 * (1 - 0.16 * Pressure);
        using var box = context.PushTransform(Matrix.CreateTranslation(-12, -12) * Matrix.CreateScale(scale, scale)
            * Matrix.CreateTranslation(Bounds.Width / 2, Bounds.Height / 2));
        _pen.Brush = ink;
        if (Artwork is { } artwork)
        {
            using var clip = context.PushClip(new Rect(0, 0, 24, 24));
            using var body = context.PushTransform(
                Turn(artwork.Rotation * t) * Matrix.CreateTranslation(0, -artwork.Lift * t));
            using (var wash = context.PushOpacity(0.08 + 0.14 * t))
                context.DrawGeometry(ink, null, artwork.Outline);
            context.DrawGeometry(null, _pen, artwork.Outline);
            if (artwork.Detail is { } detail)
            {
                using var detailTurn = context.PushTransform(Turn(artwork.DetailRotation * t));
                context.DrawGeometry(null, _pen, detail);
            }
            return;
        }
        if (Kind == GlyphKind.None)
            return;
        if (Kind == GlyphKind.More)
        {
            for (var i = 0; i < 3; i++)
                context.DrawEllipse(ink, null, new Point(4 + i * 8, 12 - 3 * Math.Sin(Math.Clamp(1.35 * t - i * 0.175, 0, 1) * Math.PI)), 2, 2);
            return;
        }
        if (Kind == GlyphKind.Filter)
        {
            for (var i = 0; i < 3; i++)
            {
                var x = i == 1 ? 16 - 7 * t : 7 + i + 6 * t;
                var y = 5 + i * 7;
                context.DrawLine(_pen, new Point(2, y), new Point(x - 2.3, y));
                context.DrawLine(_pen, new Point(x + 2.3, y), new Point(22, y));
                context.DrawEllipse(null, _pen, new Point(x, y), 2.3, 2.3);
            }
            return;
        }
        var parts = Shapes[Kind];
        using var motion = context.PushTransform(Body(Kind, t));
        if (parts.Tint)
        {
            using var wash = context.PushOpacity(0.08 + 0.14 * t);
            context.DrawGeometry(ink, null, parts.Outline);
        }
        context.DrawGeometry(Kind is GlyphKind.StarFilled or GlyphKind.Play ? ink : null, _pen, parts.Outline);
        if (parts.Detail is not null)
        {
            using var detail = context.PushTransform(Detail(Kind, t));
            context.DrawGeometry(null, _pen, parts.Detail);
        }
    }

    private static Matrix Turn(double degrees, double x = 12, double y = 12) =>
        Matrix.CreateRotation(degrees * Math.PI / 180, new Point(x, y));

    private static Matrix Body(GlyphKind kind, double t) => kind switch
    {
        GlyphKind.Radio => Scale(1 + 0.09 * t, 1 + 0.09 * t),
        GlyphKind.Notebook => Turn(-8 * t),
        GlyphKind.Layers => Matrix.CreateTranslation(0, -1.5 * t),
        GlyphKind.Refresh => Turn(155 * t),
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
        GlyphKind.Library => Turn(13 * t, 18, 20),
        GlyphKind.Folder => Scale(1, 1 - 0.28 * t, 20),
        GlyphKind.Trash => Turn(-10 * t, 3, 6),
        GlyphKind.Panel or GlyphKind.List => Matrix.CreateTranslation(-2 * t, 0),
        GlyphKind.Grid => Scale(1 - 0.12 * t, 1 - 0.12 * t),
        GlyphKind.Download or GlyphKind.Sort => Matrix.CreateTranslation(0, 2 * t),
        GlyphKind.Search => Scale(1 + 0.1 * t, 1 + 0.1 * t),
        GlyphKind.Settings or GlyphKind.Palette => Matrix.Identity,
        _ => Matrix.CreateTranslation(0, -1.5 * t),
    };
}
