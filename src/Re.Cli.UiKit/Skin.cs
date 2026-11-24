using Spectre.Console;
using SpectreColor = Spectre.Console.Color;

namespace Re.Cli.UiKit;

/// <summary>Renders the head of a 64×64 Minecraft skin as a Spectre canvas: the 8×8 block at
/// (8,8), cropped, upscaled nearest-neighbor, transparent pixels skipped.</summary>
public static class Skin
{
    /// <summary>Builds the skin head canvas, or null when the file is missing, unreadable, exceeds
    /// 4 MiB or 4096 pixels per side, or <paramref name="scale"/> is outside 1–512
    /// (a renderer degrades gracefully — no skin, no card).</summary>
    public static Canvas? Head(string? skinFilePath, int scale = 4)
    {
        if (string.IsNullOrEmpty(skinFilePath) || scale is <= 0 or > RasterImage.MaxDimension / 8)
            return null;

        try
        {
            using var image = RasterImage.Load(skinFilePath);
            if (image is null || image.Width < 16 || image.Height < 16)
                return null;

            var size = 8 * scale;
            var canvas = new Canvas(size, size);
            for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var pixel = image.GetPixel(8 + x / scale, 8 + y / scale);
                if (pixel.Alpha < 128)
                    continue;
                canvas.SetPixel(x, y, new SpectreColor(pixel.Red, pixel.Green, pixel.Blue));
            }

            return canvas;
        }
        catch
        {
            return null;
        }
    }
}
