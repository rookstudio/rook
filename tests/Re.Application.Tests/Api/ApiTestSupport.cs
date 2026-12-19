using System.Collections.Concurrent;
using Re.Abi;
using Re.Accounts;
using Re.Application.Api;
using Re.Application.ContentUpdates;
using Re.Application.Doctor;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Application.Play;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Product;
using Re.Product.Api;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Application.Tests.Api;

internal static class ApiFixtures
{
    public static readonly DateTimeOffset Start = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    public static GameStatus Status(
        string id = "eco:test",
        string name = "Test Game",
        bool ready = true,
        string summary = "all set") =>
        new(
            id,
            name,
            ready,
            summary,
            [new ReadinessStep("Setup", ready, ready ? null : "rl test setup")],
            Next: ready ? null : "run setup")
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
                    "main", "Main", id, "1.0", Selected: true, Installed: true,
                    PendingInstall: false, AccountId: null),
            ],
            Targets =
            [
                new GameTarget(
                    id,
                    name,
                    "main",
                    "Main",
                    GameTargetKind.Instance,
                    GameTargetIsolation.Isolated,
                    "1.0",
                    1,
                    Active: true)
                {
                    Capabilities = [GameTargetCapabilities.Launch, GameTargetCapabilities.Backup],
                    Rules = new GameTargetRules(
                        CanSelect: true, CanCreate: true, CanDelete: true),
                },
                new GameTarget(
                    id,
                    name,
                    "alt",
                    "Alt",
                    GameTargetKind.Profile,
                    GameTargetIsolation.Switched,
                    "1.0",
                    0,
                    Active: false)
                {
                    Rules = new GameTargetRules(CanSelect: true, CanCreate: true, CanDelete: true),
                },
            ],
        };

    public static ContentProfile Profile(string gameId = "eco:test", string instanceId = "main") =>
        new(
            gameId,
            instanceId,
            "Main",
            "1.0",
            [
                new ContentEntry("mod:a", "Mod A", ContentKinds.Mod, "1.0", "catalog", Enabled: true) { Order = 0 },
                new ContentEntry("mod:b", "Mod B", ContentKinds.Mod, "2.0", "catalog", Enabled: false),
            ],
            new ContentPolicy())
        {
            Sources = [new ContentSource("https", "https://example.invalid", "Install mods")],
        };

    public static ApplicationRuntime Runtime(
        IGameStatus[] games,
        ApplicationApiDependencies? extra = null,
        Action<ApplicationApiDependencies>? configure = null)
    {
        var registry = new GameStatusRegistry();
        foreach (var game in games)
            registry.Add(game);
        var deps = new ApplicationApiDependencies
        {
            Games = registry,
            Targets = new GameTargetRegistry(registry),
            Stats = extra?.Stats,
            Checkpoints = extra?.Checkpoints,
            Accounts = extra?.Accounts,
            AccountService = extra?.AccountService,
            AccountProviders = extra?.AccountProviders,
            AccountBroker = extra?.AccountBroker,
            Settings = extra?.Settings,
            LocalIdentities = extra?.LocalIdentities,
            Doctor = extra?.Doctor,
            Diagnostics = extra?.Diagnostics,
            Launch = extra?.Launch,
            ContentUpdates = extra?.ContentUpdates,
            ContentPacks = extra?.ContentPacks,
            CatalogGeneration = extra?.CatalogGeneration ?? "gen-1",
            CatalogDigest = extra?.CatalogDigest ?? "digest-1",
            TrustMode = extra?.TrustMode ?? "permissive",
            ModuleContractVersion = extra?.ModuleContractVersion ?? "4",
            Time = extra?.Time ?? new FixedTimeProvider(Start),
        };
        configure?.Invoke(deps);
        return ApplicationRuntime.Create(deps);
    }

    public static IReadOnlyList<OperationEvent> CollectSync(
        IAsyncEnumerable<OperationEvent> events,
        CancellationToken ct = default)
    {
        var list = new List<OperationEvent>();
        var enumerator = events.GetAsyncEnumerator(ct);
        try
        {
            while (enumerator.MoveNextAsync().AsTask().GetAwaiter().GetResult())
                list.Add(enumerator.Current);
        }
        finally
        {
            enumerator.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        return list;
    }

    public static async Task<List<StateEvent>> CollectUntilAsync(
        IAsyncEnumerable<StateEvent> events,
        Func<StateEvent, bool> done,
        CancellationToken ct = default)
    {
        var list = new List<StateEvent>();
        await foreach (var item in events.WithCancellation(ct))
        {
            list.Add(item);
            if (done(item))
                break;
        }
        return list;
    }

    public static PageRequest Page(string? cursor = null, int limit = 10) =>
        new(limit, cursor);
}

internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

internal sealed class ApiFakeGame : IGameStatus,
    IContentGame,
    IContentApply,
    IContentEdit,
    IContentDeployment,
    IContentDeploymentIngest,
    IContentPackLifecycle,
    IContentUpdate,
    IGameTargetSwitch,
    IGameTargetLifecycle
{
    private readonly List<GameTarget> _targets;
    private readonly List<ContentProfile> _profiles;

    public ApiFakeGame(GameStatus status, ContentProfile? profile = null)
    {
        Status = status;
        _targets = status.Targets.ToList();
        _profiles = profile is null ? [ApiFixtures.Profile(status.Id)] : [profile];
    }

    public GameStatus Status { get; set; }
    public string Id => Status.Id;
    public string GameId => Status.Id;
    public string DisplayName => Status.DisplayName;
    public GameStatus? InspectFailure { get; set; }

    public bool FailApply { get; set; }
    public bool FailSelect { get; set; }
    public Action? OnListProfilesReturned { get; set; }
    public Action<int>? AfterDeploymentPlan { get; set; }
    public int DeploymentPlanCalls { get; private set; }
    public int DeploymentMutationCount { get; private set; }
    public TaskCompletionSource? ApplyStarted { get; set; }
    public TaskCompletionSource? ApplyRelease { get; set; }
    public int UpdateCheckCalls { get; private set; }
    public int PackCheckCalls { get; private set; }
    public List<ContentUpdateApplyRequest> UpdateApplyRequests { get; } = [];
    public List<ContentDeploymentIngestRequest> IngestRequests { get; } = [];
    public List<ContentDeploymentPurgeRequest> PurgeRequests { get; } = [];
    public List<ContentPackPinRequest> PinRequests { get; } = [];
    public List<ContentPackRollbackRequest> RollbackRequests { get; } = [];
    public ContentResolution Resolution { get; set; } = new(
        true,
        [new ContentPackage("mod:a", "Mod A", ContentKinds.Mod, "1.0", "catalog")],
        Next: "rl something");
    public ContentApplyResult ApplyResult { get; set; } = new(
        true,
        [new ContentPackage("mod:a", "Mod A", ContentKinds.Mod, "1.0", "catalog")],
        [],
        Next: "rl next")
    {
        NextCommand = new LauncherNextCommand("next", ["--flag"]),
    };
    public ContentDeploymentState DeploymentState { get; set; } = new(
        "main",
        "rev-1",
        "auto",
        [
            new ContentFileState(
                new ContentFileTarget("content", "mods/a.jar"),
                "mod:a",
                ContentDeploymentStates.Deployed,
                "sha",
                "sha"),
        ],
        [],
        []);
    public ContentDeploymentPlan DeploymentPlan { get; set; } = new(
        "main",
        "op-1",
        "plan-hash",
        "auto",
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
    public ContentDeploymentResult DeploymentResult { get; set; } = new(
        true, "op-1", "rev-2", 1, 0, 0, []);
    public ContentDeploymentIngestResult IngestResult { get; set; } = new(
        true, "op-2", "rev-3", 1, 0, []);
    public List<ContentPackGeneration> Generations { get; set; } =
    [
        new("pack-a", "g1", "1.0", Active: true),
        new("pack-a", "g2", "2.0", Previous: false),
    ];
    public ContentPackCheck PackCheck { get; set; } = new(
        "eco:test", "main", "pack-a", "1.0", "2.0", true, false, "update available", ["mod:a"]);
    public ContentPackResult PackResult { get; set; } = new(
        true, "eco:test", "main", "pack-a", "1.0", "2.0", "applied", ["mod:a"]);
    public ContentUpdateCheck UpdateCheck { get; set; } = new(
        "eco:test", "main", "1.0", "2.0", true, "update available", ["mod:a"]);
    public ContentUpdateResult UpdateResult { get; set; } = new(
        "eco:test", "main", true, "1.0", "2.0", 1, "updated", ["mod:a"]);

    public List<ContentPackage> SearchItems { get; } = [];
    public List<ContentApplyRequest?> ApplyRequests { get; } = [];
    public List<ContentDeploymentRequest?> DeploymentRequests { get; } = [];
    public List<ContentPackApplyRequest?> PackApplyRequests { get; } = [];
    public List<ContentToggleRequest?> ToggleRequests { get; } = [];
    public List<string> LifecycleCalls { get; } = [];
    public IReadOnlyList<string> CreatedTargetIds { get; private set; } = [];
    public int StartCalls { get; private set; }

    public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
        InspectFailure is { } failure
            ? throw new InvalidOperationException(failure.Summary)
            : Task.FromResult(Status with { Targets = _targets.ToArray() });

    public ContentEditView Edits { get; set; } = new(Enabled: true, Order: true, Sort: true);

    public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(CancellationToken ct = default)
    {
        var profiles = _profiles.Select(profile => profile with { Edit = Edits }).ToArray();
        OnListProfilesReturned?.Invoke();
        return Task.FromResult<IReadOnlyList<ContentProfile>>(profiles);
    }

    public Task<IReadOnlyList<ContentPackage>> SearchAsync(
        ContentQuery query, CancellationToken ct = default)
    {
        IEnumerable<ContentPackage> items = SearchItems;
        if (!string.IsNullOrWhiteSpace(query.Query) && SearchItems.Count == 0)
        {
            items =
            [
                new ContentPackage("mod:a", "Mod A", ContentKinds.Mod, "1.0", "catalog"),
                new ContentPackage("mod:b", "Mod B", ContentKinds.Mod, "2.0", "catalog"),
            ];
        }
        return Task.FromResult<IReadOnlyList<ContentPackage>>(
            items.Skip((query.Page - 1) * query.Limit).Take(query.Limit).ToArray());
    }

    public Task<ContentResolution> ResolveAsync(
        ContentPlanRequest request, CancellationToken ct = default) =>
        Task.FromResult(Resolution);

    public async Task<ContentApplyResult> ApplyAsync(
        ContentApplyRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct = default)
    {
        ApplyRequests.Add(request);
        progress?.Report(new ContentApplyProgress(ContentApplyStages.Download, 1, 1, 0.5));
        ApplyStarted?.TrySetResult();
        if (ApplyRelease is not null)
            await ApplyRelease.Task.WaitAsync(ct);
        await Task.Yield();
        if (FailApply)
            throw new ContentCapabilityException(ContentErrorCodes.NoApply, "apply exploded");
        return ApplyResult;
    }

    public Task<ContentProfile> SetEnabledAsync(
        ContentToggleRequest request, CancellationToken ct = default)
    {
        ToggleRequests.Add(request);
        var profile = _profiles[0];
        var enabled = request.Enabled;
        var updated = profile with
        {
            Entries = profile.Entries.Select(entry =>
                request.EntryIds.Contains(entry.Id, StringComparer.Ordinal)
                    ? entry with { Enabled = enabled }
                    : entry).ToArray(),
        };
        _profiles[0] = updated;
        return Task.FromResult(updated with { Edit = Edits });
    }

    public Task<ContentProfile> ReorderAsync(
        ContentOrderRequest request, CancellationToken ct = default)
    {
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
        ContentSortRequest request, CancellationToken ct = default) =>
        Task.FromResult(_profiles[0] with { Edit = Edits });

    public Task<ContentDeploymentState> InspectAsync(
        string instanceId, bool deep = false, CancellationToken ct = default) =>
        Task.FromResult(DeploymentState);

    public Task<ContentDeploymentPlan> PlanAsync(
        string instanceId, string method = ContentDeploymentMethods.Auto,
        CancellationToken ct = default)
    {
        DeploymentPlanCalls++;
        var plan = DeploymentPlan with { Method = method };
        AfterDeploymentPlan?.Invoke(DeploymentPlanCalls);
        return Task.FromResult(plan);
    }

    public Task<ContentDeploymentResult> ApplyAsync(
        ContentDeploymentRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default)
    {
        DeploymentRequests.Add(request);
        if (!request.Confirmed)
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.ConsentRequired, "confirm required");
        if (string.IsNullOrWhiteSpace(request.ExpectedPlanHash)
            || request.ExpectedPlanHash != DeploymentPlan.PlanHash)
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.PlanMismatch, "plan mismatch");
        }
        DeploymentMutationCount++;
        progress?.Report(new ContentApplyProgress("write", 1, 1, 1));
        return Task.FromResult(DeploymentResult);
    }

    public Task<ContentDeploymentRecovery> RecoverAsync(
        string instanceId, CancellationToken ct = default) =>
        Task.FromResult(new ContentDeploymentRecovery(
            instanceId, false, null, ContentDeploymentRecoveryOutcomes.None, []));

    public Task<ContentDeploymentResult> PurgeAsync(
        ContentDeploymentPurgeRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default)
    {
        PurgeRequests.Add(request);
        if (!request.Confirmed)
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.ConsentRequired, "confirm required");
        return Task.FromResult(DeploymentResult);
    }

    public Task<ContentDeploymentIngestResult> IngestAsync(
        ContentDeploymentIngestRequest request, CancellationToken ct = default)
    {
        IngestRequests.Add(request);
        return Task.FromResult(IngestResult);
    }

    public Task<IReadOnlyList<ContentPackGeneration>> ListGenerationsAsync(
        string? instanceId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ContentPackGeneration>>(Generations);

    public Task<ContentPackCheck> CheckAsync(
        string? instanceId, string packId, CancellationToken ct = default)
    {
        PackCheckCalls++;
        return Task.FromResult(PackCheck with { PackId = packId });
    }

    public Task<ContentPackResult> PinAsync(
        ContentPackPinRequest request, CancellationToken ct = default)
    {
        PinRequests.Add(request);
        return Task.FromResult(PackResult with { PackId = request.PackId, GameId = request.GameId });
    }

    public Task<ContentPackResult> ApplyAsync(
        ContentPackApplyRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        PackApplyRequests.Add(request);
        if (!request.Confirmed)
            throw new ContentPackException(
                ContentPackErrorCodes.ConfirmationRequired, "confirm required");
        return Task.FromResult(PackResult with { PackId = request.PackId, GameId = request.GameId });
    }

    public Task<ContentPackResult> RollbackAsync(
        ContentPackRollbackRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        RollbackRequests.Add(request);
        return Task.FromResult(PackResult with { PackId = request.PackId, GameId = request.GameId });
    }

    public Task<ContentUpdateCheck> CheckAsync(
        string? instanceId, CancellationToken ct = default)
    {
        UpdateCheckCalls++;
        return Task.FromResult(UpdateCheck with { InstanceId = instanceId });
    }

    public Task<ContentUpdateResult> ApplyAsync(
        ContentUpdateApplyRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        UpdateApplyRequests.Add(request);
        if (!request.Confirmed)
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.ConfirmationRequired, "confirm required");
        return Task.FromResult(UpdateResult with { InstanceId = request.InstanceId });
    }

    public Task<GameTarget> SelectTargetAsync(
        string targetId, CancellationToken ct = default)
    {
        LifecycleCalls.Add($"select:{targetId}");
        if (FailSelect)
            throw new GameTargetException(GameTargetErrorCodes.NoTarget, "select failed");
        var index = _targets.FindIndex(target => target.Id == targetId);
        if (index < 0)
            throw new GameTargetException(GameTargetErrorCodes.NoTarget, "missing target");
        _targets[index] = _targets[index] with { Active = true };
        for (var i = 0; i < _targets.Count; i++)
        {
            if (i != index && _targets[i].Active)
                _targets[i] = _targets[i] with { Active = false };
        }
        return Task.FromResult(_targets[index]);
    }

    public Task<GameTarget> CreateTargetAsync(
        GameTargetCreateRequest request, CancellationToken ct = default)
    {
        LifecycleCalls.Add($"create:{request.Name}");
        var created = new GameTarget(
            Id, DisplayName, request.Name.ToLowerInvariant(), request.Name,
            request.Kind, GameTargetIsolation.Isolated, "1.0", 0, Active: false)
        {
            Rules = new GameTargetRules(CanSelect: true, CanCreate: true, CanDelete: true),
        };
        _targets.Add(created);
        CreatedTargetIds = [created.Id];
        return Task.FromResult(created);
    }

    public Task DeleteTargetAsync(string targetId, CancellationToken ct = default)
    {
        LifecycleCalls.Add($"delete:{targetId}");
        _targets.RemoveAll(target => target.Id == targetId);
        return Task.CompletedTask;
    }
}

