using SkiaSharp;

namespace Re.Cli.UiKit;

internal static class RasterImage
{
    internal const int MaxDimension = 4096;
    private const long MaxEncodedBytes = 4 * 1024 * 1024;

    internal static SKBitmap? Load(string path)
    {
        using var source = File.OpenRead(path);
        if (source.Length > MaxEncodedBytes)
            return null;

        using var codec = SKCodec.Create(source);
        if (codec is null)
            return null;

        var info = codec.Info;
        if (info.Width is <= 0 or > MaxDimension || info.Height is <= 0 or > MaxDimension)
            return null;

        // Inspect dimensions before allocating pixels; a small encoded icon can expand enormously.
        var bitmap = new SKBitmap(info.Width, info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var decoded = false;
        try
        {
            decoded = codec.GetPixels(bitmap.Info, bitmap.GetPixels()) == SKCodecResult.Success;
            return decoded ? bitmap : null;
        }
        finally
        {
            if (!decoded)
                bitmap.Dispose();
        }
    }
}
