using System.Text.Json;
using FluentAssertions;
using Respect.CommandLine;
using Spectre.Console;

namespace Re.Cli.Tests;

public sealed class CommandManualTests
{
    [Theory]
    [InlineData(28)]
    [InlineData(44)]
    [InlineData(96)]
    public async Task DirectorySeparatesActionsFromDeeperMenusAndOnlyNamesVisibleRoutes(int width)
    {
        using var output = new StringWriter();
        var app = Catalog(output, width);
        (await CommandManual.RunAsync(app, ["--no-color", "shelf", "-h"])).Should().Be(0);
        var text = output.ToString();
        text.Should().Contain("Commands").And.Contain("rl shelf get <ID>").And.Contain("Explore")
            .And.Contain("rl shelf profiles --help").And.Contain("list").And.NotContain("private")
            .And.NotContain("Profiles subcommands").And.NotContain("\u001b");
        text.Split('\n').Should().OnlyContain(line => line.GetCellWidth() <= width && !line.EndsWith(" "));
    }

    [Fact]
    public async Task LongDescriptionsCannotStealCellsFromACopyableInvocation()
    {
        using var output = new StringWriter();
        var app = Catalog(output, 72);
        void Add(string[] path, CommandDescriptor descriptor) => app.Registry.Register(new CommandContribution
            { SourceId = "fixture", ParentPath = [.. path], Descriptor = descriptor });
        Add([], new() { Id = new("extension"), Name = "extension" });
        Add(["extension"], new() { Id = new("p"), Name = "profiles" });
        Add(["extension", "profiles"], new() { Id = new("use"), Name = "use", Arguments = [new() { Name = "instance" }],
            Summary = "Select the default instance for this installed extension" });
        (await CommandManual.RunAsync(app, ["extension", "profiles", "--help"])).Should().Be(0);
        output.ToString().Should().Contain("rl extension profiles use <INSTANCE>");
        output.ToString().Split('\n').Should().OnlyContain(line => line.GetCellWidth() <= 72);
    }

    [Fact]
    public async Task LeafKeepsExamplesBeforeOptionsAndDoesNotDropAnnotationsOrBracketedLiterals()
    {
        using var output = new StringWriter();
        var app = Catalog(output, 80);
        (await CommandManual.RunAsync(app, ["--help", "shelf", "get"])).Should().Be(0);
        var text = output.ToString();
        text.Should().StartWith("rl shelf get").And.Contain("<ID>").And.Contain("-d, --detail")
            .And.Contain("Look up [local] data.").And.Contain("rl shelf get main");
        text.IndexOf("Examples", StringComparison.Ordinal).Should().BeLessThan(text.IndexOf("Global options", StringComparison.Ordinal));

        output.GetStringBuilder().Clear();
        (await CommandManual.RunAsync(app, ["shelf", "get", "--help", "--json"])).Should().Be(0);
        using var document = JsonDocument.Parse(output.ToString());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("path").EnumerateArray().Select(p => p.GetString()).Should().Equal("rl", "shelf", "get");
        foreach (var option in data.GetProperty("globalOptions").EnumerateArray())
            text.Should().Contain("--" + option.GetProperty("name").GetString());
    }

