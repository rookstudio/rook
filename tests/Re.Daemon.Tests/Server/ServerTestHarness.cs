using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Abi;
using Re.Application;
using Re.Application.ContentUpdates;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Host;
using Re.Kernel;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Server;

/// <summary>One deterministic daemon process fixture over a throwaway profile: a real
/// <see cref="HostRuntime"/> + product SQLite store, a custom generation loader contributing an
/// in-process fixture game (no module assemblies, no child processes), a real endpoint listener
/// and a <see cref="DaemonClient"/> for typed roundtrips.</summary>
internal sealed class ServerFixture : IAsyncDisposable
{
    private readonly string _root;
    private readonly ComponentStoreCapturePlugin _componentStoreCapture;
    private readonly List<DaemonClient> _clients = [];
    private int _generationLoads;
    private int _disposed;

    private ServerFixture(
        string root,
        ProductPaths paths,
        HostRuntime runtime,
        ServerFixtureGame game,
        ComponentStoreCapturePlugin componentStoreCapture,
        ServerFixtureSurfaceProvider surfaceProvider)
    {
        _root = root;
        Paths = paths;
        Runtime = runtime;
        Game = game;
        _componentStoreCapture = componentStoreCapture;
        SurfaceProvider = surfaceProvider;
    }

    internal HostRuntime Runtime { get; }

    internal ServerFixtureSurfaceProvider SurfaceProvider { get; }

    internal ProductPaths Paths { get; }

    internal DaemonEndpointPathInfo EndpointPaths =>
        Server?.EndpointPaths ?? Paths.DaemonEndpointInfo;

    internal IReadOnlyList<string> RegistryCachePaths => RegistryCachePathsFor(Paths);

    internal ServerFixtureGame Game { get; }

    internal DaemonProcess? Server { get; private set; }

    internal Task<int>? ServerTask { get; private set; }

    internal int GenerationLoads => Volatile.Read(ref _generationLoads);

    internal static async Task<ServerFixture> CreateAsync(
        bool seedModule = false,
        bool seedConflictPlugin = false,
        bool seedDuplicateRoot = false,
        int registryOffers = 1)
    {
        var root = Directory.CreateTempSubdirectory("rook-daemon-server-").FullName;
        var paths = ProductPaths.FromProfileRoot(root);
        Directory.CreateDirectory(paths.UserModules);
        SeedRegistryCache(paths, registryOffers);
        string? bundledRoot = null;
        if (seedModule || seedDuplicateRoot)
            SeedExampleModule(paths);
        if (seedConflictPlugin)
            SeedConflictPluginModule(paths);
        if (seedDuplicateRoot)
        {
            bundledRoot = Path.Combine(root, "bundled-modules");
            Directory.CreateDirectory(bundledRoot);
            SeedExampleModule(bundledRoot);
        }
        var creation = await HostRuntime.CreateAsync(
            ["--profile", root, "--no-color", "daemon", "run"],
            paths,
            new KernelWorkspace(paths.KernelWorkspace),
            new SqliteAppStore(paths.Store),
            new LauncherHostOptions(),
            configurePlatformPlugins: null,
            bundledRoots: bundledRoot is null ? null : [bundledRoot],
            allowDevelopmentWithoutInventory: true).ConfigureAwait(false);
        if (creation.RecoveryError is not null)
            throw new InvalidOperationException(creation.RecoveryError);
        var runtime = creation.Runtime
            ?? throw new InvalidOperationException("The host runtime was not created.");
        var capture = new ComponentStoreCapturePlugin();
        runtime.Host.AddPlugin(ComponentStoreCapturePlugin.Id, capture, TrustLevel.Trusted);
        return new ServerFixture(
            root,
            paths,
            runtime,
            new ServerFixtureGame(root),
            capture,
            new ServerFixtureSurfaceProvider());
    }

    internal IStore ComponentStore =>
        ComponentStoreAsync(CancellationToken.None).GetAwaiter().GetResult();

    internal async Task<IStore> ComponentStoreAsync(CancellationToken ct = default)
    {
        await Runtime.EnsureDaemonHostAsync(ct).ConfigureAwait(false);
        return await _componentStoreCapture.Store.WaitAsync(ct).ConfigureAwait(false);
    }

    internal async Task StartServerAsync(
        Func<LauncherRuntime, ModuleTrustPolicy, CancellationToken, Task<PendingGeneration>>? loader = null,
        DaemonProcessOptions? options = null,
        CancellationToken ct = default)
    {
        var configured = options ?? new DaemonProcessOptions
        {
            ShutdownGrace = TimeSpan.FromSeconds(2),
            SignalGrace = TimeSpan.FromSeconds(2),
            SessionCloseWait = TimeSpan.FromMilliseconds(250),
            ReplyFlushTimeout = TimeSpan.FromSeconds(1),
        };
        var generationLoader = loader
            ?? configured.GenerationLoader
            ?? ((launcher, trust, token) =>
            {
                Interlocked.Increment(ref _generationLoads);
                return ServerFixtureGeneration.CreateAsync(this, launcher, trust, token);
            });
        var effective = configured with { GenerationLoader = generationLoader };
        Server = DaemonProcess.Create(Runtime, effective);
        ServerTask = Server.RunAsync(ct);
        var ready = await Server.Ready.WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        if (!ready)
        {
            var exit = ServerTask.IsCompleted ? ServerTask.Result : -1;
            throw new InvalidOperationException(
                $"The fixture daemon did not become ready (exit code {exit}).");
        }
    }

