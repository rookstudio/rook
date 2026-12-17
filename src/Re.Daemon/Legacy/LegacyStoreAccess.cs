using System.Runtime.CompilerServices;
using Re.Abi;
using Re.LauncherHost;

namespace Re.Daemon.Legacy;

/// <summary>Captures the host's version-checking component store through the public activation
/// contract (<see cref="IActivationContext.Store"/>). The host's <see cref="Re.Host.PluginHost"/>
/// wraps the product store in a component-versioning layer that is not otherwise reachable from
/// this assembly; registering one host-owned capture plugin while composing the daemon prepares
/// the legacy migration with the exact same enveloped store the typed ledger uses. No legacy
/// component registration is duplicated here.</summary>
internal static class LegacyStoreAccess
{
    private static readonly ConditionalWeakTable<Re.Host.PluginHost, LegacyStoreCapturePlugin> Captures =
        new();

    internal static async Task<IStore> EnsureAsync(HostRuntime runtime, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        var plugin = Captures.GetValue(
            runtime.Host,
            static host =>
            {
                var capture = new LegacyStoreCapturePlugin();
                host.AddPlugin(LegacyStoreCapturePlugin.Id, capture, TrustLevel.Trusted);
                return capture;
            });
        await runtime.EnsureDaemonHostAsync(ct).ConfigureAwait(false);
        return await plugin.Store.WaitAsync(ct).ConfigureAwait(false);
    }

    private sealed class LegacyStoreCapturePlugin : IPlugin
    {
        internal static readonly PluginId Id = new("re.daemon.legacy-store");

        private readonly TaskCompletionSource<IStore> _store =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task<IStore> Store => _store.Task;

        public void Configure(IPluginBuilder builder)
        {
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(context);
            _store.TrySetResult(context.Store);
            return Task.CompletedTask;
        }

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
