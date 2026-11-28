
using Re.Abi;
using Re.Accounts;
using Re.Application.Launching;
using Re.Application.Reconciliation;
using Re.Cli;
using Re.Eco.Sunrise;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Host;
using Re.Kernel;
using Re.Testing;
using ReLib.Engine.Abstractions.Java;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Components;
using ReLib.Meta.Abstractions.Profiles;
using Respect.CommandLine;
using Spectre.Console;

namespace Re.Acceptance.Tests;

/// <summary>The launcher a person runs, assembled the way <c>Re.Cli.App/Program.cs</c> assembles it
/// and pointed at nothing real.
///
/// <para>Four things are substituted and no more: where the world lives, where bytes come from,
/// where metadata comes from, and which executable stands in for a JVM. Everything between them is
/// the shipping code - the same clamp, the same contribution points, the same Respect application,
/// the same dispatcher, the same kernel session, the same ecosystem. A harness that reached past
/// any of it would be proving a second launcher.</para>
///
/// <para>The samples <c>Program.cs</c> also registers are left out on purpose. They exist to show
/// the platform is not a Minecraft launcher, which their own suites prove; here they would only add
/// subject kinds nobody asks for. What is deliberately kept is the <c>--kind</c> on every command,
/// because that is what the MVP contract writes down and what a person will actually type.</para>
/// </summary>
internal sealed class Launcher : IAsyncDisposable
{
    private readonly HttpClient _client;
    private readonly StringWriter _output;
    private readonly StringWriter _error;
    private readonly string _root;

    private Launcher(
        CommandLineApplication app,
        PluginHost host,
        TestAccounts accounts,
        CannedHttp transport,
        HttpClient client,
        KernelWorkspace workspace,
        StubJava java,
        FixedJavaLocator javaLocator,
        StringWriter output,
        StringWriter error,
        string root)
    {
        App = app;
        Host = host;
        AccountPlugins = accounts;
        Transport = transport;
        Workspace = workspace;
        Java = java;
        JavaLocator = javaLocator;
        _client = client;
        _output = output;
        _error = error;
        _root = root;
    }

    /// <summary>The built application, over a live host.</summary>
    public CommandLineApplication App { get; }

    /// <summary>The host the commands dispatch through.</summary>
    public PluginHost Host { get; }

    /// <summary>The account repository over the launcher's product store.</summary>
    public AccountRepository Accounts => AccountPlugins.Repository;

    /// <summary>The account module's test composition, including provider-backed seeding.</summary>
    public TestAccounts AccountPlugins { get; }

    /// <summary>The account plugin's scoped credential vault.</summary>
    public ISecretVault AccountSecrets => Host.SecretsFor(Re.Module.Accounts.AccountProductPlugin.Id);

    /// <summary>The transport, holding every address the run asked for.</summary>
    public CannedHttp Transport { get; }

    /// <summary>This run's throwaway workspace: journal, world and content store.</summary>
    public KernelWorkspace Workspace { get; }

    /// <summary>The executable the launch is pointed at, and what it recorded.</summary>
    public StubJava Java { get; }

    /// <summary>The ReLib Java seam, including exact-target and discovery observations.</summary>
    public FixedJavaLocator JavaLocator { get; }

    /// <summary>Starts a launcher over the pinned version, serving every byte it publishes.</summary>
    public static Task<Launcher> StartAsync() =>
        StartAsync(Vanilla.Transport(), [Vanilla.Component()]);

    /// <summary>Starts a launcher over a substituted transport, which is how an unreachable host or
    /// a corrupted body is put in front of the real pipeline.</summary>
    public static Task<Launcher> StartAsync(CannedHttp transport) =>
        StartAsync(transport, [Vanilla.Component()]);