    internal DaemonClient CreateClient(Func<DaemonClientOptions, DaemonClientOptions>? configure = null)
    {
        var options = new DaemonClientOptions
        {
            Paths = EndpointPaths,
            ModuleContractVersion = ModuleContract.Version.ToString(CultureInfo.InvariantCulture),
            RequiredCapabilities = DaemonProcess.Capabilities,
            ConnectTimeout = TimeSpan.FromSeconds(3),
            HandshakeTimeout = TimeSpan.FromSeconds(3),
            CallTimeout = TimeSpan.FromSeconds(10),
            AutoStartTimeout = TimeSpan.FromSeconds(3),
            ReconnectAttempts = 2,
            ReconnectBaseDelay = TimeSpan.FromMilliseconds(10),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(50),
        };
        if (configure is not null)
            options = configure(options);
        var client = new DaemonClient(options);
        lock (_clients)
            _clients.Add(client);
        return client;
    }

    internal async Task<int> StopServerAsync(int graceSeconds = 0, bool cancelActive = true)
    {
        if (Server is null || ServerTask is null)
            return 0;
        Server.RequestShutdown(graceSeconds, cancelActive);
        return await ServerTask.WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        DaemonClient[] clients;
        lock (_clients)
        {
            clients = _clients.ToArray();
            _clients.Clear();
        }
        foreach (var client in clients)
        {
            try
            {
                await client.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
            }
        }
        if (Server is not null && ServerTask is not null && !ServerTask.IsCompleted)
        {
            Server.RequestShutdown(0, cancelActive: true);
            try
            {
                await ServerTask.WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is TimeoutException or OperationCanceledException)
            {
            }
        }
        Runtime.Dispose();
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
        }
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private static readonly string[] DefaultRegistrySources =
    [
        "https://raw.githubusercontent.com/rookstudio/rook-registry/registry/index.json",
        "https://cdn.jsdelivr.net/gh/rookstudio/rook-registry@registry/index.json",
    ];

    private static IReadOnlyList<string> RegistryCachePathsFor(ProductPaths paths)
    {
        var directory = Path.Combine(paths.Cache, "registry");
        return DefaultRegistrySources
            .Select(source => Path.Combine(
                directory,
                Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)))
                    + ".json"))
            .ToArray();
    }

    private static void SeedRegistryCache(ProductPaths paths, int offerCount = 1)
    {
        var cacheRoot = Path.Combine(paths.Cache, "registry");
        Directory.CreateDirectory(cacheRoot);
        var now = DateTimeOffset.UtcNow;
        var count = Math.Max(1, offerCount);
        var modules = Enumerable.Range(0, count)
            .Select(index => index == 0
                ? new ModuleRegistryEntry(
                    "external-sample",
                    "2.0.0",
                    ModuleKinds.Extension,
                    "External Sample",
                    "Fixture registry offer.",
                    new ModuleRegistryPackage(
                        "https://example.invalid/packages/external-sample-2.0.0.tar.gz",
                        new string('a', 64)))
                { Triggers = ["app-installed:discord", "app-installed:steam"] }
                : new ModuleRegistryEntry(
                    $"extra-sample-{index:D2}",
                    "1.0.0",
                    ModuleKinds.Extension,
                    $"Extra Sample {index}",
                    "Fixture registry offer.",
                    new ModuleRegistryPackage(
                        $"https://example.invalid/packages/extra-sample-{index:D2}-1.0.0.tar.gz",
                        new string('b', 64))))
            .ToArray();
        var document = new ModuleRegistryDocument(
            SchemaVersion: ModuleRegistry.CurrentSchemaVersion,
            Kind: ModuleRegistry.Kind,
            Name: "Fixture Registry",
            IssuedAt: now.AddHours(-1),
            ExpiresAt: now.AddDays(1),
            Modules: modules);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            document, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        foreach (var path in RegistryCachePathsFor(paths))
            File.WriteAllBytes(path, bytes);
    }

    private static void SeedExampleModule(ProductPaths paths) =>
        SeedExampleModule(paths.UserModules);

    private static void SeedExampleModule(string moduleRoot)
    {
        var assembly = typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location;
        var sourceDirectory = Path.GetDirectoryName(assembly)!;
        var directory = Path.Combine(moduleRoot, "external-sample");
        Directory.CreateDirectory(directory);
        File.Copy(assembly, Path.Combine(directory, Path.GetFileName(assembly)), overwrite: true);
        File.Copy(
            Path.Combine(sourceDirectory, "module.json"),
            Path.Combine(directory, "module.json"),
            overwrite: true);
        var deps = Path.Combine(
            sourceDirectory,
            Path.GetFileNameWithoutExtension(assembly) + ".deps.json");
        if (File.Exists(deps))
            File.Copy(deps, Path.Combine(directory, Path.GetFileName(deps)), overwrite: true);
    }

    private static void SeedConflictPluginModule(ProductPaths paths)
    {
        var assembly = typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location;
        var sourceDirectory = Path.GetDirectoryName(assembly)!;
        var directory = Path.Combine(paths.UserModules, "external-conflict");
        Directory.CreateDirectory(directory);
        File.Copy(assembly, Path.Combine(directory, Path.GetFileName(assembly)), overwrite: true);
        var deps = Path.Combine(
            sourceDirectory,
            Path.GetFileNameWithoutExtension(assembly) + ".deps.json");
        if (File.Exists(deps))
            File.Copy(deps, Path.Combine(directory, Path.GetFileName(deps)), overwrite: true);
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            """
            {
              "schemaVersion": 5,
              "packageFormat": 2,
              "id": "external-conflict",
              "version": "1.0.0",
              "assembly": "Re.Sample.ExternalModule.dll",
              "minHostApi": 5,
              "entry": "Re.Sample.ExternalModule.ConflictingPluginModule"
            }
            """);
    }
}

