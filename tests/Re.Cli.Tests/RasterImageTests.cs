using FluentAssertions;
using Re.Cli.UiKit;
using SkiaSharp;
using Spectre.Console;

namespace Re.Cli.Tests;

public sealed class RasterImageTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"re-raster-{Guid.NewGuid():N}");

    public RasterImageTests() => Directory.CreateDirectory(directory);

    [Theory]
    [InlineData("Re.Cli.UiKit.SkiaSharp.LICENSE.txt", "Permission is hereby granted")]
    [InlineData("Re.Cli.UiKit.SkiaSharp.THIRD-PARTY-NOTICES.txt", "Copyright")]
    public void NativeLibraryNoticesAreEmbeddedInTheToolkit(string name, string notice)
    {
        using var resource = typeof(Pixels).Assembly.GetManifestResourceStream(name);
        resource.Should().NotBeNull();
        using var reader = new StreamReader(resource!);
        reader.ReadToEnd().Should().Contain(notice);
    }

    [Theory]
    [InlineData(40, 20, 16, 8)]
    [InlineData(20, 40, 8, 16)]
    [InlineData(8, 8, 16, 16)]
    [InlineData(4096, 1, 16, 1)]
    public void PixelsFitsTheCanvasWithoutStretching(int width, int height, int expectedWidth, int expectedHeight)
    {
        using var image = new SKBitmap(width, height);
        var path = Save(image);

        var canvas = Pixels.From(path);

        canvas.Should().NotBeNull();
        canvas!.Width.Should().Be(expectedWidth);
        canvas.Height.Should().Be(expectedHeight);
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public void PixelsDetectsSupportedFormatsFromBytes(SKEncodedImageFormat format)
    {
        using var image = new SKBitmap(32, 16);
        image.Erase(new SKColor(200, 30, 30));
        var path = Save(image, format);

        var canvas = Pixels.From(path);

        canvas.Should().NotBeNull();
        canvas!.Width.Should().Be(16);
        canvas.Height.Should().Be(8);
    }

    [Fact]
    public void PixelsPreservesColoursAndSkipsPixelsBelowTheAlphaThreshold()
    {
        using var image = new SKBitmap(2, 1, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        image.SetPixel(0, 0, new SKColor(20, 140, 240, 128));
        image.SetPixel(1, 0, new SKColor(240, 20, 40, 127));
        var path = Save(image);
        var expected = new Canvas(2, 1).SetPixel(0, 0, new Spectre.Console.Color(20, 140, 240));

        var canvas = Pixels.From(path, cells: 2);

        canvas.Should().NotBeNull();
        Render(canvas!).Should().Be(Render(expected));
    }

    [Fact]
    public void PixelsDownsamplesWithNearestNeighbourRatherThanBlendingColours()
    {
        using var image = new SKBitmap(4, 2);
        image.Erase(new SKColor(250, 0, 0));
        image.SetPixel(1, 1, new SKColor(0, 250, 0));
        image.SetPixel(3, 1, new SKColor(0, 0, 250));
        var path = Save(image);
        var expected = new Canvas(2, 1)
            .SetPixel(0, 0, new Spectre.Console.Color(0, 250, 0))
            .SetPixel(1, 0, new Spectre.Console.Color(0, 0, 250));

        var canvas = Pixels.From(path, cells: 2);

        canvas.Should().NotBeNull();
        Render(canvas!).Should().Be(Render(expected));
    }

    [Theory]
    [InlineData(32)]
    [InlineData(64)]
    public void CropReplicatesOnlyItsPixels(int height)
    {
        using var image = new SKBitmap(64, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        image.Erase(new SKColor(0, 0, 0, 0));
        image.SetPixel(0, 0, new SKColor(250, 0, 0));
        image.SetPixel(8, 8, new SKColor(20, 140, 240, 128));
        image.SetPixel(9, 8, new SKColor(240, 20, 40, 127));
        var path = Save(image);
        var expected = new Canvas(16, 16);
        for (var y = 0; y < 2; y++)
        for (var x = 0; x < 2; x++)
            expected.SetPixel(x, y, new Spectre.Console.Color(20, 140, 240));

        var canvas = Pixels.From(path, cells: 16, new PixelCrop(8, 8, 8, 8));

        canvas.Should().NotBeNull();
        Render(canvas!).Should().Be(Render(expected));
    }

    [Theory]
    [InlineData(4097, 16)]
    [InlineData(16, 4097)]
    public void OversizedDimensionsDegradeToText(int width, int height)
    {
        using var image = new SKBitmap(width, height);
        var path = Save(image);

        Pixels.From(path).Should().BeNull();
        Pixels.From(path, 16, new PixelCrop(8, 8, 8, 8)).Should().BeNull();
    }

    [Fact]
    public void OversizedEncodedFilesDegradeToText()
    {
        using var image = new SKBitmap(64, 64);
        var path = Save(image);
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Write))
            file.SetLength(4 * 1024 * 1024 + 1);

        Pixels.From(path).Should().BeNull();
        Pixels.From(path, 16, new PixelCrop(8, 8, 8, 8)).Should().BeNull();
    }

    [Fact]
    public void InvalidImagesDegradeToText()
    {
        var path = Path.Combine(directory, "broken.png");
        File.WriteAllText(path, "not an image");

        Pixels.From(path).Should().BeNull();
        Pixels.From(path, 16, new PixelCrop(8, 8, 8, 8)).Should().BeNull();
    }

    [Fact]
    public void CropLargerThanTheImageIsUnreadable()
    {
        using var image = new SKBitmap(15, 15);
        var path = Save(image);

        Pixels.From(path, 16, new PixelCrop(8, 8, 8, 8)).Should().BeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public void InvalidOutputSizesDegradeToText(int size)
    {
        using var image = new SKBitmap(64, 64);
        var path = Save(image);

        Pixels.From(path, size).Should().BeNull();
        Pixels.From(path, size, new PixelCrop(8, 8, 8, 8)).Should().BeNull();
    }

    private string Save(SKBitmap bitmap, SKEncodedImageFormat format = SKEncodedImageFormat.Png)
    {
        var path = Path.Combine(directory, $"{Guid.NewGuid():N}.png");
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(format, 100);
        using var output = File.Create(path);
        encoded.SaveTo(output);
        return path;
    }

    private static string Render(Canvas canvas)
    {
        using var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.Yes,
            ColorSystem = ColorSystemSupport.TrueColor,
            Out = new AnsiConsoleOutput(writer),
        });
        console.Profile.Width = 200;
        console.Write(canvas);
        return writer.ToString();
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);
}
