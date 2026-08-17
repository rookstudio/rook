using Re.Abi;
using Re.Host;

namespace Re.Testing;

/// <summary>The canonical way to write plugin conformance tests: wraps a real
/// <see cref="Re.Host.PluginHost"/> over in-memory platform services and drives its lifecycle.
/// <c>CreateBuilder()</c> → <c>AddPlugin(...)</c> → <c>BuildAsync()</c> → assert.</summary>
public sealed class TestHostBuilder
{
    private readonly PluginHost _host = new(
        new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());

    /// <summary>Registers a plugin under an explicit id with a trust tier.</summary>
    public TestHostBuilder AddPlugin(PluginId id, IPlugin plugin, TrustLevel trust)
    {
        _host.AddPlugin(id, plugin, trust);
        return this;
    }

    /// <summary>Builds and activates the registered plugins, returning the live test host.</summary>
    public async Task<TestHost> BuildAsync(CancellationToken ct = default)
    {
        await _host.BuildAsync(ct);
        return new TestHost(_host);
    }
}

/// <summary>An activated host for assertions. Everything a plugin could observe is reachable
/// through this surface.</summary>
public sealed class TestHost
{
    private readonly PluginHost _host;

    internal TestHost(PluginHost host) => _host = host;

    /// <summary>Starts building a fresh test host — the canonical test seam.</summary>
    public static TestHostBuilder CreateBuilder() => new();

    /// <summary>Resolves a live extension-point view.</summary>
    public IExtensionPoint<TContribution> ExtensionPoint<TContribution>(ExtensionPointId id)
        => _host.ExtensionPoint<TContribution>(id);

    /// <summary>A plugin's contribution verdicts.</summary>
    public IReadOnlyList<ContributionStatus> Diagnostics(PluginId id) => _host.Diagnostics(id);

    /// <summary>A plugin's private container.</summary>
    public IServiceProvider Services(PluginId id) => _host.Services(id);

    /// <summary>A plugin's current lifecycle state.</summary>
    public PluginState State(PluginId id) => _host.State(id);

    /// <summary>Deactivates every active plugin.</summary>
    public Task DeactivateAsync(CancellationToken ct = default) => _host.DeactivateAsync(ct);

    /// <summary>The shared platform event bus, for publishing and asserting after lifecycle
    /// transitions.</summary>
    public IEvents Events => _host.SharedEvents;
}