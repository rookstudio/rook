using System.Text.Json;
using FluentAssertions;
using Re.Application.Doctor;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Product;
using Xunit;

namespace Re.Application.Tests.Doctor;

public sealed class ProductDoctorTests
{
    [Fact]
    public async Task Inspect_AggregatesEveryProductSubsystem()
    {
        var probes = Enum.GetValues<DoctorArea>()
            .Select(area => new Probe(area.ToString(), area,
                [new DoctorFinding("ok", DoctorSeverity.Information)]));

        var report = await new ProductDoctor(probes).InspectAsync();

        report.Diagnostics.Select(item => item.Area).Should()
            .BeEquivalentTo(Enum.GetValues<DoctorArea>());
        report.IsHealthy.Should().BeTrue();
        report.Truncated.Should().BeFalse();
    }

    [Fact]
    public async Task Inspect_BoundsDiagnostics()
    {
        var findings = Enumerable.Range(0, 20)
            .Select(index => new DoctorFinding($"finding-{index}", DoctorSeverity.Warning))
            .ToArray();

        var report = await new ProductDoctor(
            [new Probe("product-state", DoctorArea.ProductState, findings)],
            diagnosticLimit: 5).InspectAsync();

        report.Diagnostics.Should().HaveCount(5);
        report.Truncated.Should().BeTrue();
    }

    [Fact]
    public async Task Inspect_PropagatesCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var doctor = new ProductDoctor(
            [new Probe("journal", DoctorArea.EffectJournal, [], cancellation)]);

        var act = () => doctor.InspectAsync(cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ProbeFailure_DropsExceptionMessageAndSecretSentinel()
    {
        const string sentinel = "refresh-token-sentinel";
        var doctor = new ProductDoctor(
            [new ThrowingProbe("vault", DoctorArea.SecretVault, sentinel)]);

        var report = await doctor.InspectAsync();
        var json = JsonSerializer.Serialize(report);

        report.Diagnostics.Should().ContainSingle().Which.Code.Should().Be("probe-failed");
        json.Should().NotContain(sentinel);
        json.ToLowerInvariant().Should().NotContain("token").And.NotContain("secretref");
    }

    [Fact]
    public async Task OneMalformedFindingBecomesAProbeFailureWithoutHidingTheReport()
    {
        var doctor = new ProductDoctor(
        [
            new Probe(
                "module-load",
                DoctorArea.Ecosystem,
                [
                    new DoctorFinding(string.Empty, DoctorSeverity.Warning),
                    new DoctorFinding("healthy", DoctorSeverity.Information),
                ]),
            new Probe(
                "product-state",
                DoctorArea.ProductState,
                [new DoctorFinding("state-ok", DoctorSeverity.Information)]),
        ]);

        var report = await doctor.InspectAsync();

        report.Diagnostics.Should().Contain(item =>
            item.Code == DoctorCodes.ProbeFailed
            && item.Probe == "module-load"
            && item.Message!.Contains("invalid finding", StringComparison.Ordinal));
        report.Diagnostics.Should().Contain(item =>
            item.Code == "healthy" && item.Probe == "module-load");
        report.Diagnostics.Should().Contain(item =>
            item.Code == "state-ok" && item.Probe == "product-state");
        report.Diagnostics.Should().OnlyContain(item => item.Code != string.Empty);
    }

    [Fact]
    public void ModuleLoadErrors_KeepOnlyAValidatedModuleId()
    {
        const string path = "/home/fixture/secret-store/modules/example.dll";
        const string exception = "System.IO.FileNotFoundException: access denied";

        var findings = ModuleLoadFindings.FromErrors(
        [
            $"Module 'example' assembly '{path}' is missing.",
            $"Module manifest '{path}.json' could not be read: {exception}",
            $"Module '../{path}' registration failed: {exception}",
        ]);

        findings.Should().HaveCount(3);
        findings.Should().OnlyContain(item =>
            item.Code == DoctorCodes.ModuleLoadFailed
            && item.Severity == DoctorSeverity.Warning
            && item.Remediation == DoctorRemediations.RetryOrInspectSubsystem
            && item.RepairDisposition == DoctorRepairDisposition.None);
        findings[0].Message.Should().Be("Module 'example' failed to load.");
        findings[0].Details!["module"].Should().Be("example");
        findings[1].Message.Should().Be(ModuleLoadFindings.GenericMessage);
        findings[1].Details.Should().BeNull();
        findings[2].Message.Should().Be(ModuleLoadFindings.GenericMessage);
        findings[2].Details.Should().BeNull();

        var json = JsonSerializer.Serialize(findings);
        json.Should().NotContain(path)
            .And.NotContain("FileNotFoundException")
            .And.NotContain("access denied");
    }

    [Fact]
    public async Task ModuleLoadFailure_RedactsProbeEvidenceFromReportAndView()
    {
        const string path = "/home/fixture/secret-store/modules/example.dll";
        const string exception = "System.IO.FileNotFoundException: access denied";
        var raw = new DoctorFinding(
            DoctorCodes.ModuleLoadFailed,
            DoctorSeverity.Error,
            path,
            DoctorRepairDisposition.ExplicitRecovery)
        {
            Message = $"Module manifest '{path}' could not be read: {exception}",
            Details = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["module"] = path,
                ["exception"] = exception,
            },
        };
        var doctor = new ProductDoctor(
            [new Probe("module-load", DoctorArea.Ecosystem, [raw])]);

        var report = await doctor.InspectAsync();
        var diagnostic = report.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Remediation.Should().Be(DoctorRemediations.RetryOrInspectSubsystem);
        diagnostic.Message.Should().Be(ModuleLoadFindings.GenericMessage);
        diagnostic.Details.Should().BeNull();
        diagnostic.Severity.Should().Be(DoctorSeverity.Error);
        diagnostic.RepairDisposition.Should().Be(DoctorRepairDisposition.ExplicitRecovery);

        var json = JsonSerializer.Serialize(report);
        json.Should().NotContain(path)
            .And.NotContain("FileNotFoundException")
            .And.NotContain("access denied");

        var view = new LauncherDoctorView(
            report.IsHealthy,
            report.Truncated,
            report.Diagnostics.Select(item => new LauncherDoctorDiagnosticView(
                item.Area.ToString(),
                item.Probe,
                item.Code,
                item.Severity.ToString(),
                item.Remediation,
                item.RepairDisposition.ToString())
            {
                Message = item.Message,
                Details = item.Details,
            }).ToArray());
        var viewJson = JsonSerializer.Serialize(view);
        viewJson.Should().NotContain(path)
            .And.NotContain("FileNotFoundException")
            .And.NotContain("access denied");
    }

