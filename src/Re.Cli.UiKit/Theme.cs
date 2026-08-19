using Spectre.Console;

namespace Re.Cli.UiKit;

/// <summary>The unified visual language. Named tokens (border color, emphasis, muted) let every
/// surface and every plugin draw from the same palette, so output is consistent no matter who
/// authored it. <see cref="Current"/> is process-wide and mutable; primitives consult it for
/// their defaults (e.g. <see cref="Ui.Frame"/> border color).</summary>
public sealed class Theme
{
    private static readonly Theme DefaultInstance = new()
    {
        _borderColor = Color.Grey,
        _emphasisColor = Color.Green,
        _mutedColor = Color.Grey42,
    };

    private static Theme? _current;

    /// <summary>The active process-wide theme. Mutable; replace to re-skin the whole surface at
    /// once (e.g. a dark/light switch or a branding override). Defaults to a neutral grey-green
    /// palette.</summary>
    public static Theme Current
    {
        get => _current ??= DefaultInstance;
        set => _current = value;
    }

    private Color? _borderColor;
    private Color? _emphasisColor;
    private Color? _mutedColor;

    /// <summary>Border color for framed panels; null means a surface-chosen default.</summary>
    public Color? BorderColor
    {
        get => _borderColor;
        set => _borderColor = value;
    }

    /// <summary>Accent color for emphasis (titles, highlights, positive values).</summary>
    public Color? EmphasisColor
    {
        get => _emphasisColor;
        set => _emphasisColor = value;
    }

    /// <summary>Muted color for low-priority text (ids, secondary info).</summary>
    public Color? MutedColor
    {
        get => _mutedColor;
        set => _mutedColor = value;
    }
}