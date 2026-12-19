using Re.Accounts;
using Re.Application;
using Re.Application.Api;
using Re.Application.ContentUpdates;
using Re.Application.Doctor;
using Re.Application.Product;
using Re.Product;
using Re.Testing;

namespace Rook.Desktop.Core.Tests.Support;

/// <summary>In-process application runtime with one capable game contribution, checkpoints,
/// settings, local identity, doctor and prompt-producing account provider. It drives the real
/// application API and operation coordinator without a daemon socket.</summary>
internal sealed class InProcessEffectfulFixture
{
    public const string GameId = "eco:test";
    public const string ProviderId = "prompt-provider";
    public const string PackId = "pack-a";

    private InProcessEffectfulFixture(
        ApplicationRuntime runtime,
        CapableGame game,
        FakeCheckpoints checkpoints,
        EffectfulSettings settings,
        EffectfulIdentities identities,
        EffectfulDoctor doctor,
        AccountRepository accounts,
        PromptAccountProvider provider)
    {
        Runtime = runtime;
        Game = game;
        Checkpoints = checkpoints;
        Settings = settings;
        Identities = identities;
        Doctor = doctor;
        Accounts = accounts;
        Provider = provider;
    }

    public ApplicationRuntime Runtime { get; }

    public CapableGame Game { get; }

    public FakeCheckpoints Checkpoints { get; }

    public EffectfulSettings Settings { get; }

    public EffectfulIdentities Identities { get; }

    public EffectfulDoctor Doctor { get; }

    public AccountRepository Accounts { get; }

    public PromptAccountProvider Provider { get; }

    public static InProcessEffectfulFixture Create()
    {
        var game = new CapableGame();
        var games = new GameStatusRegistry();
        games.Add(game);
        var checkpoints = new FakeCheckpoints();
        var settings = new EffectfulSettings();
        var identities = new EffectfulIdentities();
        var doctor = new EffectfulDoctor();
        var store = new InMemoryStore();
        var accounts = new AccountRepository(store);
        var providers = new AccountProviderRegistry();
        var provider = new PromptAccountProvider(ProviderId, "Prompt Provider", confirmSecret: true);
        providers.Register(provider);
        var vault = new InMemorySecretVault();
        var service = new AccountService(accounts, providers, () => vault);
        var runtime = ApplicationRuntime.Create(new ApplicationApiDependencies
        {
            Games = games,
            Targets = new GameTargetRegistry(games),
            Checkpoints = checkpoints,
            Accounts = accounts,
            AccountService = service,
            AccountProviders = providers,
            AccountBroker = service,
            Settings = settings,
            LocalIdentities = identities,
            Doctor = doctor,
            ContentPacks = new ContentPackWorkflow(games),
            ContentUpdates = new ContentUpdateWorkflow(games, settings),
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
        });
        return new InProcessEffectfulFixture(
            runtime, game, checkpoints, settings, identities, doctor, accounts, provider);
    }
}

