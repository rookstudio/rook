using System.Text;
using FluentAssertions;
using Re.Abi;
using Re.Cli;
using Re.Cli.Commands;
using Re.Contracts.Commands;
using Re.Host;
using Re.Kernel.Contracts;
using Re.Sample.Managed;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

/// <summary>The bridge from a surface to the convergence engine, tested as the architecture states
/// it: propose → approve → apply, with consent as the only gate between show and change. These were
/// driven by hand when the bridge was built; a property this load-bearing does not stay proven by
/// an afternoon at a keyboard.</summary>
public class KernelBridgeTests
{
    private const string Subject = "bridge-profile";

    [Fact]
    public async Task PlanShowTouchesNothingAndReportsTheIrreversibleStage()
    {
        var (host, workspace) = await HostAsync();

        var output = await new PlanShowCommand(host, workspace).HandleAsync(
            new PlanShowInput(Subject), new NoContext(), CancellationToken.None);

        output.Stages.Should().HaveCount(2, "the sample declares one irreversible step, which must cut its own stage");
        output.Stages[1].Irreversible.Should().BeTrue();
        output.Stages[1].Refusals.Should().BeEmpty("the sample stays inside its granted area");
        output.Stages.Sum(s => s.Bytes).Should().BeGreaterThan(0);

        // The whole point of a dry-run: it is the same pipeline, stopped before approval. Opening a
        // session materializes empty directories (bookkeeping); the invariant is that not one byte
        // was placed and not one row was recorded.
        Directory.EnumerateFiles(workspace.World, "*", SearchOption.AllDirectories)
            .Should().BeEmpty("show must not place a single byte in the world");
        Directory.EnumerateFiles(workspace.Stage, "*", SearchOption.AllDirectories)
            .Should().BeEmpty("show must not stage anything");
        (await new JournalShowCommand(workspace).HandleAsync(
            new JournalShowInput(Tail: null), new NoContext(), CancellationToken.None))
            .Total.Should().Be(0, "show must not record an intent, so it leaves no audit footprint");
    }

    [Fact]
    public async Task ApplyWithoutConsentLeavesTheIrreversibleTargetUntouched()
    {
        var (host, workspace) = await HostAsync();

        var output = await new PlanApplyCommand(host, workspace).HandleAsync(
            new PlanApplyInput(Subject, AllowIrreversible: null), new NoContext(), CancellationToken.None);

        output.Outcome.Should().Be("Complete");
        output.DeclinedStages.Should().Equal(new[] { 1 },
            "stage 1 is irreversible and was not named in --allow-irreversible");

        foreach (var name in new[] { "content/alpha.bin", "content/beta.bin", "content/gamma.bin" })
            File.Exists(Path.Combine(workspace.World, Subject, name))
                .Should().BeTrue($"the reversible stage was approved and applied {name}");

        File.Exists(Path.Combine(workspace.World, Subject, "shared/config.cfg"))
            .Should().BeFalse("the destructive step ran without consent — the one failure this suite exists to catch");
    }

    [Fact]
    public async Task SecondApplySkipsEverythingAlreadySatisfied()
    {
        var (host, workspace) = await HostAsync();
        var command = new PlanApplyCommand(host, workspace);

        await command.HandleAsync(
            new PlanApplyInput(Subject, AllowIrreversible: null), new NoContext(), CancellationToken.None);
        var again = await command.HandleAsync(
            new PlanApplyInput(Subject, AllowIrreversible: null), new NoContext(), CancellationToken.None);

        again.Applied.Should().Be(0, "every promised fingerprint already matches");
        again.Skipped.Should().Be(3, "idempotence, made visible rather than assumed");
        again.DeclinedStages.Should().Equal(new[] { 1 });
    }

    [Fact]
    public async Task NamedIrreversibleStageIsConsentedToAndApplied()
    {
        var (host, workspace) = await HostAsync();

        var output = await new PlanApplyCommand(host, workspace).HandleAsync(
            new PlanApplyInput(Subject, AllowIrreversible: "1"), new NoContext(), CancellationToken.None);

        output.DeclinedStages.Should().BeEmpty("the irreversible stage was named, so it was approved");
        File.Exists(Path.Combine(workspace.World, Subject, "shared/config.cfg"))
            .Should().BeTrue("naming the stage is what consent looks like from the outside");
    }

    [Fact]
    public async Task JournalRecordsEveryIntentAndOutcome()
    {
        var (host, workspace) = await HostAsync();

        await new PlanApplyCommand(host, workspace).HandleAsync(
            new PlanApplyInput(Subject, AllowIrreversible: "1"), new NoContext(), CancellationToken.None);

        var journal = await new JournalShowCommand(workspace).HandleAsync(
            new JournalShowInput(Tail: null), new NoContext(), CancellationToken.None);

        journal.Rows.Should().HaveCount(8, "four steps, each with an intent and an outcome");
        journal.Rows.Count(r => r.Kind == "Intent").Should().Be(4);
        journal.Rows.Count(r => r.Kind == "Outcome").Should().Be(4);
        journal.Rows.Should().OnlyContain(r => r.Writes.StartsWith(Subject, StringComparison.Ordinal),
            "every journal row names the target it declared it would write — the audit answer");
    }

