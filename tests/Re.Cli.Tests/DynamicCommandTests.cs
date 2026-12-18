using FluentAssertions;
using Re.Abi;
using Re.Cli;
using Re.Contracts.Commands;
using Respect.CommandLine;
using AbiContext = Re.Abi.IExecutionContext;

namespace Re.Cli.Tests;

/// <summary>A dynamic source is queried once while the surface is built; its declarations pass the
/// same route and descriptor checks as a plugin's, and its handler renders like a plugin result.</summary>
public sealed class DynamicCommandTests
{
    private const string SourceId = "dyn.test";

    [Fact]
    public async Task SurfaceAdmitsRootAndNestedCommands()
    {
        var host = await SurfaceFixture.BuildHostAsync();
        var source = Source();

        var surface = ReCliApplication.Surface(host, [source]);

        source.ListCalls.Should().Be(1, "the surface reads a source once per build");

        surface.Diagnostics.Should().BeEmpty();
        surface.DynamicCommands.Should().HaveCount(2);
        surface.DynamicCommands.Select(command => command.Declaration.Id.Value)
            .Should().Equal("dyn.test/hello", "dyn.test/tool.cache");
        surface.DynamicCommands[0].Path.Should().Equal("hello");
        surface.DynamicCommands[1].Path.Should().Equal("tool", "cache");
        surface.DynamicCommands.Should().OnlyContain(
            command => command.Contribution.SourceId == SourceId);
    }

    [Fact]
    public async Task HelpSynthesizesTheDynamicParentGroup()
    {
        var (app, output, error) = await AppAsync(Source());

        var captured = await RunAsync(app, output, error, "tool");

        // A bare group is a usage error whose manual lists the real children; the group exists
        // only because a dynamic command mounts under it. Both the diagnostic and the manual are
        // written to the error lane.
        captured.Exit.Should().Be(2);
        captured.Error.Should().Contain("requires a subcommand");
        captured.Error.Should().Contain("cache");
    }

    [Fact]
    public async Task DuplicateRouteIsADiagnosticAndTheFirstClaimWins()
    {
        var source = Source(commands:
        [
            Hello(SourceId + "/hello"),
            Hello(SourceId + "/hello"),
        ]);

        var surface = ReCliApplication.Surface(await SurfaceFixture.BuildHostAsync(), [source]);

        surface.Diagnostics.Should().Contain(
            diagnostic => diagnostic.Code == DiagnosticCodes.DuplicateCommandId);
        surface.DynamicCommands.Should().ContainSingle()
            .Which.Declaration.Id.Value.Should().Be("dyn.test/hello");
    }

    [Fact]
    public async Task DynamicCommandOutsideItsRootIsADiagnostic()
    {
        var source = Source(
            commands: [Hello("other.module/hello")],
            commandRoot: "dyn.test");

        var surface = ReCliApplication.Surface(await SurfaceFixture.BuildHostAsync(), [source]);

        surface.DynamicCommands.Should().BeEmpty();
        surface.Diagnostics.Should().Contain(
            diagnostic => diagnostic.Code == DiagnosticCodes.InvalidDescriptor
                && diagnostic.Message.Contains("outside its command root"));
    }

    [Fact]
    public async Task DynamicCommandCannotTakeAStaticRoute()
    {
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(new PluginId("dyn.static"), new StaticPlugin(), TrustLevel.Trusted);
        await host.BuildAsync();

        var source = Source(commands: [Hello("dyn.static/ping")], commandRoot: "dyn.static");
        var surface = ReCliApplication.Surface(host, [source]);

        surface.Commands.Should().ContainSingle(
            command => command.CommandId.Value == "dyn.static/ping");
        surface.DynamicCommands.Should().BeEmpty("the static claim came first");
        surface.Diagnostics.Should().Contain(
            diagnostic => diagnostic.Code == DiagnosticCodes.DuplicateCommandId);
    }

    [Fact]
    public async Task MachineReadableExecutionWritesTheEnvelope()
    {
        var source = Source();
        var (app, output, error) = await AppAsync(source);

        source.ListCalls.Should().Be(1, "Create builds the dynamic surface once");

        var captured = await RunAsync(app, output, error, "--json", "hello", "hi");

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("\"message\":\"hi\"");
        captured.Written.Should().NotContain("payloadType").And.NotContain("schemaVersion");

        var catalog = await app.Registry.GetCatalogAsync();
        catalog.TryGetRoot("hello", out var hello).Should().BeTrue();
        hello!.Descriptor.PayloadType.Should().Be("DynHello");
        hello.Descriptor.Effects.Should().Be(CommandEffect.FileWrite);
        hello.Descriptor.Options.Should().ContainSingle(option =>
            option.Name == "item" && option.Effects == CommandEffect.FileWrite);
        catalog.TryGetRoot("tool", out var tool).Should().BeTrue();
        tool!.TryGetChild("cache", out var cache).Should().BeTrue();
        cache!.Descriptor.Execution.Should().Be(CommandExecutionMode.ReadOnly);

        var invocation = source.LastInvocation;
        invocation.Should().NotBeNull();
        invocation!.CommandId.Should().Be("dyn.test/hello");
        invocation.MachineReadable.Should().BeTrue();
        invocation.Values["name"].Should().Be("hi");
        // A flag that was not typed is present and false, not absent.
        invocation.Values.Should().ContainKey("verbose").WhoseValue.Should().Be(false);
    }