internal sealed class ApiFakeCheckpoints : IGameTargetCheckpoints
{
    private readonly List<GameTargetCheckpoint> _items = [];
    public int Creates { get; private set; }
    public int Restores { get; private set; }
    public Exception? RestoreFailure { get; set; }

    public Task<IReadOnlyList<GameTargetCheckpoint>> ListAsync(
        string? gameId = null, string? targetId = null, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<GameTargetCheckpoint>>(
            _items.Where(item =>
                (gameId is null || item.GameId == gameId)
                && (targetId is null || item.TargetId == targetId)).ToArray());

    public Task<GameTargetCheckpoint> CreateAsync(
        string gameId, string targetId, string reason, CancellationToken ct = default)
    {
        Creates++;
        var checkpoint = new GameTargetCheckpoint(
            $"cp-{Creates}", gameId, "Test Game", targetId, "Main", DateTimeOffset.UtcNow,
            reason, 2, 128, []);
        _items.Add(checkpoint);
        return Task.FromResult(checkpoint);
    }

    public Task<GameTargetCheckpointRestore> RestoreAsync(
        string checkpointId, CancellationToken ct = default)
    {
        Restores++;
        if (RestoreFailure is not null)
            throw RestoreFailure;
        if (_items.All(item => item.Id != checkpointId))
            throw new GameTargetException(GameTargetErrorCodes.CheckpointMissing, "missing checkpoint");
        return Task.FromResult(new GameTargetCheckpointRestore(
            checkpointId, 2, 128, [], []));
    }

    public Task<bool> RemoveAsync(string checkpointId, CancellationToken ct = default) =>
        Task.FromResult(_items.RemoveAll(item => item.Id == checkpointId) > 0);
}

internal sealed class ApiFakeDoctor : IProductDoctor
{
    public DoctorReport Report { get; set; } = new(
        [
            new DoctorDiagnostic(
                (DoctorArea)0, "probe", DoctorCodes.ProductStateAbsent, DoctorSeverity.Information,
                null, DoctorRepairDisposition.None),
        ],
        Truncated: false);

