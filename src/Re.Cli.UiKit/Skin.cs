using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Spectre.Console;
using SpectreColor = Spectre.Console.Color;

namespace Re.Cli.UiKit;

/// <summary>Renders the head portion of a Minecraft skin as a Spectre canvas. A 64×64 skin
/// layout has the head in the 8×8 block at (8,8); it is cropped, upscaled with nearest
/// neighbor and rasterized into a pixel canvas, skipping transparent pixels.</summary>
public static class Skin
{
    /// <summary>Builds the skin head canvas from <paramref name="skinFilePath"/>, or null when
    /// the file is missing or unreadable (a renderer degrades gracefully — no skin, no card).</summary>
    /// <param name="skinFilePath">Path to a 64×64 Minecraft skin PNG.</param>
    /// <param name="scale">Nearest-neighbor upscale factor for the 8×8 head block.</param>
    public static Canvas? Head(string? skinFilePath, int scale = 4)
    {
        if (string.IsNullOrEmpty(skinFilePath) || !File.Exists(skinFilePath))
            return null;

        try
        {
            using var image = Image.Load<Rgba32>(skinFilePath);
            using var head = image.Clone(ctx => ctx.Crop(new SixLabors.ImageSharp.Rectangle(8, 8, 8, 8)));
            head.Mutate(ctx => ctx.Resize(8 * scale, 8 * scale, KnownResamplers.NearestNeighbor));

            var canvas = new Canvas(head.Width, head.Height);
            for (var y = 0; y < head.Height; y++)
            for (var x = 0; x < head.Width; x++)
            {
                var pixel = head[x, y];
                if (pixel.A < 128)
                    continue;
                canvas.SetPixel(x, y, new SpectreColor(pixel.R, pixel.G, pixel.B));
            }

            return canvas;
        }
        catch
        {
            return null;
        }
    }
}