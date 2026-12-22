using System.Text.Json;
using Re.Accounts;
using Re.Application;
using Re.Application.Doctor;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Application.Play;
using Re.Application.Reconciliation;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Cli;
using Re.Host;
using Re.Kernel;
using Re.Module.Sdk;
using Re.Platform;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Sharing;
using Re.Testing;
using Respect.CommandLine;
using Spectre.Console;
using AbiCommandId = Re.Abi.CommandId;

namespace Re.Module.Testing;

/// <summary>Options for a module test host. Every dependency is replaceable, while the defaults
/// are deterministic in-memory services. A module that needs a catalog, account directory or
/// another shared service publishes it through <see cref="Services"/> before the module registers.</summary>
public sealed record ModuleTestHostOptions
{
    /// <summary>The shared services the module may resolve during registration. Defaults to a new
    /// registry seeded with in-memory platform services.</summary>
    public ModuleServices? Services { get; init; }

    /// <summary>Trust tier assigned to every plugin the module contributes. Defaults to
    /// <see cref="Re.Abi.TrustLevel.Signed"/>; a test that exercises permissive packaging sets
    /// <see cref="Re.Abi.TrustLevel.Unsigned"/> while the platform vocabulary stays trusted.</summary>
    public TrustLevel TrustLevel { get; init; } = Re.Abi.TrustLevel.Signed;

    /// <summary>The prompt implementation the host exposes. Defaults to a non-interactive
    /// <see cref="TestPrompt"/> so an automated run never blocks.</summary>
    public IPrompt? Prompt { get; init; }

    /// <summary>Whether the host presents a machine-readable surface to the module.</summary>
    public bool MachineReadable { get; init; }

    /// <summary>Whether the machine surface has a prompt answer channel; meaningful only with
    /// <see cref="MachineReadable"/>.</summary>
    public bool PromptBridge { get; init; }

    /// <summary>Deployment settings exposed through <c>ModuleOptions.Setting</c>. Only names in
    /// <see cref="Settings"/> are visible, matching the loader's manifest scoping.</summary>
    public IReadOnlyDictionary<string, string> Configuration { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Setting names the module may read; empty by default.</summary>
    public IReadOnlyList<string> Settings { get; init; } = [];

    /// <summary>Path to the module's <c>module.json</c> (or its containing directory). When
    /// <see cref="Settings"/> is empty, the host reads the manifest's declared setting names so a
    /// test does not duplicate a list that already exists in the module it is testing. Explicit
    /// <see cref="Settings"/> always wins.</summary>
    public string? ManifestPath { get; init; }

    /// <summary>Whether to seed the provider-neutral account stack (repository, directory, service,
    /// broker and registrar) over the host store and vault. Defaults to true; set false when a test
    /// deliberately exercises a composition where the accounts module is absent.</summary>
    public bool SeedAccountServices { get; init; } = true;

    /// <summary>Progress sink exposed through <c>ModuleOptions.Progress</c>. Defaults to a
    /// <see cref="RecordingProgress"/> owned by the host.</summary>
    public IProgress<OperationProgress>? Progress { get; init; }

    /// <summary>The root vault the host scopes per plugin. It is deliberately not published to
    /// <see cref="Services"/>; a module reaches only its activation-context view.</summary>
    public ISecretVault? Secrets { get; init; }
}

/// <summary>A command a module registered, with the plugin that owns it and its full declaration.</summary>
public sealed record ModuleCommand(
    PluginId Plugin,
    AbiCommandId Id,
    string? Summary,
    CommandDeclaration Declaration)
{
    /// <summary>The declaration id in wire form, for example <c>re.product/demo.hello</c>.</summary>
    public string Route => Id.Value;
}

/// <summary>The result of one command line through the real parser and dispatcher.</summary>
public sealed record ModuleRun(int ExitCode, string StandardOutput, string StandardError)
{
    /// <summary>True when the command reported success; the exit code is the shell contract.</summary>
    public bool Succeeded => ExitCode == 0;
}

/// <summary>One prompt request observed by <see cref="TestPrompt"/>.</summary>
public sealed record PromptCall(
    string Kind,
    string Text,
    IReadOnlyList<string> Options);

/// <summary>A deterministic prompt for module tests. It records every request and consumes
/// explicitly queued answers; an empty answer queue means the declared default, never a block.</summary>
public sealed class TestPrompt : IPrompt
{
    private readonly object _gate = new();
    private readonly Queue<bool> _confirms = new();
    private readonly Queue<string?> _asks = new();
    private readonly Queue<string?> _secrets = new();
    private readonly Queue<int?> _selections = new();
    private readonly List<PromptCall> _calls = [];

    /// <summary>Whether module code should treat this prompt as an available person. Defaults to
    /// false so an automated host is explicit about its non-interactive nature.</summary>
    public bool IsInteractive { get; set; }

    /// <summary>The requests observed so far, in order.</summary>
    public IReadOnlyList<PromptCall> Calls
    {
        get
        {
            lock (_gate)
                return _calls.ToArray();
        }
    }

    /// <summary>Queues the answer for the next confirmation.</summary>
    public TestPrompt AnswerConfirm(bool value)
    {
        lock (_gate)
            _confirms.Enqueue(value);
        return this;
    }

    /// <summary>Queues the answer for the next free-form question.</summary>
    public TestPrompt AnswerText(string? value)
    {
        lock (_gate)
            _asks.Enqueue(value);
        return this;
    }

    /// <summary>Queues the answer for the next secret prompt.</summary>
    public TestPrompt AnswerSecret(string? value)
    {
        lock (_gate)
            _secrets.Enqueue(value);
        return this;
    }

    /// <summary>Queues the answer for the next selection.</summary>
    public TestPrompt AnswerSelection(int? index)
    {
        lock (_gate)
            _selections.Enqueue(index);
        return this;
    }

    /// <inheritdoc />
    public Task<bool> ConfirmAsync(
        string question, bool defaultValue = false, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        bool value;
        lock (_gate)
        {
            _calls.Add(new PromptCall("confirm", question, []));
            value = _confirms.Count > 0 ? _confirms.Dequeue() : defaultValue;
        }
        return Task.FromResult(value);
    }

