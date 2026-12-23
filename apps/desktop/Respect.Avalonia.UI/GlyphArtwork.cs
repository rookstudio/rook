using Avalonia.Media;

namespace Respect.Avalonia.UI;

/// <summary>A reusable custom glyph parsed once from validated 24-unit path figures.</summary>
public sealed class GlyphArtwork
{
    private GlyphArtwork(Geometry outline, Geometry? detail, int rotation, int lift, int detailRotation)
    {
        Outline = outline;
        Detail = detail;
        Rotation = rotation;
        Lift = lift;
        DetailRotation = detailRotation;
    }

    internal Geometry Outline { get; }

    internal Geometry? Detail { get; }

    /// <summary>Degrees the body turns while engaged.</summary>
    public int Rotation { get; }

    /// <summary>Units the body rises while engaged.</summary>
    public int Lift { get; }

    /// <summary>Degrees the detail turns independently while engaged.</summary>
    public int DetailRotation { get; }

    /// <summary>Parses already validated outline and optional detail paths, returning null when either fails.</summary>
    public static GlyphArtwork? TryCreate(string outline, string? detail, int rotation, int lift, int detailRotation)
    {
        if (string.IsNullOrWhiteSpace(outline))
            return null;
        try
        {
            var body = StreamGeometry.Parse(outline);
            var extra = string.IsNullOrWhiteSpace(detail) ? null : StreamGeometry.Parse(detail);
            return new GlyphArtwork(body, extra, rotation, lift, detailRotation);
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException
            or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }
}
