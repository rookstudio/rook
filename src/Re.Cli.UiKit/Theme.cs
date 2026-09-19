using Spectre.Console;

namespace Re.Cli.UiKit;

/// <summary>The unified visual language: named tokens every surface and plugin draw from.
/// <see cref="Current"/> is process-wide and mutable; primitives consult it for their defaults.</summary>
public sealed class Theme
{
    private static readonly Theme DefaultInstance = new()
    {
        _borderColor = Color.Grey,
        _emphasisColor = Color.Green,
        _mutedColor = Color.Grey42,
    };

    private static Theme? _current;

    /// <summary>The active process-wide theme; replace to re-skin the whole surface at once.</summary>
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