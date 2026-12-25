using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Product;
using Re.Vocab.Core;
using Spectre.Console;

namespace Re.Cli.Tests;

/// <summary>Locks the shared fetch page: one layout draws every game's status from facts alone — a
/// heading, boxed sections of glyph-labelled facts, the next command and a palette — the game's
/// supplied logo sits beside them, the emblem degrades away on a narrow terminal instead of breaking
/// the boxes, and a value carrying markup brackets stays literal.</summary>
public class FetchPageRendererTests
{
    [Fact]
    public void GuestStatusRoundTripsMulticolourArt()
    {
        var view = SampleView() with
        {
            Art = new FetchArt([new FetchArtLine([new FetchArtRun("▀", "#abc") { Background = "#def" },
                new FetchArtRun("X")])]),
        };
        var options = JsonSerializerOptions.Web;
        var reply = JsonSerializer.Deserialize<FetchView>(JsonSerializer.Serialize(view, options), options);
        reply!.Art.Should().BeEquivalentTo(view.Art);
    }

    [Fact]
    public void Render_DrawsHeadingSectionsFactsAndNext()
    {
        var written = Capture(console => FetchPageRenderer.Render(console, SampleView()));

        written.Should().Contain("Hoxiee @ fab")
            .And.Contain("RookEx")
            .And.Contain("Launcher").And.Contain("0.0.0-preview.37")
            .And.Contain("fab").And.Contain("Minecraft").And.Contain("1.21.1")
            .And.Contain("rl minecraft instance launch fab --allow-launch");
    }

    [Fact]
    public void Render_DoesNotInventBlockLettersWithoutArt()
    {
        var written = Capture(
            console => FetchPageRenderer.Render(console, SampleView() with { Art = null }));

        written.Should().NotContain("_ _")
            .And.NotContain("|  \\/  |")
            .And.Contain("Hoxiee @ fab")
            .And.Contain("Minecraft");
    }

    [Fact]
    public void Render_DrawsSuppliedArtBesideTheBoxes()
    {
        var view = SampleView() with
        {
            Art = new FetchArt(
            [
                new FetchArtLine("  /\\  ", "#7cb342"),
                new FetchArtLine(" /  \\ ", "#7cb342"),
                new FetchArtLine("/____\\", "#689f38"),
            ]),
        };

        var written = Capture(console => FetchPageRenderer.Render(console, view));

        written.Split('\n').Single(line => line.Contains("Hoxiee @ fab"))
            .Should().Contain("/\\");
        written.Should().Contain("/\\")
            .And.Contain("/____\\")
            .And.Contain("Minecraft");
        // The art's colour survives to the canvas, so a game's logo is its own picture rather than
        // a monochrome block.
        written.Should().Contain("38;2;124;179;66");
    }

    [Fact]
    public void Render_ArtWithAMalformedColour_FallsBackToTextWithoutThrowing()
    {
        var view = SampleView() with
        {
            Art = new FetchArt([new FetchArtLine("[red]not markup[/]", "[red]")]),
        };

        var written = Capture(console => FetchPageRenderer.Render(console, view));

        written.Should().Contain("[red]not markup[/]");
    }

    [Fact]
    public void Render_KeepsEveryLineInsideANarrowTerminal()
    {
        var written = Capture(
            console => FetchPageRenderer.Render(console, SampleView()), width: 80, color: false);

        var widest = written
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r'))
            .Select(line => line.GetCellWidth())
            .DefaultIfEmpty(0)
            .Max();

        widest.Should().BeLessThanOrEqualTo(80, "the page wraps inside the terminal, not past it");
        written.Split('\n').Should().OnlyContain(
            line => !line.EndsWith(' '),
            "plain output carries no cell padding for a log or a pipe");
        written.Should().Contain("Minecraft").And.Contain("1.21.1");
    }

    [Fact]
    public void Render_DropsTheEmblemWhenThereIsNoRoomForTheBoxes()
    {
        var written = Capture(
            console => FetchPageRenderer.Render(console, SampleView()), width: 50, color: false);

        written.Should().NotContain("▀")
            .And.Contain("Instances").And.Contain("Minecraft");
    }

