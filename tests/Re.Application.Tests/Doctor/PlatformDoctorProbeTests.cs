using FluentAssertions;
using Re.Application.Doctor;
using Xunit;

namespace Re.Application.Tests.Doctor;

public sealed class PlatformDoctorProbeTests
{
    [Theory]
    [InlineData(ProductStateHealth.Ok, DoctorCodes.ProductStateOk, DoctorSeverity.Information)]
    [InlineData(ProductStateHealth.Absent, DoctorCodes.ProductStateAbsent, DoctorSeverity.Information)]
    [InlineData(ProductStateHealth.SchemaUnsupported, DoctorCodes.ProductStateSchemaUnsupported, DoctorSeverity.Error)]
    [InlineData(ProductStateHealth.Unreadable, DoctorCodes.ProductStateUnreadable, DoctorSeverity.Error)]
    public async Task ProductStateProbe_MapsHealthToStableCode(
        ProductStateHealth health, string code, DoctorSeverity severity)
    {
        var probe = new ProductStateDoctorProbe(new ProductState(health));

        var findings = await probe.InspectAsync();

        findings.Should().ContainSingle().Which.Should().Match<DoctorFinding>(item =>
            item.Code == code && item.Severity == severity);
    }

    [Fact]
    public async Task ProductStateProbe_SchemaUnsupported_HasNoAutomaticRepair()
    {
        var probe = new ProductStateDoctorProbe(new ProductState(ProductStateHealth.SchemaUnsupported));

        var finding = (await probe.InspectAsync()).Should().ContainSingle().Subject;

        finding.RepairDisposition.Should().Be(DoctorRepairDisposition.None);
        finding.Remediation.Should().Be(DoctorRemediations.UpgradeToSupportedSchema);
    }

    [Theory]
    [InlineData(MetadataCacheHealth.Ok, DoctorCodes.MetadataCacheOk, DoctorSeverity.Information)]
    [InlineData(MetadataCacheHealth.Absent, DoctorCodes.MetadataCacheAbsent, DoctorSeverity.Information)]
    [InlineData(MetadataCacheHealth.Unreadable, DoctorCodes.MetadataCacheUnreadable, DoctorSeverity.Warning)]
    public async Task MetadataCacheProbe_MapsHealthToStableCode(
        MetadataCacheHealth health, string code, DoctorSeverity severity)
    {
        var probe = new MetadataCacheDoctorProbe(new MetadataCache(health));

        var findings = await probe.InspectAsync();

        findings.Should().ContainSingle().Which.Should().Match<DoctorFinding>(item =>
            item.Code == code && item.Severity == severity);
    }

    [Fact]
    public async Task MetadataCacheProbe_Unreadable_IsReconstructibleManagedState()
    {
        var probe = new MetadataCacheDoctorProbe(new MetadataCache(MetadataCacheHealth.Unreadable));

        var finding = (await probe.InspectAsync()).Should().ContainSingle().Subject;

        finding.RepairDisposition.Should().Be(DoctorRepairDisposition.ManagedState);
        finding.Remediation.Should().Be(DoctorRemediations.RebuildMetadataCache);
    }

    [Theory]
    [InlineData(SecretVaultAvailability.Available, DoctorCodes.SecretVaultAvailable, DoctorSeverity.Information)]
    [InlineData(SecretVaultAvailability.Unavailable, DoctorCodes.SecretVaultUnavailable, DoctorSeverity.Warning)]
    [InlineData(SecretVaultAvailability.Unknown, DoctorCodes.SecretVaultAvailabilityUnknown, DoctorSeverity.Information)]
    public async Task SecretVaultProbe_MapsAvailabilityToStableCode(
        SecretVaultAvailability availability, string code, DoctorSeverity severity)
    {
        var inspection = new SecretVault(availability);
        var probe = new SecretVaultDoctorProbe(inspection);

        var findings = await probe.InspectAsync();

        findings.Should().ContainSingle().Which.Should().Match<DoctorFinding>(item =>
            item.Code == code && item.Severity == severity);
    }

    [Fact]
    public async Task SecretVaultProbe_UnavailableVault_IsAWarningNotAnError()
    {
        var doctor = new ProductDoctor(
            [new SecretVaultDoctorProbe(new SecretVault(SecretVaultAvailability.Unavailable))]);

        var report = await doctor.InspectAsync();

        report.IsHealthy.Should().BeTrue();
    }

    [Fact]
    public async Task PlatformProbes_PropagateCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var product = () => new ProductStateDoctorProbe(
            new ProductState(ProductStateHealth.Ok)).InspectAsync(cancellation.Token);
        var cache = () => new MetadataCacheDoctorProbe(
            new MetadataCache(MetadataCacheHealth.Ok)).InspectAsync(cancellation.Token);
        var vault = () => new SecretVaultDoctorProbe(
            new SecretVault(SecretVaultAvailability.Available)).InspectAsync(cancellation.Token);

        await product.Should().ThrowAsync<OperationCanceledException>();
        await cache.Should().ThrowAsync<OperationCanceledException>();
        await vault.Should().ThrowAsync<OperationCanceledException>();
    }

    private sealed class ProductState(ProductStateHealth health) : IProductStateInspection
    {
        public Task<ProductStateHealth> ReadHealthAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(health);
        }
    }

    private sealed class MetadataCache(MetadataCacheHealth health) : IMetadataCacheInspection
    {
        public Task<MetadataCacheHealth> ReadHealthAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(health);
        }
    }

    private sealed class SecretVault(SecretVaultAvailability availability) : ISecretVaultInspection
    {
        public Task<SecretVaultAvailability> ReadAvailabilityAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(availability);
        }
    }
}
