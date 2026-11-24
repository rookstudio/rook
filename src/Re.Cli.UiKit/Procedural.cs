using SkiaSharp;
using Spectre.Console;
using SpectreColor = Spectre.Console.Color;

namespace Re.Cli.UiKit;

/// <summary>Synthesizes a deterministic placeholder image when a real one is missing, so a card is
/// never blank. Everything here is a pure function of a seed string: the same id always draws the
/// same tile, offline and without a byte of network or a bundled asset. This is the general
/// counterpart to <see cref="Skin"/> and <see cref="Pixels"/>, which draw real bytes.</summary>
public static class Procedural
{
    private const int Cells = 8;

    /// <summary>Draws a symmetric 8×8 identicon head from <paramref name="seed"/>, upscaled
    /// nearest-neighbor by <paramref name="scale"/>, so an account with no fetched skin still gets
    /// a stable, distinctive avatar. Mirrored down the middle the way a face reads.</summary>
    public static Canvas Avatar(string seed, int scale = 4)
    {
        // Two independent hues off the same seed: a vivid figure over a muted ground, so the tile
        // reads as a filled square rather than floating pixels.
        var figure = Hue(Fnv(seed), saturation: 0.62, value: 0.85);
        var ground = Hue(Fnv(seed + ":ground"), saturation: 0.30, value: 0.28);
        return Tile(seed, scale, figure, ground);
    }

    /// <summary>Draws a symmetric block icon from <paramref name="seed"/> for an instance with no
    /// real icon. The figure hue is <paramref name="tint"/> when a surface knows a brand colour,
    /// else derived from the seed; the ground is a darkened wash of it, so the icon reads as a solid
    /// tile that a whole gallery can tell apart at a glance.</summary>
    public static Canvas Icon(string seed, int scale = 4, SpectreColor? tint = null)
    {
        var figure = tint ?? Hue(Fnv(seed), saturation: 0.55, value: 0.80);
        var ground = Darken(figure, 0.30);
        return Tile(seed, scale, figure, ground);
    }

    /// <summary>Writes a procedural block-icon PNG for <paramref name="seed"/> to
    /// <paramref name="path"/>, tinted by the caller's brand colour. The bytes are a plain raster a
    /// surface reads back with <see cref="Pixels"/>, so the icon path is uniform whether it came
    /// from a modpack or was synthesized here. The parent directory is created as needed.</summary>
    public static void WriteIcon(
        string path, string seed, (byte R, byte G, byte B) brand, int pixelsPerCell = 8)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelsPerCell);
        var figure = new SKColor(brand.R, brand.G, brand.B, 255);
        var ground = Scale(figure, 0.30);
        var pattern = Pattern(seed);
        var size = checked(Cells * pixelsPerCell);
        using var image = new SKBitmap(size, size, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        for (var cy = 0; cy < Cells; cy++)
        for (var cx = 0; cx < Cells; cx++)
        {
            var color = pattern[cx, cy] ? figure : ground;
            for (var y = 0; y < pixelsPerCell; y++)
            for (var x = 0; x < pixelsPerCell; x++)
                image.SetPixel(cx * pixelsPerCell + x, cy * pixelsPerCell + y, color);
        }

        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);
        using var raster = SKImage.FromBitmap(image);
        using var encoded = raster.Encode(SKEncodedImageFormat.Png, 100);
        using var output = File.Create(path);
        encoded.SaveTo(output);
    }

    private static Canvas Tile(string seed, int scale, SpectreColor figure, SpectreColor ground)
    {
        var pattern = Pattern(seed);
        var canvas = new Canvas(Cells * scale, Cells * scale);
        for (var cy = 0; cy < Cells; cy++)
        for (var cx = 0; cx < Cells; cx++)
        {
            var color = pattern[cx, cy] ? figure : ground;
            for (var y = 0; y < scale; y++)
            for (var x = 0; x < scale; x++)
                canvas.SetPixel(cx * scale + x, cy * scale + y, color);
        }

        return canvas;
    }

    // A stable lit/unlit map: the left half decides the pattern and the right half mirrors it, so
    // the tile reads as one symmetric figure. A one-cell border stays unlit so the figure sits
    // inside the tile instead of bleeding to its edge.
    private static bool[,] Pattern(string seed)
    {
        var lit = new bool[Cells, Cells];
        for (var cy = 0; cy < Cells; cy++)
        for (var cx = 0; cx < Cells; cx++)
        {
            var column = cx < Cells / 2 ? cx : Cells - 1 - cx;
            var edge = cx == 0 || cx == Cells - 1 || cy == 0 || cy == Cells - 1;
            lit[cx, cy] = !edge && (Fnv($"{seed}:{column},{cy}") & 1u) == 1u;
        }

        return lit;
    }

    // FNV-1a 32-bit: a stable hash across processes, unlike string.GetHashCode which is randomized
    // per run and would draw a different tile for the same account each launch.
    private static uint Fnv(string text)
    {
        var hash = 2166136261u;
        foreach (var c in text)
        {
            hash ^= c;
            hash *= 16777619u;
        }

        return hash;
    }

    private static SpectreColor Hue(uint hash, double saturation, double value)
    {
        var h = hash % 360 / 60.0;
        var c = value * saturation;
        var x = c * (1 - Math.Abs(h % 2 - 1));
        var m = value - c;
        var (r, g, b) = (int)h switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return new SpectreColor(
            (byte)Math.Round((r + m) * 255),
            (byte)Math.Round((g + m) * 255),
            (byte)Math.Round((b + m) * 255));
    }

    private static SpectreColor Darken(SpectreColor color, double factor) => new(
        (byte)Math.Round(color.R * factor),
        (byte)Math.Round(color.G * factor),
        (byte)Math.Round(color.B * factor));

    private static SKColor Scale(SKColor color, double factor) => new(
        (byte)Math.Round(color.Red * factor),
        (byte)Math.Round(color.Green * factor),
        (byte)Math.Round(color.Blue * factor),
        255);
}