    [Fact]
    public void SuppliedArt_FitsTheSameCanvasBesideTheStatusBoxes()
    {
        // A shipping game supplies a 32 by 16 half-block sprite: two source rows collapse into one
        // rendered line, and the page must still keep its boxes beside it.
        var art = new FetchArt(
            [.. Enumerable.Range(0, 16).Select(_ => new FetchArtLine(new string('▀', 32)))]);
        art.Lines.Should().HaveCount(16);
        art.Lines.Should().OnlyContain(line => line.Runs.Sum(run => run.Text.GetCellWidth()) == 32);

        var written = Capture(
            console => FetchPageRenderer.Render(console, SampleView() with { Art = art }),
            width: 104, color: false);
        written.Should().Contain("▀").And.Contain("Minecraft").And.Contain("╭").And.Contain("Next");
        written.Split('\n').Should().OnlyContain(line => line.TrimEnd('\r').GetCellWidth() <= 104);
    }

    [Fact]
    public void Render_KeepsBracketedValuesLiteral()
    {
        var view = new FetchView(
            "Offline",
            [
                new FetchSection(
                    "Account",
                    [
                        new FetchFact(
                            FetchIcon.Account,
                            "Name",
                            "[red]not markup[/]",
                            Emphasis.Positive),
                    ]),
            ]);

        var written = Capture(console => FetchPageRenderer.Render(console, view));

        written.Should().Contain("[red]not markup[/]")
            .And.NotContain("\u001b[31mnot markup");
    }

    [Fact]
    public void FetchProductResult_KeepsTheViewOutOfJson()
    {
        var result = new FetchProductResult(
            true,
            [new ResultField("Launcher", "1.0")],
            SampleView(),
            new { instances = 2 });

        var json = JsonNode.Parse(JsonSerializer.Serialize(
            result, new JsonSerializerOptions(JsonSerializerDefaults.Web)))!;

        json.AsObject().Should().NotContainKeys("view", "View");
        json["fields"]!.AsArray().Should().ContainSingle();
        json["payload"]!["instances"]!.GetValue<int>().Should().Be(2);
    }

    private static FetchView SampleView() => new(
        "Hoxiee @ fab",
        [
            new FetchSection(
                "RookEx",
                [
                    new FetchFact(FetchIcon.Launcher, "Launcher", "0.0.0-preview.37"),
                    new FetchFact(FetchIcon.Account, "Account", "Hoxiee (elyby)"),
                    new FetchFact(
                        FetchIcon.Data,
                        "Data",
                        "/home/hoshi/.local/share/rook/instances/fab/data/long/path"),
                    new FetchFact(FetchIcon.Instances, "Instances", "10"),
                ]),
            new FetchSection(
                "fab",
                [
                    new FetchFact(FetchIcon.Version, "Minecraft", "1.21.1"),
                    new FetchFact(FetchIcon.Loader, "Loader", "Fabric 0.16.5"),
                    new FetchFact(FetchIcon.Java, "Java", "Managed (Java 21)"),
                    new FetchFact(FetchIcon.Installed, "Installed", "yes", Emphasis.Positive),
                ]),
        ])
    {
        Emblem = new FetchEmblem("Minecraft", "minecraft"),
        Art = SampleArt(),
        Next = "rl minecraft instance launch fab --allow-launch",
    };

    private static FetchArt SampleArt() =>
        new([.. Enumerable.Range(0, 16).Select(_ => new FetchArtLine(new string('▀', 32)))]);

    private static string Capture(Action<IAnsiConsole> write, int width = 190, bool color = true)
    {
        var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(writer),
            Ansi = color ? AnsiSupport.Yes : AnsiSupport.No,
            ColorSystem = color ? ColorSystemSupport.TrueColor : ColorSystemSupport.NoColors,
        });
        console.Profile.Width = width;
        try
        {
            write(console);
            return writer.ToString();
        }
        finally
        {
            writer.Dispose();
        }
    }
}
