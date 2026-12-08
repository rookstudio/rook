using FluentAssertions;
using Re.Vocab.Core;
using Spectre.Console;

namespace Re.Cli.Tests;

/// <summary>Locks the rich renderer's mapping of the neutral presentation vocabulary onto Spectre:
/// a fields block, a table and a card gallery each render their labels and values, an emphasized
/// value survives to the output, and a card whose image is missing degrades to text without
/// throwing.</summary>
public class RichRendererTests
{
    [Fact]
    public void FieldsSection_RendersLabelsAndValues()
    {
        var view = new PresentationView([
            new FieldsSection([
                PresentedField.Of("Name", "Main"),
                PresentedField.Of("Loader", "Fabric", Emphasis.Positive),
                PresentedField.Of("Server", null),
            ])
            { Title = "Instance" },
        ]);

        var written = Capture(() => RichRenderer.Render(view));

        written.Should().Contain("Instance")
            .And.Contain("Name").And.Contain("Main")
            .And.Contain("Loader").And.Contain("Fabric")
            .And.Contain("Server").And.Contain("—");
    }

    [Fact]
    public void TableSection_RendersHeadersAndPadsShortRows()
    {
        var view = new PresentationView([
            new TableSection(
                ["Id", "Version"],
                [
                    [new PresentedValue("sodium"), new PresentedValue("0.5.3", Emphasis.Accent)],
                    [new PresentedValue("lithium")], // short row → padded with a dash
                ])
            { Title = "Mods" },
        ]);

        var written = Capture(() => RichRenderer.Render(view));

        written.Should().Contain("Mods")
            .And.Contain("Id").And.Contain("Version")
            .And.Contain("sodium").And.Contain("0.5.3")
            .And.Contain("lithium").And.Contain("—");
    }

    [Fact]
    public void CardsSection_WithMissingImage_DegradesToText()
    {
        var view = new PresentationView([
            new CardsSection([
                new PresentedCard(
                    "HoSHIZA",
                    new ImageRef(ImageRole.Avatar, "/does/not/exist.png"),
                    [PresentedField.Of("UUID", "6196b21c")])
                {
                    TitleEmphasis = Emphasis.Positive,
                },
            ])
            { Title = "Accounts" },
        ]);

        var written = Capture(() => RichRenderer.Render(view));

        written.Should().Contain("Accounts")
            .And.Contain("HoSHIZA")
            .And.Contain("UUID").And.Contain("6196b21c");
    }

    [Fact]
    public void CardsSection_WithFallbackSeed_SynthesizesAnAvatar()
    {
        var view = new PresentationView([
            new CardsSection([
                new PresentedCard(
                    "Offline",
                    new ImageRef(ImageRole.Avatar, string.Empty) { FallbackSeed = "offline:1" },
                    [PresentedField.Of("Provider", "offline")]),
            ]),
        ]);

        var written = Capture(() => RichRenderer.Render(view));

        // A synthesized avatar draws canvas half-blocks; the card is illustrated, not text-only.
        written.Should().Contain("Offline").And.Contain("▀");
    }

    [Fact]
    public void CardsSection_WithCaptionedImage_KeepsImageCaptionAndDetail()
    {
        var view = new PresentationView([
            new CardsSection([
                new PresentedCard(
                    "Account: Offline",
                    new ImageRef(ImageRole.Avatar, string.Empty)
                    {
                        FallbackSeed = "offline:1",
                        Caption = "Skin",
                    },
                    [PresentedField.Of("Provider", "offline")]),
            ]),
        ]);

        var written = Capture(() => RichRenderer.Render(view));

        written.Should().Contain("Skin").And.Contain("Account: Offline")
            .And.Contain("Provider").And.Contain("offline").And.Contain("▀");
    }

    [Fact]
    public void CardsSection_WithIconRoleFallbackSeed_SynthesizesABlockIcon()
    {
        var view = new PresentationView([
            new CardsSection([
                new PresentedCard(
                    "Main",
                    new ImageRef(ImageRole.Icon, string.Empty) { FallbackSeed = "inst:main" },
                    [PresentedField.Of("Minecraft", "1.21.1")]),
            ])
            { Title = "Instances" },
        ]);

        var written = Capture(() => RichRenderer.Render(view));

        // An icon role with no source but a seed draws a procedural block icon, so an instance card
        // is illustrated offline the same way an account card is.
        written.Should().Contain("Instances").And.Contain("Main").And.Contain("▀");
    }