    public Task<DoctorReport> InspectAsync(DoctorRequest request, CancellationToken ct = default) =>
        Task.FromResult(Report);
}

internal sealed class ApiFakeSettings : ISettingsService
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    public Dictionary<string, bool> ThrowOnSet { get; } = new(StringComparer.Ordinal);

    public Task<LauncherSettingsList> ListAsync(CancellationToken ct)
    {
        var list = new List<LauncherSettingView>
        {
            Resolve(ProductSettingKeys.TrustMode, "permissive", ["permissive", "pinned"]),
            Resolve(ProductSettingKeys.UpdateChannel, "stable", ["stable", "beta"]),
        };
        return Task.FromResult(new LauncherSettingsList(list));
    }

    public Task<LauncherSettingView> GetAsync(string key, CancellationToken ct)
    {
        if (key is not (ProductSettingKeys.TrustMode or ProductSettingKeys.UpdateChannel))
            throw new ProductSettingException("SETTINGS_UNKNOWN_KEY", $"unknown key {key}");
        var allowed = key == ProductSettingKeys.TrustMode
            ? new[] { "permissive", "pinned" }
            : new[] { "stable", "beta" };
        return Task.FromResult(Resolve(key, allowed[0], allowed));
    }

    public Task<LauncherSettingView> SetAsync(string key, string value, CancellationToken ct)
    {
        if (key is not (ProductSettingKeys.TrustMode or ProductSettingKeys.UpdateChannel))
            throw new ProductSettingException("SETTINGS_UNKNOWN_KEY", $"unknown key {key}");
        var allowed = key == ProductSettingKeys.TrustMode
            ? new[] { "permissive", "pinned" }
            : new[] { "stable", "beta" };
        if (!allowed.Contains(value, StringComparer.Ordinal))
            throw new ProductSettingException("SETTINGS_INVALID_VALUE", "invalid value");
        _values[key] = value;
        return Task.FromResult(Resolve(key, allowed[0], allowed));
    }

