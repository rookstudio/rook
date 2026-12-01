using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Host;
using Respect.CommandLine;
using AbiContext = Re.Abi.IExecutionContext;

namespace Re.Cli.Tests;

/// <summary>Locks the surface's admission contract: one module's malformed id or rejected
/// descriptor is a diagnostic for that declaration, the rest of the surface stays live, and a
/// duplicate id is reported by the catalog rather than claimed twice.</summary>
public sealed class SurfaceAdmissionTests
{
    public sealed record EmptyInput;
    public sealed record Output(string Source);
    public sealed record RejectedInput([property: Flag("--help")] bool Help);

    [Command("surface.valid/ping", Summary = "ping")]
    public sealed class ValidPing : ICommand<EmptyInput, Output>
    {
        public Task<Output> HandleAsync(EmptyInput input, AbiContext context, CancellationToken ct) =>
            Task.FromResult(new Output("valid-handler"));
    }

    [Command("surface.rejected", Summary = "declares a reserved option")]
    public sealed class RejectedCommand : ICommand<RejectedInput, Output>
    {
        public Task<Output> HandleAsync(RejectedInput input, AbiContext context, CancellationToken ct) =>
            Task.FromResult(new Output("rejected-handler"));
    }

    [Command("surface.duplicate", Summary = "first duplicate")]
    public sealed class FirstDuplicate : ICommand<EmptyInput, Output>
    {
        public Task<Output> HandleAsync(EmptyInput input, AbiContext context, CancellationToken ct) =>
            Task.FromResult(new Output("first-handler"));
    }

    [Command("surface.duplicate", Summary = "second duplicate")]
    public sealed class SecondDuplicate : ICommand<EmptyInput, Output>
    {
        public Task<Output> HandleAsync(EmptyInput input, AbiContext context, CancellationToken ct) =>
            Task.FromResult(new Output("second-handler"));
    }

    [Fact]
    public async Task MalformedIdDoesNotStopTheValidSibling()
    {
        var (host, output, error) = await BrokenSurfaceAsync();

        var app = ReCliApplication.Create(host, Options(output, error));

        // The malformed id and the rejected descriptor each report once, at admission.
        app.Options.InitialDiagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == DiagnosticCodes.InvalidDescriptor
            && diagnostic.Message.Contains("surface.broken/"));
        app.Options.InitialDiagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == DiagnosticCodes.InvalidDescriptor
            && diagnostic.Message.Contains("reserved"));
        app.Options.InitialDiagnostics.Should().HaveCount(2);

        // The catalog never sees the two rejected declarations, so it has nothing to report twice.
        var catalog = await app.Registry.GetCatalogAsync();
        catalog.Diagnostics.Should().NotContain(
            diagnostic => diagnostic.Code == DiagnosticCodes.InvalidDescriptor);

        var exit = await app.RunAsync(["ping"]);
        exit.Should().Be(0);
        output.ToString().Should().Contain("valid-handler");
    }

    [Fact]
    public async Task SurfaceReturnsOnlyAdmittedCommands()
    {
        var (host, _, _) = await BrokenSurfaceAsync();

        var surface = ReCliApplication.Surface(host);

        surface.Commands.Select(command => command.CommandId.Value).Should().Equal("surface.valid/ping");
        surface.Commands.Should().OnlyContain(command => command.RespectId.Value == "surface.valid.ping");
        surface.Commands[0].Path.Should().Equal("ping");
        surface.Diagnostics.Should().HaveCount(2);
        surface.Diagnostics.Should().OnlyContain(
            diagnostic => diagnostic.Code == DiagnosticCodes.InvalidDescriptor);
    }

    [Fact]
    public async Task DuplicateIdIsLeftToTheCatalogAndOnlyTheFirstHandlerRuns()
    {
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(
            new PluginId("dup.first"), new Plugin(builder => builder.AddCommand<FirstDuplicate, EmptyInput, Output>()),
            TrustLevel.Trusted);
        host.AddPlugin(
            new PluginId("dup.second"), new Plugin(builder => builder.AddCommand<SecondDuplicate, EmptyInput, Output>()),
            TrustLevel.Trusted);
        await host.BuildAsync();

        var output = new StringWriter();
        var error = new StringWriter();
        var app = ReCliApplication.Create(host, Options(output, error));

        // Admission keeps one handler; the duplicate report belongs to the catalog, not here.
        var surface = ReCliApplication.Surface(host);
        surface.Commands.Should().ContainSingle(command => command.CommandId.Value == "surface.duplicate");
        surface.Diagnostics.Should().NotContain(
            diagnostic => diagnostic.Code == DiagnosticCodes.DuplicateCommandId);

        var catalog = await app.Registry.GetCatalogAsync();
        catalog.Diagnostics.Should().Contain(
            diagnostic => diagnostic.Code == DiagnosticCodes.DuplicateCommandId);

        var exit = await app.RunAsync(["duplicate"]);
        exit.Should().Be(0);
        output.ToString().Should().Contain("first-handler");
    }

    [Fact]
    public void DeclarationBuilderRejectsAMalformedIdAtRegistration()
    {
        var act = () => CommandDeclarationBuilder.Build<EmptyInput>(
            new CommandAttribute("surface/"));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*EmptyInput*surface/*");
    }

    /// <summary>A host whose one plugin declares a valid command, a descriptor the engine
    /// rejects, and an id that bypassed the builder's check.</summary>
    private static async Task<(PluginHost Host, StringWriter Output, StringWriter Error)> BrokenSurfaceAsync()
    {
        var plugin = new CapturingPlugin(builder =>
        {
            builder.AddCommand<ValidPing, EmptyInput, Output>();
            builder.AddCommand<RejectedCommand, RejectedInput, Output>();
        });
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(new PluginId("surface.plugin"), plugin, TrustLevel.Trusted);
        await host.BuildAsync();

        // A declaration from a source that did not go through CommandDeclarationBuilder: the id
        // check lives at registration, so only the surface sees this one.
        ((PluginBuilder)plugin.Builder!).Commands[new Re.Abi.CommandId("surface.broken/")] = new CommandRegistration(
            new CommandDeclaration(new Re.Abi.CommandId("surface.broken/"), null, Stability.Stable, []),
            typeof(ValidPing), typeof(EmptyInput), typeof(Output), CompleterConfig: null);

        return (host, new StringWriter(), new StringWriter());
    }

    private static ApplicationOptions Options(StringWriter output, StringWriter error) => new()
    {
        Name = "rl-test",
        StandardOutput = output,
        StandardError = error,
        Terminal = TerminalCapabilities.Plain,
    };

    private sealed class Plugin(Action<IPluginBuilder> configure) : IPlugin
    {
        public void Configure(IPluginBuilder builder) => configure(builder);
        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;
        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class CapturingPlugin(Action<IPluginBuilder> configure) : IPlugin
    {
        public IPluginBuilder? Builder { get; private set; }

        public void Configure(IPluginBuilder builder)
        {
            Builder = builder;
            configure(builder);
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;
        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
