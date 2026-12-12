using FluentAssertions;
using Re.Abi;
using Re.Application.Execution;
using Re.Application.Launching;
using Re.Application.Reconciliation;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Application.Tests.Execution;

public sealed class ProductionOperationWorkflowTests
{
    private const string Kind = "eco:test/operation";

    /// <summary>A real executable with a chosen exit code, replacing a POSIX true/false.</summary>
    private static string Executable(int exitCode) => TestProcess.Executable(
        Path.Combine(Path.GetTempPath(), $"re-operation-{Guid.NewGuid():N}"),
        $"exit {exitCode}");

    [Fact]
    public async Task Install_uses_jobs_stable_id_and_truthful_monotonic_stages()
    {
        var fixture = await Fixture.CreateAsync();
        var progress = new CapturingProgress();
        var workflow = fixture.Reconciliation(progress);

        var result = await workflow.InstallAsync(
            "install:subject:stable",
            fixture.ReconciliationRequest);

        result.OperationId.Should().Be("install:subject:stable");
        result.Status.Should().Be(OperationStatus.Succeeded);
        result.Value!.Succeeded.Should().BeTrue();
        fixture.Jobs.RunCount.Should().Be(1);
        // The one plan step streams a reconcile report as it settles, then the stage's final report
        // closes it: prepare, reconcile (streamed), reconcile (final), finalize, terminal finalize.
        progress.Items.Select(item => item.StageKey)
            .Should().Equal("prepare", "reconcile", "reconcile", "finalize", "finalize");
        progress.Items.Select(item => item.Fraction).Should().BeInAscendingOrder();
        var payloadBytes = System.Text.Encoding.UTF8.GetByteCount("operation workflow");
        progress.Items.Should().OnlyContain(item =>
            item.OperationId == "install:subject:stable" &&
            item.TotalFiles == 1 &&
            item.TotalBytes == payloadBytes);
        // Non-streamed reports name the subject; the streamed reconcile report names the settled step.
        progress.Items.Select(item => item.CurrentItem).Should()
            .OnlyContain(item => item == "subject" || item!.Contains("subject"));
        progress.Items.Last().Status.Should().Be(OperationStatus.Succeeded);
    }

    [Fact]
    public async Task Cancellation_stops_before_production_workflow_is_issued()
    {
        var fixture = await Fixture.CreateAsync();
        var progress = new CancelingProgress(fixture.Jobs, "prepare");
        var workflow = fixture.Reconciliation(progress);

        var result = await workflow.RepairAsync("repair:subject:stable", fixture.ReconciliationRequest);

        result.Status.Should().Be(OperationStatus.Canceled);
        fixture.Plan.Calls.Should().Be(1);
        progress.Items.Last().Should().Match<OperationProgress>(item =>
            item.Status == OperationStatus.Canceled &&
            item.StageKey == "prepare" &&
            item.CompletedFiles == 0);
    }

