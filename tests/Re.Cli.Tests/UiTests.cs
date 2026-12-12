using FluentAssertions;
using Re.Cli.UiKit;
using SkiaSharp;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli.Tests;

/// <summary>Smoke-locks the component toolkit: primitives render without throwing, the row
/// composition produces side-by-side frames, and the skin head renders a real image into a
/// canvas at the expected scale.</summary>
public class UiTests
{
    [Fact]
    public void Frame_RendersWithTitle()
    {
        var written = Capture(() => Ui.Write(Ui.Frame(new Text("hello"), title: "Box")));
        written.Should().Contain("Box");
    }

[Fact]
    public void Row_PlacesFramesSideBySide()
    {
        // The long UUID widens the second frame so panel headers are not truncated.
        var row = Ui.Row(
            Ui.Frame(new Text("skin"), title: "Skin"),
            Ui.Frame(
                Ui.Pairs(("UUID", "6196b21c-4e72-4ab9-b67c-cd6bdf1fc0d0")),
                title: "Account: HoSHIZA"));
        var written = Capture(() => Ui.Write(row));

        written.Should().Contain("Skin").And.Contain("Account: HoSHIZA");
        // Both frames share the same output line (side-by-side), not stacked.
        written.Split('\n').First(l => l.Contains("┌"))
            .Should().Contain("Skin").And.Contain("Account: HoSHIZA");
    }

    [Fact]
    public void Pairs_RendersLabelsAndNullAsDash()
    {
        var written = Capture(() => Ui.Write(Ui.Pairs(("Username", "HoSHIZA"), ("UUID", null))));
        written.Should().Contain("Username").And.Contain("HoSHIZA").And.Contain("\u2014");
    }

    [Fact]
    public void Stack_RendersVertically()
    {
        var written = Capture(() => Ui.Write(Ui.Stack(new Text("a"), new Text("b"))));
        written.Replace("\r\n", "\n").Trim().Should().Be("a\nb");
    }

    [Fact]
    public void SkinHead_RendersPixelCanvas_FromRealImage()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ui-skin-{Guid.NewGuid():N}.png");
        try
        {
            using (var image = new SKBitmap(64, 64))
            {
                for (var y = 0; y < 8; y++)
                for (var x = 0; x < 8; x++)
                    image.SetPixel(x + 8, y + 8, new SKColor(200, 30, 30, 255));
                using var raster = SKImage.FromBitmap(image);
                using var encoded = raster.Encode(SKEncodedImageFormat.Png, 100);
                using var output = File.Create(path);
                encoded.SaveTo(output);
            }

            var canvas = Pixels.From(path, cells: 16, new PixelCrop(8, 8, 8, 8));
            canvas.Should().NotBeNull();
            canvas!.Width.Should().Be(16); // 8 * 2
            canvas.Height.Should().Be(16);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CropMissingFile_ReturnsNull()
    {
        Pixels.From("/does/not/exist.png", 16, new PixelCrop(8, 8, 8, 8)).Should().BeNull();
    }

    [Fact]
    public void ProceduralAvatar_IsDeterministicAndSquare()
    {
        var first = Procedural.Avatar("offline:steve", scale: 2);
        var second = Procedural.Avatar("offline:steve", scale: 2);
        var other = Procedural.Avatar("offline:alex", scale: 2);

        first.Width.Should().Be(16); // 8 cells * scale 2
        first.Height.Should().Be(16);

        // The same seed draws the same tile every run; a different seed draws a different one.
        var render = new Func<Canvas, string>(canvas => Capture(() => Ui.Write(canvas)));
        render(first).Should().Be(render(second));
        render(first).Should().NotBe(render(other));
    }

    [Fact]
    public void ProceduralIcon_IsDeterministicAndTintable()
    {
        var render = new Func<Canvas, string>(canvas => Capture(() => Ui.Write(canvas)));
        var plain = Procedural.Icon("inst:main", scale: 2);

        render(Procedural.Icon("inst:main", scale: 2)).Should().Be(render(plain));
        render(Procedural.Icon("inst:other", scale: 2)).Should().NotBe(render(plain));
        // A brand tint changes the drawn colours, so a loader's icon reads distinctly from the
        // seed-hued default even for the same instance id.
        render(Procedural.Icon("inst:main", scale: 2, new Spectre.Console.Color(241, 106, 46)))
            .Should().NotBe(render(plain));
    }

    [Fact]
    public void WriteIcon_WritesAReadableSquarePng()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ui-icon-{Guid.NewGuid():N}.png");
        try
        {
            Procedural.WriteIcon(path, "inst:main", (241, 106, 46), pixelsPerCell: 4);

            File.Exists(path).Should().BeTrue();
            using var image = SKBitmap.Decode(path);
            image.Should().NotBeNull();
            image!.Width.Should().Be(32); // 8 cells * 4 px
            image.Height.Should().Be(32);
            // A surface reads the written bytes straight back as a canvas, the same path a real
            // modpack icon takes.
            Pixels.From(path).Should().NotBeNull();
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Every id here is a record struct over one string; the synthesized <c>ToString</c>
    /// would turn a column of ids into debugger output.</summary>
    [Fact]
    public void Fallback_RendersASingleValueWrapper_AsItsValue()
    {
        var written = Capture(() => Fallback.RenderAsync(
            new FallbackRow(new ModRef("sodium")), CancellationToken.None).GetAwaiter().GetResult());

        written.Should().Contain("sodium").And.NotContain("ModRef {");
    }

    /// <summary>Two members and no own <c>ToString</c>: the renderer must not pick which one the cell means.</summary>
    [Fact]
    public void Fallback_LeavesAMultiMemberRecord_AsItWroteItself()
    {
        var written = Capture(() => Fallback.RenderAsync(
            new FallbackRow(new Pair("a", "b")), CancellationToken.None).GetAwaiter().GetResult());

        written.Should().Contain("Pair {");
    }

    [Fact]
    public void FallbackKeepsRowCollectionsAndTheirSiblingMetadata()
    {
        var text = Capture(() => Fallback.RenderAsync(new { Truncated = true, Names = new[] { "[local]" } },
            CancellationToken.None).GetAwaiter().GetResult());
        text.Should().Contain("Truncated").And.Contain("True").And.Contain("Names").And.Contain("[local]");
    }

    /// <summary>One cell, so only the cell's own rendering is under test.</summary>
    private sealed record FallbackRow(object Cell);

    private readonly record struct Pair(string Left, string Right);

    private static string Capture(Action write)
    {
        var writer = new StringWriter();
        var prevAnsi = AnsiConsole.Console;
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            // Canvas rendering carries its distinction in colours; ambient NO_COLOR/TERM must not
            // make a tile comparison vacuous.
            Ansi = AnsiSupport.Yes,
            ColorSystem = ColorSystemSupport.TrueColor,
            Out = new AnsiConsoleOutput(writer),
        });
        console.Profile.Width = 200; // side-by-side panels need a wide buffer
        AnsiConsole.Console = console;
        try
        {
            write();
            return writer.ToString();
        }
        finally
        {
            AnsiConsole.Console = prevAnsi;
        }
    }
}