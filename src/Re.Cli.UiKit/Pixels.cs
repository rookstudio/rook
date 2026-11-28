
using Spectre.Console;
using SpectreColor = Spectre.Console.Color;

namespace Re.Cli.UiKit;

/// <summary>Renders a raster image as a Spectre canvas of coloured blocks, downscaled to a
/// small square so it sits inside a card. The surface samples the whole image, a producer-supplied
/// <see cref="PixelCrop"/>, or a centre square; it never knows a game's atlas layout.</summary>
public static class Pixels
{
    /// <summary>Builds a canvas from the image at <paramref name="imageFilePath"/>, fit into a
    /// <paramref name="cells"/>×<paramref name="cells"/> block, or null when the file is missing,
    /// unreadable, exceeds 4 MiB or 4096 pixels per side, or the canvas size is outside 1–4096,
    /// so a card degrades to text.</summary>
    /// <param name="imageFilePath">The image file to sample.</param>
    /// <param name="cells">The largest canvas side, in cells; the image keeps its aspect.</param>
    /// <param name="crop">The region to show, or null for the whole image. The region must fit
    /// inside the image; an out-of-bounds or empty crop is unreadable and yields null, so a
    /// mismatched atlas falls back instead of showing a partial face.</param>
    /// <param name="square">Centre-crop to a square before fitting, so an avatar keeps its face
    /// proportions instead of being stretched by a wide source.</param>
    public static Canvas? From(
        string? imageFilePath,
        int cells = 16,
        PixelCrop? crop = null,
        bool square = false)
    {
        if (string.IsNullOrEmpty(imageFilePath) || cells is <= 0 or > RasterImage.MaxDimension)
            return null;

        try
        {
            using var image = RasterImage.Load(imageFilePath);
            if (image is null)
                return null;
            var region = RegionOf(image.Width, image.Height, crop, square);
            if (region is null)
                return null;

            var (left, top, sourceWidth, sourceHeight) = region.Value;
            // Fit without stretching and sample directly, avoiding a second decoded image allocation.
            var ratio = Math.Min((double)cells / sourceWidth, (double)cells / sourceHeight);
            var width = Math.Max(1, (int)Math.Round(sourceWidth * ratio));
            var height = Math.Max(1, (int)Math.Round(sourceHeight * ratio));
            var canvas = new Canvas(width, height);
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var sourceX = left + Math.Min(
                    sourceWidth - 1, (int)((x + 0.5) * sourceWidth / width));
                var sourceY = top + Math.Min(
                    sourceHeight - 1, (int)((y + 0.5) * sourceHeight / height));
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

    /// <summary>The pixel window to sample: the producer's crop when it fits the image, a centred
    /// square, or the whole image. Null when the crop does not fit — a mismatched atlas degrades to
    /// the placeholder instead of showing a partial face.</summary>
    private static (int Left, int Top, int Width, int Height)? RegionOf(
        int imageWidth,
        int imageHeight,
        PixelCrop? crop,
        bool square)
    {
        int left = 0, top = 0, width = imageWidth, height = imageHeight;
        if (crop is { } requested)
        {
            if (requested.Width <= 0
                || requested.Height <= 0
                || requested.X < 0
                || requested.Y < 0
                || (long)requested.X + requested.Width > imageWidth
                || (long)requested.Y + requested.Height > imageHeight)
            {
                return null;
            }

            left = requested.X;
            top = requested.Y;
            width = requested.Width;
            height = requested.Height;
        }
        else if (square)
        {
            var side = Math.Min(imageWidth, imageHeight);
            left = (imageWidth - side) / 2;
            top = (imageHeight - side) / 2;
            width = height = side;
        }

        return width > 0 && height > 0 ? (left, top, width, height) : null;
    }
}
