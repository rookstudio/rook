using FluentAssertions;
using Re.Cli.UiKit;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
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
        // Realistic card: the skin frame next to an account frame whose content (a long UUID)
        // widens it enough that the panel headers are not truncated.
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
        written.Trim().Should().Be("a\nb");
    }

    [Fact]
    public void SkinHead_RendersPixelCanvas_FromRealImage()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ui-skin-{Guid.NewGuid():N}.png");
        try
        {
            using (var image = new Image<Rgba32>(64, 64))
            {
                for (var y = 0; y < 8; y++)
                for (var x = 0; x < 8; x++)
                    image[x + 8, y + 8] = new Rgba32(200, 30, 30, 255);
                image.SaveAsPng(path);
            }

            var canvas = Skin.Head(path, scale: 2);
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
    public void SkinHead_MissingFile_ReturnsNull()
    {
        Skin.Head("/does/not/exist.png").Should().BeNull();
    }

    /// <summary>A record struct over one string is what every id in this project is, and the table
    /// is where they are read. The synthesized <c>ToString</c> names the type and the property as
    /// well, which turns a column of ids into a column of debugger output.</summary>
    [Fact]
    public void Fallback_RendersASingleValueWrapper_AsItsValue()
    {
        var written = Capture(() => Fallback.RenderAsync(
            new FallbackRow(new ModRef("sodium")), CancellationToken.None).GetAwaiter().GetResult());

        written.Should().Contain("sodium").And.NotContain("ModRef {");
    }

    /// <summary>Two members and no <c>ToString</c> of its own: nothing here is entitled to pick which
    /// of them the cell means, so the record is left to speak for itself.</summary>
    [Fact]
    public void Fallback_LeavesAMultiMemberRecord_AsItWroteItself()
    {
        var written = Capture(() => Fallback.RenderAsync(
            new FallbackRow(new Pair("a", "b")), CancellationToken.None).GetAwaiter().GetResult());

        written.Should().Contain("Pair {");
    }

    /// <summary>One cell, so the table has one column and the cell's own rendering is all that is
    /// under test.</summary>
    private sealed record FallbackRow(object Cell);

    private readonly record struct Pair(string Left, string Right);

    private static string Capture(Action write)
    {
        var writer = new StringWriter();
        var prevAnsi = AnsiConsole.Console;
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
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