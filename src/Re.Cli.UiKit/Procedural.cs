using Spectre.Console;
using SpectreColor = Spectre.Console.Color;

namespace Re.Cli.UiKit;

/// <summary>Synthesizes a deterministic placeholder image when a real one is missing, so a card is
/// never blank. Everything here is a pure function of a seed string: the same id always draws the
/// same tile, offline and without a byte of network or a bundled asset. This is the general
/// counterpart to <see cref="Skin"/> and <see cref="Pixels"/>, which draw real bytes.</summary>
public static class Procedural
{
    /// <summary>Draws a symmetric 8×8 identicon head from <paramref name="seed"/>, upscaled
    /// nearest-neighbor by <paramref name="scale"/>, so an account with no fetched skin still gets
    /// a stable, distinctive avatar. Mirrored down the middle the way a face reads.</summary>
    public static Canvas Avatar(string seed, int scale = 4)
    {
        // Two independent hues off the same seed: a vivid figure over a muted ground, so the tile
        // reads as a filled square rather than floating pixels.
        var figure = Hue(Fnv(seed), saturation: 0.62, value: 0.85);
        var ground = Hue(Fnv(seed + ":ground"), saturation: 0.30, value: 0.28);

        const int cells = 8;
        var canvas = new Canvas(cells * scale, cells * scale);
        for (var cy = 0; cy < cells; cy++)
        for (var cx = 0; cx < cells; cx++)
        {
            // The left half decides the pattern; the right half mirrors it. A one-cell border stays
            // ground so the figure sits inside the tile instead of bleeding to its edge.
            var column = cx < cells / 2 ? cx : cells - 1 - cx;
            var edge = cx == 0 || cx == cells - 1 || cy == 0 || cy == cells - 1;
            var lit = !edge && (Fnv($"{seed}:{column},{cy}") & 1u) == 1u;
            var color = lit ? figure : ground;
            for (var y = 0; y < scale; y++)
            for (var x = 0; x < scale; x++)
                canvas.SetPixel(cx * scale + x, cy * scale + y, color);
        }

        return canvas;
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
}
