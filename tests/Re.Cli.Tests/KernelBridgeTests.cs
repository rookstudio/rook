using System.Text;
using FluentAssertions;
using Re.Abi;
using Re.Cli;
using Re.Cli.Commands;
using Re.Contracts.Commands;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Sample.Managed;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

/// <summary>The surface-to-kernel bridge: propose, approve, apply — consent is the only gate between show and change.</summary>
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

        // A session materializes empty directories (bookkeeping); the invariant is zero bytes
        // placed and zero journal rows.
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

    [Fact]
    public void APromiseTheSdkSpellsIsAnAddressTheKernelReads()
    {
        var promise = Promise.Of(Encoding.UTF8.GetBytes("bytes an ecosystem holds"));

        BlobId.TryParse(promise, out var id).Should().BeTrue(
            "the SDK spells a promise and the kernel parses it, from two repositories that never " +
            "reference each other's spelling - nothing but this keeps them one convention");
        id.Algorithm.Should().Be("sha256");
        Promise.Published("SHA1", "ABCDEF").Should().Be("sha1:abcdef",
            "a publisher's capitalisation is not a second content address");
    }

    [Fact]
    public async Task DeclaredStorageRootIsUsedInsteadOfTheSubjectSpelling()
    {
        var workspace = new KernelWorkspace(
            Path.Combine(Path.GetTempPath(), $"re-declared-root-{Guid.NewGuid():N}"));
        var host = SurfaceFixture.NewHost(
            (PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted),
            (DeclaredRootEcosystem.Id, new DeclaredRootEcosystem(), TrustLevel.Signed));
        await host.BuildAsync();

        var shown = await new PlanShowCommand(host, workspace).HandleAsync(
            new PlanShowInput("named"), new NoContext(), CancellationToken.None);
        var applied = await new PlanApplyCommand(host, workspace).HandleAsync(
            new PlanApplyInput("named"), new NoContext(), CancellationToken.None);

        shown.Stages.SelectMany(stage => stage.Refusals).Should().NotContain("capability.ungranted");
        applied.Outcome.Should().Be("Complete");
        File.Exists(Path.Combine(workspace.World, "storage", "named", "content.bin"))
            .Should().BeTrue();
        Directory.Exists(Path.Combine(workspace.World, "named")).Should().BeFalse();
    }

    // ---- Several ecosystems, one subject id: the planner is chosen, never guessed ----

    private sealed class DeclaredRootEcosystem : IPlugin
    {
        public static readonly PluginId Id = new("test.declared-root");
        private const string Kind = "eco:test.declared-root/profile";

        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(
                VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(Kind, [Aspects.Reconcilable], "Declared root"));
            builder.Export<IReconcilable>(_ => new DeclaredRootPlan());
            builder.Export<IStorageBoundaryProvider>(_ => new DeclaredRootBoundaries());
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class DeclaredRootPlan : IReconcilable
    {
        public Task<IReadOnlyList<PlannedStep>> PlanAsync(EntityRef subject, CancellationToken ct)
        {
            var target = $"storage/{subject.Id}/content.bin";
            var bytes = Encoding.UTF8.GetBytes("declared root");
            return Task.FromResult<IReadOnlyList<PlannedStep>>([
                new PlannedStep(
                    new StepEnvelope(
                        new StepId(target),
                        [new Effect("fs", target, Write: true)],
                        Reversibility.Compensable,
                        Interruptible: true,
                        new Payload("test.declared-root/write@1", bytes)),
                    new Dictionary<string, string> { [target] = Promise.Of(bytes) }),
            ]);
        }
    }

    private sealed class DeclaredRootBoundaries : IStorageBoundaryProvider
    {
        public Task<StorageBoundaryDeclaration> DescribeAsync(
            EntityRef subject,
            CancellationToken ct) =>
            Task.FromResult(new StorageBoundaryDeclaration(
                [new WritableRootDeclaration("fs", $"storage/{subject.Id}", Custody.Owned)],
                []));
    }

    /// <summary>A rival ecosystem writing different content, so wrong routing is observable in the world.</summary>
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
            builder.Export<IStorageBoundaryProvider>(_ => new SubjectStorageBoundaries());
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class SubjectStorageBoundaries : IStorageBoundaryProvider
    {
        public Task<StorageBoundaryDeclaration> DescribeAsync(
            EntityRef subject,
            CancellationToken ct) =>
            Task.FromResult(new StorageBoundaryDeclaration(
                [new WritableRootDeclaration("fs", subject.Id, Custody.Owned)],
                []));
    }

    private sealed class RivalPlan : IReconcilable
    {
        public Task<IReadOnlyList<PlannedStep>> PlanAsync(EntityRef subject, CancellationToken ct)
        {
            var target = $"{subject.Id}/rival.bin";
            var bytes = Encoding.UTF8.GetBytes("rival payload");
            var digest = Promise.Of(bytes);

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

    /// <summary>The real composition root over a throwaway workspace — no real user data.</summary>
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

    /// <summary>A context that answers nothing; it throws the moment a command starts asking.</summary>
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