/// <summary>Captures the host's version-checking component store for tests that seed or inspect
/// durable typed rows. It is test-owned and registered before the daemon host builds.</summary>
internal sealed class ComponentStoreCapturePlugin : IPlugin
{
    internal static readonly PluginId Id = new("re.daemon.tests.component-store");

    private readonly TaskCompletionSource<IStore> _store =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Task<IStore> Store => _store.Task;

    public void Configure(IPluginBuilder builder)
    {
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        _store.TrySetResult(context.Store);
        return Task.CompletedTask;
    }

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Builds deterministic fixture generations through the host's real generation
/// preparation (real services, placement map, catalog snapshot and plugin host) and then adds the
/// in-process fixture game to the generation's game registry. No module assembly is loaded and no
/// child process is spawned.</summary>
internal static class ServerFixtureGeneration
{
    internal static async Task<PendingGeneration> CreateAsync(
        ServerFixture fixture,
        LauncherRuntime launcher,
        ModuleTrustPolicy trust,
        CancellationToken ct)
    {
        var pending = await LauncherGenerationFactory
            .PrepareAsync(launcher.Runtime, trust, launcher.Time, ct)
            .ConfigureAwait(false);
        var games = pending.Services.Find<IGameStatusRegistry>()
            ?? pending.Services.Require<IGameStatusRegistry>();
        games.Add(fixture.Game);
        pending.Services.Find<IModuleSurfaceRegistry>()
            ?.Register(fixture.SurfaceProvider);
        return pending;
    }
}

/// <summary>In-process host-trusted catalog provider used to roundtrip overview surfaces and
/// typed surface edits through the real daemon transport.</summary>
internal sealed class ServerFixtureSurfaceProvider : ISurfacePackageRemover, ISurfaceFormProvider,
    ISurfaceExchangeProvider
{
    internal const string SurfaceId = "library.catalog";
    internal const string EntryId = "fixture:game";
    internal const string InstallItemId = "item:game";
    internal const string FormItemId = "item:form";
    internal const string RelatedItemId = "item:game-tool";
    internal const string PackageProvider = "fixture";
    internal static readonly string PackageRevision = new('a', 128);
    internal static readonly string FormInitialRevision = new('c', 64);
    internal static readonly string FormUpdatedRevision = new('d', 64);
    internal const string ExchangeReadAction = "inspect";
    internal const string ExchangeSectionsAction = "inspect-sections";
    internal const string ExchangeMutateAction = "mutate";
    internal const string ExchangeInitialRevision = "rev-exchange-1";
    internal const string ExchangeUpdatedRevision = "rev-exchange-2";

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> ExchangeDeclarations =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [ExchangeReadAction] = [],
            [ExchangeSectionsAction] = [],
            [ExchangeMutateAction] = [SurfaceFormEffects.Write],
        };

    private ModuleSurface _surface = Create();
    private int _installCount;
    private int _removeCount;
    private int _formSubmitCount;
    private int _exchangeCount;

    internal int InstallCount => Volatile.Read(ref _installCount);

    internal int RemoveCount => Volatile.Read(ref _removeCount);

    internal int FormSubmitCount => Volatile.Read(ref _formSubmitCount);

    internal SurfaceFormRequest? LastFormRequest { get; private set; }

    internal int ExchangeCount => Volatile.Read(ref _exchangeCount);

    internal SurfaceExchangeRequest? LastExchangeRequest { get; private set; }

