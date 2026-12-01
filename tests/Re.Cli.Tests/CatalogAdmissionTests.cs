using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;
using Respect.CommandLine;
using AbiContext = Re.Abi.IExecutionContext;

namespace Re.Cli.Tests;

public sealed class CatalogAdmissionTests
{
    [Fact]
    public async Task RejectedCommandDoesNotLeaveSynthesizedAncestors()
    {
        var harness = await Fixture(builder => builder.AddCommand<RejectedLeaf, RejectedInput, Output>());

        var catalog = await harness.App.Registry.GetCatalogAsync();
        var captured = await harness.RunAsync("orphan");

        // The rejected descriptor is reported once, at admission, where it becomes an initial
        // diagnostic; the catalog only ever sees contributions that survived that pass.
        harness.App.Options.InitialDiagnostics.Should().Contain(
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        catalog.Diagnostics.Should().NotContain(
            diagnostic => diagnostic.Code == DiagnosticCodes.InvalidDescriptor);
        catalog.TryGetRoot("orphan", out _).Should().BeFalse();
        captured.Exit.Should().Be(2);
        captured.Error.Should().Contain(DiagnosticCodes.UnknownCommand);
    }

    [Fact]
    public async Task ValidSiblingKeepsOnlyItsOwnAncestorChain()
    {
        var harness = await Fixture(builder =>
        {
            builder.AddCommand<RejectedLeaf, RejectedInput, Output>();
            builder.AddCommand<ValidChild, EmptyInput, Output>();
        });

        var catalog = await harness.App.Registry.GetCatalogAsync();
        catalog.TryGetRoot("orphan", out var parent).Should().BeTrue();
        parent!.Children.Select(child => child.Name).Should().Equal("status");
        var captured = await harness.RunAsync("orphan", "status");
        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("valid-child");
    }

    [Fact]
    public async Task RejectedParentCannotBlockOrHandleItsSynthesizedReplacement()
    {
        var harness = await Fixture(builder =>
        {
            builder.AddCommand<RejectedParent, RejectedInput, Output>();
            builder.AddCommand<ValidChild, EmptyInput, Output>();
        });

        var catalog = await harness.App.Registry.GetCatalogAsync();
        catalog.Diagnostics.Should().NotContain(diagnostic => diagnostic.Code == DiagnosticCodes.UnknownParentPath);
        var group = await harness.RunAsync("orphan");
        group.Exit.Should().Be(2);
        group.Error.Should().Contain(DiagnosticCodes.MissingSubcommand);
        group.Written.Should().NotContain("rejected");
        var child = await harness.RunAsync("orphan", "status");
        child.Exit.Should().Be(0);
        child.Written.Should().Contain("valid-child");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task DuplicateIdsKeepTheHandlerOfTheFirstValidContribution(bool rejectFirst, bool rejectSecond)
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (new PluginId("admission.first"), new Plugin(builder =>
            {
                if (rejectFirst)
                    builder.AddCommand<RejectedPing, RejectedInput, Output>();
                else
                    builder.AddCommand<FirstPing, EmptyInput, Output>();
            }), TrustLevel.Trusted),
            (new PluginId("admission.second"), new Plugin(builder =>
            {
                if (rejectSecond)
                    builder.AddCommand<RejectedPing, RejectedInput, Output>();
                else
                    builder.AddCommand<SecondPing, EmptyInput, Output>();
            }), TrustLevel.Trusted));

        var catalog = await harness.App.Registry.GetCatalogAsync();
        catalog.TryGetRoot("ping", out var command).Should().BeTrue();
        command!.SourceId.Should().Be(rejectFirst ? "admission.second" : "admission.first");
        var captured = await harness.RunAsync("ping");
        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain(rejectFirst ? "second-handler" : "first-handler");
        captured.Written.Should().NotContain("rejected");
    }

    [Fact]
    public async Task DuplicateIdMountedElsewhereCannotLeaveAnEmptyGroup()
    {
        var harness = await Fixture(builder =>
        {
            builder.AddCommand<RootPing, EmptyInput, Output>();
            builder.AddCommand<NestedPing, EmptyInput, Output>();
        });

        var catalog = await harness.App.Registry.GetCatalogAsync();
        catalog.Diagnostics.Should().Contain(diagnostic => diagnostic.Code == DiagnosticCodes.DuplicateCommandId);
        catalog.TryGetRoot("orphan", out _).Should().BeFalse();
        var captured = await harness.RunAsync("ping");
        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("root-handler");
    }

