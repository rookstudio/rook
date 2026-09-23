using Spectre.Console;

namespace Re.Cli.UiKit;

/// <summary>The unified visual language: named tokens every surface and plugin draw from.
/// <see cref="Current"/> is process-wide and mutable; primitives consult it for their defaults.
/// Colours are a Minecraft-flavoured palette — grass green for the positive/selected voice, gold
/// for recommendations, aqua for informational notes, a warm red for failure — chosen to read on
/// both light and dark terminals.</summary>
public sealed class Theme
{
    private static readonly Theme DefaultInstance = new()
    {
        _borderColor = new Color(74, 103, 65),      // dim mossy green, quiet frame
        _emphasisColor = new Color(112, 194, 81),   // grass green: positive, selected, present
        _accentColor = new Color(252, 202, 70),     // gold: recommended, highlights
        _infoColor = new Color(96, 197, 178),        // diamond aqua: informational
        _warningColor = new Color(230, 184, 66),     // amber: snapshots, pre-releases, caveats
        _dangerColor = new Color(226, 88, 68),       // redstone: failure, errors
        _mutedColor = Color.Grey54,                  // ids, secondary text
    };

    private static Theme? _current;

    /// <summary>The active process-wide theme; replace to re-skin the whole surface at once.</summary>
    public static Theme Current
    {
        get => _current ??= DefaultInstance;
        set => _current = value;
    }

    private Color? _borderColor;
    private Color _emphasisColor;
    private Color _accentColor;
    private Color _infoColor;
    private Color _warningColor;
    private Color _dangerColor;
    private Color _mutedColor;

    /// <summary>Border color for framed panels; null means a surface-chosen default.</summary>
    public Color? BorderColor
    {
        get => _borderColor;
        set => _borderColor = value;
    }

    /// <summary>Accent color for emphasis (titles, highlights, positive values).</summary>
    public Color EmphasisColor
    {
        get => _emphasisColor;
        set => _emphasisColor = value;
    }

    /// <summary>Highlight color for recommendations and headline values.</summary>
    public Color AccentColor
    {
        get => _accentColor;
        set => _accentColor = value;
    }

    /// <summary>Informational color for neutral notes.</summary>
    public Color InfoColor
    {
        get => _infoColor;
        set => _infoColor = value;
    }

    /// <summary>Cautionary color for snapshots, pre-releases and caveats.</summary>
    public Color WarningColor
    {
        get => _warningColor;
        set => _warningColor = value;
    }

    /// <summary>Failure color for errors and negative states.</summary>
    public Color DangerColor
    {
        get => _dangerColor;
        set => _dangerColor = value;
    }

    /// <summary>Muted color for low-priority text (ids, secondary info).</summary>
    public Color MutedColor
    {
        get => _mutedColor;
        set => _mutedColor = value;
    }

    /// <summary>The colour a semantic <see cref="Tone"/> resolves to under this theme.</summary>
    public Color ColorOf(Tone tone) => tone switch
    {
        Tone.Positive => _emphasisColor,
        Tone.Accent => _accentColor,
        Tone.Info => _infoColor,
        Tone.Warning => _warningColor,
        Tone.Negative => _dangerColor,
        Tone.Muted => _mutedColor,
        _ => Color.Default,
    };

    /// <summary>Wraps plain text in this theme's colour for a <paramref name="tone"/>, escaping the
    /// text first so a value carrying brackets can never be read as markup. <see cref="Tone.Neutral"/>
    /// is left uncoloured. This is the one place dynamic text becomes coloured markup, so escaping
    /// lives here rather than being re-derived at every call site.</summary>
    public string Wrap(Tone tone, string text)
    {
        var escaped = Markup.Escape(text);
        return tone == Tone.Neutral ? escaped : $"[{Hex(ColorOf(tone))}]{escaped}[/]";
    }

    /// <summary>A <c>#rrggbb</c> markup tag for a colour; Spectre parses hex tags directly, so this
    /// keeps <see cref="Wrap"/> independent of any named-colour table.</summary>
    private static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
}

/// <summary>A surface-neutral emphasis a value or cell can carry, so colour is chosen once by
/// meaning rather than re-sniffed from text at each surface.</summary>
public enum Tone
{
    /// <summary>Ordinary text; the terminal's default foreground.</summary>
    Neutral,

    /// <summary>Something present, enabled, healthy or selected.</summary>
    Positive,

    /// <summary>A recommendation or headline worth the eye.</summary>
    Accent,

    /// <summary>A neutral informational note.</summary>
    Info,

    /// <summary>A caveat, a snapshot, a pre-release — proceed knowingly.</summary>
    Warning,

    /// <summary>A failure or a negative state.</summary>
    Negative,

    /// <summary>Low-priority text: ids, timestamps, secondary detail.</summary>
    Muted,
}
