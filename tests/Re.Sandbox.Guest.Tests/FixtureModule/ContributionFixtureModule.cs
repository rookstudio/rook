using Re.Application.Doctor;
using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Sandbox.Guest.Fixture;

/// <summary>A module that registers one dynamic status provider and one doctor probe through the
/// guest configuration seams.</summary>
public sealed class ContributionFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-contributions";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddGame(new ContributionStaticGame());
        builder.Services.Require<IGameStatusRegistry>().AddProvider(new ContributionStatusProvider());
        builder.AddDoctorProbe(new ContributionDoctorProbe());
    }
}

/// <summary>A module whose doctor probe fails, used to verify guest error propagation.</summary>
public sealed class FailingProbeFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-doctor-fail";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddDoctorProbe(new FailingDoctorProbe());
    }
}

internal sealed class ContributionStaticGame : IGameStatus
{
    public string Id => "eco:fixture-static";

    public string DisplayName => "Contribution Static Game";

    public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
        Task.FromResult(new GameStatus(
            Id,
            DisplayName,
            true,
            "static-ready",
            [new ReadinessStep("Static loaded", true, null)]));
}

internal sealed class ContributionStatusProvider : IGameStatusProvider
{
    public Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // The duplicate entry proves the provider result dedupes deterministically first-wins.
        return Task.FromResult<IReadOnlyList<IGameStatus>>(
        [
            new ContributionDynamicGame(),
            new ContributionDynamicGame(),
            new ContributionDynamicPlainGame(),
        ]);
    }
}

internal sealed class ContributionDynamicGame :
    IGameStatus,
    IGameUpdate,
    IDiagnostics,
    IExternalStoreGame
{
    public const string GameId = "eco:fixture-dynamic";

    public string Id => GameId;

    public string DisplayName => "Contribution Dynamic Game";

    string IGameUpdate.GameId => Id;

    string IDiagnostics.GameId => Id;

    public bool RequiresCurrentVersion => true;

    public IReadOnlyList<string> ExternalStores { get; } = ["steam"];

    public Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new GameStatus(
            Id,
            DisplayName,
            true,
            "dynamic-ready",
            [new ReadinessStep("Dynamic loaded", true, null)]));
    }

    public Task<GameUpdateCheck> CheckAsync(string? instanceId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new GameUpdateCheck(
            Id,
            instanceId,
            "1.0",
            "2.0",
            true,
            false,
            "Dynamic update available"));
    }

    public Task<GameUpdateResult> ApplyAsync(
        GameUpdateRequest request,
        IProgress<GameUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _ = progress;
        return Task.FromResult(new GameUpdateResult(
            Id,
            request.InstanceId,
            true,
            "1.0",
            "2.0",
            "Dynamic updated"));
    }

    public Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<DiagnosticSource>>(
        [
            new DiagnosticSource("dynamic-log", DiagnosticSourceKinds.GameLog, "/tmp/dynamic.log"),
        ]);
    }

    public Task<DiagnosticReport> DiagnoseAsync(
        DiagnosticRequest request,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new DiagnosticReport(
            Id,
            request.InstanceId,
            "2026-01-01T00:00:00Z",
            [],
            ["dynamic-warning"]));
    }
}

internal sealed class ContributionDynamicPlainGame : IGameStatus
{
    public string Id => "eco:fixture-dynamic-plain";

    public string DisplayName => "Contribution Dynamic Plain";

    public Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new GameStatus(
            Id,
            DisplayName,
            true,
            "dynamic-plain-ready",
            [new ReadinessStep("Dynamic plain loaded", true, null)]));
    }
}

internal sealed class ContributionDoctorProbe : IDoctorProbe
{
    public string Id => "fixture.doctor";

    public DoctorArea Area => DoctorArea.Ecosystem;

    public Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<DoctorFinding>>(
        [
            new DoctorFinding(
                "fixture.ok",
                DoctorSeverity.Information,
                "fixture.remediation",
                DoctorRepairDisposition.ManagedState)
            {
                Message = "Fixture probe healthy",
                Details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["module"] = "fixture",
                },
            },
            new DoctorFinding("fixture.warning", DoctorSeverity.Warning)
            {
                Message = "Fixture probe warning",
            },
        ]);
    }
}

internal sealed class FailingDoctorProbe : IDoctorProbe
{
    public string Id => "fixture.doctor-fail";

    public DoctorArea Area => DoctorArea.Ecosystem;

    public Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default) =>
        Task.FromException<IReadOnlyList<DoctorFinding>>(
            new InvalidOperationException("fixture probe boom"));
}