    [Fact]
    public void TableSection_WithImageCell_DrawsThePictureBesideTheTextColumns()
    {
        var view = new PresentationView([
            new TableSection(
                ["Skin", "Username", "Provider"],
                [
                    [
                        new PresentedValue(null)
                        {
                            Image = new ImageRef(ImageRole.Avatar, string.Empty)
                            {
                                FallbackSeed = "offline:1",
                            },
                        },
                        new PresentedValue("Aardvark", Emphasis.Positive),
                        new PresentedValue("offline", Emphasis.Muted),
                    ],
                ])
            { Title = "Accounts" },
        ]);

        var written = Capture(() => RichRenderer.Render(view));

        // The skin column draws a synthesized head (canvas half-blocks) while the text columns stay
        // themselves, so an account row reads as a picture beside its name and provider.
        written.Should().Contain("Accounts")
            .And.Contain("Aardvark").And.Contain("offline").And.Contain("▀");
    }

    [Fact]
    public void NarrowTable_KeepsEveryLabelAndValueAndEscapesTheSectionTitle()
    {
        var view = new PresentationView([
            new TableSection(["Profile", "State", "Next"], [
                [new("Main"), new("Ready"), new("rl demo play")],
                [new("Other"), new("Offline")],
            ]) { Title = "Profiles [local]" },
        ]);
        var output = Capture(() => RichRenderer.Render(view), width: 26, color: false);
        output.Should().Contain("Profiles [local]").And.Contain("rl demo play").And.Contain("—");
        output.Split("Profile ").Length.Should().Be(3);
        output.Split('\n').Should().OnlyContain(line => line.GetCellWidth() <= 26);
    }

    [Fact]
    public void WideListingGivesLongCommandsTheWholeLineInsteadOfWrappingAColumn()
    {
        const string command = "rl demo install --game-dir /a/long/path/to/a/game --allow-write";
        var view = new PresentationView([
            new TableSection(["Profile", "State", "Next"], [
                [new("The blue profile"), new("The local install is missing"), new(command)],
            ]) { Title = "Profiles" },
        ]);
        var output = Capture(() => RichRenderer.Render(view), width: 76, color: false);
        output.Should().Contain(command);
        output.Split('\n').Should().OnlyContain(line => line.GetCellWidth() <= 76);
    }

    [Fact]
    public void LongPath_BreaksAtDirectorySeparators_NotMidName()
    {
        const string path =
            "/home/player/.local/share/rook/instances/a-very-long-instance-name/mods/example-mod-1.0.0.jar";
        var output = RenderField("Installation location", path, width: 32);

        output.Split('\n').Should().OnlyContain(line => line.GetCellWidth() <= 32);
        var pieces = output.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && path.Contains(line, StringComparison.Ordinal))
            .ToArray();
        string.Concat(pieces).Should().Be(path, "wrapping must not drop or reorder characters");
        pieces.Take(pieces.Length - 1).Should().OnlyContain(piece =>
            piece.EndsWith('/') || piece.EndsWith('-') || piece.EndsWith('.') || piece.EndsWith('_'));
    }

    [Fact]
    public void DottedTypeName_BreaksAtDots()
    {
        const string type = "Re.Product.Launcher.View";
        var output = RenderField("Type", type, width: 12);

        output.Split('\n').Should().OnlyContain(line => line.GetCellWidth() <= 12);
        var pieces = output.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && type.Contains(line, StringComparison.Ordinal))
            .ToArray();
        string.Concat(pieces).Should().Be(type);
        pieces.Take(pieces.Length - 1).Should().OnlyContain(piece => piece.EndsWith('.'));
    }

    private static string RenderField(string label, string value, int width)
    {
        var view = new PresentationView([
            new FieldsSection([PresentedField.Of(label, value)]),
        ]);
        return Capture(() => RichRenderer.Render(view), width: width, color: false);
    }

    private static string Capture(Action write, int width = 200, bool color = true)
    {
        var writer = new StringWriter();
        var prevAnsi = AnsiConsole.Console;
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = color ? AnsiSupport.Yes : AnsiSupport.No,
            ColorSystem = color ? ColorSystemSupport.TrueColor : ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(writer),
        });
        console.Profile.Width = width;
        console.Profile.Capabilities.Unicode = true;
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
