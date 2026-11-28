namespace Re.Cli.UiKit;

/// <summary>A pixel rectangle a surface samples from a raster image, in image coordinates. The
/// toolkit keeps its own primitive so it stays free of contract packages; a caller maps whatever
/// presentation vocabulary it uses onto this rectangle. A crop that does not fit the image is
/// unreadable, not clamped.</summary>
/// <param name="X">Left edge in pixels.</param>
/// <param name="Y">Top edge in pixels.</param>
/// <param name="Width">Region width in pixels; must be positive.</param>
/// <param name="Height">Region height in pixels; must be positive.</param>
public readonly record struct PixelCrop(int X, int Y, int Width, int Height);
