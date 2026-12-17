using Re.LauncherHost;
using System.Text.RegularExpressions;
using FluentAssertions;
using Re.Cli;
using Re.Cli.App;
using Respect.CommandLine;
using Spectre.Console;

namespace Re.Cli.Tests;

public sealed class LauncherHomeBrandTests
{
    [Theory]
    [InlineData(88, true, true, true, 14)]
    [InlineData(60, true, true, true, 14)]
    [InlineData(44, true, true, true, 0)]
    [InlineData(88, false, true, true, 0)]
    [InlineData(88, true, false, true, 0)]
    [InlineData(88, true, true, false, 0)]
    public void ArtworkUsesOnlySpareColumnsAndNeverCarriesEssentialInformation(
        int width, bool interactive, bool unicode, bool color, int mark)
    {
        var output = Home(width, interactive, unicode, color, [], []);
        var text = WithoutStyles(output);
        text.IndexOf("Rook Launcher", StringComparison.Ordinal).Should().Be(mark == 0 ? 0 : mark + 3);
        text.Should().Contain("2.7.1").And.Contain("No game shortcuts").And.Contain("3 loaded").And.Contain("rl --help");
        if (!color && width >= 80)
            text.Should().StartWith("Rook Launcher  " + Version);
        else if (color)
            text.Should().NotContain("module contract");
        text.Any(IsPixel).Should().Be(mark != 0);
        text.Split('\n').Should().OnlyContain(line => line.GetCellWidth() <= width);
        if (!color)
            output.Should().NotContain("\u001b");
    }

    [Fact]
    public void TheMarkUsesForegroundOnlyAndEndsBeforeTheMenu()
    {
        var output = Home(80, true, true, true, [], []);
        output.Should().Contain("38;2;255;106;0").And.NotContain("48;2;").And.NotContain("48;5;");
        var lines = WithoutStyles(output).Split('\n');
        lines.Count(line => line.Any(IsPixel)).Should().Be(6);
        lines.Skip(6).Should().OnlyContain(line => !line.Any(IsPixel));
    }

    [Fact]
    public async Task ALongGameRouteBorrowsTheArtworkColumnRatherThanSplittingTheCommand()
    {
        var name = "external-" + new string('x', 46);
        var roots = await Games(name);
        var text = WithoutStyles(Home(80, true, true, true, roots, [name]));
        text.Should().Contain("1 game shortcut").And.Contain($"rl {name} status");
        text.Any(IsPixel).Should().BeFalse();
    }

    [Fact]
    public async Task GameShelfPairsRealRoutesButKeepsOneRoutePerLineInAPipe()
    {
        string[] games = ["birch", "cedar", "elm"];
        var roots = await Games(games);
        var rich = WithoutStyles(Home(95, true, true, true, roots, games));
        rich.Split('\n').Should().Contain(line => line.Contains("rl birch status") && line.Contains("rl cedar status"));
        rich.Should().Contain("rl elm status").And.Contain("3 game shortcuts");
        var plain = Home(95, false, true, false, roots, games);
        foreach (var game in games)
            plain.Split('\n').Should().Contain(line => line.Trim() == $"rl {game} status");
    }

    private static async Task<CatalogCommand[]> Games(params string[] names)
    {
        var registry = new CommandRegistry();
        foreach (var name in names)
        {
            registry.Register(new CommandContribution { SourceId = "fixture", Descriptor = new() { Name = name, Id = new(name) } });
            registry.Register(new CommandContribution { SourceId = "fixture", ParentPath = [name],
                Descriptor = new() { Name = "status", Id = new(name + ".status") } });
        }
        return [.. (await registry.GetCatalogAsync()).Roots];
    }

    private const string Version = "2.7.1 (module contract 3; contracts 3.0.0)";

    private static string Home(int width, bool interactive, bool unicode, bool color, CatalogCommand[] roots, string[] games)
    {
        using var writer = new StringWriter { NewLine = "\n" };
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(writer), Ansi = color ? AnsiSupport.Yes : AnsiSupport.No,
            ColorSystem = color ? ColorSystemSupport.TrueColor : ColorSystemSupport.NoColors,
        });
        console.Profile.Width = width;
        console.Profile.Capabilities.Unicode = unicode;
        LauncherGuide.Home(console, interactive, Version, 3, roots, games.ToHashSet(StringComparer.Ordinal));
        return writer.ToString();
    }

    private static bool IsPixel(char c) => c is '█' or '▀' or '▄';
    private static string WithoutStyles(string value) => Regex.Replace(value, @"\x1b\[[\d;:]*m", "");
}
