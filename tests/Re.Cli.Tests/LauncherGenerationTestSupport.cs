using Re.Abi;
using Re.Application;
using Re.Application.ContentUpdates;
using Re.Application.Doctor;
using Re.Host;
using Re.Kernel;
using Re.LauncherHost;
using Re.Modules;
using Re.Module.Sdk;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Api;
using Re.Testing;

namespace Re.Cli.Tests;

/// <summary>Shared fixture for launcher generation tests: a real product store/runtime over a
/// throwaway profile with a custom generation factory that contributes a fake game and policy
/// service. The fixture never spawns a process apart from the test host itself.</summary>
internal sealed class LauncherGenerationFixture : IAsyncDisposable
{
    private readonly string _root;
    private readonly string? _previousModules;
    private readonly bool _keepProfile;

    private LauncherGenerationFixture(
        string root,
        string? previousModules,
        HostRuntime runtime,
        LauncherRuntime launcher,
        bool keepProfile)
    {
        _root = root;
        _previousModules = previousModules;
        _keepProfile = keepProfile;
        Runtime = runtime;
        Launcher = launcher;
    }

    internal HostRuntime Runtime { get; }
    internal LauncherRuntime Launcher { get; }
    internal HostGeneration Current => Launcher.Generations.Current;
    internal string Root => _root;