    public IReadOnlyDictionary<string, IReadOnlyList<string>> Exchanges => ExchangeDeclarations;

    public Task<SurfaceExchangeResult> ExchangeAsync(
        SurfaceExchangeRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (!string.Equals(request.SurfaceId, SurfaceId, StringComparison.Ordinal))
        {
            throw new SurfaceEditException(
                SurfaceErrorCodes.SurfaceNotFound,
                "The exchange does not belong to this surface.");
        }
        switch (request.Action)
        {
            case ExchangeReadAction:
                return Task.FromResult(new SurfaceExchangeResult(
                    Output: $"inspected:{request.Input}:{request.Revision}",
                    Revision: request.Revision));
            case ExchangeSectionsAction:
                return Task.FromResult(new SurfaceExchangeResult(
                    Sections:
                    [
                        new SurfaceSection(
                            "exchange.section",
                            "Remote rows",
                            [
                                new SurfaceItem(
                                    "exchange.item",
                                    "Remote row",
                                    "Delivered directly",
                                    ServerFixtureGame.GameIdValue),
                            ]),
                    ],
                    Revision: ExchangeInitialRevision));
            case ExchangeMutateAction:
                if (!string.Equals(
                    request.Revision, ExchangeInitialRevision, StringComparison.Ordinal))
                {
                    throw new SurfaceEditException(
                        "surface.exchange-stale",
                        "The exchange revision is stale.");
                }
                LastExchangeRequest = request;
                Interlocked.Increment(ref _exchangeCount);
                return Task.FromResult(new SurfaceExchangeResult(
                    Output: "mutated",
                    Revision: ExchangeUpdatedRevision));
            default:
                throw new SurfaceEditException(
                    SurfaceErrorCodes.SurfaceEditUnsupported,
                    "The fixture surface does not support this action.");
        }
    }

