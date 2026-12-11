using FluentAssertions;
using Re.Abi;
using Re.Module.Sdk;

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

    private sealed class FakeModule(string id) : ILauncherModule
    {
        public string Id => id;
        public IReadOnlyList<ModuleCommandGroup> Groups => [];
        public void Register(IModuleBuilder builder) { }
    }
}
