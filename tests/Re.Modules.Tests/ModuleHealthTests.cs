using FluentAssertions;
using Re.Abi;
using Re.Host;
using Re.Module.Sdk;
using Re.Testing;

namespace Re.Modules.Tests;

public sealed class ModuleHealthTests
{
    [Fact]
    public void LoadErrorsAreAttributedToTheManifestAndHealthyModulesStayLoaded()
    {
        var set = new LauncherModuleSet();
        set.Modules.Add(new LoadedModule(new FakeModule("healthy"), []));
        set.Errors.Add("Module 'broken' assembly 'Broken.dll' is missing.");
        set.Errors.Add("Module trust is pinned but RL_MODULE_TRUST_KEY is not set.");
        var health = new ModuleHealthRegistry();

        health.Observe(set);

        var snapshot = health.Snapshot();
        snapshot.Should().Contain(entry => entry.ModuleId == "healthy" && entry.State == "loaded");
        snapshot.Should().Contain(entry => entry.ModuleId == "broken"
            && entry.State == "failed"
            && entry.Errors.Single().Contains("Broken.dll", StringComparison.Ordinal));
        snapshot.Should().Contain(entry => entry.ModuleId.Length == 0
            && entry.Errors.Single().Contains("trust", StringComparison.Ordinal));
    }

    [Fact]
    public void ALoadedModuleThatLostAContributionIsDegraded()
    {
        var set = new LauncherModuleSet();
        set.Modules.Add(new LoadedModule(new FakeModule("loaded"), []));
        set.Errors.Add("Module 'loaded' game status 'eco:x' is declared twice; the later declaration is ignored.");
        var health = new ModuleHealthRegistry();

        health.Observe(set);

        health.Snapshot().Should().Contain(entry => entry.ModuleId == "loaded"
            && entry.State == "degraded"
            && entry.Errors.Count == 1);
    }

    [Fact]
    public async Task APluginFailureMapsToTheFirstModuleThatDeclaredIt()
    {
        var pluginId = new PluginId("re.game");
        var host = new PluginHost(
            new InMemoryStore(),
            new InMemoryEvents(),
            new InMemoryJobs(),
            new InMemorySecretVault());
        host.AddPlugin(pluginId, new FailingPlugin(), TrustLevel.Trusted);
        await host.BuildAsync();

        var set = new LauncherModuleSet();
        set.Modules.Add(new LoadedModule(new FakeModule("first"), [(pluginId, new FailingPlugin())]));
        set.Modules.Add(new LoadedModule(new FakeModule("second"), [(pluginId, new FailingPlugin())]));
        var health = new ModuleHealthRegistry();

        health.Observe(set);
        health.ObserveHost(host, set);

        health.Snapshot().Should().Contain(entry => entry.ModuleId == "first"
            && entry.State == "failed"
            && entry.Plugins["re.game"] == "failed");
        health.Snapshot().Should().Contain(entry => entry.ModuleId == "second"
            && entry.State == "loaded");
    }

    [Fact]
    public void APluginTheHostRefusedIsNotReportedAsResolved()
    {
        var pluginId = new PluginId("re.duplicate");
        var set = new LauncherModuleSet();
        set.Modules.Add(new LoadedModule(new FakeModule("owner"), [(pluginId, new FailingPlugin())]));
        var health = new ModuleHealthRegistry();
        health.Observe(set);

        health.RecordPluginRejection(set, pluginId, "already registered");

        var entry = health.Snapshot().Single();
        entry.State.Should().Be("degraded");
        entry.Plugins[pluginId.Value].Should().Be("rejected");
        entry.Errors.Single().Should().Contain("already registered");
    }

    [Fact]
    public async Task ARefusedPointVerdictMapsToTheContributingModule()
    {
        var ownerId = new PluginId("test.point-owner");
        var contributorId = new PluginId("test.point-contributor");
        var point = new ExtensionPointId("test/signed-point");
        var host = new PluginHost(
            new InMemoryStore(),
            new InMemoryEvents(),
            new InMemoryJobs(),
            new InMemorySecretVault());
        host.AddPlugin(ownerId, new PointOwner(point), TrustLevel.Trusted);
        host.AddPlugin(contributorId, new PointContributor(point), TrustLevel.Unsigned);
        await host.BuildAsync();

        var set = new LauncherModuleSet();
        set.Modules.Add(new LoadedModule(new FakeModule("owner"), [(ownerId, new PointOwner(point))]));
        set.Modules.Add(new LoadedModule(
            new FakeModule("contributor"), [(contributorId, new PointContributor(point))]));
        var health = new ModuleHealthRegistry();
        health.Observe(set);
        health.ObserveHost(host, set);
        health.ObserveDiagnostics(host, set);

        var snapshot = health.Snapshot();
        snapshot.Should().Contain(entry => entry.ModuleId == "owner"
            && entry.State == "loaded");
        snapshot.Should().Contain(entry => entry.ModuleId == "contributor"
            && entry.State == "degraded"
            && entry.Errors.Single().Contains("DeniedByTrust", StringComparison.Ordinal)
            && entry.Errors.Single().Contains(point.Value, StringComparison.Ordinal));
    }

    private interface IPointValue { }

    private sealed class PointOwner(ExtensionPointId point) : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.DefineExtensionPoint<IPointValue>(
                point,
                new ExtensionPointPolicy(MinimumTrust: TrustLevel.Signed));

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class PointContributor(ExtensionPointId point) : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.Contribute<IPointValue>(point, new Value());

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Value : IPointValue { }

    private sealed class FailingPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) { }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            throw new InvalidOperationException("activation failed");

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeModule(string id) : ILauncherModule
    {
        public string Id => id;
        public IReadOnlyList<ModuleCommandGroup> Groups => [];
        public void Configure(IModuleConfiguration builder) { }
    }
}