    // ---- Several ecosystems, one subject id: the planner is chosen, never guessed ----

    /// <summary>A second reconcilable ecosystem, so the bridge faces the case the vocabulary allows.
    /// Its planner writes one file with different content, so routing to the wrong ecosystem is
    /// observable in the world rather than in a log line.</summary>
    private sealed class RivalEcosystem : IPlugin
    {
        public static readonly PluginId Id = new("test.rival-eco");
        public const string Kind = "eco:test.rival/profile";

        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(
                VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(Kind, new[] { Aspects.Reconcilable }, DisplayName: "Rival"));
            builder.Export<IReconcilable>(_ => new RivalPlan());
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class RivalPlan : IReconcilable
    {
        public Task<IReadOnlyList<PlannedStep>> PlanAsync(EntityRef subject, CancellationToken ct)
        {
            var target = $"{subject.Id}/rival.bin";
            var bytes = Encoding.UTF8.GetBytes("rival payload");
            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..16];

            return Task.FromResult<IReadOnlyList<PlannedStep>>(new[]
            {
                new PlannedStep(
                    new StepEnvelope(
                        new StepId($"{subject.Id}:rival"),
                        new[] { new Effect("fs", target, Write: true) },
                        Reversibility.Compensable,
                        Interruptible: true,
                        new Payload("test.rival/write@1", bytes)),
                    new Dictionary<string, string> { [target] = digest }),
            });
        }
    }

    [Fact]
    public async Task WithSeveralEcosystemsABareSubjectRefusesRatherThanGuesses()
    {
        var (host, workspace) = await HostAsync(rival: true);

        var bare = () => new PlanApplyCommand(host, workspace).HandleAsync(
            new PlanApplyInput(Subject, AllowIrreversible: null), new NoContext(), CancellationToken.None);

        (await bare.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("*--kind*",
                "with two reconcilable ecosystems the subject's planner is a choice, not the order " +
                "the plugins registered in — the wrong one's writes would land in this subject's " +
                "granted area, silently");

        var unknown = () => new PlanShowCommand(host, workspace).HandleAsync(
            new PlanShowInput(Subject, Kind: "eco:nobody/profile"), new NoContext(), CancellationToken.None);

        (await unknown.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("*eco:nobody/profile*",
                "a kind no installed ecosystem declares is a refusal naming what IS installed");
    }

    [Fact]
    public async Task AKindedSubjectGoesToTheNamedEcosystem()
    {
        var (host, workspace) = await HostAsync(rival: true);

        var output = await new PlanApplyCommand(host, workspace).HandleAsync(
            new PlanApplyInput(Subject, AllowIrreversible: null, Kind: RivalEcosystem.Kind),
            new NoContext(), CancellationToken.None);

        output.Kind.Should().Be(RivalEcosystem.Kind, "the named ecosystem planned this run");
        output.Applied.Should().Be(1, "the rival plan is a single reversible step");

        Directory.EnumerateFiles(Path.Combine(workspace.World, Subject), "*", SearchOption.AllDirectories)
            .Should().ContainSingle("only the named ecosystem wrote, and only what it declared")
            .Which.Should().EndWith("rival.bin");
    }

    /// <summary>A live host carrying the vocabulary points and the managed sample, over a throwaway
    /// workspace. The real composition root, minus the user's real data.</summary>
    private static async Task<(PluginHost Host, KernelWorkspace Workspace)> HostAsync(bool rival = false)
    {
        var workspace = new KernelWorkspace(
            Path.Combine(Path.GetTempPath(), $"re-bridge-{Guid.NewGuid():N}"));

        var plugins = new List<(PluginId Id, IPlugin Plugin, TrustLevel Trust)>
        {
            (PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted),
            (ManagedProfilePlugin.Id, new ManagedProfilePlugin(), TrustLevel.Signed),
        };
        if (rival)
            plugins.Add((RivalEcosystem.Id, new RivalEcosystem(), TrustLevel.Signed));

        var host = SurfaceFixture.NewHost(plugins.ToArray());
        await host.BuildAsync();

        return (host, workspace);
    }

    /// <summary>An execution context that answers nothing. The kernel commands ignore theirs, so a
    /// null object is the honest double: it would throw the moment one of them started asking.</summary>
    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.cli.tests");
        public Microsoft.Extensions.Logging.ILogger Log { get; } =
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        public IJobs Jobs { get; } = new InMemoryJobs();
        public IPrompt Prompt => throw new NotSupportedException("no prompt in these tests");
        public IServiceProvider Services { get; } = new NoServices();
    }

    private sealed class NoServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