    public Task<ModuleSurface> ReadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_surface);
    }

    public Task<ModuleSurface> EditAsync(SurfaceEdit edit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ct.ThrowIfCancellationRequested();
        if (!string.Equals(edit.SurfaceId, SurfaceId, StringComparison.Ordinal))
        {
            throw new SurfaceEditException(
                SurfaceErrorCodes.SurfaceNotFound,
                $"No fixture catalog owns '{edit.SurfaceId}'.");
        }
        if (edit.Kind != SurfaceEditKinds.SetFavorite)
        {
            throw new SurfaceEditException(
                SurfaceErrorCodes.SurfaceEditUnsupported,
                "The fixture catalog supports favorite edits only.");
        }
        var found = false;
        var games = _surface.Catalog!.Games.Select(game =>
        {
            if (!string.Equals(game.Id, edit.ItemId, StringComparison.Ordinal))
                return game;
            found = true;
            return game with { Favorite = edit.Value!.Value };
        }).ToArray();
        if (!found)
        {
            throw new SurfaceEditException(
                SurfaceErrorCodes.SurfaceEditRejected,
                "The fixture catalog has no matching entry.");
        }
        _surface = _surface with
        {
            Catalog = _surface.Catalog! with { Games = games },
        };
        return Task.FromResult(_surface);
    }

    public Task InstallAsync(
        string itemId, string revision, Action<string> report, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        ArgumentException.ThrowIfNullOrWhiteSpace(revision);
        ArgumentNullException.ThrowIfNull(report);
        ct.ThrowIfCancellationRequested();
        var current = Volatile.Read(ref _surface);
        var item = current.Sections.SelectMany(section => section.Items)
            .SingleOrDefault(candidate => string.Equals(candidate.Id, itemId, StringComparison.Ordinal));
        if (item?.Package is null
            || !string.Equals(item.Package.Revision, revision, StringComparison.Ordinal))
        {
            throw new SurfaceEditException(
                SurfaceErrorCodes.SurfaceEditRejected,
                "The fixture package offer no longer matches the requested revision.");
        }
        report("installing");
        ct.ThrowIfCancellationRequested();
        var updatedSections = current.Sections
            .Select(section => section with
            {
                Items = section.Items
                    .Select(candidate => string.Equals(candidate.Id, itemId, StringComparison.Ordinal)
                        ? candidate with
                        {
                            Package = candidate.Package! with { Installed = true },
                        }
                        : candidate)
                    .ToArray(),
            })
            .ToArray();
        Volatile.Write(ref _surface, current with { Sections = updatedSections });
        Interlocked.Increment(ref _installCount);
        report("installed");
        return Task.CompletedTask;
    }

    public Task RemoveAsync(
        string itemId, string revision, Action<string> report, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        ArgumentException.ThrowIfNullOrWhiteSpace(revision);
        ArgumentNullException.ThrowIfNull(report);
        ct.ThrowIfCancellationRequested();
        var current = Volatile.Read(ref _surface);
        var item = current.Sections.SelectMany(section => section.Items)
            .SingleOrDefault(candidate => string.Equals(candidate.Id, itemId, StringComparison.Ordinal));
        if (item?.Package is null
            || !item.Package.Installed
            || !item.Package.CanRemove
            || !string.Equals(item.Package.Revision, revision, StringComparison.Ordinal))
        {
            throw new SurfaceEditException(
                SurfaceErrorCodes.SurfaceEditRejected,
                "The fixture package is no longer removable at the requested revision.");
        }
        report("removing");
        ct.ThrowIfCancellationRequested();
        var updatedSections = current.Sections
            .Select(section => section with
            {
                Items = section.Items
                    .Select(candidate => string.Equals(candidate.Id, itemId, StringComparison.Ordinal)
                        ? candidate with
                        {
                            Package = candidate.Package! with { Installed = false },
                        }
                        : candidate)
                    .ToArray(),
            })
            .ToArray();
        Volatile.Write(ref _surface, current with { Sections = updatedSections });
        Interlocked.Increment(ref _removeCount);
        report("removed");
        return Task.CompletedTask;
    }

    public Task SubmitAsync(SurfaceFormRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        var current = Volatile.Read(ref _surface);
        var item = current.Sections.SelectMany(section => section.Items)
            .SingleOrDefault(candidate => string.Equals(
                candidate.Id, request.ItemId, StringComparison.Ordinal));
        if (item?.Form is not { } form
            || !string.Equals(form.Revision, request.Revision, StringComparison.Ordinal))
        {
            throw new SurfaceEditException(
                SurfaceErrorCodes.SurfaceEditRejected,
                "The fixture form revision is stale.");
        }
        if (request.Values.Count != 2
            || !request.Values.TryGetValue("difficulty", out var difficulty)
            || difficulty is not ("easy" or "normal" or "hard")
            || !request.Values.TryGetValue("seed", out var seed)
            || string.IsNullOrWhiteSpace(seed))
        {
            throw new SurfaceEditException(
                SurfaceErrorCodes.SurfaceEditRejected,
                "The fixture form values are invalid.");
        }
        var updatedSections = current.Sections
            .Select(section => section with
            {
                Items = section.Items
                    .Select(candidate => string.Equals(
                        candidate.Id, request.ItemId, StringComparison.Ordinal)
                        ? candidate with
                        {
                            Form = CreateForm(FormUpdatedRevision, difficulty, seed),
                        }
                        : candidate)
                    .ToArray(),
            })
            .ToArray();
        Volatile.Write(ref _surface, current with { Sections = updatedSections });
        LastFormRequest = request;
        Interlocked.Increment(ref _formSubmitCount);
        return Task.CompletedTask;
    }

    private static SurfaceForm CreateForm(string revision, string difficulty, string? seed) =>
        new(
            [
                new Re.Vocab.Core.SettingField(
                    "difficulty",
                    "enum",
                    "Difficulty",
                    difficulty,
                    ["easy", "normal", "hard"],
                    ReadOnly: false),
                new Re.Vocab.Core.SettingField(
                    "seed",
                    "string",
                    "Seed",
                    seed,
                    null,
                    ReadOnly: false),
            ],
            Submit: "Apply",
            Revision: revision,
            Effects: [SurfaceFormEffects.Write]);

    private static ModuleSurface Create() =>
        new(
            SurfaceId,
            "Fixture Catalog",
            [
                new SurfaceSection(
                    "shelf",
                    "Shelf",
                    [
                        new SurfaceItem(
                            InstallItemId,
                            "Fixture Game",
                            "Ready token=fixture-secret",
                            ServerFixtureGame.GameIdValue)
                        {
                            Package = new SurfacePackage(
                                "1.0.0",
                                PackageProvider,
                                "stable",
                                "linux-x64",
                                1024,
                                PackageRevision,
                                Compatible: true,
                                Installed: false)
                            {
                                Target = "Rook",
                                ReleaseTag = "v1.0.0",
                                UpdateFrom = "0.9.0",
                                CanRemove = true,
                            },
                            RelatedItemId = RelatedItemId,
                        },
                        new SurfaceItem(
                            FormItemId,
                            "Fixture Settings",
                            "Tune fixture options")
                        {
                            Form = CreateForm(
                                FormInitialRevision,
                                difficulty: "normal",
                                seed: null),
                        },
                    ]),
            ])
        {
            Catalog = new SurfaceCatalog(
                [
                    new SurfaceGame(
                        EntryId,
                        ServerFixtureGame.GameIdValue,
                        "Fixture Game",
                        Favorite: false,
                        Hidden: false)
                    {
                        Aliases = ["legacy:fixture"],
                    },
                ],
                [new SurfaceCollection("Favorites", [EntryId])]),
        };
}