    private LauncherSettingView Resolve(
        string key, string defaultValue, IReadOnlyList<string> allowed)
    {
        if (_values.TryGetValue(key, out var stored))
            return new LauncherSettingView(key, stored, "store", defaultValue, "desc", allowed);
        return new LauncherSettingView(key, defaultValue, "default", defaultValue, "desc", allowed);
    }
}

internal sealed class ApiFakeSettingsPort :
    ISettingsService,
    IContentUpdatePolicySettings
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    public int WriteCalls { get; private set; }
    public int ReadCalls { get; private set; }

    public Task<LauncherSettingsList> ListAsync(CancellationToken ct) =>
        Task.FromResult(new LauncherSettingsList([]));

    public Task<LauncherSettingView> GetAsync(string key, CancellationToken ct) =>
        Task.FromResult(new LauncherSettingView(
            key,
            _values.GetValueOrDefault(key) ?? "{}",
            _values.ContainsKey(key) ? "store" : "default",
            "{}",
            null,
            []));

    public Task<LauncherSettingView> SetAsync(string key, string value, CancellationToken ct)
    {
        _values[key] = value;
        return GetAsync(key, ct);
    }

    public Task<string> ReadAsync(string key, CancellationToken ct = default)
    {
        ReadCalls++;
        return Task.FromResult(_values.GetValueOrDefault(key) ?? "{}");
    }

    public Task WriteAsync(string key, string value, CancellationToken ct = default)
    {
        WriteCalls++;
        _values[key] = value;
        return Task.CompletedTask;
    }
}

