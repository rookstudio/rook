using Spectre.Console;
using SpectreColor = Spectre.Console.Color;

namespace Re.Cli.UiKit;

/// <summary>Renders a raster image as a Spectre canvas of coloured blocks, downscaled to
/// a small square so it sits inside a card. This is the general counterpart to <see cref="Skin"/>,
/// which crops a Minecraft head; here the whole image is drawn, transparent pixels skipped.</summary>
public static class Pixels
{
    /// <summary>Builds a canvas from the image at <paramref name="imageFilePath"/>, fit into a
    /// <paramref name="cells"/>×<paramref name="cells"/> block, or null when the file is missing,
    /// unreadable, exceeds 4 MiB or 4096 pixels per side, or the canvas size is outside 1–4096,
    /// so a card degrades to text.</summary>
    public static Canvas? From(string? imageFilePath, int cells = 16)
    {
        if (string.IsNullOrEmpty(imageFilePath) || cells is <= 0 or > RasterImage.MaxDimension)
            return null;

        try
        {
            using var image = RasterImage.Load(imageFilePath);
            if (image is null)
                return null;

            // Fit without stretching and sample directly, avoiding a second decoded image allocation.
            var ratio = Math.Min((double)cells / image.Width, (double)cells / image.Height);
            var width = Math.Max(1, (int)Math.Round(image.Width * ratio));
            var height = Math.Max(1, (int)Math.Round(image.Height * ratio));
            var canvas = new Canvas(width, height);
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var sourceX = Math.Min(image.Width - 1, (int)((x + 0.5) * image.Width / width));
                var sourceY = Math.Min(image.Height - 1, (int)((y + 0.5) * image.Height / height));
                var pixel = image.GetPixel(sourceX, sourceY);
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