    /// <inheritdoc />
    public Task<string?> AskAsync(
        string label, string? defaultValue = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string? value;
        lock (_gate)
        {
            _calls.Add(new PromptCall("ask", label, []));
            value = _asks.Count > 0 ? _asks.Dequeue() : defaultValue;
        }
        return Task.FromResult(value);
    }

    /// <inheritdoc />
    public Task<string?> AskSecretAsync(
        string label, string? defaultValue = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string? value;
        lock (_gate)
        {
            _calls.Add(new PromptCall("secret", label, []));
            value = _secrets.Count > 0 ? _secrets.Dequeue() : defaultValue;
        }
        return Task.FromResult(value);
    }

    /// <inheritdoc />
    public Task<int?> SelectAsync(
        string label, IReadOnlyList<string> options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ct.ThrowIfCancellationRequested();
        int? value;
        lock (_gate)
        {
            _calls.Add(new PromptCall("select", label, options.ToArray()));
            value = _selections.Count > 0 ? _selections.Dequeue() : null;
        }
        if (value is { } index && index < 0)
            throw new ArgumentOutOfRangeException(nameof(value), value, "Selection is invalid.");
        if (value is { } selected && selected >= options.Count)
            throw new ArgumentOutOfRangeException(
                nameof(value), selected, "Selection is outside the offered options.");
        return Task.FromResult(value);
    }

    /// <inheritdoc />
    public Task ShowAsync(
        string title, IReadOnlyList<string> lines, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
            _calls.Add(new PromptCall("show", title, lines.ToArray()));
        return Task.CompletedTask;
    }
}

/// <summary>A progress sink that records every snapshot for assertions.</summary>
public sealed class RecordingProgress : IProgress<OperationProgress>
{
    private readonly object _gate = new();
    private readonly List<OperationProgress> _events = [];

    /// <summary>All reported snapshots, in reporting order.</summary>
    public IReadOnlyList<OperationProgress> Events
    {
        get
        {
            lock (_gate)
                return _events.ToArray();
        }
    }

    /// <inheritdoc />
    public void Report(OperationProgress value)
    {
        ArgumentNullException.ThrowIfNull(value);
        lock (_gate)
            _events.Add(value);
    }
}

/// <summary>A settable clock for deterministic module tests. Time advances only when the test
/// says so; the host seeds it as the process <see cref="TimeProvider"/> unless one was supplied.</summary>
public sealed class TestTimeProvider : TimeProvider
{
    private long _ticks;

    /// <summary>The value returned by <see cref="GetUtcNow"/>; settable by the test.</summary>
    public DateTimeOffset UtcNow { get; set; } = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => UtcNow;

    /// <inheritdoc />
    public override long GetTimestamp() => Interlocked.Increment(ref _ticks);

    /// <inheritdoc />
    public override long TimestampFrequency => 1;

    /// <summary>Moves the clock forward without touching the monotonic timestamp counter.</summary>
    public void Advance(TimeSpan by) => UtcNow += by;
}

/// <summary>An environment seam with explicit variables and folders, so a module never reads the
/// machine running the test. Unset variables and folders return null or empty.</summary>
public sealed class TestPlatformEnvironment : IPlatformEnvironment
{
    private readonly Dictionary<string, string?> _variables = new(StringComparer.Ordinal);
    private readonly Dictionary<Environment.SpecialFolder, string> _folders = [];

    /// <summary>The login name reported to the module.</summary>
    public string UserName { get; set; } = "tester";

    /// <inheritdoc />
    public bool IsWindows { get; set; } = OperatingSystem.IsWindows();

    /// <inheritdoc />
    public bool IsLinux { get; set; } = OperatingSystem.IsLinux();

    /// <summary>Sets an environment variable visible to the module.</summary>
    public TestPlatformEnvironment SetVariable(string name, string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _variables[name] = value;
        return this;
    }

    /// <summary>Sets the path a well-known folder resolves to.</summary>
    public TestPlatformEnvironment SetFolder(Environment.SpecialFolder folder, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        _folders[folder] = path;
        return this;
    }

    /// <inheritdoc />
    public string? GetEnvironmentVariable(string name) =>
        _variables.TryGetValue(name, out var value) ? value : null;

    /// <inheritdoc />
    public string GetFolderPath(Environment.SpecialFolder folder) =>
        _folders.TryGetValue(folder, out var path) ? path : string.Empty;

    /// <inheritdoc />
    public string ExpandEnvironmentVariables(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        foreach (var (name, replacement) in _variables)
        {
            if (replacement is null)
                continue;
            value = value
                .Replace($"%{name}%", replacement, StringComparison.Ordinal)
                .Replace($"${name}", replacement, StringComparison.Ordinal);
        }
        return value;
    }
}

/// <summary>A deterministic host identity for module tests. A test can replace the executable,
/// base directory or daemon flag when the module inspects them.</summary>
public sealed class TestHostInfo(ProductPaths paths) : IHostInfo
{
    /// <summary>The launcher path a test can point at a fixture.</summary>
    public string Executable { get; set; } = "rl";

    /// <summary>The bundled application root; defaults to the test process directory.</summary>
    public string BaseDirectory { get; set; } = AppContext.BaseDirectory;

    /// <inheritdoc />
    public string ProductData => paths.Data;

    /// <inheritdoc />
    public string? ActiveRoot => paths.ProfileRoot ?? paths.PortableRoot;

    /// <inheritdoc />
    public string DaemonSocket => paths.DaemonSocket;

    /// <summary>Whether the test presents itself as the operation daemon.</summary>
    public bool IsDaemon { get; set; }
}

/// <summary>A process table the test fills explicitly; an unregistered name is not running.</summary>
public sealed class TestProcessQuery : IProcessQuery
{
    private readonly Dictionary<string, int[]> _processes = new(StringComparer.Ordinal);
    private readonly List<CommandLineProcess> _commandLines = [];

    /// <summary>Declares the process ids a name resolves to.</summary>
    public TestProcessQuery Set(string processName, params int[] processIds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processName);
        ArgumentNullException.ThrowIfNull(processIds);
        _processes[processName] = processIds;
        return this;
    }