internal sealed class ApiFakeLocalIdentities : ILocalIdentities
{
    private LocalIdentity? _current;

    public ApiFakeLocalIdentities(LocalIdentity? current = null) => _current = current;

    public Task<LocalIdentity?> CurrentAsync(CancellationToken ct = default) =>
        Task.FromResult(_current);

    public Task<LocalIdentity> EnsureAsync(string? displayName = null, CancellationToken ct = default) =>
        Task.FromResult(_current ??= new LocalIdentity(
            "local-1", displayName ?? "Player", ApiFixtures.Start, ApiFixtures.Start));

    public Task<LocalIdentity> RenameAsync(string displayName, CancellationToken ct = default)
    {
        if (_current is null)
            throw new InvalidOperationException("No identity exists.");
        _current = _current with { DisplayName = displayName, UpdatedAt = ApiFixtures.Start.AddDays(1) };
        return Task.FromResult(_current);
    }
}

internal sealed class ApiFakeAccountProvider(string id, string displayName) : IAccountProvider
{
    public string Id { get; } = id;
    public string DisplayName { get; } = displayName;
    public IReadOnlyCollection<string> Capabilities { get; } = ["game-session"];
    public List<string> Calls { get; } = [];
    public AccountChallenge? Challenge { get; set; }
    public bool RequireCredentials { get; set; }
    public bool RequireSecret { get; set; }
    public Exception? LoginFailure { get; set; }

