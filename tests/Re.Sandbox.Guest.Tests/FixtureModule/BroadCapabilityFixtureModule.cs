using Re.Abi;
using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Sandbox.Guest.Fixture;

/// <summary>A module whose game contribution implements every game-capability interface in the
/// product contracts, plus a status-only game, for extended guest capability tests.</summary>
public sealed class BroadCapabilityFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-broad";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddGame(new BroadCapabilityGame());
        builder.AddGame(new BroadPlainGame());
    }
}

/// <summary>A provider module that returns the broad and plain games on every read, for dynamic
/// provider capability and providerIndex tests.</summary>
public sealed class BroadProviderFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-broad-provider";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var registry = builder.Services.Find<IGameStatusRegistry>()
            ?? throw new InvalidOperationException("The fixture needs a game status registry.");
        registry.AddProvider(new BroadStatusProvider());
    }
}

internal sealed class BroadStatusProvider : IGameStatusProvider
{
    public Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<IGameStatus> games = [new BroadCapabilityGame(), new BroadPlainGame()];
        return Task.FromResult(games);
    }
}

/// <summary>A module whose game reports an oversized conflict-kind map; registration must fail
/// closed instead of advertising a truncated map.</summary>
public sealed class InvalidMetadataFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-invalid-meta";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddGame(new OversizedConflictMapGame());
    }
}

/// <summary>A module whose game returns null content-edit metadata; registration must fail
/// closed instead of advertising a default edit view.</summary>
public sealed class NullEditsFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-null-edits";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddGame(new NullEditsGame());
    }
}

/// <summary>A module whose game's conflict-kind metadata getter throws; registration must fail
/// closed with a clear load failure.</summary>
public sealed class BrokenMetadataFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-broken-meta";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddGame(new BrokenConflictMapGame());
    }
}