    [Fact]
    public async Task HumanExecutionFallsBackToTheResultShape()
    {
        var (app, output, error) = await AppAsync(Source());

        var captured = await RunAsync(app, output, error, "hello", "hi");

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("hi");
    }

    [Fact]
    public async Task DynamicCollectionResultRendersAsItemsAndMachineArray()
    {
        var source = Source();
        source.ResultFactory = _ => new[] { new EchoResult("a"), new EchoResult("b") };
        var (app, output, error) = await AppAsync(source);

        var human = await RunAsync(app, output, error, "hello", "x");

        human.Exit.Should().Be(0);
        human.Written.Should().Contain("Message").And.Contain("a").And.Contain("b");
        human.Written.Should().NotContain("[{\"message\"");

        var machine = await RunAsync(app, output, error, "--json", "hello", "x");

        machine.Exit.Should().Be(0);
        using var document = System.Text.Json.JsonDocument.Parse(machine.Written.Trim());
        var data = document.RootElement.GetProperty("data");
        data.ValueKind.Should().Be(System.Text.Json.JsonValueKind.Array);
        data.EnumerateArray().Select(item => item.GetProperty("message").GetString())
            .Should().Equal("a", "b");
    }

    [Fact]
    public async Task CompletionAsksTheSourceByTheHintKey()
    {
        var source = Source();
        var (app, output, error) = await AppAsync(source);

        var captured = await RunAsync(
            app, output, error, "completion", "complete", "rl-test hello --item s");

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("sac");

        var request = source.LastCompletion;
        request.Should().NotBeNull();
        request!.CommandId.Should().Be("dyn.test/hello");
        request.ParameterName.Should().Be("item");
        request.Request.Prefix.Should().Be("s");
    }

    [Fact]
    public void DuplicateSourceCannotReplaceOrRemoveTheRegisteredInstance()
    {
        var registry = new DynamicCommandSourceRegistry();
        var original = Source();
        var duplicate = Source();
        registry.Add(original);
        registry.Add(original);

        var addDuplicate = () => registry.Add(duplicate);
        addDuplicate.Should().Throw<InvalidOperationException>();
        registry.Remove(duplicate).Should().BeFalse();
        registry.Sources.Should().ContainSingle().Which.Should().BeSameAs(original);

        registry.Remove(original).Should().BeTrue();
        registry.Add(duplicate);
        registry.Sources.Should().ContainSingle().Which.Should().BeSameAs(duplicate);
    }

    [Fact]
    public async Task SlowSourceDoesNotBlockTheStaticSurface()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<CommandDeclaration>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new FakeSource { Id = SourceId, CommandRoot = SourceId, Commands = [], Pending = pending.Task };
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(ReCliPlugin.PluginId, new ReCliPlugin(host), TrustLevel.Trusted);
        host.AddPlugin(new PluginId("dyn.static"), new StaticPlugin(), TrustLevel.Trusted);
        await host.BuildAsync();