internal sealed class CapableGame :
    IGameStatus,
    IGameTargetSwitch,
    IGameTargetLifecycle,
    IContentGame,
    IContentApply,
    IContentEdit,
    IContentDeployment,
    IContentDeploymentIngest,
    IContentPackLifecycle,
    IContentUpdate
{
    private readonly List<GameTarget> _targets =
    [
        new GameTarget(
            InProcessEffectfulFixture.GameId,
            "Test Game",
            "main",
            "Main",
            GameTargetKind.Instance,
            GameTargetIsolation.Isolated,
            "1.0",
            1,
            Active: true)
        {
            Capabilities = [GameTargetCapabilities.Launch],
            Rules = new GameTargetRules(CanSelect: true, CanCreate: true, CanDelete: true),
        },
        new GameTarget(
            InProcessEffectfulFixture.GameId,
            "Test Game",
            "alt",
            "Alt",
            GameTargetKind.Profile,
            GameTargetIsolation.Switched,
            "1.0",
            0,
            Active: false)
        {
            Capabilities = [GameTargetCapabilities.Launch],
            Rules = new GameTargetRules(CanSelect: true, CanCreate: true, CanDelete: true),
        },
    ];

    private readonly List<ContentProfile> _profiles =
    [
        new ContentProfile(
            InProcessEffectfulFixture.GameId,
            "main",
            "Main",
            "1.0",
            [
                new ContentEntry("mod:a", "Mod A", ContentKinds.Mod, "1.0", "catalog", Enabled: true)
                {
                    Order = 0,
                },
                new ContentEntry("mod:b", "Mod B", ContentKinds.Mod, "2.0", "catalog", Enabled: false),
            ],
            new ContentPolicy()),
    ];

    public string Id => InProcessEffectfulFixture.GameId;

    public string DisplayName => "Test Game";

    public string GameId => InProcessEffectfulFixture.GameId;

    public ContentEditView Edits { get; set; } = new(Enabled: true, Order: true, Sort: true);

    public ContentResolution Resolution { get; set; } = new(
        true,
        [new ContentPackage("mod:a", "Mod A", ContentKinds.Mod, "1.0", "catalog")]);

    public ContentDeploymentPlan DeploymentPlan { get; set; } = new(
        "main",
        "op-deploy",
        "deploy-plan-hash",
        ContentDeploymentMethods.Auto,
        true,
        [
            new ContentOperation(
                ContentDeploymentOperationKinds.Link,
                new ContentFileTarget("content", "mods/a.jar"),
                "mod:a",
                ContentDeploymentStates.Missing),
        ],
        [],
        []);

    public List<ContentApplyRequest> ApplyRequests { get; } = [];

    public List<ContentDeploymentRequest> DeploymentRequests { get; } = [];

    public List<ContentDeploymentIngestRequest> IngestRequests { get; } = [];

    public List<ContentDeploymentPurgeRequest> PurgeRequests { get; } = [];

    public List<ContentPackApplyRequest> PackApplyRequests { get; } = [];

    public List<ContentPackPinRequest> PackPinRequests { get; } = [];

    public List<ContentPackRollbackRequest> PackRollbackRequests { get; } = [];

    public List<ContentUpdateApplyRequest> UpdateApplyRequests { get; } = [];

    public List<ContentToggleRequest> ToggleRequests { get; } = [];

    public List<ContentOrderRequest> OrderRequests { get; } = [];

    public List<ContentSortRequest> SortRequests { get; } = [];

    public List<string> LifecycleCalls { get; } = [];

    public int UpdateCheckCalls { get; private set; }

    public int PackCheckCalls { get; private set; }

    public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
        Task.FromResult(new GameStatus(
            Id,
            DisplayName,
            true,
            "ready",
            [new ReadinessStep("Setup", true, null)],
            Next: null)
        {
            Capabilities = new GameCapabilities
            {
                CanLaunch = true,
                ContributesInstances = true,
                ManagesInstall = true,
            },
            InstallState = LauncherGameInstallState.Installed,
            SelectedInstanceId = "main",
            Instances =
            [
                new LauncherInstanceView(
                    "main", "Main", Id, "1.0", Selected: true, Installed: true,
                    PendingInstall: false, AccountId: null),
            ],
            Targets = _targets.ToArray(),
        });

    public Task<GameTarget> SelectTargetAsync(string targetId, CancellationToken ct = default)
    {
        LifecycleCalls.Add($"select:{targetId}");
        var index = _targets.FindIndex(target =>
            string.Equals(target.Id, targetId, StringComparison.Ordinal));
        if (index < 0)
            throw new GameTargetException(GameTargetErrorCodes.NoTarget, "missing target");
        for (var i = 0; i < _targets.Count; i++)
        {
            var active = i == index;
            if (_targets[i].Active != active)
                _targets[i] = _targets[i] with { Active = active };
        }
        return Task.FromResult(_targets[index]);
    }

    public Task<GameTarget> CreateTargetAsync(
        GameTargetCreateRequest request,
        CancellationToken ct = default)
    {
        LifecycleCalls.Add($"create:{request.Name}");
        var id = request.Name.Trim().ToLowerInvariant().Replace(' ', '-');
        var created = new GameTarget(
            Id,
            DisplayName,
            id,
            request.Name,
            request.Kind,
            GameTargetIsolation.Isolated,
            "1.0",
            0,
            Active: false)
        {
            Capabilities = [GameTargetCapabilities.Launch],
            Rules = new GameTargetRules(CanSelect: true, CanCreate: true, CanDelete: true),
        };
        _targets.Add(created);
        return Task.FromResult(created);
    }

    public Task DeleteTargetAsync(string targetId, CancellationToken ct = default)
    {
        LifecycleCalls.Add($"delete:{targetId}");
        _targets.RemoveAll(target =>
            string.Equals(target.Id, targetId, StringComparison.Ordinal));
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ContentProfile>>(
            _profiles.Select(profile => profile with { Edit = Edits }).ToArray());

    public Task<IReadOnlyList<ContentPackage>> SearchAsync(
        ContentQuery query,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ContentPackage>>(
            [new ContentPackage("mod:a", "Mod A", ContentKinds.Mod, "1.0", "catalog")]);

    public Task<ContentResolution> ResolveAsync(
        ContentPlanRequest request,
        CancellationToken ct = default) =>
        Task.FromResult(Resolution);

    public async Task<ContentApplyResult> ApplyAsync(
        ContentApplyRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct = default)
    {
        ApplyRequests.Add(request);
        if (!request.Confirmed)
            throw new ContentCapabilityException(ContentErrorCodes.ConsentRequired, "confirm required");
        if (!request.AllowDownload)
            throw new ContentCapabilityException(ContentErrorCodes.DownloadNotAllowed, "network required");
        progress?.Report(new ContentApplyProgress("write", 1, 1, 1));
        await Task.Yield();
        return new ContentApplyResult(
            true,
            [new ContentPackage("mod:a", "Mod A", ContentKinds.Mod, "1.0", "catalog")],
            []);
    }

    public Task<ContentProfile> SetEnabledAsync(
        ContentToggleRequest request,
        CancellationToken ct = default)
    {
        ToggleRequests.Add(request);
        if (!request.Confirmed)
            throw new ContentCapabilityException(ContentErrorCodes.ConsentRequired, "confirm required");
        var profile = _profiles[0];
        var updated = profile with
        {
            Entries = profile.Entries.Select(entry =>
                request.EntryIds.Contains(entry.Id, StringComparer.Ordinal)
                    ? entry with { Enabled = request.Enabled }
                    : entry).ToArray(),
        };
        _profiles[0] = updated;
        return Task.FromResult(updated with { Edit = Edits });
    }

    public Task<ContentProfile> ReorderAsync(
        ContentOrderRequest request,
        CancellationToken ct = default)
    {
        OrderRequests.Add(request);
        if (!request.Confirmed)
            throw new ContentCapabilityException(ContentErrorCodes.ConsentRequired, "confirm required");
        var profile = _profiles[0];
        var byId = profile.Entries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        var ordered = request.EntryIds
            .Where(byId.ContainsKey)
            .Select((id, index) => byId[id] with { Order = index })
            .ToArray();
        var updated = profile with { Entries = ordered };
        _profiles[0] = updated;
        return Task.FromResult(updated with { Edit = Edits });
    }

    public Task<ContentProfile> SortAsync(
        ContentSortRequest request,
        CancellationToken ct = default)
    {
        SortRequests.Add(request);
        if (!request.Confirmed)
            throw new ContentCapabilityException(ContentErrorCodes.ConsentRequired, "confirm required");
        return Task.FromResult(_profiles[0] with { Edit = Edits });
    }

    public Task<ContentDeploymentState> InspectAsync(
        string instanceId,
        bool deep = false,
        CancellationToken ct = default) =>
        Task.FromResult(new ContentDeploymentState(
            instanceId,
            "rev-1",
            ContentDeploymentMethods.Auto,
            [],
            [],
            []));

    public Task<ContentDeploymentPlan> PlanAsync(
        string instanceId,
        string method = ContentDeploymentMethods.Auto,
        CancellationToken ct = default) =>
        Task.FromResult(DeploymentPlan with { Method = method });

    public Task<ContentDeploymentResult> ApplyAsync(
        ContentDeploymentRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default)
    {
        DeploymentRequests.Add(request);
        if (!request.Confirmed)
            throw new ContentCapabilityException(ContentErrorCodes.ConsentRequired, "confirm required");
        if (!string.Equals(
                request.ExpectedPlanHash,
                DeploymentPlan.PlanHash,
                StringComparison.Ordinal))
        {
            throw new ContentCapabilityException(ContentErrorCodes.InvalidPackage, "plan mismatch");
        }
        progress?.Report(new ContentApplyProgress("write", 1, 1, 1));
        return Task.FromResult(new ContentDeploymentResult(
            true,
            "op-deploy",
            "rev-2",
            1,
            0,
            0,
            []));
    }

    public Task<ContentDeploymentRecovery> RecoverAsync(
        string instanceId,
        CancellationToken ct = default) =>
        Task.FromResult(new ContentDeploymentRecovery(
            instanceId,
            false,
            null,
            ContentDeploymentRecoveryOutcomes.None,
            []));

    public Task<ContentDeploymentResult> PurgeAsync(
        ContentDeploymentPurgeRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default)
    {
        PurgeRequests.Add(request);
        if (!request.Confirmed)
            throw new ContentCapabilityException(ContentErrorCodes.ConsentRequired, "confirm required");
        return Task.FromResult(new ContentDeploymentResult(
            true,
            "op-purge",
            "rev-3",
            0,
            1,
            1,
            []));
    }

    public Task<ContentDeploymentIngestResult> IngestAsync(
        ContentDeploymentIngestRequest request,
        CancellationToken ct = default)
    {
        IngestRequests.Add(request);
        if (!request.Confirmed)
            throw new ContentCapabilityException(ContentErrorCodes.ConsentRequired, "confirm required");
        return Task.FromResult(new ContentDeploymentIngestResult(
            true,
            "op-ingest",
            "rev-4",
            1,
            0,
            []));
    }

    public Task<IReadOnlyList<ContentPackGeneration>> ListGenerationsAsync(
        string? instanceId,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ContentPackGeneration>>(
        [
            new(InProcessEffectfulFixture.PackId, "g1", "1.0", Active: true),
            new(InProcessEffectfulFixture.PackId, "g2", "2.0", Previous: false),
        ]);

    public Task<ContentPackCheck> CheckAsync(
        string? instanceId,
        string packId,
        CancellationToken ct = default)
    {
        PackCheckCalls++;
        return Task.FromResult(new ContentPackCheck(
            GameId,
            instanceId ?? "main",
            packId,
            "1.0",
            "2.0",
            true,
            false,
            "update available",
            ["mod:a"]));
    }

    public Task<ContentPackResult> PinAsync(
        ContentPackPinRequest request,
        CancellationToken ct = default)
    {
        PackPinRequests.Add(request);
        if (!request.Confirmed)
            throw new ContentPackException(ContentPackErrorCodes.ConfirmationRequired, "confirm required");
        return Task.FromResult(Result(request.GameId, request.InstanceId, request.PackId));
    }

    public Task<ContentPackResult> ApplyAsync(
        ContentPackApplyRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        PackApplyRequests.Add(request);
        if (!request.Confirmed)
            throw new ContentPackException(ContentPackErrorCodes.ConfirmationRequired, "confirm required");
        if (request.AllowNetwork is false)
            throw new ContentPackException(ContentPackErrorCodes.NetworkNotAllowed, "network required");
        progress?.Report(new ContentUpdateProgress("write", 1, 1, 1));
        return Task.FromResult(Result(request.GameId, request.InstanceId, request.PackId));
    }

    public Task<ContentPackResult> RollbackAsync(
        ContentPackRollbackRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        PackRollbackRequests.Add(request);
        if (!request.Confirmed)
            throw new ContentPackException(ContentPackErrorCodes.ConfirmationRequired, "confirm required");
        return Task.FromResult(Result(request.GameId, request.InstanceId, request.PackId));
    }

    public Task<ContentUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default)
    {
        UpdateCheckCalls++;
        return Task.FromResult(new ContentUpdateCheck(
            GameId,
            instanceId ?? "main",
            "1.0",
            "2.0",
            true,
            "update available",
            ["mod:a"]));
    }

    public Task<ContentUpdateResult> ApplyAsync(
        ContentUpdateApplyRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        UpdateApplyRequests.Add(request);
        if (!request.Confirmed)
            throw new ContentUpdateException(ContentUpdateErrorCodes.ConfirmationRequired, "confirm required");
        progress?.Report(new ContentUpdateProgress("write", 1, 1, 1));
        return Task.FromResult(new ContentUpdateResult(
            GameId,
            request.InstanceId ?? "main",
            true,
            "1.0",
            "2.0",
            1,
            "updated",
            ["mod:a"]));
    }

    private static ContentPackResult Result(string? gameId, string? instanceId, string packId) =>
        new(
            true,
            gameId ?? InProcessEffectfulFixture.GameId,
            instanceId ?? "main",
            packId,
            "1.0",
            "2.0",
            "applied",
            ["mod:a"]);
}

internal sealed class FakeCheckpoints : IGameTargetCheckpoints
{
    private readonly List<GameTargetCheckpoint> _items = [];

    public int Creates { get; private set; }

    public int Restores { get; private set; }

    public Task<IReadOnlyList<GameTargetCheckpoint>> ListAsync(
        string? gameId = null,
        string? targetId = null,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<GameTargetCheckpoint>>(
            _items.Where(item =>
                (gameId is null || string.Equals(item.GameId, gameId, StringComparison.Ordinal))
                && (targetId is null || string.Equals(item.TargetId, targetId, StringComparison.Ordinal)))
            .ToArray());

    public Task<GameTargetCheckpoint> CreateAsync(
        string gameId,
        string targetId,
        string reason,
        CancellationToken ct = default)
    {
        Creates++;
        var checkpoint = new GameTargetCheckpoint(
            $"cp-{Creates}",
            gameId,
            "Test Game",
            targetId,
            "Main",
            DateTimeOffset.UnixEpoch,
            reason,
            2,
            128,
            []);
        _items.Add(checkpoint);
        return Task.FromResult(checkpoint);
    }

    public Task<GameTargetCheckpointRestore> RestoreAsync(
        string checkpointId,
        CancellationToken ct = default)
    {
        Restores++;
        if (_items.All(item => !string.Equals(item.Id, checkpointId, StringComparison.Ordinal)))
            throw new GameTargetException(GameTargetErrorCodes.CheckpointMissing, "missing checkpoint");
        return Task.FromResult(new GameTargetCheckpointRestore(
            checkpointId,
            2,
            128,
            [],
            []));
    }

    public Task<bool> RemoveAsync(string checkpointId, CancellationToken ct = default) =>
        Task.FromResult(_items.RemoveAll(item =>
            string.Equals(item.Id, checkpointId, StringComparison.Ordinal)) > 0);
}

internal sealed class EffectfulSettings : ISettingsService, IContentUpdatePolicySettings
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public int ReadCalls { get; private set; }

    public int WriteCalls { get; private set; }

    public Task<LauncherSettingsList> ListAsync(CancellationToken ct) =>
        Task.FromResult(new LauncherSettingsList(
        [
            Resolve(ProductSettingKeys.UpdateChannel, "stable", ["stable", "beta"]),
            Resolve(ProductSettingKeys.TrustMode, "permissive", ["permissive", "pinned"]),
        ]));

    public Task<LauncherSettingView> GetAsync(string key, CancellationToken ct)
    {
        ValidateKey(key);
        return Task.FromResult(key == ProductSettingKeys.TrustMode
            ? Resolve(key, "permissive", ["permissive", "pinned"])
            : Resolve(key, "stable", ["stable", "beta"]));
    }

    public Task<LauncherSettingView> SetAsync(string key, string value, CancellationToken ct)
    {
        ValidateKey(key);
        var allowed = key == ProductSettingKeys.TrustMode
            ? new[] { "permissive", "pinned" }
            : new[] { "stable", "beta" };
        if (!allowed.Contains(value, StringComparer.Ordinal))
            throw new ProductSettingException("settings.invalid-value", "invalid value");
        lock (_values)
            _values[key] = value;
        return Task.FromResult(Resolve(key, allowed[0], allowed));
    }

    public Task<string> ReadAsync(string key, CancellationToken ct = default)
    {
        ReadCalls++;
        lock (_values)
            return Task.FromResult(_values.GetValueOrDefault(key) ?? "{}");
    }

    public Task WriteAsync(string key, string value, CancellationToken ct = default)
    {
        WriteCalls++;
        lock (_values)
            _values[key] = value;
        return Task.CompletedTask;
    }

    private static void ValidateKey(string key)
    {
        if (key is not (ProductSettingKeys.UpdateChannel or ProductSettingKeys.TrustMode))
            throw new ProductSettingException("settings.unknown-key", $"unknown key {key}");
    }

    private LauncherSettingView Resolve(
        string key,
        string defaultValue,
        IReadOnlyList<string> allowed)
    {
        string value;
        string source;
        lock (_values)
        {
            if (_values.TryGetValue(key, out var stored))
            {
                value = stored;
                source = "store";
            }
            else
            {
                value = defaultValue;
                source = "default";
            }
        }
        return new LauncherSettingView(key, value, source, defaultValue, "test setting", allowed);
    }
}

internal sealed class EffectfulIdentities(DateTimeOffset createdAt) : ILocalIdentities
{
    private LocalIdentity _current = new("local-1", "Player", createdAt, createdAt);

    public EffectfulIdentities() : this(DateTimeOffset.UnixEpoch)
    {
    }

    public Task<LocalIdentity?> CurrentAsync(CancellationToken ct = default) =>
        Task.FromResult<LocalIdentity?>(_current);

    public Task<LocalIdentity> EnsureAsync(
        string? displayName = null,
        CancellationToken ct = default) =>
        Task.FromResult(_current);

    public Task<LocalIdentity> RenameAsync(
        string displayName,
        CancellationToken ct = default)
    {
        _current = _current with
        {
            DisplayName = displayName,
            UpdatedAt = _current.UpdatedAt.AddMinutes(1),
        };
        return Task.FromResult(_current);
    }
}

internal sealed class EffectfulDoctor : IProductDoctor
{
    public DoctorReport Report { get; set; } = new(
        [
            new DoctorDiagnostic(
                DoctorArea.ProductState,
                "state",
                DoctorCodes.ProductStateOk,
                DoctorSeverity.Information,
                null,
                DoctorRepairDisposition.None)
            {
                Message = "state ok",
                Details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["password"] = "super-secret-value",
                },
            },
        ],
        Truncated: false);

    public int InspectCalls { get; private set; }

    public Task<DoctorReport> InspectAsync(
        DoctorRequest request,
        CancellationToken ct = default)
    {
        InspectCalls++;
        return Task.FromResult(Report);
    }
}