    [Fact]
    public async Task ModuleLoadFailure_KeepsValidatedModuleId()
    {
        var report = await new ProductDoctor(
        [
            new Probe(
                "module-load",
                DoctorArea.Ecosystem,
                ModuleLoadFindings.FromErrors(
                    ["Module 'example' assembly '/secret/example.dll' is missing."])),
        ]).InspectAsync();

        var diagnostic = report.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Message.Should().Be("Module 'example' failed to load.");
        diagnostic.Details!["module"].Should().Be("example");
        diagnostic.Remediation.Should().Be(DoctorRemediations.RetryOrInspectSubsystem);
    }

    [Fact]
    public async Task Inspect_SortsBeforeApplyingDiagnosticLimit()
    {
        var doctor = new ProductDoctor(
        [
            new Probe("zeta", DoctorArea.StorageCapacity,
            [
                new DoctorFinding("z-code", DoctorSeverity.Warning),
                new DoctorFinding("a-code", DoctorSeverity.Warning),
            ]),
            new Probe("beta", DoctorArea.ProductState,
                [new DoctorFinding("b-code", DoctorSeverity.Warning)]),
            new Probe("alpha", DoctorArea.ProductState,
                [new DoctorFinding("c-code", DoctorSeverity.Warning)]),
        ], diagnosticLimit: 3);

        var report = await doctor.InspectAsync();

        report.Diagnostics.Select(item => (item.Area, item.Probe, item.Code)).Should().Equal(
            (DoctorArea.ProductState, "alpha", "c-code"),
            (DoctorArea.ProductState, "beta", "b-code"),
            (DoctorArea.StorageCapacity, "zeta", "a-code"));
        report.Truncated.Should().BeTrue();
    }

    [Fact]
    public async Task EffectJournalProbe_ReportsOnlyStableStateCodes()
    {
        var healthy = await new EffectJournalDoctorProbe(new Journal()).InspectAsync();
        var unclosed = await new EffectJournalDoctorProbe(new Journal(UnclosedEntry())).InspectAsync();

        healthy.Should().ContainSingle().Which.Code.Should().Be(DoctorCodes.EffectJournalOk);
        unclosed.Should().ContainSingle().Which.Should().Be(new DoctorFinding(
            DoctorCodes.EffectJournalUnclosedIntent,
            DoctorSeverity.Error,
            DoctorRemediations.ResolveUnclosedIntent,
            DoctorRepairDisposition.ExplicitRecovery));
    }