    [Fact]
    public async Task SynthesizedGroupDoesNotClaimARealCommandsIdentifier()
    {
        var harness = await Fixture(builder =>
        {
            builder.AddCommand<CacheRoot, EmptyInput, Output>();
            builder.AddCommand<CacheClear, EmptyInput, Output>();
        });

        var catalog = await harness.App.Registry.GetCatalogAsync();
        catalog.Diagnostics.Should().BeEmpty();
        var root = await harness.RunAsync("cache");
        root.Exit.Should().Be(0);
        root.Written.Should().Contain("cache-root");
        var group = await harness.RunAsync("orphan", "cache");
        group.Exit.Should().Be(2);
        group.Error.Should().Contain(DiagnosticCodes.MissingSubcommand);
        var child = await harness.RunAsync("orphan", "cache", "clear");
        child.Exit.Should().Be(0);
        child.Written.Should().Contain("cache-clear");
    }

    private static Task<SurfaceFixture.CliHarness> Fixture(Action<IPluginBuilder> configure) =>
        SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (new PluginId("admission.fixture"), new Plugin(configure), TrustLevel.Trusted));

    private sealed class Plugin(Action<IPluginBuilder> configure) : IPlugin
    {
        public void Configure(IPluginBuilder builder) => configure(builder);
        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;
        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    public sealed record EmptyInput;
    public sealed record RejectedInput([property: Flag("--help")] bool Help);
    public sealed record Output(string Source);

    [Command("admission.orphan.cache.clear")]
    public sealed class RejectedLeaf : ICommand<RejectedInput, Output>
    {
        public Task<Output> HandleAsync(RejectedInput input, AbiContext context, CancellationToken ct) =>
            Task.FromResult(new Output("rejected"));
    }

    [Command("admission.orphan")]
    public sealed class RejectedParent : ICommand<RejectedInput, Output>
    {
        public Task<Output> HandleAsync(RejectedInput input, AbiContext context, CancellationToken ct) =>
            Task.FromResult(new Output("rejected"));
    }

    [Command("admission.orphan.status")]
    public sealed class ValidChild : ICommand<EmptyInput, Output>
    {
        public Task<Output> HandleAsync(EmptyInput input, AbiContext context, CancellationToken ct) =>
            Task.FromResult(new Output("valid-child"));
    }

    [Command("shared.ping")]
    public sealed class FirstPing : ICommand<EmptyInput, Output>
    {
        public Task<Output> HandleAsync(EmptyInput input, AbiContext context, CancellationToken ct) =>
            Task.FromResult(new Output("first-handler"));
    }

    [Command("shared.ping")]
    public sealed class SecondPing : ICommand<EmptyInput, Output>
    {
        public Task<Output> HandleAsync(EmptyInput input, AbiContext context, CancellationToken ct) =>
            Task.FromResult(new Output("second-handler"));
    }

    [Command("shared.ping")]
    public sealed class RejectedPing : ICommand<RejectedInput, Output>
    {
        public Task<Output> HandleAsync(RejectedInput input, AbiContext context, CancellationToken ct) =>
            Task.FromResult(new Output("rejected"));
    }

    [Command("shared.orphan/ping")]
    public sealed class RootPing : ICommand<EmptyInput, Output>
    {
        public Task<Output> HandleAsync(EmptyInput input, AbiContext context, CancellationToken ct) =>
            Task.FromResult(new Output("root-handler"));
    }

    [Command("shared/orphan.ping")]
    public sealed class NestedPing : ICommand<EmptyInput, Output>
    {
        public Task<Output> HandleAsync(EmptyInput input, AbiContext context, CancellationToken ct) =>
            Task.FromResult(new Output("nested-handler"));
    }

    [Command("admission.orphan/cache")]
    public sealed class CacheRoot : ICommand<EmptyInput, Output>
    {
        public Task<Output> HandleAsync(EmptyInput input, AbiContext context, CancellationToken ct) =>
            Task.FromResult(new Output("cache-root"));
    }

    [Command("admission/orphan.cache.clear")]
    public sealed class CacheClear : ICommand<EmptyInput, Output>
    {
        public Task<Output> HandleAsync(EmptyInput input, AbiContext context, CancellationToken ct) =>
            Task.FromResult(new Output("cache-clear"));
    }
}