        try
        {
            var surface = await Task.Run(() => ReCliApplication.Surface(host, [source]))
                .WaitAsync(TimeSpan.FromSeconds(8));
            surface.Diagnostics.Should().Contain(diagnostic => diagnostic.Code == DiagnosticCodes.ProviderFailed);
            surface.Commands.Should().Contain(command => command.CommandId.Value == "dyn.static/ping");
        }
        finally
        {
            pending.TrySetResult([]);
        }
    }

    [Fact]
    public async Task ThrowingSourceIsADiagnosticAndStaticCommandsStillRun()
    {
        var source = Source(listFailure: new InvalidOperationException("source is down"));
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(ReCliPlugin.PluginId, new ReCliPlugin(host), TrustLevel.Trusted);
        host.AddPlugin(new PluginId("dyn.static"), new StaticPlugin(), TrustLevel.Trusted);
        await host.BuildAsync();

        var surface = ReCliApplication.Surface(host, [source]);
        surface.Diagnostics.Should().Contain(
            diagnostic => diagnostic.Code == DiagnosticCodes.ProviderFailed
                && diagnostic.Message.Contains(SourceId));
        surface.Commands.Should().Contain(
            command => command.CommandId.Value == "dyn.static/ping");

        var output = new StringWriter();
        var error = new StringWriter();
        var app = ReCliApplication.Create(
            host, Options(output, error), dynamicSources: [source]);

        var captured = await RunAsync(app, output, error, "ping");
        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("static-pong");
    }

    private static async Task<(CommandLineApplication App, StringWriter Output, StringWriter Error)>
        AppAsync(IDynamicCommandSource source)
    {
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(ReCliPlugin.PluginId, new ReCliPlugin(host), TrustLevel.Trusted);
        await host.BuildAsync();

        var output = new StringWriter();
        var error = new StringWriter();
        var app = ReCliApplication.Create(host, Options(output, error), dynamicSources: [source]);
        return (app, output, error);
    }

    private static async Task<SurfaceFixture.Captured> RunAsync(
        CommandLineApplication app, StringWriter output, StringWriter error, params string[] args)
    {
        output.GetStringBuilder().Clear();
        error.GetStringBuilder().Clear();

        var previous = Spectre.Console.AnsiConsole.Console;
        Spectre.Console.AnsiConsole.Console = Spectre.Console.AnsiConsole.Create(
            new Spectre.Console.AnsiConsoleSettings
            {
                Out = new Spectre.Console.AnsiConsoleOutput(output),
            });
        try
        {
            var exit = await app.RunAsync(args);
            return new SurfaceFixture.Captured(output.ToString(), exit, error.ToString());
        }
        finally
        {
            Spectre.Console.AnsiConsole.Console = previous;
        }
    }

    private static ApplicationOptions Options(StringWriter output, StringWriter error) => new()
    {
        Name = "rl-test",
        StandardOutput = output,
        StandardError = error,
        Terminal = TerminalCapabilities.Plain,
    };

    private static FakeSource Source(
        IReadOnlyList<CommandDeclaration>? commands = null,
        Exception? listFailure = null,
        string? commandRoot = null) => new()
        {
            Id = SourceId,
            CommandRoot = commandRoot ?? SourceId,
            Commands = commands ?? new CommandDeclaration[] { Hello("dyn.test/hello"), ToolCache() },
            ListFailure = listFailure,
        };

    private static CommandDeclaration Hello(string id) => new(
        new Re.Abi.CommandId(id),
        Summary: "Say hello",
        Stability: Stability.Stable,
        Params:
        [
            new ParamDeclaration(
                "name", ParamKind.Argument, WireType.String, Required: true, Position: 0,
                LongName: null, ShortName: null, Help: null, CompleterTypeName: null,
                Dependencies: null, IdTypeName: null),
            new ParamDeclaration(
                "item", ParamKind.Option, WireType.String, Required: false, Position: null,
                LongName: "--item", ShortName: null, Help: null,
                CompleterTypeName: "dyn.items", Dependencies: null, IdTypeName: null,
                Effect: ParamEffect.Write),
            new ParamDeclaration(
                "verbose", ParamKind.Flag, WireType.Boolean, Required: false, Position: null,
                LongName: "--verbose", ShortName: null, Help: null, CompleterTypeName: null,
                Dependencies: null, IdTypeName: null),
        ],
        PayloadType: "DynHello");

    private static CommandDeclaration ToolCache() => new(
        new Re.Abi.CommandId("dyn.test/tool.cache"),
        Summary: "Clear the tool cache",
        Stability: Stability.Stable,
        Params: [],
        Execution: CommandExecution.ReadOnly);

    public sealed record EchoResult(string Message);

    private sealed class FakeSource : IDynamicCommandSource
    {
        public required string Id { get; init; }
        public required string CommandRoot { get; init; }
        public required IReadOnlyList<CommandDeclaration> Commands { get; init; }
        public Exception? ListFailure { get; init; }
        public Task<IReadOnlyList<CommandDeclaration>>? Pending { get; init; }
        public Func<DynamicCommandInvocation, object?>? ResultFactory { get; set; }

        public DynamicCommandInvocation? LastInvocation { get; private set; }
        public DynamicCompletionRequest? LastCompletion { get; private set; }
        public int ListCalls { get; private set; }

        public ValueTask<IReadOnlyList<CommandDeclaration>> GetCommandsAsync(
            CancellationToken ct = default)
        {
            ListCalls++;
            if (ListFailure is not null)
                throw ListFailure;

            return Pending is { } pending ? new ValueTask<IReadOnlyList<CommandDeclaration>>(pending)
                : ValueTask.FromResult(Commands);
        }

        public ValueTask<object?> ExecuteAsync(
            DynamicCommandInvocation invocation, CancellationToken ct = default)
        {
            LastInvocation = invocation;
            if (ResultFactory is not null)
                return ValueTask.FromResult(ResultFactory(invocation));
            return ValueTask.FromResult<object?>(new EchoResult(
                invocation.Values.TryGetValue("name", out var name) && name is string text
                    ? text
                    : "cached"));
        }

        public ValueTask<IReadOnlyList<CompletionCandidate>> CompleteAsync(
            DynamicCompletionRequest request, CancellationToken ct = default)
        {
            LastCompletion = request;
            return ValueTask.FromResult<IReadOnlyList<CompletionCandidate>>(
                [new CompletionCandidate("sac", "a candidate")]);
        }
    }

    public sealed record EmptyInput;
    public sealed record StaticOutput(string Value);

    [Command("dyn.static/ping", Summary = "ping")]
    public sealed class StaticPing : ICommand<EmptyInput, StaticOutput>
    {
        public Task<StaticOutput> HandleAsync(
            EmptyInput input, AbiContext context, CancellationToken ct) =>
            Task.FromResult(new StaticOutput("static-pong"));
    }

    private sealed class StaticPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.AddCommand<StaticPing, EmptyInput, StaticOutput>();

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