/// <summary>In-process fixture game covering status, target switch, content profile/search and
/// content update contributions. Optional release gates let tests hold work open for prompt,
/// cancel, drain and reload assertions without spawning a child process.</summary>
internal sealed class ServerFixtureGame : IGameStatus, IGameTargetSwitch, IContentGame,
    IContentUpdate, IDiagnostics
{
    internal const string GameIdValue = "eco:fixture";
    internal const string TargetIdValue = "alt";
    internal const string InstanceIdValue = "main";

    private int _selectCalls;
    private int _applyCalls;
    private int _inspectCalls;
    private int _checkCalls;

    internal ServerFixtureGame(string root)
    {
        DiagnosticsRoot = Path.Combine(root, "diagnostics-fixture");
        Directory.CreateDirectory(DiagnosticsRoot);
        DiagnosticsLogPath = Path.Combine(DiagnosticsRoot, "latest.log");
        File.WriteAllText(
            DiagnosticsLogPath,
            "[INFO] starting fixture\n[ERROR] fixture failure Authorization: Bearer secretfixturetoken123\n");
        DiagnosticsSources =
        [
            new DiagnosticSource(
                "latest",
                DiagnosticSourceKinds.SessionLog,
                DiagnosticsLogPath,
                "latest.log")
            {
                Root = DiagnosticsRoot,
            },
        ];
        DiagnosticsFindings =
        [
            new DiagnosticFinding(
                "fixture.diagnostic",
                DiagnosticSeverities.Warning,
                "Fixture warning",
                "Fixture detail"),
        ];
    }

    internal string DiagnosticsRoot { get; }

    internal string DiagnosticsLogPath { get; }

    internal IReadOnlyList<DiagnosticSource> DiagnosticsSources { get; }

    internal IReadOnlyList<DiagnosticFinding> DiagnosticsFindings { get; set; }

    public string Id => GameIdValue;

    public string DisplayName => "Fixture Game";

    public string GameId => GameIdValue;

    public int SelectCalls => Volatile.Read(ref _selectCalls);

    public int ApplyCalls => Volatile.Read(ref _applyCalls);

    public int InspectCalls => Volatile.Read(ref _inspectCalls);

    public int CheckCalls => Volatile.Read(ref _checkCalls);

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

    public async Task<GameTarget> SelectTargetAsync(
        string targetId, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _selectCalls);
        SelectEntered?.TrySetResult();
        if (SelectRelease is not null)
            await SelectRelease.Task.WaitAsync(ct).ConfigureAwait(false);
        return Status().Targets.Single(target => target.Id == targetId) with { Active = true };
    }

    public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ContentProfile>>(
        [
            new ContentProfile(
                GameIdValue,
                InstanceIdValue,
                "Fixture Game",
                "1.0",
                [],
                new ContentPolicy()),
        ]);

    public Task<IReadOnlyList<ContentPackage>> SearchAsync(
        ContentQuery query, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ContentPackage>>([]);

    public Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId, CancellationToken ct = default) =>
        Task.FromResult(DiagnosticsSources);

    public Task<DiagnosticReport> DiagnoseAsync(
        DiagnosticRequest request, CancellationToken ct = default) =>
        Task.FromResult(new DiagnosticReport(
            GameIdValue,
            request.InstanceId,
            "2026-12-19T00:00:00Z",
            DiagnosticsFindings,
            []));

    public Task<ContentResolution> ResolveAsync(
        ContentPlanRequest request, CancellationToken ct = default) =>
        Task.FromResult(new ContentResolution(true, []));

    internal static GameTarget Target(bool active = true) =>
        Status().Targets.Single() with { Active = active };

    public Task<ContentUpdateCheck> CheckAsync(
        string? instanceId, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _checkCalls);
        return Task.FromResult(new ContentUpdateCheck(
            GameIdValue, instanceId, "1.0", "2.0", Available: true, "update available", ["mod"]));
    }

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

    private static GameStatus Status() =>
        new(GameIdValue, "Fixture Game", true, "ready", [], null)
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
                    "Fixture Game",
                    TargetIdValue,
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
}

/// <summary>Low-level raw client over a real Unix socket for handshake skew, malformed frame,
/// unsupported-method and stalled-reader tests. Uses only the shared protocol codec.</summary>
internal sealed class RawDaemonClient : IAsyncDisposable
{
    private readonly TcpOrUnix _transport;
    private int _disposed;

    private RawDaemonClient(TcpOrUnix transport)
    {
        _transport = transport;
    }

    internal Stream Stream => _transport.Stream;

    internal Socket Socket => _transport.Socket;

    internal HelloResponse? Hello { get; private set; }

    internal ApiError? HelloError { get; private set; }

    internal static async Task<RawDaemonClient> ConnectSilentAsync(
        DaemonEndpointPathInfo paths, CancellationToken ct = default)
    {
        var socket = await ConnectSocketAsync(paths, ct).ConfigureAwait(false);
        var stream = new NetworkStream(socket, ownsSocket: true);
        return new RawDaemonClient(new TcpOrUnix(socket, stream));
    }

