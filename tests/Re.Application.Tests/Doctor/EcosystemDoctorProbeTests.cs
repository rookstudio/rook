using FluentAssertions;
using Re.Application.Doctor;
using Xunit;

namespace Re.Application.Tests.Doctor;

public sealed class EcosystemDoctorProbeTests
{
    [Fact]
    public async Task InstanceStorageProbe_NoInstances_IsHealthyOk()
    {
        var probe = new InstanceStorageDoctorProbe(new Inventory());

        var findings = await probe.InspectAsync();

        findings.Should().ContainSingle().Which.Code.Should().Be(DoctorCodes.InstanceStorageOk);
    }

    [Fact]
    public async Task InstanceStorageProbe_AllHealthyInstances_IsHealthyOk()
    {
        var probe = new InstanceStorageDoctorProbe(new Inventory(
            Instance("main"), Instance("second")));

        var findings = await probe.InspectAsync();

        findings.Should().ContainSingle().Which.Code.Should().Be(DoctorCodes.InstanceStorageOk);
    }

    [Fact]
    public async Task InstanceStorageProbe_OutdatedLayout_WarnsWithUserOwnedDisposition()
    {
        var probe = new InstanceStorageDoctorProbe(new Inventory(
            Instance("main", layoutOutdated: true)));

        var finding = (await probe.InspectAsync()).Should().ContainSingle().Subject;

        finding.Code.Should().Be(DoctorCodes.InstanceStorageLayoutOutdated);
        finding.Severity.Should().Be(DoctorSeverity.Warning);
        finding.Remediation.Should().Be(DoctorRemediations.MigrateInstanceLayout);
        finding.RepairDisposition.Should().Be(DoctorRepairDisposition.UserOwnedData);
    }

    [Fact]
    public async Task InstanceStorageProbe_PendingSeal_WarnsWithExplicitRecovery()
    {
        var probe = new InstanceStorageDoctorProbe(new Inventory(
            Instance("main", installIncomplete: true)));

        var finding = (await probe.InspectAsync()).Should().ContainSingle().Subject;

        finding.Code.Should().Be(DoctorCodes.InstanceStorageInstallIncomplete);
        finding.Severity.Should().Be(DoctorSeverity.Warning);
        finding.Remediation.Should().Be(DoctorRemediations.RepairInstall);
        finding.RepairDisposition.Should().Be(DoctorRepairDisposition.ExplicitRecovery);
    }

    [Fact]
    public async Task InstanceStorageProbe_MultipleConditions_AggregatesOneFindingPerCondition()
    {
        var probe = new InstanceStorageDoctorProbe(new Inventory(
            Instance("a", layoutOutdated: true),
            Instance("b", layoutOutdated: true),
            Instance("c", installIncomplete: true)));

        var findings = await probe.InspectAsync();

        findings.Select(item => item.Code).Should().BeEquivalentTo(
        [
            DoctorCodes.InstanceStorageLayoutOutdated,
            DoctorCodes.InstanceStorageInstallIncomplete,
        ]);
    }

    [Fact]
    public async Task JavaRuntimeProbe_MissingExplicitTarget_WarnsWithoutAutomaticRepair()
    {
        var probe = new JavaRuntimeDoctorProbe(new Inventory(
            Instance("main", explicitJavaTargetMissing: true)));

        var finding = (await probe.InspectAsync()).Should().ContainSingle().Subject;

        finding.Code.Should().Be(DoctorCodes.JavaRuntimeExplicitTargetMissing);
        finding.Severity.Should().Be(DoctorSeverity.Warning);
        finding.Remediation.Should().Be(DoctorRemediations.ReselectJavaRuntime);
        finding.RepairDisposition.Should().Be(DoctorRepairDisposition.None);
    }

    [Fact]
    public async Task JavaRuntimeProbe_NoMissingTarget_IsHealthyOk()
    {
        var probe = new JavaRuntimeDoctorProbe(new Inventory(Instance("main")));

        var findings = await probe.InspectAsync();

        findings.Should().ContainSingle().Which.Code.Should().Be(DoctorCodes.JavaRuntimeOk);
    }

    [Fact]
    public async Task JavaRuntimeProbe_ManagedRuntimePending_WarnsWithManagedStateInstall()
    {
        var probe = new JavaRuntimeDoctorProbe(new Inventory(
            Instance("main", managedJavaRuntimePending: true)));

        var finding = (await probe.InspectAsync()).Should().ContainSingle().Subject;

        finding.Code.Should().Be(DoctorCodes.JavaRuntimeManagedRuntimePending);
        finding.Severity.Should().Be(DoctorSeverity.Warning);
        finding.Remediation.Should().Be(DoctorRemediations.InstallManagedJavaRuntime);
        finding.RepairDisposition.Should().Be(DoctorRepairDisposition.ManagedState);
    }

