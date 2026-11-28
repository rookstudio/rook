using Re.Accounts;
using Re.Application;
using Re.Application.Doctor;
using Re.Application.Operations;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Cli;
using Re.Host;
using Re.Module.Sdk;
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

/// <summary>A real <see cref="PluginHost"/> and the real CLI application, assembled over module
/// declarations and in-memory services. Tests exercise the shipping registration, activation,
/// command parsing, dispatch and rendering path; only external I/O is substituted.</summary>
public sealed class ModuleTestHost : IAsyncDisposable
{
    private readonly CommandLineApplication _application;
    private readonly StringWriter _output;
    private readonly StringWriter _error;
    private readonly PluginHost _host;

    private ModuleTestHost(
        PluginHost host,
        CommandLineApplication application,
        StringWriter output,
        StringWriter error,
        IStore store,
        IEvents events,
        IJobs jobs,
        ISecretVault secrets,
        IPrompt prompt,
        IProgress<OperationProgress> progress,
        ModuleServices services,
        IReadOnlyList<ModuleCommand> commands,
        IReadOnlyList<IEcosystemReadiness> readiness,
        IReadOnlyList<ILauncherGame> games,
        IReadOnlyList<IDoctorProbe> doctorProbes,
        IReadOnlyList<string> daemonKinds,
        AccountProviderRegistry accountProviders,
        ShareGameRegistry shareGames)
    {
        _host = host;
        _application = application;
        _output = output;
        _error = error;
        Store = store;
        Events = events;
        Jobs = jobs;
        Secrets = secrets;
        Prompt = prompt;
        Progress = progress;
        Services = services;
        Commands = commands;
        Readiness = readiness;
        Games = games;
        DoctorProbes = doctorProbes;
        DaemonKinds = daemonKinds;
        AccountProviders = accountProviders;
        ShareGames = shareGames;
    }

    /// <summary>The live plugin host. Useful for diagnostics and direct dispatch assertions.</summary>
    public PluginHost Host => _host;

    /// <summary>The shared service registry passed to the module.</summary>
    public ModuleServices Services { get; }

    /// <summary>The store backing the host.</summary>
    public IStore Store { get; }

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

    /// <summary>Every command the module registered after activation.</summary>
    public IReadOnlyList<ModuleCommand> Commands { get; }

    /// <summary>Readiness contributions the module registered.</summary>
    public IReadOnlyList<IEcosystemReadiness> Readiness { get; }

    /// <summary>Home-screen games the module registered.</summary>
    public IReadOnlyList<ILauncherGame> Games { get; }

    /// <summary>Doctor probes the module registered.</summary>
    public IReadOnlyList<IDoctorProbe> DoctorProbes { get; }

    /// <summary>Daemon operation kinds the module claimed.</summary>
    public IReadOnlyList<string> DaemonKinds { get; }

    /// <summary>The account-provider registry exposed to the module and seeded by the host.</summary>
    public AccountProviderRegistry AccountProviders { get; }

    /// <summary>The shared-profile adapter registry exposed to the module and seeded by the host.</summary>
    public ShareGameRegistry ShareGames { get; }

    /// <summary>Loads one module through the real host and builds the real CLI surface.</summary>
    public static async Task<ModuleTestHost> StartAsync(
        ILauncherModule module,
        ModuleTestHostOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(module);
        options ??= new ModuleTestHostOptions();

        var services = options.Services ?? new ModuleServices();
        var store = services.Find<IStore>() ?? new InMemoryStore();
        var events = services.Find<IEvents>() ?? new InMemoryEvents();
        var jobs = services.Find<IJobs>() ?? new InMemoryJobs();
        var secrets = options.Secrets ?? new InMemorySecretVault();
        var prompt = options.Prompt ?? new TestPrompt();
        var progress = options.Progress ?? new RecordingProgress();
        var accountProviders = services.Find<AccountProviderRegistry>()
            ?? new AccountProviderRegistry();
        var shareGames = services.Find<ShareGameRegistry>() ?? new ShareGameRegistry();

        if (services.Find<IStore>() is null)
            services.Provide<IStore>(store);
        if (services.Find<AccountProviderRegistry>() is null)
            services.Provide(accountProviders);
        if (services.Find<ShareGameRegistry>() is null)
            services.Provide(shareGames);
        if (services.Find<IEvents>() is null)
            services.Provide<IEvents>(events);
        if (services.Find<IJobs>() is null)
            services.Provide<IJobs>(jobs);
        if (services.Find<ModuleOptions>() is null)
        {
            services.Provide(new ModuleOptions(
                options.MachineReadable,
                progress,
                options.Configuration)
            {
                PromptBridge = options.PromptBridge,
            }.WithSettings(options.Settings));
        }

        var builder = new TestModuleBuilder(services);
        module.Register(builder);
        foreach (var provider in builder.AccountProviders)
            accountProviders.Register(provider);
        foreach (var game in builder.ShareGames)
            shareGames.Add(game);

        var host = new PluginHost(store, events, jobs, secrets, prompt: prompt);
        foreach (var (id, plugin) in builder.Plugins)
            host.AddPlugin(id, plugin, TrustLevel.Signed);
        await host.BuildAsync(ct);

        var commands = host.InstalledPlugins
            .SelectMany(installed => host.Declarations(installed.Id)
                .Select(declaration => new ModuleCommand(
                    installed.Id,
                    declaration.Id,
                    declaration.Summary,
                    declaration)))
            .ToArray();

        var groups = module.Groups
            .Where(group => !string.IsNullOrWhiteSpace(group.Name))
            .Select(group => new ReCliGroup(group.Name, group.Summary, group.Rank));
        var output = new StringWriter();
        var error = new StringWriter();
        var application = ReCliApplication.Create(
            host,
            new ApplicationOptions
            {
                Name = "rl",
                StandardOutput = output,
                StandardError = error,
                Terminal = TerminalCapabilities.Plain,
            },
            groups);

        return new ModuleTestHost(
            host,
            application,
            output,
            error,
            store,
            events,
            jobs,
            secrets,
            prompt,
            progress,
            services,
            commands,
            builder.Readiness,
            builder.LauncherGames,
            builder.DoctorProbes,
            builder.DaemonKinds,
            accountProviders,
            shareGames);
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
    }

    private sealed class TestModuleBuilder(ModuleServices services) : IModuleBuilder
    {
        public ModuleServices Services { get; } = services;
        public List<(PluginId Id, IPlugin Plugin)> Plugins { get; } = [];
        public List<IDoctorProbe> DoctorProbes { get; } = [];
        public List<IEcosystemReadiness> Readiness { get; } = [];
        public List<ILauncherGame> LauncherGames { get; } = [];
        public List<IAccountProvider> AccountProviders { get; } = [];
        public List<IShareGame> ShareGames { get; } = [];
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

        public void AddReadiness(IEcosystemReadiness readiness)
        {
            ArgumentNullException.ThrowIfNull(readiness);
            Readiness.Add(readiness);
        }

        public void AddLauncherGame(ILauncherGame game)
        {
            ArgumentNullException.ThrowIfNull(game);
            LauncherGames.Add(game);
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