    /// <summary>Starts a launcher over an explicit set of metadata components, which is how a
    /// loader - and therefore a mods journey - is put in front of the real pipeline.</summary>
    public static async Task<Launcher> StartAsync(
        CannedHttp transport,
        IReadOnlyList<MetaComponent> components,
        Re.Eco.Minecraft.Java.IManagedJavaResolver? managedResolver = null,
        string? curseForgeApiKey = null,
        ISunriseLauncher? sunrise = null,
        ISunriseGames? sunriseGames = null,
        ISunriseSessionSource? sunriseSessions = null,
        IPrompt? prompt = null)
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-acceptance", Guid.NewGuid().ToString("n"));
        var java = StubJava.Write(Path.Combine(root, "java"));
        java.WriteRelease(17);
        var javaLocator = new FixedJavaLocator(java.Path, 17);
        return await StartAsync(
            transport, components, new InMemoryStore(), javaLocator, java, root, managedResolver,
            curseForgeApiKey, sunrise, sunriseGames, sunriseSessions, prompt);
    }

    private static async Task<Launcher> StartAsync(
        CannedHttp transport,
        IReadOnlyList<MetaComponent> components,
        IStore store,
        FixedJavaLocator javaLocator,
        StubJava java,
        string root,
        Re.Eco.Minecraft.Java.IManagedJavaResolver? managedResolver = null,
        string? curseForgeApiKey = null,
        ISunriseLauncher? sunrise = null,
        ISunriseGames? sunriseGames = null,
        ISunriseSessionSource? sunriseSessions = null,
        IPrompt? prompt = null)
    {
        var workspace = new KernelWorkspace(Path.Combine(root, "kernel"));
        var metadataCache = Path.Combine(root, "metadata");
        var client = new HttpClient(transport);

        var host = new PluginHost(
            store, new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault(),
            prompt: prompt);

        void Add(PluginId id, IPlugin plugin, TrustLevel claimed) =>
            host.AddPlugin(id, plugin, PlatformTrust.Clamp(id, claimed));

        Add(PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted);
        Add(
            ReCliPlugin.PluginId,
            new ReCliPlugin(
                host,
                new GameContextResolver(Path.Combine(root, "config")),
                workspace,
                new HttpFetcher(client)),
            TrustLevel.Trusted);
        var minecraft = new MinecraftPlugin(
            client, new FixedSource([.. components]), metadataCache,
            javaLocator: javaLocator, curseForgeApiKey: curseForgeApiKey);
        Add(MinecraftPlugin.Id, minecraft, TrustLevel.Signed);
        Add(
            Re.Cli.App.VersionProductPlugin.Id,
            new Re.Cli.App.VersionProductPlugin(minecraft),
            TrustLevel.Signed);
        var accounts = TestAccounts.Attach(
            host,
            store,
            new InMemorySecretVault(),
            new TestAccountProvider("minecraft:java-session", "minecraft:elyby-session"));
        var reconciliation = new ReconciliationWorkflow(host, workspace, new HttpFetcher(client));
        var launch = new LaunchWorkflow(host, workspace, reconciliation);
        if (sunrise is not null)
        {
            var sunriseEcosystem = new SunrisePlugin(sunrise, sunriseGames, sunriseSessions);
            Add(SunrisePlugin.Id, sunriseEcosystem, TrustLevel.Signed);
            Add(
                Re.Cli.App.SunriseProductPlugin.Id,
                new Re.Cli.App.SunriseProductPlugin(
                    sunriseEcosystem.Launcher, launch, sunriseSessions),
                TrustLevel.Signed);
        }
        Add(
            Re.Cli.App.MinecraftProductPlugin.Id,
            new Re.Cli.App.MinecraftProductPlugin(
                accounts.Repository,
                accounts.Service,
                reconciliation,
                launch,
                java: managedResolver is null
                    ? minecraft.JavaRuntimeFacade
                    : store => minecraft.JavaRuntimeFacade(store, managedResolver),
                deleteStorage: (instance, ct) =>
                    Re.Cli.App.InstanceStorageDeletion.DeleteAsync(
                        workspace, instance, ct),
                offlineAccounts: accounts.OfflineAccounts,
                versionCatalog: minecraft.CreateVersionCatalog),
            TrustLevel.Signed);
        Add(
            Re.Cli.App.StatusProductPlugin.Id,
            new Re.Cli.App.StatusProductPlugin(
                accounts.Repository, Path.Combine(root, "data")),
            TrustLevel.Signed);
        Add(
            Re.Cli.App.ModProductPlugin.Id,
            new Re.Cli.App.ModProductPlugin(minecraft, reconciliation),
            TrustLevel.Signed);
        Add(
            Re.Cli.App.PackProductPlugin.Id,
            new Re.Cli.App.PackProductPlugin(minecraft, reconciliation),
            TrustLevel.Signed);
        Add(
            Re.Cli.App.SnapshotProductPlugin.Id,
            new Re.Cli.App.SnapshotProductPlugin(minecraft, workspace),
            TrustLevel.Signed);
        Add(
            Re.Cli.App.StoreProductPlugin.Id,
            new Re.Cli.App.StoreProductPlugin(minecraft, workspace),
            TrustLevel.Signed);
        Add(
            Re.Cli.App.CommandCatalogPlugin.Id,
            new Re.Cli.App.CommandCatalogPlugin(host),
            TrustLevel.Signed);

        await host.BuildAsync();

        var output = new StringWriter();
        var error = new StringWriter();
        var app = ReCliApplication.Create(host, new ApplicationOptions
        {
            Name = "rl",
            StandardOutput = output,
            StandardError = error,

            // Stated, not detected: Plain is the same 80-column pipe on every machine.
            Terminal = TerminalCapabilities.Plain,
        });

        return new Launcher(
            app, host, accounts, transport, client, workspace, java, javaLocator,
            output, error, root);
    }

    /// <summary>Runs one command line, exactly as a shell would, and returns what each lane
    /// received together with the process exit code the caller's shell would see.</summary>
    public async Task<Run> RunAsync(params string[] args)
    {
        _output.GetStringBuilder().Clear();
        _error.GetStringBuilder().Clear();

        var previous = AnsiConsole.Console;
        AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(_output),
        });
        try
        {
            var exit = await App.RunAsync(args);
            return new Run(exit, _output.ToString(), _error.ToString());
        }
        finally
        {
            AnsiConsole.Console = previous;
        }
    }

    /// <summary>The absolute path a realm-addressed target resolves to, for asserting on the
    /// world without going through the realm's own resolution.</summary>
    public string WorldPath(string target) =>
        Path.Combine(Workspace.World, target.Replace('/', Path.DirectorySeparatorChar));

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await Host.DeactivateAsync();
        _client.Dispose();
        _output.Dispose();
        _error.Dispose();

        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    /// <summary>What one command line produced: the exit code a script would branch on, and the two
    /// lanes it would read.</summary>
    public sealed record Run(int Exit, string Output, string Error);
}