    [Fact]
    public async Task AnOptionOwnedByTheCommandAndALiteralAfterTheTerminatorAreNotHelp()
    {
        var fixture = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), Re.Abi.TrustLevel.Trusted));
        (await CommandManual.RunAsync(fixture.App, ["echo", "--", "--help"])).Should().Be(0);
        fixture.Output.ToString().Should().Contain("Message").And.Contain("--help").And.NotContain("Global options");

        using var output = new StringWriter();
        var app = Catalog(output, 80);
        app.Registry.Register(new CommandContribution { SourceId = "fixture", Descriptor = new CommandDescriptor
        {
            Id = new CommandId("local"), Name = "local", Options = [new() { Name = "history", Short = 'h' }],
        } });
        app.Handlers.Add(new CommandId("local"), context => { context.Output.WriteLine("local handler"); return 0; });
        (await CommandManual.RunAsync(app, ["local", "-h"])).Should().Be(0);
        output.ToString().Should().Be("local handler\n");
    }

    [Fact]
    public async Task BareGroupUsesTheSameNavigationOnStderrAndKeepsTheJsonDiagnostic()
    {
        var fixture = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), Re.Abi.TrustLevel.Trusted));
        var result = await fixture.RunAsync("tool");
        result.Exit.Should().Be(2);
        result.Written.Should().BeEmpty();
        result.Error.Should().Contain("RCL1013").And.Contain("Explore").And.Contain("rl-test tool cache --help");
        var wire = await fixture.RunAsync("--json", "tool");
        wire.Exit.Should().Be(2);
        wire.Error.Should().BeEmpty();
        using var document = JsonDocument.Parse(wire.Written);
        document.RootElement.GetProperty("diagnostics")[0].GetProperty("code").GetString().Should().Be("RCL1013");
        wire.Written.Should().NotContain("Explore");
    }

    [Fact]
    public async Task ACatalogWarningStillRendersTheCustomManual()
    {
        using var output = new StringWriter();
        var app = Catalog(output, 80);
        // Same root name under two sources: a catalog warning, not a failed admission.
        app.Registry.Register(new CommandContribution
            { SourceId = "other", Descriptor = new() { Id = new("shelf-shadow"), Name = "shelf", Summary = "Shadowed shelf" } });

        (await CommandManual.RunAsync(app, ["--no-color", "shelf", "-h"])).Should().Be(0);
        var text = output.ToString();
        text.Should().Contain("Explore").And.Contain("rl shelf get <ID>").And.NotContain("USAGE");
    }

    [Fact]
    public async Task ADeprecationWarningStillRendersTheCustomManual()
    {
        using var output = new StringWriter();
        var app = Catalog(output, 80);
        app.Registry.Register(new CommandContribution
        {
            SourceId = "fixture",
            Descriptor = new()
            {
                Id = new("legacy"), Name = "legacy", Summary = "Old route",
                Visibility = CommandVisibility.Deprecated, DeprecationMessage = "Use shelf instead.",
            },
        });

        (await CommandManual.RunAsync(app, ["legacy", "-h"])).Should().Be(0);
        var text = output.ToString();
        text.Should().Contain("Usage").And.Contain("rl legacy").And.NotContain("USAGE");
    }

    [Fact]
    public async Task AnInitialWarningDoesNotReplaceTheCustomManual()
    {
        using var output = new StringWriter();
        var app = Catalog(output, 80, initialDiagnostics: Diagnostic.Warning("RCL2001", "a plugin declared a dubious name"));

        (await CommandManual.RunAsync(app, ["--no-color", "shelf", "-h"])).Should().Be(0);
        var text = output.ToString();
        text.Should().Contain("Explore").And.Contain("rl shelf get <ID>").And.NotContain("USAGE");
    }

    [Fact]
    public async Task ACatalogErrorFallsBackToTheFrameworkHelp()
    {
        using var output = new StringWriter();
        var app = Catalog(output, 80, ConflictPolicy.Fail);
        app.Registry.Register(new CommandContribution
            { SourceId = "other", Descriptor = new() { Id = new("shelf-shadow"), Name = "shelf", Summary = "Shadowed shelf" } });

        (await CommandManual.RunAsync(app, ["--no-color", "shelf", "-h"])).Should().Be(0);
        output.ToString().Should().Contain("USAGE").And.NotContain("Explore");
    }

    [Fact]
    public async Task RequiredInputsAreVisibleInTheRootDirectoryAndLeadTheOptionList()
    {
        using var output = new StringWriter();
        var app = Catalog(output, 80);
        app.Registry.Register(new CommandContribution { SourceId = "fixture", Descriptor = new()
        {
            Name = "inspect", Id = new("inspect"), Arguments = [new() { Name = "item" }],
            Options = [new() { Name = "verbose" }, new() { Name = "source", Arity = Arity.ExactlyOne, ValueName = "PATH", Required = true }],
        } });
        (await App.LauncherGuide.ShowAsync(app, ["--help"], new HashSet<string>())).Should().Be(0);
        output.ToString().Should().Contain("rl inspect --source=<PATH> <ITEM>").And.NotContain("--verbose");
        output.GetStringBuilder().Clear();
        (await CommandManual.RunAsync(app, ["inspect", "--help"])).Should().Be(0);
        var text = output.ToString();
        text.Should().Contain("Required options").And.Contain("Other options").And.Contain("--verbose");
        text.IndexOf("Required options", StringComparison.Ordinal).Should().BeLessThan(text.IndexOf("--verbose", StringComparison.Ordinal));
    }

    private static CommandLineApplication Catalog(
        TextWriter writer, int width,
        ConflictPolicy policy = ConflictPolicy.PriorityThenQualify,
        params Diagnostic[] initialDiagnostics)
    {
        var app = new CommandLineApplication(
            new CommandRegistry(new CommandRegistryOptions { ConflictPolicy = policy }),
            new ApplicationOptions
            {
                Name = "rl", Terminal = TerminalCapabilities.Plain with { Width = width }, Help = HelpOptions.Compact,
                StandardOutput = writer, StandardError = TextWriter.Null,
                InitialDiagnostics = [.. initialDiagnostics],
            });
        void Add(string[] parents, CommandDescriptor value) => app.Registry.Register(new CommandContribution
            { SourceId = "fixture", ParentPath = [.. parents], Descriptor = value });
        Add([], new() { Id = new("shelf"), Name = "shelf", Summary = "Manage the library" });
        Add(["shelf"], new() { Id = new("get"), Name = "get", Summary = "Show one item", Description = "Look up [local] data.",
            Arguments = [new() { Name = "id" }], Options = [new() { Name = "detail", Short = 'd' }],
            Examples = [new() { CommandLine = "rl shelf get main", Description = "Inspect main" }] });
        Add(["shelf"], new() { Id = new("profiles"), Name = "profiles", Summary = "Profiles subcommands" });
        Add(["shelf", "profiles"], new() { Id = new("list"), Name = "list" });
        Add(["shelf", "profiles"], new() { Id = new("private"), Name = "private", Visibility = CommandVisibility.Hidden });
        return app;
    }
}
