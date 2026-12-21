using System.IO.Compression;
using System.Text;
using FluentAssertions;
using Re.Abi;
using Re.Application.Reconciliation;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Application.Tests.Reconciliation;

public sealed class ReconciliationWorkflowTests
{
    private const string Kind = "eco:test/application";

    [Fact]
    public async Task PlanDoesNotWriteWorldStageOrJournal()
    {
        var (workflow, workspace) = await CreateAsync();

        var plan = await workflow.PlanAsync(new ReconciliationTarget("named", Kind));

        plan.Source.Should().Be(TestEcosystem.Id);
        plan.Stages.Should().ContainSingle();
        Directory.EnumerateFiles(workspace.World, "*", SearchOption.AllDirectories)
            .Should().BeEmpty();
        Directory.EnumerateFiles(workspace.Stage, "*", SearchOption.AllDirectories)
            .Should().BeEmpty();
        await using var session = new KernelSession(workspace, []);
        (await session.ReadJournalAsync(CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task PlanReportsOnlyReachedSourcesAndExactNetworkBytes()
    {
        var workspace = Workspace();
        var host = Host((SourcedEcosystem.Id, new SourcedEcosystem()));
        await host.BuildAsync();
        var workflow = new ReconciliationWorkflow(host, workspace);

        var plan = await workflow.PlanAsync(new ReconciliationTarget("named", Kind));

        plan.ReachedSources.Should().ContainSingle()
            .Which.Prefix.Should().Be("https://example.test/");
        plan.NetworkBytes.Should().Be(Encoding.UTF8.GetByteCount("sourced workflow"));
        plan.SameVolume.Should().BeTrue(
            "a test workspace keeps its store beside the world");
    }

    [Fact]
    public async Task InstallWithoutAnySourceConsentRefusesBeforePayloadWork()
    {
        var workspace = Workspace();
        var host = Host((SourcedEcosystem.Id, new SourcedEcosystem()));
        await host.BuildAsync();
        var workflow = new ReconciliationWorkflow(host, workspace);

        var refused = await workflow.InstallAsync(new ReconciliationApplyRequest(
            new ReconciliationTarget("named", Kind), ReconciliationSourceConsent.None, []));

        refused.Succeeded.Should().BeFalse();
        refused.Code.Should().Be("reconciliation.source-consent-required");
        refused.Outcome.Should().Be(OutcomeKind.Refused);
        refused.Applied.Should().Be(0);
        refused.UnconsentedSources.Should().Contain("https://example.test/");
        Directory.EnumerateFiles(workspace.World, "*", SearchOption.AllDirectories)
            .Should().BeEmpty();
        await using var session = new KernelSession(workspace, []);
        (await session.ReadJournalAsync(CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task InstallAndInspectUseTheSamePromises()
    {
        var (workflow, workspace) = await CreateAsync();
        var target = new ReconciliationTarget("named", Kind);

        (await workflow.InspectAsync(target)).IsSatisfied.Should().BeFalse();
        var installed = await workflow.InstallAsync(new ReconciliationApplyRequest(
            target, ReconciliationSourceConsent.None, []));
        var inspected = await workflow.InspectAsync(target);

        installed.Succeeded.Should().BeTrue();
        inspected.IsSatisfied.Should().BeTrue();
        File.ReadAllText(Path.Combine(workspace.World, "managed", "named", "content.bin"))
            .Should().Be("application workflow");
    }

    [Fact]
    public async Task RepairRestoresManagedStateWithoutChangingSealedData()
    {
        var (workflow, workspace) = await CreateAsync();
        var target = new ReconciliationTarget("named", Kind);
        var request = new ReconciliationApplyRequest(
            target, ReconciliationSourceConsent.None, []);
        await workflow.InstallAsync(request);
        var managed = Path.Combine(workspace.World, "managed", "named", "content.bin");
        var userData = Path.Combine(workspace.World, "managed", "named", "user-data", "save.dat");
        File.WriteAllText(managed, "corrupted");
        Directory.CreateDirectory(Path.GetDirectoryName(userData)!);
        File.WriteAllText(userData, "keep me");

        var repaired = await workflow.RepairAsync(request);

        repaired.Succeeded.Should().BeTrue();
        File.ReadAllText(managed).Should().Be("application workflow");
        File.ReadAllText(userData).Should().Be("keep me");
    }

    [Fact]
    public async Task RepairIgnoresIrreversibleStageApproval()
    {
        var (workflow, workspace) = await CreateAsync(Reversibility.Irreversible);
        var target = new ReconciliationTarget("named", Kind);

        var repaired = await workflow.RepairAsync(new ReconciliationApplyRequest(
            target, ReconciliationSourceConsent.None, [0]));

        repaired.Succeeded.Should().BeFalse();
        repaired.Status.Should().Be(OperationStatus.Failed);
        repaired.Code.Should().Be("reconciliation.incomplete");
        repaired.DeclinedStages.Should().Equal(0);
        repaired.Applied.Should().Be(0);
        File.Exists(Path.Combine(workspace.World, "managed", "named", "content.bin"))
            .Should().BeFalse();
        await using var session = new KernelSession(workspace, []);
        (await session.ReadJournalAsync(CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task RepairTreatsSatisfiedIrreversibleStageAsAlreadyPresent()
    {
        var (workflow, workspace) = await CreateAsync(Reversibility.Irreversible);
        var target = new ReconciliationTarget("named", Kind);
        var installed = await workflow.InstallAsync(new ReconciliationApplyRequest(
            target, ReconciliationSourceConsent.None, [0]));
        installed.Succeeded.Should().BeTrue();

        var repaired = await workflow.RepairAsync(new ReconciliationApplyRequest(
            target, ReconciliationSourceConsent.None, []));

        repaired.Succeeded.Should().BeTrue();
        repaired.Skipped.Should().Be(1);
        repaired.DeclinedStages.Should().BeEmpty();
    }

    [Fact]
    public async Task QuarantinedRecoveryStopsBeforeFreshEffects()
    {
        var (workflow, workspace) = await CreateAsync();
        var target = new ReconciliationTarget("named", Kind);
        var stale = InterruptedStep(target, "stale");
        await WriteIntentAsync(workspace, stale);
        var managed = Path.Combine(workspace.World, "managed", "named", "content.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(managed)!);
        File.WriteAllText(managed, "unexplained");

        var repaired = await workflow.RepairAsync(new ReconciliationApplyRequest(
            target, ReconciliationSourceConsent.None, []));

        repaired.Succeeded.Should().BeFalse();
        repaired.Status.Should().Be(OperationStatus.RecoveryRequired);
        repaired.Code.Should().Be("reconciliation.recovery-required");
        repaired.Outcome.Should().Be(OutcomeKind.Wedged);
        repaired.Applied.Should().Be(0);
        repaired.Recovered.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new ReconciliationRecovery(
                stale.Step.Id, RecoveryCase.Quarantined,
                ["managed/named/content.bin"]));
        File.ReadAllText(managed).Should().Be("unexplained");
        await using var session = new KernelSession(workspace, []);
        (await session.ReadJournalAsync(CancellationToken.None)).Should().ContainSingle();
    }

    [Fact]
    public async Task IndeterminateRecoveryIsReportedAndNotReplayed()
    {
        var (workflow, workspace) = await CreateAsync(
            Reversibility.Irreversible,
            new StepId("interrupted:process"));
        var target = new ReconciliationTarget("named", Kind);
        var process = InterruptedProcess(target);
        await WriteIntentAsync(workspace, process);

        var repaired = await workflow.RepairAsync(new ReconciliationApplyRequest(
            target, ReconciliationSourceConsent.None, []));

        repaired.Succeeded.Should().BeFalse();
        repaired.Status.Should().Be(OperationStatus.Failed);
        repaired.Code.Should().Be("reconciliation.incomplete");
        repaired.Applied.Should().Be(0);
        repaired.DeclinedStages.Should().Equal(0);
        repaired.Recovered.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new ReconciliationRecovery(
                process.Step.Id, RecoveryCase.Indeterminate, ["/bin/never-run"]));
        File.Exists(Path.Combine(workspace.World, "managed", "named", "content.bin"))
            .Should().BeFalse();
        await using var session = new KernelSession(workspace, []);
        (await session.ReadJournalAsync(CancellationToken.None))
            .Count(row => row.Step == process.Step.Id && row.Kind == JournalKind.Intent)
            .Should().Be(1);
        (await session.ReadJournalAsync(CancellationToken.None))
            .Count(row => row.Step == process.Step.Id && row.Kind == JournalKind.Outcome)
            .Should().Be(1);
    }

    [Fact]
    public async Task StageOverridesWritesAnAbsoluteTargetFileUnderItsParentRealmRoot()
    {
        var workspace = Workspace();
        var targetRoot = Path.Combine(
            Path.GetTempPath(), $"re-stage-overrides-{Guid.NewGuid():N}");
        Directory.CreateDirectory(targetRoot);
        try
        {
            var host = Host((TestEcosystem.Id, new TestEcosystem("application workflow")));
            await host.BuildAsync();
            var workflow = new ReconciliationWorkflow(host, workspace);
            var bytes = Encoding.UTF8.GetBytes("override payload");
            var archive = Path.Combine(targetRoot, "overrides.zip");
            using (var stream = File.Create(archive))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("content.bin");
                using var writer = entry.Open();
                writer.Write(bytes);
            }

            var target = Path.Combine(targetRoot, "content.bin");
            var step = new PlannedStep(
                new StepEnvelope(
                    new StepId("override:content"),
                    [
                        new Effect("file", "content.bin", Write: false, ExactBytes: bytes.Length),
                        new Effect("fs", target, Write: true),
                    ],
                    Reversibility.Compensable,
                    Interruptible: true,
                    new Payload("test.application/override@1", default)),
                new Dictionary<string, string> { [target] = Promise.Of(bytes) });

            var result = await workflow.StageOverridesAsync(
                new ReconciliationTarget("named", Kind), archive, [step]);

            result.Succeeded.Should().BeTrue();
            result.Applied.Should().Be(1);
            File.Exists(target).Should().BeTrue();
            File.ReadAllBytes(target).Should().Equal(bytes);
            Directory.Exists(target).Should().BeFalse(
                "the file target must not be materialized as a realm directory");
        }
        finally
        {
            if (Directory.Exists(targetRoot))
                TestDirectory.Delete(targetRoot);
            if (Directory.Exists(workspace.Root))
                TestDirectory.Delete(workspace.Root);
        }
    }

    [Fact]
    public async Task StageOverridesRejectsASiblingFilesystemReadInAnAbsoluteStep()
    {
        var workspace = Workspace();
        var targetRoot = Path.Combine(
            Path.GetTempPath(), $"re-stage-overrides-read-{Guid.NewGuid():N}");
        Directory.CreateDirectory(targetRoot);
        try
        {
            var host = Host((TestEcosystem.Id, new TestEcosystem("application workflow")));
            await host.BuildAsync();
            var workflow = new ReconciliationWorkflow(host, workspace);
            var bytes = Encoding.UTF8.GetBytes("payload");
            var archive = Path.Combine(targetRoot, "overrides.zip");
            using (var stream = File.Create(archive))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("content.bin");
                using var writer = entry.Open();
                writer.Write(bytes);
            }
            var target = Path.Combine(targetRoot, "content.bin");
            var sibling = Path.Combine(targetRoot, "sibling.txt");
            File.WriteAllText(sibling, "private");
            var step = new PlannedStep(
                new StepEnvelope(
                    new StepId("override:read"),
                    [
                        new Effect("file", "content.bin", Write: false, ExactBytes: bytes.Length),
                        new Effect("fs", target, Write: true),
                        new Effect("fs", "sibling.txt", Write: false),
                    ],
                    Reversibility.Compensable,
                    Interruptible: true,
                    new Payload("test.application/override@1", default)),
                new Dictionary<string, string> { [target] = Promise.Of(bytes) });

            var act = () => workflow.StageOverridesAsync(
                new ReconciliationTarget("named", Kind), archive, [step]);

            await act.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*only archive reads and absolute filesystem writes*");
            File.Exists(target).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(targetRoot))
                TestDirectory.Delete(targetRoot);
            if (Directory.Exists(workspace.Root))
                TestDirectory.Delete(workspace.Root);
        }
    }

    [Fact]
    public async Task DuplicateKindFromDifferentSourcesIsRejected()
    {
        var workspace = Workspace();
        var host = Host(
            (TestEcosystem.Id, new TestEcosystem("application workflow")),
            (new PluginId("test.application.rival"), new TestEcosystem("rival")));
        await host.BuildAsync();
        var workflow = new ReconciliationWorkflow(host, workspace);

        var action = () => workflow.PlanAsync(new ReconciliationTarget("named", Kind));

        (await action.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("*registration order*");
    }

    [Fact]
    public async Task InstallRefusesWhileAnotherApplyHoldsTheWorkspaceLease()
    {
        var (workflow, workspace) = await CreateAsync();
        using var held = ApplyLease.Acquire(workspace);

        var action = () => workflow.InstallAsync(new ReconciliationApplyRequest(
            new ReconciliationTarget("named", Kind), ReconciliationSourceConsent.None, []));

        var refusal = await action.Should().ThrowAsync<ApplyLeaseBusyException>();
        refusal.Which.Message.Should().Be("another apply is already running in this workspace");
        Directory.Exists(workspace.World).Should().BeFalse(
            "a refused apply must not touch the world");
        await using var session = new KernelSession(workspace, []);
        (await session.ReadJournalAsync(CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task DryRunPlanningDoesNotClaimTheLease()
    {
        var (workflow, workspace) = await CreateAsync();
        using var held = ApplyLease.Acquire(workspace);

        var plan = await workflow.PlanAsync(new ReconciliationTarget("named", Kind));

        plan.Source.Should().Be(TestEcosystem.Id,
            "a preview performs no effects, so it must not wait on (or take) the apply lease");
    }

    [Fact]
    public async Task InstallReleasesTheLeaseAfterSuccess()
    {
        var (workflow, workspace) = await CreateAsync();

        var installed = await workflow.InstallAsync(new ReconciliationApplyRequest(
            new ReconciliationTarget("named", Kind), ReconciliationSourceConsent.None, []));

        installed.Succeeded.Should().BeTrue();
        using var reacquired = ApplyLease.Acquire(workspace);
    }

    [Fact]
    public async Task RepairReleasesTheLeaseAfterAFailedResult()
    {
        var (workflow, workspace) = await CreateAsync(Reversibility.Irreversible);

        var repaired = await workflow.RepairAsync(new ReconciliationApplyRequest(
            new ReconciliationTarget("named", Kind), ReconciliationSourceConsent.None, []));

        repaired.Status.Should().Be(OperationStatus.Failed);
        using var reacquired = ApplyLease.Acquire(workspace);
    }

    [Fact]
    public async Task InstallReleasesTheLeaseWhenPlanningThrows()
    {
        var workspace = Workspace();
        var host = Host((BrokenEcosystem.Id, new BrokenEcosystem()));
        await host.BuildAsync();
        var workflow = new ReconciliationWorkflow(host, workspace);

        var action = () => workflow.InstallAsync(new ReconciliationApplyRequest(
            new ReconciliationTarget("named", Kind), ReconciliationSourceConsent.None, []));

        await action.Should().ThrowAsync<InvalidOperationException>();
        using var reacquired = ApplyLease.Acquire(workspace);
    }

    private static async Task<(ReconciliationWorkflow Workflow, KernelWorkspace Workspace)> CreateAsync(
        Reversibility reversibility = Reversibility.Compensable,
        StepId? stepId = null)
    {
        var workspace = Workspace();
        var host = Host((TestEcosystem.Id, new TestEcosystem(
            "application workflow", reversibility, stepId)));
        await host.BuildAsync();
        return (new ReconciliationWorkflow(host, workspace), workspace);
    }

    private static async Task WriteIntentAsync(KernelWorkspace workspace, PlannedStep planned)
    {
        Directory.CreateDirectory(workspace.Root);
        await using var journal = new SqliteJournal(workspace.Journal);
        await journal.WriteIntentsAsync(
            new OperationId("interrupted:test"), [(planned.Step, planned.Expected)],
            CancellationToken.None);
    }

    private static PlannedStep InterruptedStep(ReconciliationTarget target, string content)
    {
        var path = $"managed/{target.Subject}/content.bin";
        var bytes = Encoding.UTF8.GetBytes(content);
        return new PlannedStep(
            new StepEnvelope(
                new StepId("interrupted:filesystem"),
                [new Effect("fs", path, Write: true)],
                Reversibility.Compensable,
                Interruptible: true,
                new Payload("test.application/write@1", bytes)),
            new Dictionary<string, string> { [path] = Promise.Of(bytes) });
    }

    private static PlannedStep InterruptedProcess(ReconciliationTarget target) => new(
        new StepEnvelope(
            new StepId("interrupted:process"),
            [
                new Effect("proc", "/bin/never-run", Write: true),
                new Effect("fs", $"managed/{target.Subject}", Write: false),
            ],
            Reversibility.Irreversible,
            Interruptible: false,
            new Payload("test.application/process@1", default)),
        new Dictionary<string, string>());

    private static KernelWorkspace Workspace() => new(Path.Combine(
        Path.GetTempPath(), $"re-application-workflow-{Guid.NewGuid():N}"));

    private static PluginHost Host(params (PluginId Id, IPlugin Plugin)[] plugins)
    {
        var host = new PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        host.AddPlugin(new PluginId("test.vocabulary"), new VocabularyPlugin(), TrustLevel.Trusted);
        foreach (var (id, plugin) in plugins)
            host.AddPlugin(id, plugin, TrustLevel.Signed);
        return host;
    }

    private sealed class VocabularyPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            var policy = new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.DeclarationOrder,
                OnConflict.AllHonored,
                TrustLevel.Signed,
                WireMode.Serializable);
            builder.DefineExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds, policy);
            builder.DefineExtensionPoint<SourceDeclaration>(VocabularyPoints.Sources, policy);
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;
        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class TestEcosystem(
        string content,
        Reversibility reversibility = Reversibility.Compensable,
        StepId? stepId = null) : IPlugin
    {
        public static readonly PluginId Id = new("test.application.ecosystem");

        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(Kind, [Aspects.Reconcilable], "Application test"));
            builder.Export<IReconcilable>(_ => new Plan(content, reversibility, stepId));
            builder.Export<IStorageBoundaryProvider>(_ => new Boundaries());
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;
        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class BrokenEcosystem : IPlugin
    {
        public static readonly PluginId Id = new("test.application.broken");

        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(Kind, [Aspects.Reconcilable], "Broken application test"));
            builder.Export<IReconcilable>(_ => new BrokenPlan());
            builder.Export<IStorageBoundaryProvider>(_ => new Boundaries());
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;
        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class BrokenPlan : IReconcilable
    {
        public Task<IReadOnlyList<PlannedStep>> PlanAsync(EntityRef subject, CancellationToken ct) =>
            throw new InvalidOperationException("planner exploded");
    }

    private sealed class SourcedEcosystem : IPlugin
    {
        public static readonly PluginId Id = new("test.application.sourced");

        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(Kind, [Aspects.Reconcilable], "Application test"));
            builder.Contribute(VocabularyPoints.Sources,
                new SourceDeclaration("net", "https://example.test/", "test source"));
            builder.Export<IReconcilable>(_ => new Plan(
                "sourced workflow", Reversibility.Compensable, stepId: null,
                network: true, emptyPayload: true));
            builder.Export<IStorageBoundaryProvider>(_ => new Boundaries());
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Plan(
        string content,
        Reversibility reversibility,
        StepId? stepId,
        bool network = false,
        bool emptyPayload = false) : IReconcilable
    {
        public Task<IReadOnlyList<PlannedStep>> PlanAsync(EntityRef subject, CancellationToken ct)
        {
            var target = $"managed/{subject.Id}/content.bin";
            var bytes = Encoding.UTF8.GetBytes(content);
            var payload = emptyPayload ? ReadOnlyMemory<byte>.Empty : bytes;
            var effects = network
                ? new[]
                {
                    new Effect("net", "https://example.test/file", Write: false, ExactBytes: bytes.Length),
                    new Effect("fs", target, Write: true),
                }
                : [new Effect("fs", target, Write: true)];
            return Task.FromResult<IReadOnlyList<PlannedStep>>([
                new PlannedStep(
                    new StepEnvelope(
                        stepId ?? new StepId($"{subject.Kind}:{subject.Id}:content"),
                        effects,
                        reversibility,
                        Interruptible: reversibility != Reversibility.Irreversible,
                        new Payload("test.application/write@1", payload)),
                    new Dictionary<string, string> { [target] = Promise.Of(bytes) }),
            ]);
        }
    }

    private sealed class Boundaries : IStorageBoundaryProvider
    {
        public Task<StorageBoundaryDeclaration> DescribeAsync(EntityRef subject, CancellationToken ct) =>
            Task.FromResult(new StorageBoundaryDeclaration(
                [new WritableRootDeclaration("fs", $"managed/{subject.Id}", Custody.Owned)],
                [new SealedSubtreeDeclaration(
                    "fs", $"managed/{subject.Id}/user-data", "user-data", Custody.Foreign)]));
    }

    // ---- An ecosystem whose files live outside the workspace world ----

    [Fact]
    public async Task InstallWritesIntoADeclaredAbsoluteRootOutsideTheWorld()
    {
        var workspace = Workspace();
        var external = ExternalDirectory();
        try
        {
            var host = Host((ExternalRootEcosystem.Id, new ExternalRootEcosystem(external)));
            await host.BuildAsync();
            var workflow = new ReconciliationWorkflow(host, workspace);
            var target = new ReconciliationTarget("named", ExternalRootEcosystem.Kind);

            var installed = await workflow.InstallAsync(new ReconciliationApplyRequest(
                target, ReconciliationSourceConsent.None, []));
            var inspected = await workflow.InspectAsync(target);

            installed.Succeeded.Should().BeTrue();
            File.ReadAllText(Path.Combine(external, "content.bin")).Should().Be("external payload");
            File.Exists(Path.Combine(workspace.World, "content.bin")).Should().BeFalse(
                "the declared root is the whole boundary, not a prefix inside the world");
            inspected.IsSatisfied.Should().BeTrue(
                "inspection opens the same roots the apply wrote through");
        }
        finally
        {
            TestDirectory.Delete(external);
        }
    }

    [Fact]
    public async Task RecoveryObservesAnIntentRoutedToTheExternalRoot()
    {
        var workspace = Workspace();
        var external = ExternalDirectory();
        try
        {
            var host = Host((ExternalRootEcosystem.Id, new ExternalRootEcosystem(external)));
            await host.BuildAsync();
            var workflow = new ReconciliationWorkflow(host, workspace);
            var target = new ReconciliationTarget("named", ExternalRootEcosystem.Kind);

            // The durable intent a killed apply leaves: rooted outside the world, no effect yet.
            var bytes = Encoding.UTF8.GetBytes("external payload");
            var interrupted = new StepEnvelope(
                new StepId("interrupted:external"),
                [new Effect("fs", "content.bin", Write: true)],
                Reversibility.Compensable,
                Interruptible: true,
                new Payload("test.application/external@1", bytes))
            {
                Root = external,
            };
            Directory.CreateDirectory(workspace.Root);
            await using (var journal = new SqliteJournal(workspace.Journal))
                await journal.WriteIntentsAsync(
                    new OperationId("interrupted"), [(interrupted,
                        new Dictionary<string, string> { ["content.bin"] = Promise.Of(bytes) })],
                    CancellationToken.None);

            var installed = await workflow.InstallAsync(new ReconciliationApplyRequest(
                target, ReconciliationSourceConsent.None, []));

            installed.Succeeded.Should().BeTrue(
                "recovery must open the external root, or the intent quarantines as an unknown root");
            installed.Recovered.Should().ContainSingle()
                .Which.Case.Should().Be(RecoveryCase.NeverStarted);
        }
        finally
        {
            TestDirectory.Delete(external);
        }
    }

    [Fact]
    public async Task CrossVolumeStoreCopiesInsteadOfRefusingTheWrite()
    {
        var store = CrossVolumeStore();
        var workspace = Workspace() with { StoreRoot = store };
        try
        {
            var host = Host((TestEcosystem.Id, new TestEcosystem("application workflow")));
            await host.BuildAsync();
            var workflow = new ReconciliationWorkflow(host, workspace);
            var target = new ReconciliationTarget("named", Kind);

            if (OperatingSystem.IsLinux() && Directory.Exists("/dev/shm"))
            {
                var plan = await workflow.PlanAsync(target);
                plan.SameVolume.Should().BeFalse(
                    "the content store is on a different filesystem than the world");
            }

            var installed = await workflow.InstallAsync(new ReconciliationApplyRequest(
                target, ReconciliationSourceConsent.None, []));

            installed.Succeeded.Should().BeTrue(
                "a cross-volume materialization copies rather than refusing the plan");
            installed.Code.Should().Be("reconciliation.complete");
            File.ReadAllText(Path.Combine(workspace.World, "managed", "named", "content.bin"))
                .Should().Be("application workflow");
        }
        finally
        {
            if (Directory.Exists(workspace.Root))
                TestDirectory.Delete(workspace.Root);
            if (Directory.Exists(store))
                TestDirectory.Delete(store);
        }
    }

    private static string CrossVolumeStore()
    {
        var root = OperatingSystem.IsLinux() && Directory.Exists("/dev/shm")
            ? "/dev/shm"
            : Path.GetTempPath();
        var path = Path.Combine(root, $"re-cross-volume-store-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static string ExternalDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"re-external-app-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>An ecosystem that owns a directory outside the workspace world, the way a game's
    /// own config folder sits beside the platform's storage.</summary>
    private sealed class ExternalRootEcosystem(string root) : IPlugin
    {
        public static readonly PluginId Id = new("test.application.external-root");
        public const string Kind = "eco:test.application.external-root/profile";

        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(Kind, [Aspects.Reconcilable], "External root test"));
            builder.Export<IReconcilable>(_ => new ExternalRootPlan(root));
            builder.Export<IStorageBoundaryProvider>(_ => new ExternalRootBoundaries(root));
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class ExternalRootPlan(string root) : IReconcilable
    {
        public Task<IReadOnlyList<PlannedStep>> PlanAsync(EntityRef subject, CancellationToken ct)
        {
            var bytes = Encoding.UTF8.GetBytes("external payload");
            const string target = "content.bin";
            return Task.FromResult<IReadOnlyList<PlannedStep>>([
                new PlannedStep(
                    new StepEnvelope(
                        new StepId($"{subject.Kind}:{subject.Id}:external"),
                        [new Effect("fs", target, Write: true)],
                        Reversibility.Compensable,
                        Interruptible: true,
                        new Payload("test.application/external@1", bytes))
                    {
                        Root = root,
                    },
                    new Dictionary<string, string> { [target] = Promise.Of(bytes) }),
            ]);
        }
    }

    private sealed class ExternalRootBoundaries(string root) : IStorageBoundaryProvider
    {
        public Task<StorageBoundaryDeclaration> DescribeAsync(EntityRef subject, CancellationToken ct) =>
            Task.FromResult(new StorageBoundaryDeclaration(
                [new WritableRootDeclaration("fs", root, Custody.Owned)],
                []));
    }
}
