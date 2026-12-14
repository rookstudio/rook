using FluentAssertions;
using Re.Abi;
using Re.Testing;

namespace Re.Host.Tests;

/// <summary>Broker guarantees: per-plugin secret ownership, the plugin quarantine circuit breaker,
/// and the AskUser demand channel; they live here, not in <c>KernelInvariants</c>, because they
/// are broker behaviour, not kernel convergence.</summary>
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

            // The owner's own reference must still work: scoping must not break the owner.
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
            // Registered after the stasher so the reference exists: a real cross-plugin attempt, not a race.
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

        // The refusal may arrive bare or wrapped in an aggregate; either way it must name who was refused.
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

    /// <summary>Fails on the given attempt numbers, succeeds on every other - one plugin plays
    /// both the transient case and the reset case.</summary>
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
        // Without a reset the plugin would quarantine on attempt 4, with one only on attempt 6:
        // the state after attempt 4 is the whole proof.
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

    // ---- AskUser: the demand channel for a contested single slot ----

    private sealed class SingleSlotDeclarer : TestPlugin
    {
        public static readonly PluginId Id = new("test.slot-declarer");
        public static readonly ExtensionPointId Slot = new("test/single-slot");

        public override void Configure(IPluginBuilder builder)
            => builder.DefineExtensionPoint<IFoo>(Slot, new ExtensionPointPolicy(
                Cardinality.One, Ordering.Priority, OnConflict.AskUser,
                Wire: WireMode.InProcessOnly));
    }

    private sealed class SlotContributor : TestPlugin
    {
        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(SingleSlotDeclarer.Slot, new Foo());
    }

    private sealed class NoPointPlugin : TestPlugin
    {
        public override void Configure(IPluginBuilder builder)
        {
        }
    }

    /// <summary>Answers what it was told to answer and records what it was asked.</summary>
    private sealed class RecordingDemand(PluginId? answer) : IConflictDemand
    {
        public (ExtensionPointId Point, IReadOnlyList<ConflictCandidate> Candidates)? Asked;

        public Task<PluginId?> ChooseAsync(
            ExtensionPointId point, IReadOnlyList<ConflictCandidate> candidates, CancellationToken ct)
        {
            Asked = (point, candidates);
            return Task.FromResult(answer);
        }
    }

    [Fact]
    public async Task AskUserHonorsTheChosenCandidateAndRecordsTheQuestion()
    {
        var alpha = new PluginId("test.slot-alpha");
        var beta = new PluginId("test.slot-beta");
        var demand = new RecordingDemand(beta);

        var host = await HostWith(demand,
            (SingleSlotDeclarer.Id, new SingleSlotDeclarer(), TrustLevel.Trusted),
            (alpha, new SlotContributor(), TrustLevel.Signed),
            (beta, new SlotContributor(), TrustLevel.Signed));

        var point = host.ExtensionPoint<IFoo>(SingleSlotDeclarer.Slot);
        point.Contributions.Should().ContainSingle("the slot is Cardinality.One")
            .Which.Source.Should().Be(beta, "the channel chose beta, and the broker honors it");

        host.Diagnostics(alpha).Should().ContainSingle(s => s.Point == SingleSlotDeclarer.Slot)
            .Which.Reason.Should().Contain("chose test.slot-beta",
                "the loser's verdict names who won, so a plugin author can see why they lost");

        demand.Asked.Should().NotBeNull("the broker asked before resolving");
        demand.Asked!.Value.Point.Should().Be(SingleSlotDeclarer.Slot,
            "the broker authors the question: the point, exactly");
        demand.Asked!.Value.Candidates.Select(c => c.Source)
            .Should().Equal(new[] { alpha, beta }, "both candidates, in the point's declared order");
    }

    [Fact]
    public async Task UnrelatedPluginActivationDoesNotReconcileAnUnchangedAskUserPoint()
    {
        var alpha = new PluginId("test.slot-alpha");
        var beta = new PluginId("test.slot-beta");
        var unrelated = new PluginId("test.no-points");
        var demand = new RecordingDemand(beta);
        var host = new Re.Host.PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault(),
            conflictDemand: demand);
        host.AddPlugin(SingleSlotDeclarer.Id, new SingleSlotDeclarer(), TrustLevel.Trusted);
        host.AddPlugin(alpha, new SlotContributor(), TrustLevel.Signed);
        host.AddPlugin(beta, new SlotContributor(), TrustLevel.Signed);
        host.AddPlugin(unrelated, new NoPointPlugin(), TrustLevel.Trusted);

        await host.ApplyAsync([SingleSlotDeclarer.Id, alpha, beta]);
        demand.Asked.Should().NotBeNull();
        demand.Asked = null;

        await host.ApplyAsync([SingleSlotDeclarer.Id, alpha, beta, unrelated]);

        host.State(unrelated).Should().Be(PluginState.Active);
        demand.Asked.Should().BeNull(
            "activating a plugin with no contributions leaves the resolved point untouched");
    }

    [Fact]
    public async Task AnUnansweredChoiceYieldsTheSlotToNobody()
    {
        var alpha = new PluginId("test.slot-alpha");
        var beta = new PluginId("test.slot-beta");

        var silent = await HostWith(new RecordingDemand(answer: null),
            (SingleSlotDeclarer.Id, new SingleSlotDeclarer(), TrustLevel.Trusted),
            (alpha, new SlotContributor(), TrustLevel.Signed),
            (beta, new SlotContributor(), TrustLevel.Signed));

        silent.ExtensionPoint<IFoo>(SingleSlotDeclarer.Slot).Contributions.Should().BeEmpty(
            "an unanswered question is not a default: choosing on a person's behalf is the opposite of asking");

        var stray = await HostWith(new RecordingDemand(new PluginId("test.nobody")),
            (SingleSlotDeclarer.Id, new SingleSlotDeclarer(), TrustLevel.Trusted),
            (alpha, new SlotContributor(), TrustLevel.Signed),
            (beta, new SlotContributor(), TrustLevel.Signed));

        stray.ExtensionPoint<IFoo>(SingleSlotDeclarer.Slot).Contributions.Should().BeEmpty(
            "an answer naming a non-candidate is treated as no answer, not as a wildcard");
        stray.Diagnostics(alpha).Should().ContainSingle(s => s.Point == SingleSlotDeclarer.Slot)
            .Which.Reason.Should().Contain("unanswered",
                "the verdict says the question went unanswered rather than pretending a contest happened");
    }

    // ---- Failed activation: what the attempt registered, the attempt loses ----

    /// <summary>Registers a subscription, a dynamic contribution and a lifetime observation,
    /// then fails, so rollback has real state to withdraw.</summary>
    private sealed class HalfActivatedThenBroken : TestPlugin
    {
        public static readonly PluginId Id = new("test.half-activated");
        public int EventsHandled;
        public CancellationToken? LifetimeSeen;

        public override void Configure(IPluginBuilder builder)
        {
        }

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            LifetimeSeen = context.Lifetime;
            context.Events.Subscribe<EvtMsg>((_, _) =>
            {
                EventsHandled++;
                return Task.CompletedTask;
            });
            context.Contribute(SingleSlotDeclarer.Slot, new Foo());
            throw new InvalidOperationException("broke after registering");
        }
    }

    [Fact]
    public async Task AFailedActivationWithdrawsWhatItRegistered()
    {
        var broken = new HalfActivatedThenBroken();
        var host = await HostWith(
            (SingleSlotDeclarer.Id, new SingleSlotDeclarer(), TrustLevel.Trusted),
            (HalfActivatedThenBroken.Id, broken, TrustLevel.Trusted));

        host.State(HalfActivatedThenBroken.Id).Should().Be(PluginState.Failed);

        await host.SharedEvents.PublishAsync(new EvtMsg());
        broken.EventsHandled.Should().Be(0,
            "a failed plugin is not live: its handler must not sit on the shared bus");

        host.ExtensionPoint<IFoo>(SingleSlotDeclarer.Slot).Contributions.Should().BeEmpty(
            "a failed plugin contributes nothing, however far its activation got");

        broken.LifetimeSeen!.Value.IsCancellationRequested.Should().BeTrue(
            "the failed attempt is over, so its token fires rather than outliving it");

        // A retry registers again and fails again; it must not stack on the withdrawn attempt.
        await host.RetryAsync(HalfActivatedThenBroken.Id);
        await host.SharedEvents.PublishAsync(new EvtMsg());

        broken.EventsHandled.Should().Be(0, "a retry does not resurrect the withdrawn handler");
        host.ExtensionPoint<IFoo>(SingleSlotDeclarer.Slot).Contributions.Should().BeEmpty(
            "each failed attempt withdraws itself, so retries do not duplicate");
    }

    // ---- Lifetime: the token describes this attempt, not the plugin's whole registration ----

    private sealed class LifetimeWitness : TestPlugin
    {
        public static readonly PluginId Id = new("test.lifetime");
        public CancellationToken? Seen;

        public override void Configure(IPluginBuilder builder)
        {
        }

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            Seen = context.Lifetime;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task AReEnabledPluginRunsOnAFreshLifetimeToken()
    {
        var witness = new LifetimeWitness();
        var host = await HostWith((LifetimeWitness.Id, witness, TrustLevel.Trusted));
        var first = witness.Seen;
        first.Should().NotBeNull("the first activation handed the plugin its token");

        await host.DeactivateAsync();
        first!.Value.IsCancellationRequested.Should().BeTrue(
            "cancellation on deactivation is the ABI's promise");

        await host.ApplyAsync(new[] { LifetimeWitness.Id });
        host.State(LifetimeWitness.Id).Should().Be(PluginState.Active);
        var second = witness.Seen;

        second!.Value.IsCancellationRequested.Should().BeFalse(
            "a re-enabled plugin is running, so its token must not be the corpse of the last life");
        second.Value.Equals(first.Value).Should().BeFalse(
            "each activation attempt gets its own token, so a stale observer cannot be mistaken " +
            "for a live one");
    }

    private static async Task<Re.Host.PluginHost> HostWith(
        params (PluginId Id, IPlugin Plugin, TrustLevel Trust)[] plugins)
        => await HostWith(null, plugins);

    private static async Task<Re.Host.PluginHost> HostWith(
        IConflictDemand? demand,
        params (PluginId Id, IPlugin Plugin, TrustLevel Trust)[] plugins)
    {
        var h = new Re.Host.PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault(),
            conflictDemand: demand);
        foreach (var (id, plugin, trust) in plugins)
            h.AddPlugin(id, plugin, trust);
        await h.BuildAsync();
        return h;
    }
}