    [Fact]
    public async Task JavaRuntimeProbe_ManagedRuntimeUnresolved_WarnsWithReselectAndNoRepair()
    {
        var probe = new JavaRuntimeDoctorProbe(new Inventory(
            Instance("main", managedJavaRuntimeUnresolved: true)));

        var finding = (await probe.InspectAsync()).Should().ContainSingle().Subject;

        finding.Code.Should().Be(DoctorCodes.JavaRuntimeManagedRuntimeUnresolved);
        finding.Severity.Should().Be(DoctorSeverity.Warning);
        finding.Remediation.Should().Be(DoctorRemediations.ReselectJavaRuntime);
        finding.RepairDisposition.Should().Be(DoctorRepairDisposition.None);
    }

    [Fact]
    public async Task JavaRuntimeProbe_MultipleConditions_AggregatesOneFindingPerCondition()
    {
        var probe = new JavaRuntimeDoctorProbe(new Inventory(
            Instance("a", explicitJavaTargetMissing: true),
            Instance("b", managedJavaRuntimePending: true),
            Instance("c", managedJavaRuntimeUnresolved: true)));

        var findings = await probe.InspectAsync();

        findings.Select(item => item.Code).Should().BeEquivalentTo(
        [
            DoctorCodes.JavaRuntimeExplicitTargetMissing,
            DoctorCodes.JavaRuntimeManagedRuntimePending,
            DoctorCodes.JavaRuntimeManagedRuntimeUnresolved,
        ]);
    }

    [Fact]
    public async Task ContentGenerationProbe_PendingContent_WarnsWithManagedState()
    {
        var probe = new ContentGenerationDoctorProbe(new Inventory(
            Instance("main", contentPending: true)));

        var finding = (await probe.InspectAsync()).Should().ContainSingle().Subject;

        finding.Code.Should().Be(DoctorCodes.ContentGenerationPending);
        finding.Severity.Should().Be(DoctorSeverity.Warning);
        finding.Remediation.Should().Be(DoctorRemediations.ApplyDesiredContent);
        finding.RepairDisposition.Should().Be(DoctorRepairDisposition.ManagedState);
    }

    [Fact]
    public async Task ContentGenerationProbe_NoPendingContent_IsHealthyOk()
    {
        var probe = new ContentGenerationDoctorProbe(new Inventory(Instance("main")));

        var findings = await probe.InspectAsync();

        findings.Should().ContainSingle().Which.Code.Should().Be(DoctorCodes.ContentGenerationOk);
    }

    [Fact]
    public async Task EcosystemWarnings_DoNotFlipReportUnhealthy()
    {
        var inventory = new Inventory(
            Instance("main", layoutOutdated: true, installIncomplete: true,
                contentPending: true, explicitJavaTargetMissing: true));
        var doctor = new ProductDoctor(
        [
            new InstanceStorageDoctorProbe(inventory),
            new JavaRuntimeDoctorProbe(inventory),
            new ContentGenerationDoctorProbe(inventory),
        ]);

        var report = await doctor.InspectAsync();

        report.IsHealthy.Should().BeTrue();
    }

    [Fact]
    public async Task EcosystemProbes_PropagateCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var inventory = new Inventory(Instance("main"));

        var storage = () => new InstanceStorageDoctorProbe(inventory).InspectAsync(cancellation.Token);
        var java = () => new JavaRuntimeDoctorProbe(inventory).InspectAsync(cancellation.Token);
        var content = () => new ContentGenerationDoctorProbe(inventory).InspectAsync(cancellation.Token);

        await storage.Should().ThrowAsync<OperationCanceledException>();
        await java.Should().ThrowAsync<OperationCanceledException>();
        await content.Should().ThrowAsync<OperationCanceledException>();
    }

    private static EcosystemInstanceHealth Instance(
        string id,
        bool layoutOutdated = false,
        bool installIncomplete = false,
        bool contentPending = false,
        bool explicitJavaTargetMissing = false,
        bool managedJavaRuntimePending = false,
        bool managedJavaRuntimeUnresolved = false) =>
        new(id, layoutOutdated, installIncomplete, contentPending, explicitJavaTargetMissing,
            managedJavaRuntimePending, managedJavaRuntimeUnresolved);

    private sealed class Inventory(params EcosystemInstanceHealth[] instances)
        : IInstanceInventoryInspection
    {
        public Task<IReadOnlyList<EcosystemInstanceHealth>> ReadAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<EcosystemInstanceHealth>>(instances);
        }
    }
}