    internal static async Task<RawDaemonClient> ConnectAsync(
        DaemonEndpointPathInfo paths,
        HelloRequest? hello = null,
        bool readHello = true,
        bool sendHello = true,
        CancellationToken ct = default)
    {
        var socket = await ConnectSocketAsync(paths, ct).ConfigureAwait(false);
        var token = paths.UsesLoopbackRecord
            ? DaemonEndpointStore.ReadEndpoint(paths.Endpoint)?.Token
            : paths.TokenFile is null ? null : DaemonEndpointStore.ReadToken(paths.TokenFile);
        var stream = new NetworkStream(socket, ownsSocket: true);
        var raw = new RawDaemonClient(new TcpOrUnix(socket, stream));
        if (!sendHello)
            return raw;
        if (hello is null && token is null)
            return raw;
        var request = hello ?? DefaultHello(token ?? string.Empty);
        await raw.WriteFrameAsync(DaemonFrameKind.Hello, 0, request, ct).ConfigureAwait(false);
        if (!readHello)
            return raw;
        var header = await DaemonFrameCodec.ReadHeaderAsync(stream, ct).ConfigureAwait(false);
        if (header is null)
            return raw;
        if (header.Value.Kind == DaemonFrameKind.Hello)
        {
            raw.Hello = await DaemonFrameCodec.ReadBodyAsync(
                stream,
                header.Value,
                DaemonProtocolJsonContext.Default.HelloResponse,
                ct).ConfigureAwait(false);
        }
        else if (header.Value.Kind == DaemonFrameKind.Error)
        {
            raw.HelloError = await DaemonFrameCodec.ReadBodyAsync(
                stream,
                header.Value,
                DaemonProtocolJsonContext.Default.ApiError,
                ct).ConfigureAwait(false);
        }
        return raw;
    }