    internal static async Task<LauncherGenerationFixture> CreateAsync(
        Func<LauncherRuntime, ModuleTrustPolicy, CancellationToken, Task<PendingGeneration>> loader,
        Func<long>? externalRevision = null,
        TimeProvider? time = null,
        string? modulesRoot = null,
        string? profileRoot = null,
        bool keepProfileOnDispose = false,
        Func<HostRuntime, Task>? prepareRuntime = null,
        int? retention = null)
    {
        var root = profileRoot ?? Directory.CreateTempSubdirectory("rook-launcher-generation-").FullName;
        var previous = Environment.GetEnvironmentVariable("RL_MODULES");
        try
        {
            Environment.SetEnvironmentVariable("RL_MODULES", modulesRoot);
            var paths = ProductPaths.FromProfileRoot(root);
            var creation = await HostRuntime.CreateAsync(
                ["--profile", root, "--no-color", "daemon", "run"],
                paths,
                new KernelWorkspace(paths.KernelWorkspace),
                new SqliteAppStore(paths.Store),
                new LauncherHostOptions(),
                configurePlatformPlugins: null,
                allowDevelopmentWithoutInventory: true);
            if (creation.RecoveryError is not null)
                throw new InvalidOperationException(creation.RecoveryError);
            var runtime = creation.Runtime
                ?? throw new InvalidOperationException("The host runtime was not created.");
            try
            {
                if (prepareRuntime is not null)
                    await prepareRuntime(runtime).ConfigureAwait(false);
                var launcher = retention is null
                    ? await LauncherRuntime.CreateAsync(
                        runtime, externalRevision, time, loader, CancellationToken.None)
                    : await LauncherRuntime.CreateAsync(
                        runtime,
                        externalRevision,
                        time,
                        loader,
                        LauncherRuntime.DefaultEventHistoryLimit,
                        retention.Value,
                        CancellationToken.None);
                return new LauncherGenerationFixture(
                    root, previous, runtime, launcher, keepProfileOnDispose);
            }
            catch
            {
                runtime.Dispose();
                throw;
            }
        }
        catch
        {
            Environment.SetEnvironmentVariable("RL_MODULES", previous);
            if (!keepProfileOnDispose)
                TryDelete(root);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Launcher.DisposeAsync().ConfigureAwait(false);
        Runtime.Dispose();
        Environment.SetEnvironmentVariable("RL_MODULES", _previousModules);
        if (!_keepProfile)
            TryDelete(_root);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Builds a complete pending generation over fixture services without loading a module
/// assembly. Production generation loading is covered separately against the real loader.</summary>
internal static class LauncherGenerationTestFactory
{
    internal static PendingGeneration Pending(
        LauncherRuntime launcher,
        ModuleTrustPolicy trust,
        string catalogGeneration,
        FixtureGame? game = null,
        ModulePlacementMap? placement = null,
        IProductDoctor? doctor = null,
        IGameStatus? extraGame = null,
        Action<ModuleServices>? configureServices = null,
        LauncherModuleSet? modules = null)
    {
        var runtime = launcher.Runtime;
        var host = new PluginHost(
            runtime.Store,
            new AppEvents(),
            runtime.Jobs,
            runtime.Secrets,
            conflictDemand: null,
            prompt: runtime.Prompt);
        var services = new ModuleServices();
        var games = new GameStatusRegistry();
        if (game is not null)
            games.Add(game);
        if (extraGame is not null)
            games.Add(extraGame);
        services.Provide<IGameStatusRegistry>(games);
        services.Provide<IGameTargetRegistry>(new GameTargetRegistry(games));
        services.Provide<ISettingsService>(runtime.ProductSettings);
        services.Provide<IContentUpdatePolicySettings>(runtime.ProductSettings);
        if (doctor is not null)
            services.Provide(doctor);
        var updates = new ContentUpdateWorkflow(games, runtime.ProductSettings);
        services.Provide(updates);
        services.Provide<IContentUpdateGate>(updates);
        configureServices?.Invoke(services);
        modules ??= new LauncherModuleSet();
        var snapshot = LauncherGenerationFactory.CreateCatalogSnapshot(
            [], catalogGeneration, launcher.Time.GetUtcNow());
        return new PendingGeneration
        {
            Modules = modules,
            Host = host,
            Services = services,
            TrustPolicy = trust,
            CatalogSnapshot = snapshot,
            Placement = placement ?? new ModulePlacementMap(
                new Dictionary<string, ModuleOperationPlacement>(StringComparer.Ordinal)),
        };
    }
}

/// <summary>One in-process game fixture implementing the capabilities the typed API and
/// scheduled-update host exercise. No operation starts a child process.</summary>
internal sealed class FixtureGame : IGameStatus, IGameTargetSwitch, IContentUpdate
{
    internal const string GameIdValue = "eco:test";

    private int _selectCalls;
    private int _applyCalls;
    private int _inspectCalls;

    public string Id => GameIdValue;
    public string DisplayName => "Test Game";
    public string GameId => GameIdValue;
    public int SelectCalls => Volatile.Read(ref _selectCalls);
    public int ApplyCalls => Volatile.Read(ref _applyCalls);
    public int InspectCalls => Volatile.Read(ref _inspectCalls);
    public TaskCompletionSource? SelectEntered { get; set; }
    public TaskCompletionSource? SelectRelease { get; set; }
    public TaskCompletionSource? ApplyEntered { get; set; }
    public TaskCompletionSource? ApplyRelease { get; set; }
    public TaskCompletionSource? InspectEntered { get; set; }
    public TaskCompletionSource? InspectRelease { get; set; }

    public async Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        Interlocked.Increment(ref _inspectCalls);
        InspectEntered?.TrySetResult();
        if (InspectRelease is not null)
            await InspectRelease.Task.WaitAsync(ct).ConfigureAwait(false);
        return Status();
    }

    private static GameStatus Status() =>
        new(GameIdValue, "Test Game", true, "ready", [], null)
        {
            Capabilities = new GameCapabilities
            {
                ManagesInstall = true,
                HasMods = true,
                CanLaunch = true,
                ContributesInstances = true,
            },
            Targets =
            [
                new GameTarget(
                    GameIdValue,
                    "Test Game",
                    "alt",
                    "Alternate",
                    GameTargetKind.Profile,
                    GameTargetIsolation.Switched,
                    "1.0",
                    0,
                    Active: false)
                {
                    Rules = new GameTargetRules(CanSelect: true),
                },
            ],
        };

    public async Task<GameTarget> SelectTargetAsync(
        string targetId, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _selectCalls);
        SelectEntered?.TrySetResult();
        if (SelectRelease is not null)
            await SelectRelease.Task.WaitAsync(ct).ConfigureAwait(false);
        return Status().Targets.Single(target => target.Id == targetId) with
        {
            Active = true,
        };
    }

    public Task<ContentUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default) =>
        Task.FromResult(new ContentUpdateCheck(
            GameIdValue,
            instanceId,
            "1.0",
            "2.0",
            Available: true,
            "update available",
            ["mod"]));

    public async Task<ContentUpdateResult> ApplyAsync(
        ContentUpdateApplyRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        Interlocked.Increment(ref _applyCalls);
        ApplyEntered?.TrySetResult();
        if (ApplyRelease is not null)
            await ApplyRelease.Task.WaitAsync(ct).ConfigureAwait(false);
        progress?.Report(new ContentUpdateProgress("download", 0.5, 1, 2));
        return new ContentUpdateResult(
            request.GameId,
            request.InstanceId,
            Updated: true,
            FromVersion: "1.0",
            ToVersion: "2.0",
            Applied: 1,
            Summary: "updated",
            Changes: ["mod"]);
    }
}

