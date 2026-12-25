using Re.Kernel;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;
using Respect.CommandLine;

namespace Re.LauncherHost;

/// <summary>The launcher composition root: bootstrap/global options, the passive router over
/// host-owned read models, then either the active CLI composition or the daemon's host and module
/// generations. It knows the host, kernel, daemon and module contract; it knows no game.</summary>
internal static class LauncherHost
{
    internal static Task<int> RunAsync(string[] args) =>
        RunAsync(args, LauncherHostOptions.Default);

    internal static async Task<int> RunAsync(string[] args, LauncherHostOptions options)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(options);

        var refreshStatus = PassiveHost.IsStatusRefresh(args);
        if (refreshStatus)
            args = PassiveHost.StripStatusRefresh(args);
        var bootstrap = CliArguments.Scan(args);
        if (bootstrap.HasErrors)
        {
            foreach (var diagnostic in bootstrap.Diagnostics)
            {
                if (diagnostic.Severity == DiagnosticSeverity.Error)
                    Console.Error.WriteLine("rl: " + diagnostic.Message);
            }
            return ExitCodes.UsageError;
        }
        var profileRoot = CliArguments.BootstrapValue(bootstrap, "profile", out var profileError);
        if (profileError is not null)
        {
            Console.Error.WriteLine("rl: " + profileError);
            return ExitCodes.UsageError;
        }
        var rootOption = CliArguments.BootstrapValue(bootstrap, "root", out var rootError);
        if (rootError is not null)
        {
            Console.Error.WriteLine("rl: " + rootError);
            return ExitCodes.UsageError;
        }
        if (profileRoot is not null && rootOption is not null)
        {
            Console.Error.WriteLine("rl: use either --profile or --root, not both.");
            return ExitCodes.UsageError;
        }
        var version = LauncherIdentity.Version();

        // The binary can identify itself without opening a profile or executing installed modules.
        // Mixed requests still need the real catalog (local switches, the terminator and diagnostics).
        if (bootstrap.Remaining.Any(token => token.Text == "--version")
            && bootstrap.Remaining.All(token => token.Text is "--version" or "--json" or "--no-color"))
        {
            var versionApp = new CommandLineApplication(new CommandRegistry(), new ApplicationOptions
            {
                Name = "rl", Version = version, Parser = CliArguments.ApplicationParser,
            });
            return await versionApp.RunAsync(args);
        }
        var paths = ProductPaths.FromEnvironment(rootOption, null, profileRoot);
        StartupTrace.Mark("paths");

        // Passive reads own no product store, jobs, vault, PluginHost or module code. A miss, an
        // incompatible snapshot or a dynamic root falls through to the active composition below.
        var passiveExit = await PassiveHost.TryRunAsync(
            args,
            paths,
            version,
            refreshStatus,
            options.BundleRoot,
            options.Clock?.Invoke(),
            options.ReadDaemonStatus).ConfigureAwait(false);
        if (passiveExit is not null)
            return passiveExit.Value;

        // Active CLI and daemon compositions cannot be incomplete: a caller that omits platform
        // plugin registration fails before any profile state is opened. The daemon process path is
        // host-composed and never invokes the CLI platform plugin callback. Passive reads above
        // stay callback-free.
        var isDaemon = DaemonInvocation.IsRun(args);
        Action<LauncherComposition>? configurePlatformPlugins = isDaemon
            ? null
            : options.RequirePlatformPlugins();

        var workspace = new KernelWorkspace(paths.KernelWorkspace)
        {
            AdditionalStoreRoots = KernelWorkspace.ParseStoreRoots(
                Environment.GetEnvironmentVariable("RL_KERNEL_STORE_ROOTS")),
            StoreCapacities = KernelWorkspace.ParseStoreCapacities(
                Environment.GetEnvironmentVariable("RL_KERNEL_STORE_CAPACITY")),
        };
        SqliteAppStore store;
        try
        {
            // A restore writes a validated sibling instead of replacing the live database under an open
            // process. Adopt it before any store, module or daemon can read the old file.
            ProductStoreRestore.AdoptPending(paths.Store);
            store = new SqliteAppStore(paths.Store);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or Microsoft.Data.Sqlite.SqliteException)
        {
            // A read-only probe still answers when the store cannot be opened: schema version, integrity
            // and the next action. The refusal must never read as data loss when the bytes are intact.
            var inspection = SqliteAppStore.Inspect(paths.Store);
            var diagnostic = Diagnostic.Error(
                "RL1001",
                $"Could not open '{paths.Store}': {ex.Message} {inspection.Message} "
                + "The database was not modified. To use a separate profile, pass `--profile DIR`, "
                + "set RL_PROFILE, or point XDG_DATA_HOME at an empty directory.");
            var failed = new CommandLineApplication(new CommandRegistry(), new ApplicationOptions
            {
                Name = "rl",
                InitialDiagnostics = [diagnostic],
                FailOnCatalogErrors = true,
                Parser = CliArguments.ApplicationParser,
            });
            return await failed.RunAsync(args);
        }

        var creation = await HostRuntime.CreateAsync(
            args, paths, workspace, store, options, configurePlatformPlugins);
        if (creation.RecoveryError is not null)
        {
            Console.Error.WriteLine(creation.RecoveryError);
            return 1;
        }
        using var runtime = creation.Runtime
            ?? throw new InvalidOperationException("The host runtime was not created.");

        // The daemon does not serve the CLI surface. It owns recovery, command children and module
        // daemon handlers, so it enters its own loop before any module or product plugin is retained by
        // this composition. That is what makes a generation swap able to unload the old assembly context.
        if (isDaemon)
        {
            return await (options.RunDaemon
                ?? throw new InvalidOperationException(
                    "Daemon composition requires LauncherHostOptions.RunDaemon."))(
                runtime, CancellationToken.None).ConfigureAwait(false);
        }

        return await ActiveComposition.RunAsync(runtime, args).ConfigureAwait(false);
    }
}