    private static async Task<Socket> ConnectSocketAsync(
        DaemonEndpointPathInfo paths, CancellationToken ct)
    {
        if (paths.UsesLoopbackRecord)
        {
            var record = DaemonEndpointStore.ReadEndpoint(paths.Endpoint)
                ?? throw new InvalidOperationException("No loopback endpoint record was published.");
            var tcp = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true,
            };
            await tcp.ConnectAsync(
                new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, record.Port), ct)
                .ConfigureAwait(false);
            return tcp;
        }
        var unix = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await unix.ConnectAsync(new UnixDomainSocketEndPoint(paths.Endpoint), ct)
            .ConfigureAwait(false);
        return unix;
    }

    internal static HelloRequest DefaultHello(
        string token,
        int? wireVersion = null,
        int? apiMajor = null,
        int? apiMinor = null,
        string? moduleContractVersion = null,
        DaemonCapabilities required = DaemonCapabilities.None)
    {
        var nonce = DaemonHandshake.NewNonce();
        return new HelloRequest(
            string.Empty,
            wireVersion ?? DaemonWire.WireVersion,
            apiMajor ?? ApplicationApiVersion.Major,
            apiMinor ?? ApplicationApiVersion.Minor,
            "raw-test-client",
            "1.0.0",
            moduleContractVersion ?? ModuleContract.Version.ToString(CultureInfo.InvariantCulture),
            required)
        {
            ClientNonce = nonce,
            ClientProof = DaemonHandshake.ComputeClientProof(token, nonce),
        };
    }

    internal static string ReadToken(DaemonEndpointPathInfo paths) =>
        paths.UsesLoopbackRecord
            ? DaemonEndpointStore.ReadEndpoint(paths.Endpoint)?.Token
                ?? throw new InvalidOperationException("No loopback endpoint record.")
            : DaemonEndpointStore.ReadToken(
                paths.TokenFile ?? throw new InvalidOperationException("No token file path."))
                ?? throw new InvalidOperationException("No token was published.");

    internal async Task WriteFrameAsync(
        DaemonFrameKind kind, uint correlationId, object payload, CancellationToken ct = default) =>
        await DaemonFrameCodec.WriteFrameAsync(
            _transport.Stream, kind, correlationId, payload, ct).ConfigureAwait(false);

    internal async Task WriteRawAsync(byte[] bytes, CancellationToken ct = default)
    {
        await _transport.Stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await _transport.Stream.FlushAsync(ct).ConfigureAwait(false);
    }

    internal async Task<DaemonFrameHeader?> ReadHeaderAsync(CancellationToken ct = default) =>
        await DaemonFrameCodec.ReadHeaderAsync(_transport.Stream, ct).ConfigureAwait(false);

    internal async Task<ApiError> ReadErrorAsync(DaemonFrameHeader header, CancellationToken ct = default) =>
        await DaemonFrameCodec.ReadBodyAsync(
            _transport.Stream,
            header,
            DaemonProtocolJsonContext.Default.ApiError,
            ct).ConfigureAwait(false);

    internal async Task<DaemonReply> ReadReplyAsync(DaemonFrameHeader header, CancellationToken ct = default) =>
        await DaemonFrameCodec.ReadBodyAsync(
            _transport.Stream,
            header,
            DaemonProtocolJsonContext.Default.DaemonReply,
            ct).ConfigureAwait(false);

    internal async Task<DaemonStreamControl> ReadStreamControlAsync(
        DaemonFrameHeader header, CancellationToken ct = default) =>
        await DaemonFrameCodec.ReadBodyAsync(
            _transport.Stream,
            header,
            DaemonProtocolJsonContext.Default.DaemonStreamControl,
            ct).ConfigureAwait(false);

    internal async Task<DaemonStreamEvent> ReadStreamEventAsync(
        DaemonFrameHeader header, CancellationToken ct = default) =>
        await DaemonFrameCodec.ReadBodyAsync(
            _transport.Stream,
            header,
            DaemonProtocolJsonContext.Default.DaemonStreamEvent,
            ct).ConfigureAwait(false);

    internal async Task<DaemonReply> CallRawJsonAsync(
        uint correlationId, string json, CancellationToken ct = default)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var header = new DaemonFrameHeader(
            DaemonFrameKind.Call, correlationId, body.Length);
        var headerBytes = new byte[DaemonFrameHeader.Size];
        header.Encode(headerBytes);
        await WriteRawAsync([.. headerBytes, .. body], ct).ConfigureAwait(false);
        while (true)
        {
            var replyHeader = await ReadHeaderAsync(ct).ConfigureAwait(false)
                ?? throw new IOException("The connection closed before a reply arrived.");
            if (replyHeader.CorrelationId != correlationId
                || (replyHeader.Kind != DaemonFrameKind.Reply
                    && replyHeader.Kind != DaemonFrameKind.Error))
            {
                throw new InvalidOperationException(
                    $"Unexpected frame {replyHeader.Kind} correlation {replyHeader.CorrelationId}.");
            }
            if (replyHeader.Kind == DaemonFrameKind.Error)
                throw new ApiException(await ReadErrorAsync(replyHeader, ct).ConfigureAwait(false));
            return await ReadReplyAsync(replyHeader, ct).ConfigureAwait(false);
        }
    }

    internal async Task<DaemonReply> CallAsync(
        uint correlationId, DaemonCall call, CancellationToken ct = default)
    {
        await WriteFrameAsync(DaemonFrameKind.Call, correlationId, call, ct).ConfigureAwait(false);
        while (true)
        {
            var header = await ReadHeaderAsync(ct).ConfigureAwait(false)
                ?? throw new IOException("The connection closed before a reply arrived.");
            if (header.CorrelationId != correlationId
                || (header.Kind != DaemonFrameKind.Reply && header.Kind != DaemonFrameKind.Error))
            {
                throw new InvalidOperationException(
                    $"Unexpected frame {header.Kind} correlation {header.CorrelationId}.");
            }
            if (header.Kind == DaemonFrameKind.Error)
                throw new ApiException(await ReadErrorAsync(header, ct).ConfigureAwait(false));
            return await ReadReplyAsync(header, ct).ConfigureAwait(false);
        }
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return ValueTask.CompletedTask;
        try
        {
            _transport.Stream.Dispose();
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
        }
        _transport.Socket.Dispose();
        return ValueTask.CompletedTask;
    }

    private sealed record TcpOrUnix(Socket Socket, Stream Stream);
}

/// <summary>Test transport wrapping the real socket transport so a connection can be killed or
/// new connects refused to simulate a network drop without stopping the daemon gracefully.</summary>
internal sealed class FaultingDaemonTransport : IDaemonTransport
{
    private readonly DaemonSocketTransport _inner = new();
    private readonly object _gate = new();
    private Stream? _current;
    private int _connects;
    private int _refuseConnects;

    internal int Connects => Volatile.Read(ref _connects);

    internal bool RefuseConnects
    {
        get => Volatile.Read(ref _refuseConnects) != 0;
        set => Volatile.Write(ref _refuseConnects, value ? 1 : 0);
    }

    public async ValueTask<DaemonTransportConnection> ConnectAsync(
        DaemonEndpointPathInfo paths, CancellationToken ct)
    {
        if (RefuseConnects)
            throw new IOException("The test transport is refusing connections.");
        var connection = await _inner.ConnectAsync(paths, ct).ConfigureAwait(false);
        var wrapped = new KillableStream(connection.Stream);
        lock (_gate)
            _current = wrapped;
        Interlocked.Increment(ref _connects);
        return connection with { Stream = wrapped };
    }

    internal void KillCurrent()
    {
        Stream? stream;
        lock (_gate)
        {
            stream = _current;
            _current = null;
        }
        stream?.Dispose();
    }

    private sealed class KillableStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;

        public override bool CanWrite => inner.CanWrite;

        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) =>
            inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) =>
            inner.Read(buffer, offset, count);

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);

        public override void Write(byte[] buffer, int offset, int count) =>
            inner.Write(buffer, offset, count);

        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.WriteAsync(buffer, cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