/// <summary>A fixed clock for deterministic scheduler/reload tests.</summary>
internal sealed class GenerationTestClock(DateTimeOffset utcNow) : TimeProvider
{
    private DateTimeOffset _now = utcNow;

    public override DateTimeOffset GetUtcNow() => _now;

    internal void Advance(TimeSpan by) => _now = _now.Add(by);
}

/// <summary>Content-search game whose SearchAsync can be held open across a generation reload.</summary>
internal sealed class BlockingContentGame : IGameStatus, IContentGame
{
    internal const string GameIdValue = "eco:content";

    private int _searchCalls;

    public string Id => GameIdValue;
    public string DisplayName => "Content Game";
    public string GameId => GameIdValue;
    public int SearchCalls => Volatile.Read(ref _searchCalls);
    public TaskCompletionSource? SearchEntered { get; set; }
    public TaskCompletionSource? SearchRelease { get; set; }

    public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
        Task.FromResult(new GameStatus(GameIdValue, "Content Game", true, "ready", [], null)
        {
            Capabilities = new GameCapabilities { ManagesInstall = true, HasMods = true },
        });

    public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ContentProfile>>(
        [
            new ContentProfile(
                GameIdValue,
                "main",
                "Content Game",
                "1.0",
                [],
                new ContentPolicy()),
        ]);

    public async Task<IReadOnlyList<ContentPackage>> SearchAsync(
        ContentQuery query,
        CancellationToken ct = default)
    {
        Interlocked.Increment(ref _searchCalls);
        SearchEntered?.TrySetResult();
        if (SearchRelease is not null)
            await SearchRelease.Task.WaitAsync(ct).ConfigureAwait(false);
        return [];
    }

    public Task<ContentResolution> ResolveAsync(
        ContentPlanRequest request,
        CancellationToken ct = default) =>
        Task.FromResult(new ContentResolution(true, []));
}

/// <summary>Doctor implementation whose inspection can be held open across a reload.</summary>
internal sealed class BlockingDoctor : IProductDoctor
{
    public TaskCompletionSource? Entered { get; set; }
    public TaskCompletionSource? Release { get; set; }

    public async Task<DoctorReport> InspectAsync(
        DoctorRequest request,
        CancellationToken ct = default)
    {
        Entered?.TrySetResult();
        if (Release is not null)
            await Release.Task.WaitAsync(ct).ConfigureAwait(false);
        return new DoctorReport([], false);
    }
}

/// <summary>The minimal durable settings service used when a custom generation does not provide a
/// product settings service. Keeps values in memory and reports the closed trust/update choices.</summary>
internal sealed class TestSettingsService : ISettingsService
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public Task<LauncherSettingsList> ListAsync(CancellationToken ct) =>
        Task.FromResult(new LauncherSettingsList(
        [
            View(ProductSettingKeys.TrustMode, "permissive", ["permissive", "pinned"]),
            View(ProductSettingKeys.UpdateChannel, "stable", ["stable", "beta"]),
        ]));

    public Task<LauncherSettingView> GetAsync(string key, CancellationToken ct)
    {
        var allowed = key == ProductSettingKeys.TrustMode
            ? new[] { "permissive", "pinned" }
            : key == ProductSettingKeys.UpdateChannel
                ? new[] { "stable", "beta" }
                : throw new ProductSettingException("SETTINGS_UNKNOWN_KEY", $"Unknown setting '{key}'.");
        return Task.FromResult(View(key, allowed[0], allowed));
    }

    public Task<LauncherSettingView> SetAsync(string key, string value, CancellationToken ct)
    {
        var allowed = key == ProductSettingKeys.TrustMode
            ? new[] { "permissive", "pinned" }
            : key == ProductSettingKeys.UpdateChannel
                ? new[] { "stable", "beta" }
                : throw new ProductSettingException("SETTINGS_UNKNOWN_KEY", $"Unknown setting '{key}'.");
        if (!allowed.Contains(value, StringComparer.Ordinal))
            throw new ProductSettingException("SETTINGS_INVALID_VALUE", "Invalid setting value.");
        _values[key] = value;
        return Task.FromResult(View(key, allowed[0], allowed));
    }

    private LauncherSettingView View(string key, string fallback, IReadOnlyList<string> allowed) =>
        _values.TryGetValue(key, out var stored)
            ? new LauncherSettingView(key, stored, "store", fallback, "desc", allowed)
            : new LauncherSettingView(key, fallback, "default", fallback, "desc", allowed);
}