    [Theory]
    [InlineData(null, DoctorCodes.StorageCapacityUnknown, DoctorSeverity.Warning)]
    [InlineData(0L, DoctorCodes.StorageCapacityExhausted, DoctorSeverity.Error)]
    [InlineData(1L, DoctorCodes.StorageCapacityOk, DoctorSeverity.Information)]
    public async Task StorageCapacityProbe_MapsRealmAnswerToStableCode(
        long? capacity,
        string code,
        DoctorSeverity severity)
    {
        var finding = await new StorageCapacityDoctorProbe(new Realm(capacity)).InspectAsync();

        finding.Should().ContainSingle().Which.Should().Match<DoctorFinding>(item =>
            item.Code == code && item.Severity == severity);
    }

    [Fact]
    public async Task StorageCapacityProbe_CrossVolume_AddsAWarningAlongsideCapacity()
    {
        var probe = new StorageCapacityDoctorProbe(new Capacity(1), new Volume(false));

        var findings = await probe.InspectAsync();

        findings.Select(item => item.Code).Should().Equal(
            DoctorCodes.StorageCapacityOk, DoctorCodes.StorageCapacityCrossVolume);
        var crossVolume = findings.Last();
        crossVolume.Severity.Should().Be(DoctorSeverity.Warning);
        crossVolume.Remediation.Should().Be(DoctorRemediations.RelocateStoreToWorldVolume);
    }

    [Fact]
    public async Task StorageCapacityProbe_SameVolume_ReportsCapacityAlone()
    {
        var probe = new StorageCapacityDoctorProbe(new Capacity(1), new Volume(true));

        var findings = await probe.InspectAsync();

        findings.Should().ContainSingle().Which.Code.Should().Be(DoctorCodes.StorageCapacityOk);
    }

    [Fact]
    public async Task StorageCapacityProbe_UndeterminableVolume_ReportsCapacityAlone()
    {
        var probe = new StorageCapacityDoctorProbe(new Capacity(1), new Volume(null));

        var findings = await probe.InspectAsync();

        findings.Should().ContainSingle().Which.Code.Should().Be(DoctorCodes.StorageCapacityOk);
    }

    [Fact]
    public async Task StorageCapacityProbe_OverTarget_AddsAWarningWithEvidence()
    {
        var probe = new StorageCapacityDoctorProbe(
            new Capacity(1),
            new Volume(true),
            new Targets(new ContentStoreRootUsage("/store", 2, 100, 50, 1000)));

        var findings = await probe.InspectAsync();

        findings.Select(item => item.Code).Should().Equal(
            DoctorCodes.StorageCapacityOk, DoctorCodes.StorageTargetExceeded);
        var exceeded = findings.Last();
        exceeded.Severity.Should().Be(DoctorSeverity.Warning);
        exceeded.Remediation.Should().Be(DoctorRemediations.RebalanceStorageTargets);
        var details = exceeded.Details!;
        details["root"].Should().Be("/store");
        details["bytes"].Should().Be("100");
        details["targetBytes"].Should().Be("50");
    }

    [Fact]
    public async Task StorageCapacityProbe_WithinTarget_ReportsCapacityAlone()
    {
        var probe = new StorageCapacityDoctorProbe(
            new Capacity(1),
            new Volume(true),
            new Targets(new ContentStoreRootUsage("/store", 2, 50, 50, 1000)));

        var findings = await probe.InspectAsync();

        findings.Should().ContainSingle().Which.Code.Should().Be(DoctorCodes.StorageCapacityOk);
    }

    [Fact]
    public async Task BuiltInProbes_PropagateCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var journal = () => new EffectJournalDoctorProbe(new Journal()).InspectAsync(cancellation.Token);
        var capacity = () => new StorageCapacityDoctorProbe(new Realm(1)).InspectAsync(cancellation.Token);

        await journal.Should().ThrowAsync<OperationCanceledException>();
        await capacity.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task GenericDoctor_DoesNotNeedOrInvokeASecretVault()
    {
        var vault = new RejectingSecretVaultProbe();

        var report = await new ProductDoctor([vault]).InspectAsync();

        report.IsHealthy.Should().BeTrue();
        vault.SecretOperationCount.Should().Be(0);
    }

    [Fact]
    public void Repair_ExcludesUserDataAndIndeterminateProcessReplay()
    {
        var report = new DoctorReport(
        [
            Diagnostic("cache", DoctorRepairDisposition.ManagedState, "rebuild-cache"),
            Diagnostic("intent", DoctorRepairDisposition.ExplicitRecovery, "close-intent"),
            Diagnostic("save", DoctorRepairDisposition.UserOwnedData, "replace-save"),
            Diagnostic("process", DoctorRepairDisposition.IndeterminateProcess, "replay-process"),
        ], false);

        var proposal = DoctorRepairPlanner.Plan(report);

        proposal.Actions.Select(item => item.FindingCode).Should().Equal("cache", "intent");
        proposal.Actions.Select(item => item.Remediation).Should()
            .NotContain("replace-save")
            .And.NotContain("replay-process");
        proposal.Excluded.Select(item => item.Code).Should().Equal("save", "process");
    }

