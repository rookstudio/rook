using FluentAssertions;
using Re.Abi;
using Xunit;
using Re.Testing;

namespace Re.Host.Tests;

public sealed class TestHostConformanceTests
{
    private static readonly ExtensionPointId Point = new("fixture/point");
    private static readonly PluginId Owner = new("fixture.owner");
    private static readonly PluginId Other = new("fixture.other");

    [Theory]
    [InlineData(false, Ordering.DeclarationOrder)]
    [InlineData(true, Ordering.DeclarationOrder)]
    [InlineData(false, Ordering.Priority)]
    [InlineData(true, Ordering.Priority)]
    public async Task StaticContributionsKeepDeclarationOrderForTies(bool stub, Ordering ordering)
    {
        var plugin = new Fixture(builder =>
        {
            builder.DefineExtensionPoint<int>(Point, new ExtensionPointPolicy(Ordering: ordering, Wire: WireMode.InProcessOnly));
            for (var index = 0; index < 32; index++)
                builder.Contribute(Point, index, new ContributionMeta(Priority: 3));
        });

        var view = await BuildAsync(stub, plugin, new Fixture());
        view.Values().Should().Equal(Enumerable.Range(0, 32));
        await view.Stop();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DynamicContributionsRespectTypeAndTrust(bool stub)
    {
        var owner = new Fixture(
            builder => builder.DefineExtensionPoint<int>(Point,
                new ExtensionPointPolicy(MinimumTrust: TrustLevel.Trusted, Wire: WireMode.InProcessOnly)),
            context => context.Contribute(Point, "wrong type"));
        var other = new Fixture(activate: context => context.Contribute(Point, 42));
        var view = await BuildAsync(stub, owner, other);

        view.Values().Should().BeEmpty();
        owner.Diagnostics.Should().Contain(status => status.Verdict == ContributionVerdict.Misconfigured);
        other.Diagnostics.Should().Contain(status => status.Verdict == ContributionVerdict.DeniedByTrust);
        await view.Stop();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TeardownWithdrawsContributionsEvenIfAPluginThrows(bool stub)
    {
        var owner = new Fixture(
            builder => builder.DefineExtensionPoint<int>(Point, new ExtensionPointPolicy(Wire: WireMode.InProcessOnly)),
            context => context.Contribute(Point, 1), stop: () => throw new InvalidOperationException("fixture"));
        var other = new Fixture(activate: context => context.Contribute(Point, 2));
        var view = await BuildAsync(stub, owner, other);
        view.Values().Should().BeEquivalentTo(new[] { 1, 2 });

        await view.Stop();

        owner.Lifetime.IsCancellationRequested.Should().BeTrue();
        other.Lifetime.IsCancellationRequested.Should().BeTrue();
        other.Stopped.Should().BeTrue();
        view.Values().Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequiredImportFailureWithdrawsExportsBeforeAnyDependentActivates(bool stub)
    {
        var owner = new Fixture(builder =>
        {
            builder.Import<IDisposable>(ImportPolicy.Required);
            builder.Export<IFormatProvider>(_ => System.Globalization.CultureInfo.InvariantCulture);
        });
        var other = new Fixture(builder => builder.Import<IFormatProvider>(ImportPolicy.Required));
        var view = await BuildAsync(stub, owner, other);

        view.State(Owner).Should().Be(PluginState.Failed);
        view.State(Other).Should().Be(PluginState.Failed);
        await view.Stop();
    }

    private static async Task<View> BuildAsync(bool stub, Fixture owner, Fixture other)
    {
        if (stub)
        {
            var testHost = await TestHost.CreateBuilder()
                .AddPlugin(Owner, owner, TrustLevel.Trusted)
                .AddPlugin(Other, other, TrustLevel.Unsigned).BuildAsync();
            return new View(() => testHost.ExtensionPoint<int>(Point).Contributions.Select(c => c.Value),
                testHost.State, () => testHost.DeactivateAsync());
        }

        var host = new PluginHost(new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        host.AddPlugin(Owner, owner, TrustLevel.Trusted);
        host.AddPlugin(Other, other, TrustLevel.Unsigned);
        await host.BuildAsync();
        return new View(() => host.ExtensionPoint<int>(Point).Contributions.Select(c => c.Value),
            host.State, () => host.DeactivateAsync());
    }

    private sealed record View(Func<IEnumerable<int>> Values,
        Func<PluginId, PluginState> State, Func<Task> Stop);

    private sealed class Fixture(Action<IPluginBuilder>? configure = null,
        Action<IActivationContext>? activate = null, Action? stop = null) : IPlugin
    {
        internal CancellationToken Lifetime { get; private set; }
        internal bool Stopped { get; private set; }
        internal IReadOnlyList<ContributionStatus> Diagnostics { get; private set; } = [];

        public void Configure(IPluginBuilder builder) => configure?.Invoke(builder);

        public Task ActivateAsync(IActivationContext context, CancellationToken cancellationToken)
        {
            Lifetime = context.Lifetime;
            activate?.Invoke(context);
            Diagnostics = context.Diagnostics.ToArray();
            return Task.CompletedTask;
        }

        public Task DeactivateAsync(CancellationToken cancellationToken)
        {
            Stopped = true;
            stop?.Invoke();
            return Task.CompletedTask;
        }
    }
}