internal sealed class FixedJavaLocator(string path, int majorVersion) : IJavaRuntimeLocator
{
    public List<string> Inspected { get; } = [];

    public int Discoveries { get; private set; }

    public Task<JavaRuntimeResult?> InspectAsync(
        string javaPath,
        CancellationToken ct = default)
    {
        Inspected.Add(javaPath);
        if (!File.Exists(javaPath))
            return Task.FromResult<JavaRuntimeResult?>(null);

        var release = Path.Combine(
            Directory.GetParent(Path.GetDirectoryName(javaPath)!)!.FullName,
            "release");
        if (!File.Exists(release))
            return Task.FromResult<JavaRuntimeResult?>(null);

        var version = File.ReadAllText(release);
        var marker = "JAVA_VERSION=\"";
        var start = version.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
            return Task.FromResult<JavaRuntimeResult?>(null);
        start += marker.Length;
        var end = version.IndexOf('.', start);
        if (end < 0 || !int.TryParse(version[start..end], out var inspectedMajor))
            return Task.FromResult<JavaRuntimeResult?>(null);

        return Task.FromResult<JavaRuntimeResult?>(Runtime(javaPath, inspectedMajor));
    }

    public Task<JavaRuntimeResult?> FindAnyAsync(CancellationToken ct = default) =>
        FindAsync(new JavaRequirement(), ct);

    public Task<JavaRuntimeResult?> FindAsync(
        JavaRequirement requirement,
        CancellationToken ct = default)
    {
        Discoveries++;
        return Task.FromResult<JavaRuntimeResult?>(
            File.Exists(path) && (requirement.MajorVersions.Count == 0
                || requirement.MajorVersions.Contains(majorVersion))
                ? Runtime(path, majorVersion)
                : null);
    }