    private static DoctorDiagnostic Diagnostic(
        string code,
        DoctorRepairDisposition disposition,
        string remediation) =>
        new(DoctorArea.EffectJournal, "fixture", code, DoctorSeverity.Error, remediation, disposition);

    private sealed class Probe(
        string id,
        DoctorArea area,
        IReadOnlyList<DoctorFinding> findings,
        CancellationTokenSource? cancel = null) : IDoctorProbe
    {
        public string Id => id;
        public DoctorArea Area => area;

        public Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
        {
            cancel?.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(findings);
        }
    }

    [Fact]
    public async Task NullProbeFindingsAreAProbeFailureNotACrash()
    {
        var report = await new ProductDoctor(
            [new NullProbe("broken", DoctorArea.ProductState)]).InspectAsync();

        report.Diagnostics.Should().ContainSingle()
            .Which.Code.Should().Be(DoctorCodes.ProbeFailed);
        report.IsHealthy.Should().BeFalse();
    }

    private sealed class ThrowingProbe(string id, DoctorArea area, string message) : IDoctorProbe
    {
        public string Id => id;
        public DoctorArea Area => area;
        public Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default) =>
            throw new InvalidOperationException(message);
    }

    private sealed class NullProbe(string id, DoctorArea area) : IDoctorProbe
    {
        public string Id => id;
        public DoctorArea Area => area;

        public Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DoctorFinding>>(null!);
    }

    private sealed class Journal(params JournalEntry[] entries) : IJournal
    {
        public Task WriteIntentsAsync(
            OperationId operation,
            IReadOnlyList<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)> steps,
            CancellationToken ct) => throw new InvalidOperationException("write forbidden");

        public Task WriteOutcomesAsync(
            OperationId operation,
            IReadOnlyList<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)> steps,
            CancellationToken ct) => throw new InvalidOperationException("write forbidden");

        public Task<IReadOnlyList<JournalEntry>> UnclosedAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<JournalEntry>>(entries);
        }

        public Task<IReadOnlyList<JournalEntry>> ReadAllAsync(CancellationToken ct) =>
            throw new InvalidOperationException("broad read forbidden");

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Realm(long? capacity) : IRealm
    {
        public RealmFeatures Features => default;

        public Task<long?> CapacityAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(capacity);
        }

        public Task<Fingerprint?> FingerprintAsync(
            string target, string? algorithm, CancellationToken ct) =>
            throw new InvalidOperationException("content read forbidden");

        public Task StageAsync(StepId step, ReadOnlyMemory<byte> content, CancellationToken ct) =>
            throw new InvalidOperationException("write forbidden");

        public Task<Materialization> CommitAsync(
            StepId step, string target, Fingerprint? promised, CancellationToken ct) =>
            throw new InvalidOperationException("write forbidden");

        public Task<bool> HasStagedAsync(StepId step, CancellationToken ct) =>
            throw new InvalidOperationException("staging read forbidden");

        public Task DiscardAsync(StepId step, CancellationToken ct) =>
            throw new InvalidOperationException("write forbidden");
    }

    private sealed class RejectingSecretVaultProbe : ISecretVaultDoctorProbe
    {
        public int SecretOperationCount { get; private set; }
        public string Id => "vault-availability";
        public DoctorArea Area => DoctorArea.SecretVault;

        public Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<DoctorFinding>>(
                [new DoctorFinding("vault-availability-unknown", DoctorSeverity.Information)]);
        }
    }

    private sealed class Capacity(long? capacity) : IStorageCapacityInspection
    {
        public Task<long?> ReadCapacityAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(capacity);
        }
    }

    private sealed class Volume(bool? shares) : IStorageVolumeInspection
    {
        public Task<bool?> ReadStoreSharesWorldVolumeAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(shares);
        }
    }

    private sealed class Targets(params ContentStoreRootUsage[] roots) : IStorageTargetInspection
    {
        public Task<IReadOnlyList<ContentStoreRootUsage>> ReadRootUsageAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<ContentStoreRootUsage>>(roots);
        }
    }

    private static JournalEntry UnclosedEntry() => new(
        1,
        new OperationId("operation"),
        new StepId("step"),
        JournalKind.Intent,
        [],
        new Dictionary<string, string>());
}
