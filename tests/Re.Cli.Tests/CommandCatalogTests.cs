using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Cli.App;
using Re.Contracts.Commands;
using Re.Host;
using Re.Product;
using Re.Testing;

namespace Re.Cli.Tests;

public sealed class CommandCatalogTests
{
    [Fact]
    public async Task OnlyTheAdmittedSurfaceReachesTheCatalog()
    {
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(new PluginId("tests.catalog.first"), new CatalogPlugin(), TrustLevel.Trusted);
        host.AddPlugin(new PluginId("tests.catalog.second"), new CatalogPlugin(), TrustLevel.Trusted);
        await host.BuildAsync();

        var result = await new CommandsCommand(new CommandCatalogSource(host))
            .HandleAsync(new CommandsInput(), new NoContext(), CancellationToken.None);

        var payload = result.Payload.Should().BeOfType<LauncherCommandCatalog>().Subject;

        // Two plugins claim the same valid id and a descriptor Respect rejects; only the first
        // admitted claim is in the payload, and nothing unreachable is advertised.
        var injected = payload.Commands.Where(command => command.Id.StartsWith("tests.catalog", StringComparison.Ordinal)).ToArray();
        injected.Should().ContainSingle().Which.Id.Should().Be("tests.catalog.valid");
        injected[0].Path.Should().Equal("catalog", "valid");
        injected[0].Summary.Should().Be("Valid");
        injected[0].Params.Should().ContainSingle().Which.Name.Should().Be("message");
    }

    private sealed class CatalogPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            builder.AddCommand<ValidCommand, ValidInput, TextOutput>();
            builder.AddCommand<RejectedCommand, RejectedInput, TextOutput>();
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    [Command("tests.catalog.valid", Summary = "Valid")]
    private sealed class ValidCommand : ICommand<ValidInput, TextOutput>
    {
        public Task<TextOutput> HandleAsync(ValidInput input, IExecutionContext context, CancellationToken ct)
            => Task.FromResult(new TextOutput(input.Message));
    }

    private sealed record ValidInput([property: Argument("message")] string Message);

    // A valid ABI id whose Respect command name (consecutive hyphens) fails descriptor
    // validation, so Surface rejects the declaration before it can be routed.
    [Command("tests.catalog.bad--id", Summary = "Rejected")]
    private sealed class RejectedCommand : ICommand<RejectedInput, TextOutput>
    {
        public Task<TextOutput> HandleAsync(RejectedInput input, IExecutionContext context, CancellationToken ct)
            => Task.FromResult(new TextOutput("rejected"));
    }

    private sealed record RejectedInput();

    private sealed record TextOutput(string Text);

    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.cli.tests");
        public Microsoft.Extensions.Logging.ILogger Log { get; } = NullLogger.Instance;
        public IJobs Jobs { get; } = new InMemoryJobs();
        public IPrompt Prompt => throw new NotSupportedException();
        public IServiceProvider Services { get; } = new NoServices();
    }

    private sealed class NoServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
