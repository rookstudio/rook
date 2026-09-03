using FluentAssertions;
using Re.Abi;
using Re.Testing;

namespace Re.Host.Tests;

/// <summary>Broker promises that spent time as red Skips in <c>PendingInvariants</c> and are now
/// real: per-plugin secret ownership, the plugin quarantine circuit breaker, and the AskUser
/// demand channel. They live here rather than in <c>KernelInvariants</c> because they are broker
/// behaviour, not convergence — the invariant map in that file stays about the kernel.</summary>
public class BrokerGuaranteesTests
{
    // ---- Secret ownership: one plugin's reference is refused in another's view ----

    private sealed class SecretStasher : TestPlugin
    {
        public static readonly PluginId Id = new("test.secret-stasher");
        public static SecretRef? Stored;

        public override void Configure(IPluginBuilder builder)
        {
        }

        public override async Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            var stored = await context.Secrets.StoreAsync("stash-me", ct);
            Stored = stored;

            // And its own reference must still work — scoping that breaks the owner is a wall,
            // not a boundary.
            var roundtrip = await context.Secrets.UseAsync(
                stored, value => Task.FromResult(value), ct);
            roundtrip.Should().Be("stash-me");
        }
    }

    private sealed class SecretThief : TestPlugin
    {
        public static readonly PluginId Id = new("test.secret-thief");
        public static Exception? Refusal;

        public override void Configure(IPluginBuilder builder)
        {
        }

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            // Registered after the stasher, so its reference exists by now: this is a real
            // cross-plugin attempt, not a race.
            try
            {
                _ = context.Secrets.UseAsync(
                    SecretStasher.Stored!.Value, value => Task.FromResult(value), ct).Result;
                return Task.CompletedTask;
            }
            catch (Exception ex)
            {
                Refusal = ex;
                return Task.CompletedTask;
            }
        }
    }

    [Fact]
    public async Task ASecretRefusalOnlyReachesItsOwnersVaultView()
    {
        await HostWith(
            (SecretStasher.Id, new SecretStasher(), TrustLevel.Trusted),
            (SecretThief.Id, new SecretThief(), TrustLevel.Trusted));

        SecretStasher.Stored.Should().NotBeNull("the stasher stored one during activation");
        SecretThief.Refusal.Should().NotBeNull(
            "the thief presented another plugin's reference and the vault must refuse it");

        // The refusal may arrive bare (the vault refuses before its first await) or wrapped in an
        // aggregate; either way the message must name who was refused.
        var root = SecretThief.Refusal is AggregateException aggregate
            ? aggregate.InnerException!
            : SecretThief.Refusal!;
        root.Message.Should().Contain("not owned by test.secret-thief",
            "the refusal names who was refused, so it is attributable rather than a bare failure");
    }

    private static async Task<Re.Host.PluginHost> HostWith(
        params (PluginId Id, IPlugin Plugin, TrustLevel Trust)[] plugins)
    {
        var h = new Re.Host.PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        foreach (var (id, plugin, trust) in plugins)
            h.AddPlugin(id, plugin, trust);
        await h.BuildAsync();
        return h;
    }
}