    /// <summary>Declares a named process whose command line carries the given arguments.</summary>
    public TestProcessQuery SetCommandLine(
        string processName,
        IReadOnlyList<string> arguments,
        params int[] processIds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processName);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(processIds);
        _commandLines.Add(new CommandLineProcess(processName, [.. arguments], [.. processIds]));
        return this;
    }

    /// <inheritdoc />
    public ProcessQueryResult Find(string processName) =>
        _processes.TryGetValue(processName, out var ids)
            ? new ProcessQueryResult(ids.Length > 0, ids)
            : new ProcessQueryResult(false, []);

    /// <inheritdoc />
    public ProcessQueryResult Find(ProcessQuerySpec query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var ids = new SortedSet<int>();
        if (query.Names is not null)
        {
            foreach (var name in query.Names)
            {
                if (string.IsNullOrWhiteSpace(name) || !_processes.TryGetValue(name, out var named))
                    continue;
                foreach (var id in named)
                    ids.Add(id);
            }
        }
        if (query.CommandLines is { Count: > 0 } clauses)
        {
            foreach (var clause in clauses)
            {
                if (clause is null)
                    continue;
                foreach (var entry in _commandLines)
                {
                    if (!MatchesProcessName(clause.ProcessNames, entry.Name)
                        || !ArgumentsMatch(entry.Arguments, clause.Arguments))
                    {
                        continue;
                    }
                    foreach (var id in entry.ProcessIds)
                        ids.Add(id);
                }
            }
        }
        return ids.Count == 0
            ? new ProcessQueryResult(false, [])
            : new ProcessQueryResult(true, [.. ids]);
    }

    private static bool MatchesProcessName(IReadOnlyList<string> names, string value)
    {
        foreach (var name in names)
        {
            if (string.Equals(name, value, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool ArgumentsMatch(
        IReadOnlyList<string> actual, IReadOnlyList<string> expected)
    {
        if (expected.Count == 0)
            return true;
        foreach (var want in expected)
        {
            if (string.IsNullOrWhiteSpace(want))
                continue;
            if (!actual.Any(argument => ArgumentMatches(argument, want)))
                return false;
        }
        return true;
    }

    private static bool ArgumentMatches(string actual, string expected)
    {
        if (string.Equals(actual, expected, StringComparison.Ordinal))
            return true;
        if (actual.Length <= expected.Length
            || !actual.EndsWith(expected, StringComparison.Ordinal))
        {
            return false;
        }
        var separator = actual[actual.Length - expected.Length - 1];
        return separator is '/' or '\\';
    }

    private sealed record CommandLineProcess(
        string Name,
        IReadOnlyList<string> Arguments,
        IReadOnlyList<int> ProcessIds);
}

/// <summary>A Java probe with no process start. It reports a missing runtime unless the test
/// replaces <see cref="OnInspect"/>.</summary>
public sealed class TestJavaRuntimeProbe : IJavaRuntimeProbe
{
    /// <summary>Produces the answer for one executable and minimum major; defaults to a missing
    /// runtime so no test starts a process.</summary>
    public Func<string, int, JavaRuntimeInfo> OnInspect { get; set; } =
        (executable, _) => new JavaRuntimeInfo(executable, false, false, null, "Not installed.");

    /// <inheritdoc />
    public Task<JavaRuntimeInfo> InspectAsync(
        string executable, int minimumMajor, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(OnInspect(executable, minimumMajor));
    }
}

/// <summary>An external handoff seam with no process start. It refuses by default so a module
/// test never opens a real URI handler or executable; a test replaces it through
/// <see cref="ModuleTestHostOptions.Services"/> or <see cref="OnHandoff"/>.</summary>
internal sealed class TestExternalHandoff : IExternalHandoff
{
    internal Func<ExternalHandoffRequest, ExternalHandoffResult> OnHandoff { get; set; } =
        request => new ExternalHandoffResult(
            false,
            "test.external-handoff",
            $"No external handoff is configured for '{request.Target}'.");

    public Task<ExternalHandoffResult> HandoffAsync(
        ExternalHandoffRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(OnHandoff(request));
    }
}

/// <summary>A real <see cref="PluginHost"/> and the real CLI application, assembled over module
/// declarations and in-memory services. Tests exercise the shipping registration, activation,
/// command parsing, dispatch and rendering path; only external I/O is substituted.</summary>
public sealed class ModuleTestHost : IAsyncDisposable
{
    private readonly CommandLineApplication _application;
    private readonly ReCliSurface _surface;
    private readonly StringWriter _output;
    private readonly StringWriter _error;
    private readonly PluginHost _host;
    private readonly string? _tempRoot;

    private ModuleTestHost(
        PluginHost host,
        CommandLineApplication application,
        ReCliSurface surface,
        StringWriter output,
        StringWriter error,
        string? tempRoot,
        IStore store,
        IEvents events,
        IJobs jobs,
        ISecretVault secrets,
        IPrompt prompt,
        IProgress<OperationProgress> progress,
        ModuleServices services,
        ProductPaths paths,
        KernelWorkspace workspace,
        ReconciliationWorkflow reconciliation,
        LaunchWorkflow launch,
        TimeProvider time,
        IReadOnlyList<ModuleCommand> commands,
        IReadOnlyList<IGameStatus> games,
        IReadOnlyList<IDoctorProbe> doctorProbes,
        IReadOnlyList<string> daemonKinds,
        AccountProviderRegistry accountProviders,
        ShareGameRegistry shareGames,
        ContentSortProviderRegistry contentSortProviders,
        LaunchExtensionRegistry launchExtensions,
        StoreIntegrationRegistry storeIntegrations,
        IGameStatusRegistry gameStatuses)
    {
        _host = host;
        _application = application;
        _surface = surface;
        _output = output;
        _error = error;
        _tempRoot = tempRoot;
        Store = store;
        Events = events;
        Jobs = jobs;
        Secrets = secrets;
        Prompt = prompt;
        Progress = progress;
        Services = services;
        Paths = paths;
        Workspace = workspace;
        Reconciliation = reconciliation;
        Launch = launch;
        Time = time;
        Commands = commands;
        Games = games;
        DoctorProbes = doctorProbes;
        DaemonKinds = daemonKinds;
        AccountProviders = accountProviders;
        ShareGames = shareGames;
        ContentSortProviders = contentSortProviders;
        LaunchExtensions = launchExtensions;
        StoreIntegrations = storeIntegrations;
        GameStatuses = gameStatuses;
    }

    /// <summary>The live plugin host. Useful for diagnostics and direct dispatch assertions.</summary>
    public PluginHost Host => _host;

    /// <summary>The admitted surface built once while this host was created; reusing it avoids
    /// querying dynamic command sources a second time.</summary>
    internal ReCliSurface Surface => _surface;

    /// <summary>The shared service registry passed to the module.</summary>
    public ModuleServices Services { get; }

    /// <summary>The store backing the host.</summary>
    public IStore Store { get; }

    /// <summary>The version-checking store the loaded modules actually see. It differs from
    /// <see cref="Store"/> because registered components pass through their versioning wrapper;
    /// a test that seeds a module's durable state must write here, exactly as the module would.</summary>
    public IStore ModuleStore => _host.Store;

    /// <summary>The event bus backing the host.</summary>
    public IEvents Events { get; }

    /// <summary>The jobs service backing the host.</summary>
    public IJobs Jobs { get; }

    /// <summary>The root secret vault; a plugin sees a scoped view through its activation context.</summary>
    public ISecretVault Secrets { get; }

    /// <summary>The prompt implementation used by the host.</summary>
    public IPrompt Prompt { get; }

    /// <summary>The progress sink supplied through <c>ModuleOptions</c>.</summary>
    public IProgress<OperationProgress> Progress { get; }

    /// <summary>The product paths seeded for the module; defaults to a per-host temp root.</summary>
    public ProductPaths Paths { get; }

    /// <summary>The kernel workspace seeded for the module.</summary>
    public KernelWorkspace Workspace { get; }

    /// <summary>The reconciliation workflow over this host and workspace.</summary>
    public ReconciliationWorkflow Reconciliation { get; }

    /// <summary>The launch workflow over this host, workspace and reconciliation.</summary>
    public LaunchWorkflow Launch { get; }

    /// <summary>The clock seeded for the module.</summary>
    public TimeProvider Time { get; }

    /// <summary>Every command the module registered after activation.</summary>
    public IReadOnlyList<ModuleCommand> Commands { get; }

    /// <summary>Game status contributions the module registered statically.</summary>
    public IReadOnlyList<IGameStatus> Games { get; }

    /// <summary>The live game registry the module saw through its service bag. A module that adds
    /// a provider can be read through <see cref="ListGamesAsync"/> to observe its dynamic cards.</summary>
    public IGameStatusRegistry GameStatuses { get; }

    /// <summary>The registry's read-time snapshot, re-querying any provider the module registered.</summary>
    public Task<IReadOnlyList<IGameStatus>> ListGamesAsync(CancellationToken ct = default) =>
        GameStatuses.ListAsync(ct);

    /// <summary>Doctor probes the module registered.</summary>
    public IReadOnlyList<IDoctorProbe> DoctorProbes { get; }

    /// <summary>Daemon operation kinds the module claimed.</summary>
    public IReadOnlyList<string> DaemonKinds { get; }

    /// <summary>The account-provider registry exposed to the module and seeded by the host.</summary>
    public AccountProviderRegistry AccountProviders { get; }

    /// <summary>The shared-profile adapter registry exposed to the module and seeded by the host.</summary>
    public ShareGameRegistry ShareGames { get; }

    /// <summary>The neutral content-sort provider registry exposed to the module and seeded by the
    /// host, with the loaded modules' <c>AddContentSortProvider</c> contributions applied.</summary>
    public ContentSortProviderRegistry ContentSortProviders { get; }

    /// <summary>The launch extension registry exposed to the module and shared with
    /// <see cref="Launch"/>, with the loaded modules' <c>AddLaunchExtension</c> contributions
    /// applied.</summary>
    public LaunchExtensionRegistry LaunchExtensions { get; }

    /// <summary>The store integration registry exposed to the module, with the loaded modules'
    /// <c>AddStoreIntegration</c> contributions applied.</summary>
    public StoreIntegrationRegistry StoreIntegrations { get; }

    /// <summary>Loads one module through the real host and builds the real CLI surface.</summary>
    public static Task<ModuleTestHost> StartAsync(
        ILauncherModule module,
        ModuleTestHostOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(module);
        return StartAsync(new[] { module }, options, ct);
    }

    /// <summary>Loads several modules through the real host, forking the service bag per module
    /// exactly as <c>LauncherModuleLoader</c> does. Registration order matters for services one
    /// module provides to a later module; plugin imports resolve after every module registered.</summary>
    public static async Task<ModuleTestHost> StartAsync(
        IReadOnlyList<ILauncherModule> modules,
        ModuleTestHostOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(modules);
        if (modules.Count == 0)
            throw new ArgumentException("At least one module is required.", nameof(modules));
        options ??= new ModuleTestHostOptions();

        var services = options.Services ?? new ModuleServices();
        if (services.Find<DynamicCommandSourceRegistry>() is null)
            services.Provide(new DynamicCommandSourceRegistry());
        var dynamicRegistry = services.Find<DynamicCommandSourceRegistry>();
        var store = services.Find<IStore>() ?? new InMemoryStore();
        var events = services.Find<IEvents>() ?? new InMemoryEvents();
        var jobs = services.Find<IJobs>() ?? new InMemoryJobs();
        var secrets = options.Secrets ?? new InMemorySecretVault();
        var prompt = options.Prompt ?? new TestPrompt();
        var progress = options.Progress ?? new RecordingProgress();
        var accountProviders = services.Find<AccountProviderRegistry>()
            ?? new AccountProviderRegistry();
        var shareGames = services.Find<ShareGameRegistry>() ?? new ShareGameRegistry();
        var contentSortProviders = services.Find<ContentSortProviderRegistry>()
            ?? new ContentSortProviderRegistry();
        var launchExtensions = services.Find<LaunchExtensionRegistry>()
            ?? new LaunchExtensionRegistry();
        var storeIntegrations = services.Find<StoreIntegrationRegistry>()
            ?? new StoreIntegrationRegistry();
        var partyInvites = services.Find<PartyInviteRegistry>() ?? new PartyInviteRegistry();
        var serverBrowsers = services.Find<ServerBrowserRegistry>() ?? new ServerBrowserRegistry();
        var gameStatuses = services.Find<IGameStatusRegistry>() ?? new GameStatusRegistry();

        if (services.Find<IStore>() is null)
            services.Provide<IStore>(store);
        if (services.Find<AccountProviderRegistry>() is null)
            services.Provide(accountProviders);
        if (services.Find<ShareGameRegistry>() is null)
            services.Provide(shareGames);
        if (services.Find<ContentSortProviderRegistry>() is null)
            services.Provide(contentSortProviders);
        if (services.Find<LaunchExtensionRegistry>() is null)
            services.Provide(launchExtensions);
        if (services.Find<StoreIntegrationRegistry>() is null)
            services.Provide(storeIntegrations);
        if (services.Find<PartyInviteRegistry>() is null)
            services.Provide(partyInvites);
        if (services.Find<ServerBrowserRegistry>() is null)
            services.Provide(serverBrowsers);
        if (services.Find<IGameStatusRegistry>() is null)
            services.Provide<IGameStatusRegistry>(gameStatuses);
        if (services.Find<IGameTargetRegistry>() is null)
            services.Provide<IGameTargetRegistry>(new GameTargetRegistry(gameStatuses));
        if (services.Find<IEvents>() is null)
            services.Provide<IEvents>(events);
        if (services.Find<IJobs>() is null)
            services.Provide<IJobs>(jobs);

        // Account-aware games otherwise rebuild this stack in every fixture. Seed the same
        // repository/service the accounts module publishes, while preserving any service a test
        // supplied explicitly. The opt-out keeps a test that deliberately omits the accounts module
        // honest instead of silently turning absence into availability. The account service owns
        // credential storage; the root vault stays off the service bag and is reached only through
        // the account seam.
        if (options.SeedAccountServices)
        {
            var accountRepository = services.Find<AccountRepository>()
                ?? services.Find<IAccountDirectory>() as AccountRepository;
            if (accountRepository is null && services.Find<IAccountDirectory>() is null)
            {
                accountRepository = new AccountRepository(store);
                services.Provide(accountRepository);
            }
            if (accountRepository is not null && services.Find<IAccountDirectory>() is null)
                services.Provide<IAccountDirectory>(accountRepository);

            var accountService = services.Find<AccountService>();
            if (accountService is null && accountRepository is not null
                && services.Find<IAccountSessionBroker>() is null)
            {
                accountService = new AccountService(
                    accountRepository, accountProviders, () => secrets);
                services.Provide(accountService);
            }
            if (accountService is not null)
            {
                if (services.Find<IAccountSessionBroker>() is null)
                    services.Provide<IAccountSessionBroker>(accountService);
                if (services.Find<IAccountRegistrar>() is null)
                    services.Provide<IAccountRegistrar>(accountService);
            }
        }

        string? tempRoot = null;
        var paths = services.Find<ProductPaths>();
        if (paths is null)
        {
            tempRoot = Path.Combine(
                Path.GetTempPath(), "re-module-testing", Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(tempRoot);
            paths = new ProductPaths(
                Path.Combine(tempRoot, "data"),
                Path.Combine(tempRoot, "config"),
                Path.Combine(tempRoot, "cache"),
                Path.Combine(tempRoot, "run"));
            services.Provide(paths);
        }
        // Covers Configure, plugin build/activation and CLI creation failures: the guard deletes
        // the host-owned temp tree unless startup reaches the returned host, which owns it from
        // then on.
        using var tempRootGuard = new TempRootGuard(tempRoot);
        if (services.Find<IGameTargetCheckpoints>() is null)
            services.Provide<IGameTargetCheckpoints>(new GameTargetCheckpoints(
                services.Require<IGameTargetRegistry>(),
                gameStatuses,
                Path.Combine(paths.Data, "target-checkpoints")));
        if (services.Find<IHostInfo>() is null)
            services.Provide<IHostInfo>(new TestHostInfo(paths));

        var workspace = services.Find<KernelWorkspace>() ?? new KernelWorkspace(paths.KernelWorkspace);
        if (services.Find<KernelWorkspace>() is null)
            services.Provide(workspace);
        var time = services.Find<TimeProvider>() ?? new TestTimeProvider();
        if (services.Find<TimeProvider>() is null)
            services.Provide(time);
        var environment = services.Find<IPlatformEnvironment>()
            ?? new TestPlatformEnvironment();
        if (services.Find<IPlatformEnvironment>() is null)
            services.Provide(environment);
        var processes = services.Find<IProcessQuery>() ?? new TestProcessQuery();
        if (services.Find<IProcessQuery>() is null)
            services.Provide(processes);
        var java = services.Find<IJavaRuntimeProbe>() ?? new TestJavaRuntimeProbe();
        if (services.Find<IJavaRuntimeProbe>() is null)
            services.Provide(java);
        if (services.Find<IExternalHandoff>() is null)
            services.Provide<IExternalHandoff>(new TestExternalHandoff());
        var processSessions = services.Find<IProcessSessions>();
        if (processSessions is null)
        {
            processSessions = new LocalProcessSessions(
                Path.Combine(paths.RuntimeRoot, "processes"));
            services.Provide(processSessions);
        }
        if (services.Find<HttpClient>() is null)
            services.Provide(new HttpClient());

        // The host exists before module registration so the workflows a module imports are real
        // and share its event bus, store and kernel workspace.
        var extensionContracts = services.Find<IExtensionContractRuntime>();
        var host = new PluginHost(
            store, events, jobs, secrets, prompt: prompt,
            extensionContracts: extensionContracts);
        if (extensionContracts is null)
            services.Provide<IExtensionContractRuntime>(host.ExtensionContracts);
        var reconciliation = services.Find<ReconciliationWorkflow>()
            ?? new ReconciliationWorkflow(host, workspace);
        if (services.Find<ReconciliationWorkflow>() is null)
            services.Provide(reconciliation);
        if (services.Find<IReconciliationWorkflow>() is null)
            services.Provide<IReconciliationWorkflow>(reconciliation);
        // A module launch is only observable when the workflow records play-time. Seed one
        // service for both interfaces unless the test supplied its own, so a library or game
        // test sees the same session the production composition root does.
        var playStats = services.Find<IPlayStats>() as PlayStatsService
            ?? services.Find<IPlayTracker>() as PlayStatsService
            ?? new PlayStatsService(store);
        if (services.Find<IPlayStats>() is null)
            services.Provide<IPlayStats>(playStats);
        if (services.Find<IPlayTracker>() is null)
            services.Provide<IPlayTracker>(playStats);
        var launch = services.Find<LaunchWorkflow>()
            ?? new LaunchWorkflow(
                host,
                workspace,
                reconciliation,
                playTracker: playStats,
                extensions: launchExtensions);
        if (services.Find<LaunchWorkflow>() is null)
            services.Provide(launch);
        if (services.Find<ILaunchWorkflow>() is null)
            services.Provide<ILaunchWorkflow>(launch);
        if (services.Find<IAccountLaunchWorkflow>() is null
            && services.Find<IAccountDirectory>() is { } accountDirectory
            && services.Find<IAccountSessionBroker>() is { } accountBroker)
        {
            services.Provide<IAccountLaunchWorkflow>(
                new AccountLaunchWorkflow(accountDirectory, accountBroker, launch));
        }

        // A pre-seeded ModuleOptions must not mask the options the test explicitly supplied. Merge
        // its configuration, and preserve its declared-settings scope when the caller did not
        // declare a new set; the registry keeps every other service untouched.
        var existingOptions = services.Find<ModuleOptions>();
        var configuration = new Dictionary<string, string>(StringComparer.Ordinal);
        if (existingOptions is not null)
        {
            foreach (var (key, value) in existingOptions.Configuration)
                configuration[key] = value;
        }
        foreach (var (key, value) in options.Configuration)
            configuration[key] = value;

        var seededOptions = new ModuleOptions(
            options.MachineReadable,
            progress,
            configuration)
        {
            PromptBridge = options.PromptBridge,
            IsDaemon = existingOptions?.IsDaemon ?? false,
            GameProgress = existingOptions?.GameProgress ?? new RecordingGameProgress(),
        };
        IReadOnlyList<string> declaredSettings = options.Settings.Count > 0
            ? options.Settings
            : options.ManifestPath is { Length: > 0 } manifestPath
                ? ReadManifestSettings(manifestPath)
                : existingOptions is { DeclaredSettings.Count: > 0 }
                    ? existingOptions.DeclaredSettings.ToArray()
                    : [];
        seededOptions = seededOptions.WithSettings(declaredSettings);
        services.Provide(seededOptions);

        host.AddPlugin(
            PlatformVocabularyPlugin.PluginId,
            new PlatformVocabularyPlugin(),
            TrustLevel.Trusted);

        var plugins = new List<(PluginId Id, IPlugin Plugin, ModuleOrigin Origin)>();
        var doctorProbes = new List<IDoctorProbe>();
        var games = new List<IGameStatus>();
        var gameOwners = new Dictionary<IGameStatus, PluginId>(ReferenceEqualityComparer.Instance);
        var attachments = new List<(PluginId Plugin, IPluginAttachment Attachment)>();
        var accountProvidersContributed = new List<IAccountProvider>();
        var shareGamesContributed = new List<IShareGame>();
        var contentSortProvidersContributed = new List<IContentSortProvider>();
        var launchExtensionsContributed = new List<ILaunchExtension>();
        var storeIntegrationsContributed = new List<IStoreIntegration>();
        var daemonKinds = new List<string>();
        var moduleGroups = new List<ModuleCommandGroup>();

        foreach (var module in modules)
        {
            ArgumentNullException.ThrowIfNull(module);
            var origin = new ModuleOrigin(
                module.Id,
                "test",
                0,
                "test-generation",
                null,
                options.TrustLevel.ToString());
            var staged = services.Fork();
            staged.Origin = origin;
            var builder = new TestModuleBuilder(staged);
            var sourcesBefore = dynamicRegistry?.Sources.ToHashSet<IDynamicCommandSource>(
                ReferenceEqualityComparer.Instance);
            module.Configure(builder);
            if (dynamicRegistry is not null)
                AdmitDynamicSources(module, dynamicRegistry, sourcesBefore);
            // Production absorbs only after a module registered successfully; a later module's
            // fork sees the services this one provided.
            services.AbsorbFrom(staged);
            plugins.AddRange(builder.Plugins.Select(plugin => (plugin.Id, plugin.Plugin, origin)));
            doctorProbes.AddRange(builder.DoctorProbes);
            games.AddRange(builder.Games);
            foreach (var (game, owner) in builder.GameOwners)
                gameOwners[game] = owner;
            attachments.AddRange(builder.Attachments);
            accountProvidersContributed.AddRange(builder.AccountProviders);
            shareGamesContributed.AddRange(builder.ShareGames);
            contentSortProvidersContributed.AddRange(builder.ContentSortProviders);
            launchExtensionsContributed.AddRange(builder.LaunchExtensions);
            storeIntegrationsContributed.AddRange(builder.StoreIntegrations);
            daemonKinds.AddRange(builder.DaemonKinds);
            moduleGroups.AddRange(module.Groups);
        }

        foreach (var provider in accountProvidersContributed)
            accountProviders.Register(provider);
        foreach (var game in shareGamesContributed)
            shareGames.Add(game);
        foreach (var provider in contentSortProvidersContributed)
            contentSortProviders.Add(provider);
        foreach (var extension in launchExtensionsContributed)
            launchExtensions.Add(extension);
        foreach (var integration in storeIntegrationsContributed)
            storeIntegrations.Add(integration);
        // Static AddGame contributions seed the same registry a module's provider targets, so a
        // test reads both through one snapshot. A named owner attaches after the plugin exists,
        // matching the production composition.
        var gameRegistrations = new List<(PluginId Owner, IPluginAttachment Handle)>();
        foreach (var game in games)
        {
            var handle = gameStatuses.Register(game);
            if (gameOwners.TryGetValue(game, out var owner))
                gameRegistrations.Add((owner, handle));
        }

        foreach (var (id, plugin, origin) in plugins)
            host.AddPlugin(id, plugin, options.TrustLevel, origin);
        foreach (var (owner, handle) in gameRegistrations)
            host.Attach(owner, handle);
        foreach (var (plugin, attachment) in attachments)
            host.Attach(plugin, attachment);
        await host.BuildAsync(ct);

        var commands = host.InstalledPlugins
            .SelectMany(installed => host.Declarations(installed.Id)
                .Select(declaration => new ModuleCommand(
                    installed.Id,
                    declaration.Id,
                    declaration.Summary,
                    declaration)))
            .ToArray();

        var groups = moduleGroups
            .Where(group => !string.IsNullOrWhiteSpace(group.Name))
            .Select(group => new ReCliGroup(group.Name, group.Summary, group.Rank));
        var output = new StringWriter();
        var error = new StringWriter();
        IReadOnlyList<IDynamicCommandSource>? dynamicSources =
            dynamicRegistry is { Sources.Count: > 0 } registry ? registry.Sources : null;
        var application = ReCliApplication.CreateWithSurface(
            host,
            out var admittedSurface,
            new ApplicationOptions
            {
                Name = "rl",
                StandardOutput = output,
                StandardError = error,
                Terminal = TerminalCapabilities.Plain,
            },
            groups,
            dynamicSources: dynamicSources);

        tempRootGuard.Keep();
        return new ModuleTestHost(
            host,
            application,
            admittedSurface,
            output,
            error,
            tempRoot,
            store,
            events,
            jobs,
            secrets,
            prompt,
            progress,
            services,
            paths,
            workspace,
            reconciliation,
            launch,
            time,
            commands,
            games,
            doctorProbes,
            daemonKinds,
            accountProviders,
            shareGames,
            contentSortProviders,
            launchExtensions,
            storeIntegrations,
            gameStatuses);
    }

    /// <summary>Runs one command line exactly as a shell would, through the real parser and
    /// dispatcher. Use <c>--json</c> to assert the typed machine shape.</summary>
    public async Task<ModuleRun> RunAsync(params string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _output.GetStringBuilder().Clear();
        _error.GetStringBuilder().Clear();

        var previous = AnsiConsole.Console;
        AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(_output),
        });
        try
        {
            var exit = await _application.RunAsync(args);
            return new ModuleRun(exit, _output.ToString(), _error.ToString());
        }
        finally
        {
            AnsiConsole.Console = previous;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _host.DeactivateAsync();
        _output.Dispose();
        _error.Dispose();
        if (_tempRoot is not null)
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>The test host applies the real loader's ownership rule to sources the module added
    /// during registration: a source may only use a command root the module declared in its
    /// groups. A host-seeded source that existed before registration stays trusted.</summary>
    private static void AdmitDynamicSources(
        ILauncherModule module,
        DynamicCommandSourceRegistry registry,
        IReadOnlySet<IDynamicCommandSource>? before)
    {
        var roots = module.Groups
            .Where(group => !string.IsNullOrWhiteSpace(group.Name))
            .Select(group => group.Name)
            .ToHashSet(StringComparer.Ordinal);
        var unowned = registry.Sources
            .Where(source => before is null || !before.Contains(source))
            .FirstOrDefault(source => !roots.Contains(source.CommandRoot));
        if (unowned is not null)
        {
            throw new InvalidOperationException(
                $"Module '{module.Id}' dynamic command source '{unowned.Id}' declares root "
                + $"'{unowned.CommandRoot}', which is not one of its command groups.");
        }
    }

    private static IReadOnlyList<string> ReadManifestSettings(string path)
    {
        const int maxManifestBytes = 256 * 1024;
        const int maxManifestDepth = 64;
        const int maxSettings = 256;
        var manifestPath = Directory.Exists(path)
            ? Path.Combine(path, "module.json")
            : path;
        if (!File.Exists(manifestPath))
            throw new FileNotFoundException(
                $"Module manifest not found: {manifestPath}", manifestPath);
        var info = new FileInfo(manifestPath);
        if (info.Length > maxManifestBytes)
            throw new ModuleRegistrationBoundException(
                "$.manifest", "MaxManifestBytes", maxManifestBytes, info.Length);
        var text = File.ReadAllText(manifestPath);
        if (text.Length > maxManifestBytes)
            throw new ModuleRegistrationBoundException(
                "$.manifest", "MaxManifestBytes", maxManifestBytes, text.Length);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(
                text,
                new JsonDocumentOptions
                {
                    MaxDepth = maxManifestDepth,
                    CommentHandling = JsonCommentHandling.Disallow,
                    AllowTrailingCommas = false,
                });
        }
        catch (JsonException exception) when (
            exception.Message.Contains("depth", StringComparison.OrdinalIgnoreCase))
        {
            throw new ModuleRegistrationBoundException(
                "$.manifest", "MaxManifestDepth", maxManifestDepth, maxManifestDepth + 1);
        }
        using var parsed = document;
        if (!parsed.RootElement.TryGetProperty("settings", out var settings))
            return [];
        if (settings.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException(
                $"Module manifest '{manifestPath}' has a non-array settings field.");

        var names = new List<string>();
        foreach (var item in settings.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(item.GetString()))
            {
                throw new InvalidOperationException(
                    $"Module manifest '{manifestPath}' has an invalid setting name.");
            }
            if (names.Count >= maxSettings)
                throw new ModuleRegistrationBoundException(
                    "$.manifest.settings", "MaxManifestSettings", maxSettings, names.Count + 1);
            names.Add(item.GetString()!);
        }
        return names;
    }

    private sealed class TestModuleBuilder(ModuleServices services) : IModuleConfiguration
    {
        public ModuleServices Services { get; } = services;
        public List<(PluginId Id, IPlugin Plugin)> Plugins { get; } = [];
        public List<IDoctorProbe> DoctorProbes { get; } = [];
        public List<IGameStatus> Games { get; } = [];
        public Dictionary<IGameStatus, PluginId> GameOwners { get; } =
            new(ReferenceEqualityComparer.Instance);
        public List<(PluginId Plugin, IPluginAttachment Attachment)> Attachments { get; } = [];
        public List<IAccountProvider> AccountProviders { get; } = [];
        public List<IShareGame> ShareGames { get; } = [];
        public List<IContentSortProvider> ContentSortProviders { get; } = [];
        public List<ILaunchExtension> LaunchExtensions { get; } = [];
        public List<IStoreIntegration> StoreIntegrations { get; } = [];
        public List<string> DaemonKinds { get; } = [];

        public void AddPlugin(PluginId id, IPlugin plugin)
        {
            ArgumentNullException.ThrowIfNull(plugin);
            Plugins.Add((id, plugin));
        }

        public void AddDoctorProbe(IDoctorProbe probe)
        {
            ArgumentNullException.ThrowIfNull(probe);
            DoctorProbes.Add(probe);
        }

        public void AddGame(IGameStatus game)
        {
            ArgumentNullException.ThrowIfNull(game);
            Games.Add(game);
        }

        public void AddGame(IGameStatus game, PluginId owner)
        {
            AddGame(game);
            GameOwners[game] = owner;
        }

        public void Attach(PluginId plugin, IPluginAttachment attachment)
        {
            ArgumentNullException.ThrowIfNull(attachment);
            Attachments.Add((plugin, attachment));
        }

        public void AddAccountProvider(IAccountProvider provider)
        {
            ArgumentNullException.ThrowIfNull(provider);
            AccountProviders.Add(provider);
        }

        public void AddShareGame(IShareGame game)
        {
            ArgumentNullException.ThrowIfNull(game);
            ShareGames.Add(game);
        }

        public void AddContentSortProvider(IContentSortProvider provider)
        {
            ArgumentNullException.ThrowIfNull(provider);
            ArgumentException.ThrowIfNullOrWhiteSpace(provider.GameId);
            ContentSortProviders.Add(provider);
        }

        public void AddLaunchExtension(ILaunchExtension extension)
        {
            ArgumentNullException.ThrowIfNull(extension);
            ArgumentException.ThrowIfNullOrWhiteSpace(extension.Id);
            LaunchExtensions.Add(extension);
        }

        public void AddStoreIntegration(IStoreIntegration integration)
        {
            ArgumentNullException.ThrowIfNull(integration);
            ArgumentException.ThrowIfNullOrWhiteSpace(integration.Kind);
            StoreIntegrations.Add(integration);
        }

        public void AddDaemonHandler(
            string kind,
            Func<DaemonRequest, CancellationToken, Task<SubmitResolution>> handler)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(kind);
            ArgumentNullException.ThrowIfNull(handler);
            if (!DaemonKinds.Contains(kind, StringComparer.Ordinal))
                DaemonKinds.Add(kind);
        }
    }
}

/// <summary>Receives each module-level registration as it is forwarded to the real test host
/// builder. Used by the registration parity oracle without changing the registration path.</summary>
internal interface IModuleRegistrationObserver
{
    void Plugin(PluginId id, IPlugin plugin);

    void DoctorProbe(IDoctorProbe probe);

    void Game(IGameStatus game, PluginId? owner);

    void Attachment(PluginId plugin, IPluginAttachment attachment);

    void AccountProvider(IAccountProvider provider);

    void ShareGame(IShareGame game);

    void ContentSortProvider(IContentSortProvider provider);

    void LaunchExtension(ILaunchExtension extension);

    void StoreIntegration(IStoreIntegration integration);

    void DaemonKind(string kind);
}

/// <summary>Forwards every <see cref="IModuleConfiguration"/> call to the real builder and to an
/// observer. Lives beside the test host so the daemon contract allowlist stays exact.</summary>
internal sealed class ModuleRegistrationObserverConfiguration(
    IModuleConfiguration inner,
    IModuleRegistrationObserver observer) : IModuleConfiguration
{
    public ModuleServices Services => inner.Services;

    public void AddPlugin(PluginId id, IPlugin plugin)
    {
        inner.AddPlugin(id, plugin);
        observer.Plugin(id, plugin);
    }

    public void AddDoctorProbe(IDoctorProbe probe)
    {
        inner.AddDoctorProbe(probe);
        observer.DoctorProbe(probe);
    }

    public void AddGame(IGameStatus game)
    {
        inner.AddGame(game);
        observer.Game(game, owner: null);
    }

    public void AddGame(IGameStatus game, PluginId owner)
    {
        inner.AddGame(game, owner);
        observer.Game(game, owner);
    }

    public void Attach(PluginId plugin, IPluginAttachment attachment)
    {
        inner.Attach(plugin, attachment);
        observer.Attachment(plugin, attachment);
    }

    public void AddAccountProvider(IAccountProvider provider)
    {
        inner.AddAccountProvider(provider);
        observer.AccountProvider(provider);
    }

    public void AddShareGame(IShareGame game)
    {
        inner.AddShareGame(game);
        observer.ShareGame(game);
    }

    public void AddContentSortProvider(IContentSortProvider provider)
    {
        inner.AddContentSortProvider(provider);
        observer.ContentSortProvider(provider);
    }

    public void AddLaunchExtension(ILaunchExtension extension)
    {
        inner.AddLaunchExtension(extension);
        observer.LaunchExtension(extension);
    }

    public void AddStoreIntegration(IStoreIntegration integration)
    {
        inner.AddStoreIntegration(integration);
        observer.StoreIntegration(integration);
    }

    public void AddDaemonHandler(
        string kind,
        Func<DaemonRequest, CancellationToken, Task<SubmitResolution>> handler)
    {
        inner.AddDaemonHandler(kind, handler);
        observer.DaemonKind(kind);
    }
}


/// <summary>Deletes a host-owned temporary root unless ownership was transferred to a started
/// host. A failed <c>ModuleTestHost.StartAsync</c> therefore leaves no temp tree behind.</summary>
internal sealed class TempRootGuard(string? path) : IDisposable
{
    private bool _kept;

    public void Keep() => _kept = true;

    public void Dispose()
    {
        if (_kept || string.IsNullOrEmpty(path))
            return;
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