internal sealed class BroadCapabilityGame :
    IGameStatus,
    IGameUpdate,
    IGameVerify,
    IDiagnostics,
    ICaptureSource,
    IExternalStoreGame,
    IBackupGame,
    ISaveGame,
    IContentGame,
    IContentApply,
    IContentEdit,
    IContentConflictKindSource,
    IContentUpdate,
    IContentDeployment,
    IContentDeploymentIngest,
    IContentInstaller,
    IContentPackLifecycle,
    IGameTargetSwitch,
    IGameTargetLifecycle,
    IGameVersions
{
    internal const string BroadGameId = "eco:broad";

    private static readonly ContentConflictKindMap ConflictAliases = new(
        new KeyValuePair<string, string>[]
        {
            new("missing-dependency", ContentSortConflictKinds.MissingMaster),
            new("duplicate-package-id", ContentSortConflictKinds.Duplicate),
            new("cycle", ContentSortConflictKinds.Cycle),
        });

    public string Id => BroadGameId;

    public string DisplayName => "Broad Capability Game";

    public string GameId => BroadGameId;

    public bool RequiresCurrentVersion => true;

    public IReadOnlyList<string> ExternalStores => ["steam", "hoyoplay"];

    public ContentEditView Edits => new(Enabled: true, Order: true, Sort: true);

    public ContentConflictKindMap ConflictKindMap => ConflictAliases;

    public Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new GameStatus(
            Id,
            DisplayName,
            true,
            "broad-ready",
            [new ReadinessStep("Broad capabilities loaded", true, null)])
        {
            Capabilities = new GameCapabilities
            {
                ContributesInstances = true,
                CanLaunch = true,
                RequiresCurrentVersion = true,
            },
        });
    }

    Task<GameUpdateCheck> IGameUpdate.CheckAsync(string? instanceId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(instanceId, "update-fail", StringComparison.Ordinal))
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.GameRunning,
                "Broad fixture game is running.");
        }

        return Task.FromResult(new GameUpdateCheck(
            Id,
            instanceId,
            "1.0",
            "2.0",
            Available: true,
            Mandatory: true,
            "Update available")
        {
            Source = "official",
            Changes = ["one"],
        });
    }

    Task<GameUpdateResult> IGameUpdate.ApplyAsync(
        GameUpdateRequest request,
        IProgress<GameUpdateProgress>? progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        progress?.Report(new GameUpdateProgress("done", 1, 1, 1.0));
        return Task.FromResult(new GameUpdateResult(
            Id,
            request.InstanceId,
            Updated: true,
            "1.0",
            "2.0",
            "Updated")
        {
            Steps = ["download", "write"],
            Warnings = ["restart-game"],
        });
    }

    Task<GameVerifyResult> IGameVerify.VerifyAsync(string? instanceId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new GameVerifyResult(
            Id,
            instanceId,
            Complete: true,
            3,
            0,
            0,
            "Verified")
        {
            Warnings = ["no-hashes"],
        });
    }

    Task<GameVerifyResult> IGameVerify.RepairAsync(
        GameRepairRequest request,
        IProgress<GameUpdateProgress>? progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _ = progress;
        return Task.FromResult(new GameVerifyResult(
            Id,
            request.InstanceId,
            Complete: true,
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

    Task<IReadOnlyList<DiagnosticSource>> IDiagnostics.ListSourcesAsync(
        string instanceId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<DiagnosticSource> sources =
        [
            new DiagnosticSource("log", DiagnosticSourceKinds.GameLog, "/var/log/broad.log", "Broad log")
            {
                Root = "/var/log",
            },
        ];
        return Task.FromResult(sources);
    }

    Task<DiagnosticReport> IDiagnostics.DiagnoseAsync(
        DiagnosticRequest request,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new DiagnosticReport(
            Id,
            request.InstanceId,
            "2026-01-01T00:00:00Z",
            [
                new DiagnosticFinding(
                    "broad.test",
                    DiagnosticSeverities.Warning,
                    "Broad finding",
                    "Fixture detail",
                    "rl broad"),
            ],
            ["broad-warning"]));
    }

    Task<IReadOnlyList<CaptureRoot>> ICaptureSource.ListRootsAsync(
        CaptureSourceRequest request,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<CaptureRoot> roots =
        [
            new CaptureRoot("screenshots", request.InstanceId, "/var/captures", [".png"], "Captures")
            {
                MediaKind = CaptureMediaKinds.Image,
            },
        ];
        return Task.FromResult(roots);
    }

    Task<IReadOnlyList<BackupSet>> IBackupGame.DescribeBackupAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<BackupSet> sets =
        [
            new BackupSet(
                "set-1",
                "Broad Set",
                "/data/broad",
                [new BackupItem("/data/broad/file.dat", BackupContentClass.Metadata)]),
        ];
        return Task.FromResult(sets);
    }

    Task<BackupRestoreResult> IBackupGame.RestoreAsync(
        BackupRestoreContext context,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new BackupRestoreResult(
            Restored: context.Sets.Count,
            Fetched: context.AllowNetwork ? 1 : 0,
            Warnings: ["restored-warning"],
            Failures: []));
    }

    Task<IReadOnlyList<SaveSet>> ISaveGame.ListAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<SaveSet> sets =
        [
            new SaveSet(
                Id,
                "default",
                "Broad Saves",
                "1.0",
                [new SaveRoot("saves", "/data/broad/saves")]),
        ];
        return Task.FromResult(sets);
    }

    Task<SaveSet?> ISaveGame.GetAsync(string instanceId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(instanceId, "save-fail", StringComparison.Ordinal))
        {
            throw new SaveException(
                SaveErrorCodes.NoSaveSet,
                "Broad fixture save set is missing.");
        }

        if (string.Equals(instanceId, "missing", StringComparison.Ordinal))
            return Task.FromResult<SaveSet?>(null);

        return Task.FromResult<SaveSet?>(new SaveSet(
            Id,
            instanceId,
            "Broad Saves",
            "1.0",
            [new SaveRoot("saves", "/data/broad/saves")]));
    }

    Task<IReadOnlyList<ContentProfile>> IContentGame.ListProfilesAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<ContentProfile> profiles =
        [
            new ContentProfile(
                Id,
                "default",
                "Broad Profile",
                "1.0",
                [
                    new ContentEntry("mod-1", "Mod One", ContentKinds.Mod, "1.0", "fixture")
                    {
                        Order = 0,
                    },
                ],
                new ContentPolicy())
            {
                Edit = new ContentEditView(Enabled: true, Order: true, Sort: true),
            },
        ];
        return Task.FromResult(profiles);
    }

    Task<IReadOnlyList<ContentPackage>> IContentGame.SearchAsync(
        ContentQuery query,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<ContentPackage> packages =
        [
            new ContentPackage(
                "mod:" + query.Query,
                "Found " + query.Query,
                ContentKinds.Mod,
                "2.0",
                "fixture"),
        ];
        return Task.FromResult(packages);
    }

    Task<ContentResolution> IContentGame.ResolveAsync(
        ContentPlanRequest request,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(request.InstanceId, "content-fail", StringComparison.Ordinal))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                "Broad fixture content instance is missing.");
        }

        return Task.FromResult(new ContentResolution(
            CanApply: true,
            Packages:
            [
                new ContentPackage("mod:resolved", "Resolved", ContentKinds.Mod, "2.0", "fixture"),
            ])
        {
            Warnings = ["resolve-warning"],
        });
    }

    Task<ContentApplyResult> IContentApply.ApplyAsync(
        ContentApplyRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(request.InstanceId, "content-apply-fail", StringComparison.Ordinal))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Broad fixture content apply needs consent.");
        }

        progress?.Report(new ContentApplyProgress(ContentApplyStages.Complete, 1, 1, 1.0));
        return Task.FromResult(new ContentApplyResult(
            Applied: request.Confirmed,
            Packages:
            [
                new ContentPackage("mod:applied", "Applied", ContentKinds.Mod, "2.0", "fixture"),
            ],
            Warnings: ["apply-warning"]));
    }

    Task<ContentProfile> IContentEdit.SetEnabledAsync(
        ContentToggleRequest request,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Profile(
            request.InstanceId,
            request.Enabled ? "enabled" : "disabled",
            request.EntryIds.Select(id => new ContentEntry(id, id, ContentKinds.Mod, Enabled: request.Enabled))));
    }

    Task<ContentProfile> IContentEdit.ReorderAsync(
        ContentOrderRequest request,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Profile(
            request.InstanceId,
            "reordered",
            request.EntryIds.Select((id, index) =>
                new ContentEntry(id, id, ContentKinds.Mod) { Order = index })));
    }

    Task<ContentProfile> IContentEdit.SortAsync(
        ContentSortRequest request,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var profile = Profile(
            request.InstanceId,
            request.Force ? "sorted-force" : "sorted",
            [new ContentEntry("sorted-entry", "Sorted", ContentKinds.Mod) { Order = 0 }]);
        return Task.FromResult(profile);
    }

    Task<ContentUpdateCheck> IContentUpdate.CheckAsync(
        string? instanceId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(instanceId, "content-update-fail", StringComparison.Ordinal))
        {
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.CheckFailed,
                "Broad fixture content update check failed.");
        }

        return Task.FromResult(new ContentUpdateCheck(
            Id,
            instanceId,
            "1.0",
            "2.0",
            Available: true,
            "Update available",
            ["update-one"]));
    }

    Task<ContentUpdateResult> IContentUpdate.ApplyAsync(
        ContentUpdateApplyRequest request,
        IProgress<ContentUpdateProgress>? progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        progress?.Report(new ContentUpdateProgress("done", 1.0));
        return Task.FromResult(new ContentUpdateResult(
            Id,
            request.InstanceId,
            Updated: true,
            "1.0",
            "2.0",
            Applied: 1,
            "Updated",
            ["updated-one"]));
    }

    Task<ContentDeploymentState> IContentDeployment.InspectAsync(
        string instanceId,
        bool deep,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(instanceId, "deploy-fail", StringComparison.Ordinal))
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.JournalInvalid,
                "Broad fixture deployment journal is invalid.");
        }

        return Task.FromResult(new ContentDeploymentState(
            instanceId,
            Revision: "rev-1",
            Method: deep ? "deep" : "shallow",
            Files: [],
            Conflicts: [],
            Warnings: deep ? ["deep-warning"] : []));
    }

    Task<ContentDeploymentPlan> IContentDeployment.PlanAsync(
        string instanceId,
        string method,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new ContentDeploymentPlan(
            instanceId,
            OperationId: "op-1",
            PlanHash: "plan-hash-1",
            method,
            CanApply: true,
            Operations: [],
            Conflicts: [],
            Warnings: ["plan-warning"]));
    }

    Task<ContentDeploymentResult> IContentDeployment.ApplyAsync(
        ContentDeploymentRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        progress?.Report(new ContentApplyProgress(ContentApplyStages.Complete, 1, 1, 1.0));
        return Task.FromResult(new ContentDeploymentResult(
            Applied: true,
            OperationId: "op-apply",
            Revision: "rev-2",
            Linked: 1,
            BackedUp: 0,
            Removed: 0,
            Warnings: ["deploy-apply-warning"]));
    }

    Task<ContentDeploymentRecovery> IContentDeployment.RecoverAsync(
        string instanceId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new ContentDeploymentRecovery(
            instanceId,
            Recovered: false,
            OperationId: null,
            Outcome: ContentDeploymentRecoveryOutcomes.None,
            Warnings: []));
    }

    Task<ContentDeploymentResult> IContentDeployment.PurgeAsync(
        ContentDeploymentPurgeRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        progress?.Report(new ContentApplyProgress(ContentApplyStages.Complete, 1, 1, 1.0));
        return Task.FromResult(new ContentDeploymentResult(
            Applied: true,
            OperationId: "op-purge",
            Revision: null,
            Linked: 0,
            BackedUp: 1,
            Removed: 1,
            Warnings: ["purge-warning"]));
    }

    Task<ContentDeploymentIngestResult> IContentDeploymentIngest.IngestAsync(
        ContentDeploymentIngestRequest request,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(request.InstanceId, "ingest-fail", StringComparison.Ordinal))
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.ConsentRequired,
                "Broad fixture deployment ingest needs consent.");
        }

        return Task.FromResult(new ContentDeploymentIngestResult(
            Applied: request.Confirmed,
            OperationId: "op-ingest",
            Revision: "rev-3",
            Adopted: request.Targets?.Count ?? 0,
            Missing: 0,
            Warnings: ["ingest-warning"]));
    }

    Task<ContentArchiveInstallPlan> IContentInstaller.PlanAsync(
        string instanceId,
        string archivePath,
        IReadOnlyList<ContentArchiveMapping> mappings,
        ContentInstallChoices choices,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(archivePath, "install-fail", StringComparison.Ordinal))
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.SourceMissing,
                "Broad fixture installer archive is missing.");
        }

        var warnings = new List<string> { $"mappings:{mappings.Count}" };
        if (choices.Get("choice") is { } choice)
            warnings.Add($"choice:{choice}");
        return Task.FromResult(new ContentArchiveInstallPlan(
            Id,
            instanceId,
            archivePath,
            ArchiveSha256: "archive-sha-1",
            PlanHash: "install-plan-1",
            CanApply: true,
            Files: [],
            Conflicts: [],
            Warnings: warnings,
            Choices: choices.Values ?? new Dictionary<string, string>(StringComparer.Ordinal)));
    }

    Task<ContentArchiveInstallResult> IContentInstaller.ApplyAsync(
        ContentArchiveInstallRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        progress?.Report(new ContentApplyProgress(ContentApplyStages.Complete, 1, 1, 1.0));
        return Task.FromResult(new ContentArchiveInstallResult(
            Id,
            request.InstanceId,
            request.ExpectedPlanHash ?? "no-plan",
            Installed: request.Confirmed ? 1 : 0,
            Deployment: null,
            Warnings: ["install-warning"]));
    }

    Task<IReadOnlyList<ContentPackGeneration>> IContentPackLifecycle.ListGenerationsAsync(
        string? instanceId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(instanceId, "large", StringComparison.Ordinal))
        {
            IReadOnlyList<ContentPackGeneration> oversized =
            [
                new ContentPackGeneration(
                    "pack-large",
                    "generation-large",
                    new string('x', 60 * 1024),
                    "digest-large",
                    "fixture",
                    Active: true),
            ];
            return Task.FromResult(oversized);
        }

        IReadOnlyList<ContentPackGeneration> generations =
        [
            new ContentPackGeneration(
                "pack-1",
                "gen-1",
                "1.0",
                "digest-1",
                "fixture",
                Active: true),
        ];
        return Task.FromResult(generations);
    }

    Task<ContentPackCheck> IContentPackLifecycle.CheckAsync(
        string? instanceId,
        string packId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(packId, "pack-fail", StringComparison.Ordinal))
        {
            throw new ContentPackException(
                ContentPackErrorCodes.NoPack,
                "Broad fixture pack is missing.");
        }

        return Task.FromResult(new ContentPackCheck(
            Id,
            instanceId,
            packId,
            CurrentVersion: "1.0",
            AvailableVersion: "2.0",
            Available: true,
            Pinned: false,
            "Pack update available",
            ["pack-one"]));
    }

    Task<ContentPackResult> IContentPackLifecycle.PinAsync(
        ContentPackPinRequest request,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new ContentPackResult(
            Succeeded: true,
            Id,
            request.InstanceId,
            request.PackId,
            FromVersion: "1.0",
            ToVersion: "1.0",
            request.Pinned ? "pinned" : "unpinned",
            []));
    }

    Task<ContentPackResult> IContentPackLifecycle.ApplyAsync(
        ContentPackApplyRequest request,
        IProgress<ContentUpdateProgress>? progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        progress?.Report(new ContentUpdateProgress("done", 1.0));
        return Task.FromResult(new ContentPackResult(
            Succeeded: true,
            Id,
            request.InstanceId,
            request.PackId,
            FromVersion: "1.0",
            ToVersion: request.Generation ?? "2.0",
            "pack-applied",
            ["pack-applied"]));
    }

    Task<ContentPackResult> IContentPackLifecycle.RollbackAsync(
        ContentPackRollbackRequest request,
        IProgress<ContentUpdateProgress>? progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        progress?.Report(new ContentUpdateProgress("done", 1.0));
        return Task.FromResult(new ContentPackResult(
            Succeeded: true,
            Id,
            request.InstanceId,
            request.PackId,
            FromVersion: "2.0",
            ToVersion: request.Generation ?? "1.0",
            "pack-rollback",
            ["pack-rollback"]));
    }

    Task<GameTarget> IGameTargetSwitch.SelectTargetAsync(string targetId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(targetId, "target-fail", StringComparison.Ordinal))
        {
            throw new GameTargetException(
                GameTargetErrorCodes.SelectFailed,
                "Broad fixture target cannot switch.");
        }

        return Task.FromResult(Target(targetId, "Target " + targetId));
    }

    Task<GameTarget> IGameTargetLifecycle.CreateTargetAsync(
        GameTargetCreateRequest request,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var target = Target("created", request.Name);
        return Task.FromResult(target with
        {
            Kind = request.Kind,
            Detail = request.Options is { Count: > 0 } options
                ? string.Join(",", options.Select(pair => $"{pair.Key}={pair.Value}"))
                : null,
        });
    }

    Task IGameTargetLifecycle.DeleteTargetAsync(string targetId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(targetId, "target-fail", StringComparison.Ordinal))
        {
            throw new GameTargetException(
                GameTargetErrorCodes.DeleteFailed,
                "Broad fixture target cannot be deleted.");
        }

        return Task.CompletedTask;
    }

    Task<IReadOnlyList<GameVersionInfo>> IGameVersions.ListAsync(
        string? instanceId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(instanceId, "throw", StringComparison.Ordinal))
            throw new InvalidOperationException("broad versions boom");

        IReadOnlyList<GameVersionInfo> versions =
        [
            new GameVersionInfo("1.0", "stable", "Stable 1.0", Installed: true),
            new GameVersionInfo("2.0", "beta"),
        ];
        return Task.FromResult(versions);
    }

    private ContentProfile Profile(
        string instanceId,
        string displayName,
        IEnumerable<ContentEntry> entries) =>
        new(
            Id,
            instanceId,
            displayName,
            "1.0",
            [.. entries],
            new ContentPolicy())
        {
            Edit = new ContentEditView(Enabled: true, Order: true, Sort: true),
        };

    private static GameTarget Target(string id, string name) =>
        new(
            BroadGameId,
            "Broad Capability Game",
            id,
            name,
            GameTargetKind.Profile,
            GameTargetIsolation.Switched,
            "1.0",
            ContentCount: 1,
            Active: true);
}

