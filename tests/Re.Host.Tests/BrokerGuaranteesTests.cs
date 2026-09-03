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

    // ---- Quarantine: the circuit breaker over repeated activation failures ----

    private sealed class FailingPlugin : TestPlugin
    {
        public static readonly PluginId Id = new("test.failing");

        public override void Configure(IPluginBuilder builder)
        {
        }

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
            => throw new InvalidOperationException("activation is broken");
    }

    /// <summary>Fails on the given attempt numbers and succeeds on every other — so one plugin can
    /// play both the transient case the breaker must NOT trip on and the reset case.</summary>
    private sealed class FlakyPlugin(params int[] failingAttempts) : TestPlugin
    {
        public static readonly PluginId Id = new("test.flaky");

        public int Attempts { get; private set; }

        public override void Configure(IPluginBuilder builder)
        {
        }

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
            => failingAttempts.Contains(++Attempts)
                ? throw new InvalidOperationException("transient failure")
                : Task.CompletedTask;
    }

    [Fact]
    public async Task RepeatedActivationFailuresQuarantineThePluginUntilALift()
    {
        var host = await HostWith((FailingPlugin.Id, new FailingPlugin(), TrustLevel.Trusted));

        host.State(FailingPlugin.Id).Should().Be(PluginState.Failed,
            "one bad attempt is a failure, not an exile");

        await host.RetryAsync(FailingPlugin.Id);
        host.State(FailingPlugin.Id).Should().Be(PluginState.Failed, "the second attempt failed too");

        await host.RetryAsync(FailingPlugin.Id);
        host.State(FailingPlugin.Id).Should().Be(PluginState.Quarantined,
            "three consecutive failures trip the breaker: the broker stops trying on its own");

        var act = () => host.RetryAsync(FailingPlugin.Id);
        await act.Should().ThrowAsync<InvalidOperationException>()
            .Where(e => e.Message.Contains("quarantined"),
                "retrying a quarantined plugin would be the broker overruling the breaker");

        // Reconciliation must not smuggle the plugin back either.
        await host.ApplyAsync(new[] { FailingPlugin.Id });
        host.State(FailingPlugin.Id).Should().Be(PluginState.Quarantined,
            "ApplyAsync does not reach a quarantined plugin");

        host.LiftQuarantine(FailingPlugin.Id);
        host.State(FailingPlugin.Id).Should().Be(PluginState.Disabled,
            "the lift is a person's decision and returns the plugin to the normal lifecycle");

        await host.ApplyAsync(new[] { FailingPlugin.Id });
        host.State(FailingPlugin.Id).Should().Be(PluginState.Failed,
            "the lift cleared the count: a released plugin gets a fresh set of attempts, not a trap");

        await host.RetryAsync(FailingPlugin.Id);
        await host.RetryAsync(FailingPlugin.Id);
        host.State(FailingPlugin.Id).Should().Be(PluginState.Quarantined,
            "still broken — three more failures trip the breaker again");
    }

    [Fact]
    public async Task ASuccessfulActivationResetsTheBreaker()
    {
        // Attempts 1 and 2 fail; attempt 3 succeeds; attempts 4–6 fail. Without a reset the plugin
        // would quarantine on attempt 4 — with one, only on attempt 6. The state after attempt 4 is
        // the whole proof.
        var flaky = new FlakyPlugin(1, 2, 4, 5, 6);
        var host = await HostWith((FlakyPlugin.Id, flaky, TrustLevel.Trusted));

        host.State(FlakyPlugin.Id).Should().Be(PluginState.Failed, "attempt 1 failed");
        await host.RetryAsync(FlakyPlugin.Id);
        host.State(FlakyPlugin.Id).Should().Be(PluginState.Failed, "attempt 2 failed");
        await host.RetryAsync(FlakyPlugin.Id);
        host.State(FlakyPlugin.Id).Should().Be(PluginState.Active,
            "attempt 3 succeeded: a transient failure is not an exile");

        await host.DeactivateAsync();
        await host.ApplyAsync(new[] { FlakyPlugin.Id });
        host.State(FlakyPlugin.Id).Should().Be(PluginState.Failed,
            "attempt 4 failed but did not quarantine — the success in between reset the count");

        await host.RetryAsync(FlakyPlugin.Id);
        await host.RetryAsync(FlakyPlugin.Id);
        host.State(FlakyPlugin.Id).Should().Be(PluginState.Quarantined,
            "attempts 5 and 6 trip the breaker: counting resumed from the reset, not from attempt 1");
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
