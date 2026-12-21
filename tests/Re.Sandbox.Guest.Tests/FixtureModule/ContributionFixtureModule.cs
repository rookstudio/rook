using Re.Application.Doctor;
using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Sandbox.Guest.Fixture;

/// <summary>A module that registers one dynamic status provider, one doctor probe and one
/// content-sort provider through the guest configuration seams.</summary>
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
        builder.AddContentSortProvider(new ContributionSortProvider());
    }
}

/// <summary>A module whose content-sort provider returns deliberately malformed plans selected by
/// the request instance id, used to verify guest fail-closed result validation.</summary>
public sealed class DiagnosticSortFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-sort-modes";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddContentSortProvider(new DiagnosticSortProvider());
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

internal sealed class ContributionSortProvider : IContentSortProvider
{
    public string GameId => "eco:fixture-static";

    public Task<ContentSortPlan> PlanAsync(
        ContentSortProviderRequest request,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var entry in request.Entries)
        {
            if (entry.Enabled && !string.IsNullOrWhiteSpace(entry.Id) && seen.Add(entry.Id))
                order.Add(entry.Id);
        }
        return Task.FromResult(new ContentSortPlan(request.InstanceId, order, [], []));
    }
}

internal sealed class DiagnosticSortProvider : IContentSortProvider
{
    public string GameId => "eco:fixture-sort-modes";

    public Task<ContentSortPlan> PlanAsync(
        ContentSortProviderRequest request,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var order = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in request.Entries)
        {
            if (entry.Enabled && !string.IsNullOrWhiteSpace(entry.Id) && seen.Add(entry.Id))
                order.Add(entry.Id);
        }

        switch (request.InstanceId)
        {
            case "bad-instance":
                return Task.FromResult(new ContentSortPlan("other", order, [], []));
            case "bad-order":
                order.Add("missing");
                return Task.FromResult(new ContentSortPlan(request.InstanceId, order, [], []));
            case "duplicate-order":
                if (order.Count > 0)
                    order.Add(order[0]);
                return Task.FromResult(new ContentSortPlan(request.InstanceId, order, [], []));
            case "disabled-order":
                return Task.FromResult(new ContentSortPlan(request.InstanceId, ["off"], [], []));
            case "bad-conflict":
                return Task.FromResult(new ContentSortPlan(
                    request.InstanceId,
                    order,
                    [new ContentSortConflict("bogus", [order.FirstOrDefault() ?? "a"], "bad")],
                    []));
            case "missing-ref":
                return Task.FromResult(new ContentSortPlan(
                    request.InstanceId,
                    order,
                    [
                        new ContentSortConflict(
                            ContentSortConflictKinds.MissingMaster,
                            [order.FirstOrDefault() ?? "a", "absent"],
                            "missing master"),
                    ],
                    []));
            case "too-many-conflicts":
                return Task.FromResult(new ContentSortPlan(
                    request.InstanceId,
                    order,
                    // Mirrors GuestContributionLimits.MaxContentSortConflicts + 1; the fixture
                    // project intentionally does not reference Re.Sandbox.Guest.
                    Enumerable.Range(0, 65537)
                        .Select(_ => new ContentSortConflict(
                            ContentSortConflictKinds.Other,
                            [],
                            "conflict"))
                        .ToArray(),
                    []));
            case "oversized":
                return Task.FromResult(new ContentSortPlan(
                    request.InstanceId,
                    order,
                    [],
                    Enumerable.Repeat(new string('w', 1024), 64).ToArray()));
            case "throw":
                throw new InvalidOperationException("fixture sort boom");
            case "null":
                return Task.FromResult<ContentSortPlan>(null!);
            default:
                return Task.FromResult(new ContentSortPlan(request.InstanceId, order, [], []));
        }
    }
}