    private static JavaRuntimeResult Runtime(string javaPath, int runtimeMajor) => new()
    {
        JavaPath = javaPath,
        Version = $"{runtimeMajor}.0.0",
        MajorVersion = runtimeMajor,
    };
}

/// <summary>An executable that stands in for a JVM: it records the argument vector and the working
/// directory it was handed and exits with a chosen code.
///
/// <para>The point is not that a JVM is hard to install - it is that a test asserting on a real
/// client would be asserting on Mojang's code. What has to be proven here is the platform's half:
/// that the process the kernel starts is the one ReLib assembled, at the paths the realm
/// materialized, and that its exit code comes back through the whole stack.</para></summary>
internal sealed class StubJava
{
    internal StubJava(string path)
        : this(path, System.IO.Path.Combine(
            System.IO.Path.GetDirectoryName(path)!, "invocation.txt"))
    {
    }

    private StubJava(string path, string record)
    {
        Path = path;
        Record = record;
    }

    /// <summary>The executable's absolute path, which is what the launch is granted for.</summary>
    public string Path { get; }

    /// <summary>Where it writes what it was given.</summary>
    public string Record { get; }

    /// <summary>Whether it ran at all - the assertion behind "refused before the starter".</summary>
    public bool Ran => File.Exists(Record);

    /// <summary>The argument vector of the last run, one argument per line.</summary>
    public IReadOnlyList<string> Arguments => Ran
        ? File.ReadAllLines(Record).Skip(1).ToList()
        : [];

    /// <summary>The working directory the last run was started in.</summary>
    public string WorkingDirectory => Ran ? File.ReadAllLines(Record)[0] : string.Empty;

    /// <summary>Writes a stub that exits with <paramref name="exitCode"/> into
    /// <paramref name="directory"/>.</summary>
    public static StubJava Write(string directory, int exitCode = 0)
    {
        Directory.CreateDirectory(directory);
        var record = System.IO.Path.Combine(directory, "invocation.txt");
        var path = System.IO.Path.Combine(
            directory, OperatingSystem.IsWindows() ? "java.cmd" : "java");
        var stub = new StubJava(path, record);
        stub.Rewrite(exitCode);
        return stub;
    }

    /// <summary>Writes the standard runtime manifest beside the executable's <c>bin</c> directory.</summary>
    public void WriteRelease(int majorVersion)
    {
        var home = Directory.GetParent(System.IO.Path.GetDirectoryName(Path)!)!.FullName;
        File.WriteAllText(System.IO.Path.Combine(home, "release"), $"JAVA_VERSION=\"{majorVersion}.0.0\"\n");
    }

    /// <summary>Removes the executable while leaving its runtime manifest in place.</summary>
    public void DeleteExecutable() => File.Delete(Path);

    /// <summary>Replaces the runtime manifest with bytes ReLib cannot parse.</summary>
    public void CorruptRelease() => File.WriteAllText(
        System.IO.Path.Combine(
            Directory.GetParent(System.IO.Path.GetDirectoryName(Path)!)!.FullName,
            "release"),
        "not a Java runtime manifest\n");

    /// <summary>Replaces the stub with one that exits differently, and forgets what the previous
    /// run recorded. The path stays the same, because it is the path the launch was granted
    /// for.</summary>
    public void Rewrite(int exitCode)
    {
        File.Delete(Record);
        File.WriteAllText(Path, OperatingSystem.IsWindows()
            ? "@echo off\r\n"
              + $"cd > \"{Record}\"\r\n"
              + $":loop\r\nif \"%~1\"==\"\" goto done\r\necho %~1>> \"{Record}\"\r\n"
              + "shift\r\ngoto loop\r\n:done\r\n"
              + $"exit /b {exitCode}\r\n"
            : "#!/bin/sh\n"
              + $"pwd > \"{Record}\"\n"
              + $"for argument in \"$@\"; do printf '%s\\n' \"$argument\" >> \"{Record}\"; done\n"
              + $"exit {exitCode}\n");

        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(
                Path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }
}
