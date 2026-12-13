using FluentAssertions;
using Re.Abi;
using Re.Product;
using Re.Testing;

namespace Re.Host.Tests;

/// <summary>A plug-in-owned contribution follows activation: disabling or a failed activation
/// suspends it, the next successful activation resumes it, and a handle shared by several plugins
/// stays live until the last owner leaves.</summary>
public sealed class ProviderAttachmentLifecycleTests
{
    private sealed class Attachment : IPluginAttachment
    {
        private bool _disposed;

        public int SuspendCount { get; private set; }

        public int ResumeCount { get; private set; }

        public int DisposeCount { get; private set; }

        public bool IsSuspended { get; private set; }

        public void Suspend()
        {
            if (_disposed)
                return;
            SuspendCount++;
            IsSuspended = true;
        }

        public void Resume()
        {
            if (_disposed)
                return;
            ResumeCount++;
            IsSuspended = false;
        }

        public void Dispose()
        {
            _disposed = true;
            DisposeCount++;
        }
    }

    private sealed class AttachingPlugin(IPluginAttachment attachment, bool fails = false) : TestPlugin
    {
        public override void Configure(IPluginBuilder builder)
        {
        }

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            context.Attach(attachment);
            return fails
                ? throw new InvalidOperationException("activation failed after attaching")
                : Task.CompletedTask;
        }
    }

    private sealed class RegisteredProviderPlugin(
        ProviderRegistry<string, object> registry, string key, bool fails = false) : TestPlugin
    {
        public object Provider { get; } = new();

        public ProviderRegistration<string, object>? Handle { get; private set; }

        public override void Configure(IPluginBuilder builder)
        {
        }

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            var handle = Handle ??= registry.Register(key, Provider);
            context.Attach(handle);
            return fails
                ? throw new InvalidOperationException("activation failed after registering")
                : Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ARealProviderRegistrationIsHiddenWhileDisabledAndResumesTheSameInstance()
    {
        var registry = new ProviderRegistry<string, object>();
        var id = new PluginId("test.real-provider");
        var plugin = new RegisteredProviderPlugin(registry, "real");
        var host = await HostWith((id, plugin, TrustLevel.Trusted));

        registry.Find("real").Should().BeSameAs(plugin.Provider);

        await host.DeactivateAsync();

        registry.Find("real").Should().BeNull("a suspended entry is not visible to consumers");
        registry.Entries().Should().BeEmpty();
        plugin.Handle!.IsSuspended.Should().BeTrue();

        await host.ApplyAsync(new[] { id });

        registry.Find("real").Should().BeSameAs(
            plugin.Provider, "re-enabling resumes the retained registration, not a new copy");
        plugin.Handle.IsSuspended.Should().BeFalse();
    }

    [Fact]
    public async Task ARealRegistrationFromAFailedActivationIsSuspended()
    {
        var registry = new ProviderRegistry<string, object>();
        var id = new PluginId("test.real-provider-fails");
        var plugin = new RegisteredProviderPlugin(registry, "real", fails: true);
        var host = await HostWith((id, plugin, TrustLevel.Trusted));

        host.State(id).Should().Be(PluginState.Failed);
        registry.Find("real").Should().BeNull("rollback suspends the entry the attempt registered");
        plugin.Handle!.IsSuspended.Should().BeTrue();
    }

    [Fact]
    public async Task ReEnablingDoesNotReviveAHandleReplacedWhileItWasSuspended()
    {
        var registry = new ProviderRegistry<string, object>();
        var id = new PluginId("test.real-provider-replaced");
        var plugin = new RegisteredProviderPlugin(registry, "shared");
        var host = await HostWith((id, plugin, TrustLevel.Trusted));

        await host.DeactivateAsync();
        plugin.Handle!.IsSuspended.Should().BeTrue();

        var replacement = new object();
        using var replacementHandle = registry.Register("shared", replacement);

        await host.ApplyAsync(new[] { id });

        host.State(id).Should().Be(PluginState.Active);
        registry.Find("shared").Should().BeSameAs(
            replacement, "a suspended handle that lost its key must not withdraw the replacement");
        plugin.Handle.IsSuspended.Should().BeFalse("the stale handle reports no live suspension");
    }

    [Fact]
    public async Task GenerationUnloadDisposalIsNotUndoneByAPluginResume()
    {
        var registry = new ProviderRegistry<string, object>();
        var id = new PluginId("test.real-provider-disposed");
        var plugin = new RegisteredProviderPlugin(registry, "shared");
        var host = await HostWith((id, plugin, TrustLevel.Trusted));

        plugin.Handle!.Dispose();

        await host.DeactivateAsync();
        await host.ApplyAsync(new[] { id });

        host.State(id).Should().Be(PluginState.Active);
        registry.Find("shared").Should().BeNull(
            "the generation unload owns disposal; a later plugin activation cannot revive the entry");
        plugin.Handle.IsActive.Should().BeFalse();
    }

    [Fact]
    public async Task DisablingSuspendsTheAttachmentAndReEnablingResumesIt()
    {
        var attachment = new Attachment();
        var id = new PluginId("test.attached-provider");
        var host = await HostWith((id, new AttachingPlugin(attachment), TrustLevel.Trusted));

        host.State(id).Should().Be(PluginState.Active);
        attachment.IsSuspended.Should().BeFalse("the live owner keeps the contribution visible");
        attachment.SuspendCount.Should().Be(0);

        await host.DeactivateAsync();

        host.State(id).Should().Be(PluginState.Disabled);
        attachment.IsSuspended.Should().BeTrue("a disabled plugin hides its contribution");
        attachment.SuspendCount.Should().Be(1);

        await host.ApplyAsync(new[] { id });

        host.State(id).Should().Be(PluginState.Active);
        attachment.IsSuspended.Should().BeFalse("the same handle is restored, not replaced");
        attachment.ResumeCount.Should().Be(1);
        attachment.SuspendCount.Should().Be(1, "one disable is one suspension");
        attachment.DisposeCount.Should().Be(0, "the host never disposes an owned generation handle");
    }

    [Fact]
    public async Task AFailedActivationSuspendsWhatItAttachedAndARetryKeepsItSuspended()
    {
        var attachment = new Attachment();
        var id = new PluginId("test.attached-fails");
        var host = await HostWith((id, new AttachingPlugin(attachment, fails: true), TrustLevel.Trusted));

        host.State(id).Should().Be(PluginState.Failed);
        attachment.IsSuspended.Should().BeTrue("rollback withdraws a failed attempt's contribution");
        attachment.SuspendCount.Should().Be(1);

        await host.RetryAsync(id);

        host.State(id).Should().Be(PluginState.Failed);
        attachment.IsSuspended.Should().BeTrue(
            "a retried attempt reattaches into the suspended state and fails without reviving it");
        attachment.SuspendCount.Should().Be(1, "suspending an already-suspended handle is idempotent");
        attachment.ResumeCount.Should().Be(0, "a failed activation never resumes a contribution");
    }

    [Fact]
    public async Task AHandleSharedByTwoPluginsStaysLiveUntilTheLastOwnerLeaves()
    {
        var attachment = new Attachment();
        var first = new PluginId("test.attached-shared-a");
        var second = new PluginId("test.attached-shared-b");
        var host = await HostWith(
            (first, new AttachingPlugin(attachment), TrustLevel.Trusted),
            (second, new AttachingPlugin(attachment), TrustLevel.Trusted));

        host.State(first).Should().Be(PluginState.Active);
        host.State(second).Should().Be(PluginState.Active);
        attachment.IsSuspended.Should().BeFalse();

        await host.ApplyAsync(new[] { first });

        host.State(second).Should().Be(PluginState.Disabled);
        attachment.IsSuspended.Should().BeFalse("the first plugin still owns the handle");

        await host.ApplyAsync(Array.Empty<PluginId>());

        host.State(first).Should().Be(PluginState.Disabled);
        attachment.IsSuspended.Should().BeTrue("the last live owner left");

        await host.ApplyAsync(new[] { second });

        host.State(second).Should().Be(PluginState.Active);
        attachment.IsSuspended.Should().BeFalse("one owner returning resumes the shared handle");
    }

    [Fact]
    public async Task AStaleAttachmentIsNotSuspendedOrResumedByPluginLifecycle()
    {
        var attachment = new Attachment();
        var id = new PluginId("test.attached-stale");
        var host = await HostWith((id, new AttachingPlugin(attachment), TrustLevel.Trusted));

        // The module generation unload path owns disposal; afterwards the plugin lifecycle sees a
        // stale handle and must leave it alone.
        attachment.Dispose();

        await host.DeactivateAsync();
        await host.ApplyAsync(new[] { id });

        host.State(id).Should().Be(PluginState.Active);
        attachment.DisposeCount.Should().Be(1);
        attachment.SuspendCount.Should().Be(0, "a disposed handle ignores suspension");
        attachment.ResumeCount.Should().Be(0, "a disposed handle ignores resumption");
    }

    private static async Task<Re.Host.PluginHost> HostWith(
        params (PluginId Id, IPlugin Plugin, TrustLevel Trust)[] plugins)
    {
        var host = new Re.Host.PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        foreach (var (id, plugin, trust) in plugins)
            host.AddPlugin(id, plugin, trust);
        await host.BuildAsync();
        return host;
    }
}