internal sealed class BroadPlainGame : IGameStatus
{
    public string Id => "eco:broad-plain";

    public string DisplayName => "Broad Plain Game";

    public Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new GameStatus(
            Id,
            DisplayName,
            true,
            "broad-plain-ready",
            [new ReadinessStep("Plain loaded", true, null)]));
    }
}

internal sealed class OversizedConflictMapGame : IGameStatus, IContentConflictKindSource
{
    private static readonly ContentConflictKindMap Oversized = new(
        Enumerable.Range(0, 65)
            .Select(index => new KeyValuePair<string, string>(
                $"code-{index}",
                ContentSortConflictKinds.Other)));

    public string Id => "eco:oversized-conflicts";

    public string DisplayName => "Oversized Conflict Map Game";

    public ContentConflictKindMap ConflictKindMap => Oversized;

    public Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new GameStatus(
            Id,
            DisplayName,
            true,
            "oversized-ready",
            []));
    }
}

internal sealed class NullEditsGame : IGameStatus, IContentEdit
{
    public string Id => "eco:null-edits";

    public string DisplayName => "Null Edits Game";

    public string GameId => Id;

    public ContentEditView Edits => null!;

    public Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new GameStatus(Id, DisplayName, true, "null-edits-ready", []));
    }

    public Task<ContentProfile> SetEnabledAsync(ContentToggleRequest request, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<ContentProfile> ReorderAsync(ContentOrderRequest request, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<ContentProfile> SortAsync(ContentSortRequest request, CancellationToken ct) =>
        throw new NotSupportedException();
}

internal sealed class BrokenConflictMapGame : IGameStatus, IContentConflictKindSource
{
    public string Id => "eco:broken-conflicts";

    public string DisplayName => "Broken Conflict Map Game";

    public ContentConflictKindMap ConflictKindMap =>
        throw new InvalidOperationException("broad conflict map unavailable");

    public Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new GameStatus(
            Id,
            DisplayName,
            true,
            "broken-ready",
            []));
    }
}
