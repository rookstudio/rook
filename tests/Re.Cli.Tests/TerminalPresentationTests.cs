using Re.LauncherHost;
using FluentAssertions;
using Re.Cli;
using Re.Cli.App;
using Re.Product;
using Re.Vocab.Core;
using Respect.CommandLine;
using Spectre.Console;

namespace Re.Cli.Tests;

public sealed class TerminalPresentationTests
{
    [Theory]
    [InlineData(28)]
    [InlineData(42)]
    [InlineData(100)]
    public async Task HomeOffersOnlyAnAdmittedNextActionAndFitsTheTerminal(int width)
    {
        using var writer = new StringWriter();
        var games = new HashSet<string> { "private-game", "a-long-extension-name" };
        var app = new CommandLineApplication(new CommandRegistry(), new ApplicationOptions
        {
            Name = "rl", StandardOutput = writer, Terminal = TerminalCapabilities.Plain with { Width = width },
            Help = HelpOptions.Default with { Renderer = LauncherGuide.CreateRenderer(games) },
        });
        void Add(string name, string[] parent, CommandVisibility visibility = CommandVisibility.Normal) =>
            app.Registry.Register(new CommandContribution
            {
                SourceId = "fixture",
                ParentPath = [.. parent],
                Descriptor = new CommandDescriptor
                {
                    Id = new CommandId("fixture." + string.Join('.', parent.Append(name))),
                    Name = name, Summary = "Inspect [local] settings", Visibility = visibility,
                },
            });
        Add("status", []);
        Add("module", []);
        Add("private-game", [], CommandVisibility.Hidden);
        async Task<string> Home()
        {
            writer.GetStringBuilder().Clear();
            (await app.RunAsync([])).Should().Be(0);
            var text = writer.ToString();
            text.Split('\n').Should().OnlyContain(line => line.GetCellWidth() <= width && !line.EndsWith(" "));
            text.Should().NotContain("\u001b").And.NotContain("private-game").And.NotContain("████");
            return text;
        }

        (await Home()).Should().Contain("rl status").And.NotContain("rl module install");
        Add("install", ["module"]);
        (await Home()).Should().Contain("rl module install <package>");
        Add("registry", ["module"]);
        Add("list", ["module", "registry"], CommandVisibility.Hidden);
        (await Home()).Should().Contain("rl module install <package>").And.NotContain("rl module registry list");
        Add("a-long-extension-name", []);
        (await Home()).Should().Contain("1 game shortcut").And.Contain("rl a-long-extension-name")
            .And.Contain("[local]").And.NotContain("rl module install");
    }

    [Theory]
    [InlineData(100, true, true)]
    [InlineData(40, true, false)]
    [InlineData(100, false, true)]
    public void ModulePageKeepsArtOnlyWhenItCanBeRead(int width, bool color, bool showsArt)
    {
        using var writer = new StringWriter();
        var console = ConsoleFor(writer, width, color);
        var view = new FetchView("Profile [A]", [new FetchSection("Library", [
            new FetchFact(FetchIcon.Warning, "Build", "[pending]", Emphasis.Warning),
        ])]) { Art = new FetchArt([new FetchArtLine("<emblem>", "#3a8")]), Next = "rl demo setup" };
        FetchPageRenderer.Render(console, view);
        var output = writer.ToString();
        output.Should().Contain("Profile [A]").And.Contain("Build").And.Contain("[pending]").And.Contain("rl demo setup");
        output.Contains("<emblem>", StringComparison.Ordinal).Should().Be(showsArt);
        output.Should().NotContain("\u001b[?1049");
        if (!color)
            output.Should().NotContain("\u001b");
    }

    [Fact]
    public void PlainCardsKeepTheCaptionAndTheCommandRatherThanColourlessPixels()
    {
        using var writer = new StringWriter();
        var console = ConsoleFor(writer, 31, false);
        var view = new PresentationView([new CardsSection([new PresentedCard("Profile [A]",
            new ImageRef(ImageRole.Avatar, string.Empty) { FallbackSeed = "avatar", Caption = "Portrait" },
            [PresentedField.Of("Next", "rl demo select long-profile"), PresentedField.Of("State", "ready")])])]);
        RichViewRenderer.Render(console, view);
        var output = writer.ToString();
        output.Should().Contain("Portrait").And.Contain("Profile [A]").And.Contain("rl demo select long-profile")
            .And.NotContain("▀").And.NotContain("\u001b");
        output.IndexOf("State", StringComparison.Ordinal).Should().BeLessThan(output.IndexOf("Next", StringComparison.Ordinal));
        output.Split('\n').Should().OnlyContain(line => line.GetCellWidth() <= 31);
    }

    [Fact]
    public async Task RenderingUsesTheRunsWriterAndNeverChangesTheAmbientTerminal()
    {
        var fixture = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), Re.Abi.TrustLevel.Trusted));
        using var output = new StringWriter();
        using var sentinel = new StringWriter();
        var app = ReCliApplication.Create(fixture.Host, new ApplicationOptions
        {
            Name = "rl", StandardOutput = output, Terminal = TerminalCapabilities.Plain with { Width = 32 },
        });
        var previous = AnsiConsole.Console;
        var ambient = ConsoleFor(sentinel, 120, true);
        AnsiConsole.Console = ambient;
        try
        {
            (await app.RunAsync(["--no-color", "echo", "[first]"])).Should().Be(0);
            output.ToString().Should().Contain("[first]").And.NotContain("\u001b");
            output.GetStringBuilder().Clear();
            (await app.RunAsync(["echo", "[second]"])).Should().Be(0);
            output.ToString().Should().Contain("[second]").And.NotContain("[first]");
            sentinel.ToString().Should().BeEmpty();
            ambient.Profile.Width.Should().Be(120);
            ambient.Profile.Capabilities.ColorSystem.Should().Be(ColorSystem.TrueColor);
        }
        finally
        {
            AnsiConsole.Console = previous;
        }
    }

    private static IAnsiConsole ConsoleFor(TextWriter writer, int width, bool color)
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(writer), Ansi = color ? AnsiSupport.Yes : AnsiSupport.No,
            ColorSystem = color ? ColorSystemSupport.TrueColor : ColorSystemSupport.NoColors,
        });
        console.Profile.Width = width;
        console.Profile.Capabilities.Unicode = true;
        return console;
    }
}
