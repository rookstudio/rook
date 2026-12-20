using Re.Abi;
using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Sandbox.Guest.Fixture;

/// <summary>A module whose game contribution implements every optional HoYo-family capability,
/// plus a status-only game, for guest capability snapshot and invocation tests.</summary>
public sealed class CapabilityFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-capabilities";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddGame(new CapabilityFixtureGame());
        builder.AddGame(new CapabilityFixtureStatusOnlyGame());
    }
}

internal sealed class CapabilityFixtureGame :
    IGameStatus,
    IGameUpdate,
    IGameVerify,
    IDiagnostics,
    ICaptureSource,
    IExternalStoreGame
{
    internal const string GameId = "eco:capability";

    public string Id => GameId;

    public string DisplayName => "Capability Game";

    string IGameUpdate.GameId => Id;

    string IGameVerify.GameId => Id;

    string IDiagnostics.GameId => Id;

    string ICaptureSource.GameId => Id;

    public bool RequiresCurrentVersion => true;

    public IReadOnlyList<string> ExternalStores { get; } = ["steam", "hoyoplay"];

    public Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new GameStatus(
            Id,
            DisplayName,
            true,
            "capability-ready",
            [new ReadinessStep("Capability loaded", true, null)])
        {
            Capabilities = new GameCapabilities
            {
                ContributesInstances = true,
                CanLaunch = true,
                RequiresCurrentVersion = true,
            },
            Instances =
            [
                new LauncherInstanceView(
                    "default",
                    "Capability Instance",
                    Id,
                    "1.0",
                    Selected: true,
                    Installed: true,
                    PendingInstall: false,
                    AccountId: null),
            ],
            SelectedInstanceId = "default",
            InstallState = LauncherGameInstallState.Installed,
        });
    }

    public Task<GameUpdateCheck> CheckAsync(string? instanceId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(instanceId, "fail", StringComparison.Ordinal))
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.GameRunning,
                "The capability fixture game is running.");
        }

        return Task.FromResult(new GameUpdateCheck(
            Id,
            instanceId,
            "1.0",
            "2.0",
            true,
            true,
            "Update available")
        {
            Source = "official",
            Changes = ["one"],
        });
    }

    public Task<GameUpdateResult> ApplyAsync(
        GameUpdateRequest request,
        IProgress<GameUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(request.InstanceId, "fail", StringComparison.Ordinal))
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.NotOwned,
                "The external store owns the capability fixture game.");
        }

        if (string.Equals(request.InstanceId, "throw", StringComparison.Ordinal))
            throw new InvalidOperationException("capability apply boom");
        progress?.Report(new GameUpdateProgress("done", 1, 1, 1.0));
        return Task.FromResult(new GameUpdateResult(
            Id,
            request.InstanceId,
            true,
            "1.0",
            "2.0",
            "Updated")
        {
            Steps = ["download", "write"],
            Warnings = ["restart-game"],
        });
    }

    public Task<GameVerifyResult> VerifyAsync(string? instanceId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(instanceId, "fail", StringComparison.Ordinal))
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.VerifyFailed,
                "Verification refused by the capability fixture.");
        }

        return Task.FromResult(new GameVerifyResult(
            Id,
            instanceId,
            true,
            3,
            0,
            0,
            "Verified")
        {
            Warnings = ["no-hashes"],
        });
    }

    public Task<GameVerifyResult> RepairAsync(
        GameRepairRequest request,
        IProgress<GameUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(request.InstanceId, "fail", StringComparison.Ordinal))
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.RepairRequired,
                "Repair refused by the capability fixture.");
        }

        _ = progress;
        return Task.FromResult(new GameVerifyResult(
            Id,
            request.InstanceId,
            true,
            3,
            0,
            1,
            "Repaired")
        {
            Findings =
            [
                new GameVerifyFinding("missing", "Replaced one file", "data/file.bin")
                {
                    Repaired = true,
                },
            ],
        });
    }

    public Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(instanceId, "missing", StringComparison.Ordinal))
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.NoInstance,
                "The capability fixture instance is missing.");
        }

        IReadOnlyList<DiagnosticSource> sources =
        [
            new DiagnosticSource("log", DiagnosticSourceKinds.GameLog, "/var/log/capability.log", "Capability log")
            {
                Root = "/var/log",
            },
        ];
        return Task.FromResult(sources);
    }

    public Task<DiagnosticReport> DiagnoseAsync(
        DiagnosticRequest request,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(request.SourceId, "bad", StringComparison.Ordinal))
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.NoSource,
                "The capability fixture source is missing.");
        }

        return Task.FromResult(new DiagnosticReport(
            Id,
            request.InstanceId,
            "2026-01-01T00:00:00Z",
            [
                new DiagnosticFinding(
                    "capability.test",
                    DiagnosticSeverities.Warning,
                    "Capability finding",
                    "Fixture detail",
                    "rl capability"),
            ],
            ["fixture-warning"]));
    }

    public Task<IReadOnlyList<CaptureRoot>> ListRootsAsync(
        CaptureSourceRequest request,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(request.InstanceId, "fail", StringComparison.Ordinal))
        {
            throw new CaptureException(
                CaptureErrorCodes.NoSource,
                "The capability fixture has no capture root.");
        }

        IReadOnlyList<CaptureRoot> roots =
        [
            new CaptureRoot(
                "screenshots",
                request.InstanceId,
                "/var/captures",
                [".png"],
                "Screenshots")
            {
                MediaKind = CaptureMediaKinds.Image,
            },
        ];
        return Task.FromResult(roots);
    }
}

internal sealed class CapabilityFixtureStatusOnlyGame : IGameStatus
{
    public string Id => "eco:capability-plain";

    public string DisplayName => "Capability Plain Game";

    public Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new GameStatus(
            Id,
            DisplayName,
            true,
            "plain-ready",
            [new ReadinessStep("Plain loaded", true, null)]));
    }
}