    [Fact]
    public async Task Launch_delegates_once_to_existing_launchable_path()
    {
        var fixture = await Fixture.CreateAsync(installed: true);
        var progress = new CapturingProgress();
        var workflow = fixture.Launch(progress);

        var result = await workflow.LaunchAsync(
            "launch:subject:stable",
            new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind),
                Identity: LaunchIdentity.Named("player"),
                AllowLaunch: true));

        result.Status.Should().Be(OperationStatus.Succeeded);
        result.Value!.Started.Should().BeTrue();
        fixture.Launchable.Starts.Should().Be(1);
        fixture.Jobs.RunCount.Should().Be(1);
        progress.Items.Select(item => item.StageKey)
            .Should().Equal("prepare", "launch", "finalize", "finalize");
        progress.Items.Select(item => item.Fraction).Should().BeInAscendingOrder();
    }

    [Fact]
    public async Task Declined_dry_run_succeeds_and_preserves_the_consent_description()
    {
        var fixture = await Fixture.CreateAsync(installed: true);
        var workflow = fixture.Launch(new CapturingProgress());

        var result = await workflow.LaunchAsync(
            "launch:subject:dry",
            new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind),
                Identity: LaunchIdentity.Named("player"),
                AllowLaunch: false));

        // A dry run proposes nothing, so the operation succeeds while its domain result reports that
        // no process was approved. The consent text still travels for the operator to act on.
        result.Status.Should().Be(OperationStatus.Succeeded);
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.Approved.Should().BeFalse();
        result.Value.Started.Should().BeFalse();
        result.Value.Consent.Should().NotBeNullOrWhiteSpace();
        fixture.Launchable.Starts.Should().Be(0);
    }

    [Fact]
    public async Task Uninstalled_launch_fails_and_keeps_the_refusal_detail()
    {
        var fixture = await Fixture.CreateAsync(installed: false);
        var workflow = fixture.Launch(new CapturingProgress());

        var result = await workflow.LaunchAsync(
            "launch:subject:missing",
            new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind),
                Identity: LaunchIdentity.Named("player"),
                AllowLaunch: true));

        // A launch refused before any effect is a typed failure, not a thrown exception, and its
        // domain result survives so the operator sees why the process never started.
        result.Status.Should().Be(OperationStatus.Failed);
        result.IsSuccess.Should().BeFalse();
        result.Value.Should().NotBeNull();
        var launchResult = result.Value!;
        launchResult.Refusal.Should().NotBeNull();
        launchResult.Refusal!.Code.Should().Be("launch.not-installed");
        launchResult.Started.Should().BeFalse();
        result.Diagnostics.Should().Contain(item => item.Code == "launch.not-installed");
        fixture.Launchable.Starts.Should().Be(0);
    }

    [Fact]
    public async Task Nonzero_process_exit_fails_while_preserving_the_exit_code()
    {
        var fixture = await Fixture.CreateAsync(installed: true, processSucceeds: false);
        var workflow = fixture.Launch(new CapturingProgress());

        var result = await workflow.LaunchAsync(
            "launch:subject:nonzero",
            new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind),
                Identity: LaunchIdentity.Named("player"),
                AllowLaunch: true));

        // The process ran, so this is a failure with an effect: the exit code and started flag remain
        // on the domain result even though the operation status is Failed.
        result.Status.Should().Be(OperationStatus.Failed);
        result.IsSuccess.Should().BeFalse();
        result.Value.Should().NotBeNull();
        result.Value!.Approved.Should().BeTrue();
        result.Value.Started.Should().BeTrue();
        result.Value.Successful.Should().BeFalse();
        result.Diagnostics.Should().Contain(item => item.Code == "launch.failed");
        fixture.Launchable.Starts.Should().Be(1);
    }

    [Fact]
    public async Task Failed_reconciliation_preserves_its_applied_and_failed_detail()
    {
        var fixture = await Fixture.CreateAsync(escapesBoundary: true);
        var workflow = fixture.Reconciliation(new CapturingProgress());

        // The plan targets a path with no covering grant, so the broker refuses the step before any
        // effect. The apply fails, but its detailed result must reach the caller rather than being
        // discarded as a bare status.
        var result = await workflow.InstallAsync(
            "install:subject:refused",
            fixture.ReconciliationRequest);

        result.Status.Should().Be(OperationStatus.Failed);
        result.IsSuccess.Should().BeFalse();
        result.Value.Should().NotBeNull();
        result.Value!.Subject.Id.Should().Be("subject");
        result.Value.Failed.Should().NotBeEmpty();
    }

    private sealed class Fixture
    {
        private Fixture(
            RecordingJobs jobs,
            PluginHost host,
            KernelWorkspace workspace,
            RecordingPlan plan,
            RecordingLaunch launchable,
            RecordingStarter starter)
        {
            Jobs = jobs;
            Host = host;
            Workspace = workspace;
            Plan = plan;
            Launchable = launchable;
            Starter = starter;
        }

        public RecordingJobs Jobs { get; }
        public PluginHost Host { get; }
        public KernelWorkspace Workspace { get; }
        public RecordingPlan Plan { get; }
        public RecordingLaunch Launchable { get; }
        public RecordingStarter Starter { get; }
        public ReconciliationApplyRequest ReconciliationRequest { get; } = new(
            new ReconciliationTarget("subject", Kind),
            ReconciliationSourceConsent.None,
            []);

        public ReconciliationOperationWorkflow Reconciliation(IProgress<OperationProgress> progress) =>
            new(
                new OperationOrchestrator(Jobs, progress: progress),
                new ReconciliationWorkflow(Host, Workspace));

        public LaunchOperationWorkflow Launch(IProgress<OperationProgress> progress) =>
            new(
                new OperationOrchestrator(Jobs, progress: progress),
                new LaunchWorkflow(Host, Workspace));

        public static async Task<Fixture> CreateAsync(
            bool installed = false, bool processSucceeds = true, bool escapesBoundary = false)
        {
            var workspace = new KernelWorkspace(Path.Combine(
                Path.GetTempPath(), $"re-operation-workflow-{Guid.NewGuid():N}"));
            var plan = new RecordingPlan(workspace, installed, escapesBoundary);
            var starter = new RecordingStarter();
            var launchable = new RecordingLaunch(starter, processSucceeds);
            var jobs = new RecordingJobs();
            var host = new PluginHost(
                new InMemoryStore(), new InMemoryEvents(), jobs, new InMemorySecretVault());
            host.AddPlugin(new PluginId("test.vocabulary"), new VocabularyPlugin(), TrustLevel.Trusted);
            host.AddPlugin(
                new PluginId("test.operation"),
                new ProductPlugin(plan, launchable),
                TrustLevel.Signed);
            await host.BuildAsync();
            return new Fixture(jobs, host, workspace, plan, launchable, starter);
        }
    }

    private sealed class ProductPlugin(RecordingPlan plan, RecordingLaunch launchable) : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(VocabularyPoints.SubjectKinds, new SubjectKindDeclaration(
                Kind, [Aspects.Reconcilable, Aspects.Launchable], "Operation test"));
            builder.Export<IReconcilable>(_ => plan);
            builder.Export<ILaunchable>(_ => launchable);
            builder.Export<IStorageBoundaryProvider>(_ => new Boundaries());
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;
        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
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

    private sealed class RecordingPlan(
        KernelWorkspace workspace, bool installed, bool escapesBoundary = false) : IReconcilable
    {
        public int Calls { get; private set; }

        public Task<IReadOnlyList<PlannedStep>> PlanAsync(EntityRef subject, CancellationToken ct)
        {
            Calls++;
            // An out-of-boundary target has no covering grant, so the broker refuses the step before
            // any effect; the workflow must still return the detailed apply result.
            var path = escapesBoundary
                ? $"escape/{subject.Id}/content.bin"
                : $"managed/{subject.Id}/content.bin";
            var bytes = "operation workflow"u8.ToArray();
            if (installed)
            {
                var fullPath = Path.Combine(workspace.World, path);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllBytes(fullPath, bytes);
            }
            return Task.FromResult<IReadOnlyList<PlannedStep>>([
                new PlannedStep(
                    new StepEnvelope(
                        new StepId($"{subject.Kind}:{subject.Id}:content"),
                        [new Effect("fs", path, Write: true)],
                        Reversibility.Compensable,
                        Interruptible: true,
                        new Payload("test.operation/write@1", bytes)),
                    new Dictionary<string, string> { [path] = Promise.Of(bytes) }),
            ]);
        }
    }

    private sealed class Boundaries : IStorageBoundaryProvider
    {
        public Task<StorageBoundaryDeclaration> DescribeAsync(EntityRef subject, CancellationToken ct) =>
            Task.FromResult(new StorageBoundaryDeclaration(
                [new WritableRootDeclaration("fs", $"managed/{subject.Id}", Custody.Owned)], []));
    }

    private sealed class RecordingLaunch(RecordingStarter starter, bool processSucceeds = true)
        : ILaunchable
    {
        private static readonly string Succeeds = Executable(0);
        private static readonly string Fails = Executable(1);

        private string Executable => processSucceeds ? Succeeds : Fails;
        public int Starts { get; private set; }

        public Task<LaunchDescription> DescribeAsync(
            EntityRef subject,
            LaunchRequest request,
            CancellationToken ct) => Task.FromResult(new LaunchDescription(
                Executable,
                [],
                $"managed/{subject.Id}",
                new Dictionary<string, string>(),
                new Dictionary<string, SecretRef>(),
                ProcessOwnership.Platform,
                null));

        public Task<ProcessOutcome> StartAsync(
            EntityRef subject,
            LaunchRequest request,
            LaunchDescription approved,
            IProcessStarter processStarter,
            CancellationToken ct)
        {
            Starts++;
            processStarter.Should().NotBeSameAs(starter);
            return processStarter.StartAsync(new ProcessSpec(
                approved.Executable,
                [],
                approved.WorkingArea,
                new Dictionary<string, string>(),
                new Dictionary<string, string>(),
                new Dictionary<string, SecretRef>(),
                WaitForExit: true,
                new Dictionary<string, string>(),
                ProcessOwnership.Platform), ct);
        }
    }

    private sealed class RecordingStarter : IProcessStarter
    {
        public int Starts { get; private set; }

        public Task<ProcessOutcome> StartAsync(ProcessSpec spec, CancellationToken ct)
        {
            Starts++;
            return Task.FromResult(new ProcessOutcome(
                Started: true,
                Successful: true,
                ExitCode: 0,
                StandardOutput: "",
                StandardError: "",
                Error: null,
                Duration: TimeSpan.Zero));
        }
    }

    private sealed class RecordingJobs : IJobs
    {
        private CancellationTokenSource? _active;
        public int RunCount { get; private set; }
        public void Cancel() => _active?.Cancel();

        public async Task<T> RunAsync<T>(
            string title,
            Func<IJobContext, CancellationToken, Task<T>> work,
            CancellationToken ct = default)
        {
            RunCount++;
            using var local = new CancellationTokenSource();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, local.Token);
            _active = local;
            try
            {
                return await work(new Context(), linked.Token);
            }
            finally
            {
                _active = null;
            }
        }

        private sealed class Context : IJobContext
        {
            public JobId Id { get; } = new("operation-job");
            public Microsoft.Extensions.Logging.ILogger Log { get; } =
                Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
            public void Report(JobProgress progress) { }
            public IJobContext Child(string title, double weight = 1.0) => this;
        }
    }

    private class CapturingProgress : IProgress<OperationProgress>
    {
        public List<OperationProgress> Items { get; } = [];
        public virtual void Report(OperationProgress value) => Items.Add(value);
    }

    private sealed class CancelingProgress(RecordingJobs jobs, string stage) : CapturingProgress
    {
        public override void Report(OperationProgress value)
        {
            base.Report(value);
            if (value.Status == OperationStatus.Running && value.StageKey == stage)
                jobs.Cancel();
        }
    }
}