    public async Task<AccountLoginResult> LoginAsync(
        AccountLoginRequest request, CancellationToken ct = default)
    {
        Calls.Add("login");
        if (LoginFailure is not null)
            throw LoginFailure;
        if (Challenge is not null)
            await request.PresentChallenge(Challenge, ct);
        string username = request.Name ?? "online-user";
        if (RequireCredentials)
        {
            var input = await request.AskCredentials!(
                new AccountCredentialRequest(Id, null, true, true, false, "sign in"), ct);
            if (input is null)
                throw new AccountProviderException("cancelled", "no credentials");
            username = input.Username;
        }
        if (RequireSecret)
        {
            var secret = await request.AskSecret!("API key", "paste key", ct);
            if (string.IsNullOrWhiteSpace(secret))
                throw new AccountProviderException("cancelled", "no secret");
        }
        return new AccountLoginResult(
            new AccountDraft(
                $"{Id}-{username.ToLowerInvariant()}",
                username,
                ProfileId: $"{Id}-profile"),
            string.Equals(Id, AccountProviders.Offline, StringComparison.Ordinal)
                ? null
                : new AccountCredential { AccessToken = "super-secret-token" });
    }

    public Task<AccountLoginResult> RefreshAsync(
        Account account, AccountCredential current, CancellationToken ct = default)
    {
        Calls.Add("refresh");
        return Task.FromResult(new AccountLoginResult(
            new AccountDraft(
                account.Id,
                account.Username,
                account.ProfileId),
            new AccountCredential { AccessToken = "rotated-secret-token" }));
    }
}

internal sealed class ApiFakePlayStats : IPlayStats
{
    public IReadOnlyList<GameStats> Games { get; set; } = [];
    public Task<GameStats?> GetGameAsync(string gameId, CancellationToken ct = default) =>
        Task.FromResult(Games.FirstOrDefault(game => game.GameId == gameId));
    public Task<IReadOnlyList<GameStats>> ListGamesAsync(CancellationToken ct = default) =>
        Task.FromResult(Games);
    public Task<PlaySession?> CurrentAsync(string? gameId = null, CancellationToken ct = default) =>
        Task.FromResult<PlaySession?>(null);
    public Task<IReadOnlyList<PlaySession>> RunningAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<PlaySession>>([]);
    public Task<PlaySession?> RunningForAsync(
        string gameId, string? instanceId = null, CancellationToken ct = default) =>
        Task.FromResult<PlaySession?>(null);
    public Task<PlaySession?> GetSessionAsync(
        string sessionId, CancellationToken ct = default) => Task.FromResult<PlaySession?>(null);
    public Task<PlaySessionList> SessionsAsync(
        PlaySessionQuery query, CancellationToken ct = default) =>
        Task.FromResult(new PlaySessionList([]));
    public Task<PlayStatsSummary> SummaryAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();
    public Task<int> ReconcileAsync(CancellationToken ct = default) => Task.FromResult(0);
    public Task ClearAsync(CancellationToken ct = default) => Task.CompletedTask;
}
