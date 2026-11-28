using FluentAssertions;
using Re.Cli.UiKit;

using SkiaSharp;
using Spectre.Console;

namespace Re.Cli.Tests;

/// <summary>The image surface samples a producer-declared crop; it never knows a game's atlas
/// layout. A crop outside the image is clamped, not fatal.</summary>
public sealed class PixelsTests
{
    [Fact]
    public void Crop_SamplesOnlyTheRequestedRegion()
    {
        var path = Path.Combine(Path.GetTempPath(), $"re-pixels-{Guid.NewGuid():n}.png");
        try
        {
            WriteBands(path);

            var whole = Render(Pixels.From(path, cells: 2));
            var right = Render(Pixels.From(path, cells: 2, new PixelCrop(2, 0, 2, 4)));

            whole.Should().Contain("255;0;0").And.Contain("0;0;255");
            right.Should().Contain("0;0;255").And.NotContain("255;0;0");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Crop_OutsideTheImageIsUnreadable()
    {
        var path = Path.Combine(Path.GetTempPath(), $"re-pixels-{Guid.NewGuid():n}.png");
        try
        {
            WriteBands(path);

            Pixels.From(path, cells: 2, new PixelCrop(3, 3, 40, 40)).Should().BeNull();
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>A 4×4 image: left half red, right half blue, all opaque.</summary>
    private static void WriteBands(string path)
    {
        using var bitmap = new SKBitmap(4, 4);
        for (var y = 0; y < 4; y++)
        for (var x = 0; x < 4; x++)
            bitmap.SetPixel(x, y, x < 2 ? SKColors.Red : SKColors.Blue);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = File.OpenWrite(path);
        data.SaveTo(stream);
    }

    private static string Render(Canvas? canvas)
    {
        canvas.Should().NotBeNull();
        var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.Yes,
            ColorSystem = ColorSystemSupport.TrueColor,
            Out = new AnsiConsoleOutput(writer),
        });
        console.Write(canvas!);
        return writer.ToString();
    }
}
