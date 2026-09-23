using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Spectre.Console;
using SpectreColor = Spectre.Console.Color;

namespace Re.Cli.UiKit;

/// <summary>Renders an arbitrary raster image as a Spectre canvas of coloured blocks, downscaled to
/// a small square so it sits inside a card. This is the general counterpart to <see cref="Skin"/>,
/// which crops a Minecraft head; here the whole image is drawn, transparent pixels skipped.</summary>
public static class Pixels
{
    /// <summary>Builds a canvas from the image at <paramref name="imageFilePath"/>, fit into a
    /// <paramref name="cells"/>×<paramref name="cells"/> block, or null when the file is missing or
    /// unreadable so a card degrades to text.</summary>
    public static Canvas? From(string? imageFilePath, int cells = 16)
    {
        if (string.IsNullOrEmpty(imageFilePath) || !File.Exists(imageFilePath))
            return null;

        try
        {
            using var image = Image.Load<Rgba32>(imageFilePath);
            using var scaled = image.Clone(ctx => ctx.Resize(new ResizeOptions
            {
                // Fit the image inside the square without stretching; a non-square icon keeps its
                // aspect and the canvas is sized to what actually came back.
                Size = new SixLabors.ImageSharp.Size(cells, cells),
                Mode = ResizeMode.Max,
                Sampler = KnownResamplers.NearestNeighbor,
            }));

            var canvas = new Canvas(scaled.Width, scaled.Height);
            for (var y = 0; y < scaled.Height; y++)
            for (var x = 0; x < scaled.Width; x++)
            {
                var pixel = scaled[x, y];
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
