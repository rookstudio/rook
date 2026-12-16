using System.Runtime.CompilerServices;
using Re.Abi;
using Re.Cli;
using Re.Host;
using Re.Module.Sdk;
using Re.Modules;
using Re.Modules.Management;
using Re.Platform.Local;
using Re.Platform.Local.Jobs;
using Re.Platform.Local.Secrets;
using Respect.CommandLine;

namespace Re.Cli.App;

/// <summary>The passive read cut: `module list`, `module show`, `module audit`, `module schema`,
/// shell completion script generation and `cache status` render without opening the product store,
/// starting host workflows or loading any module. The command implementations are the existing
/// data-only read paths; only the composition is narrowed and mutation/recovery side effects are
/// disabled.</summary>
internal static class PassiveCliRead
{
    /// <summary>Options whose following token is their value, so it is not mistaken for a
    /// positional command word.</summary>
    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal)
    {
        "--output",
        "--profile",
        "--root",
        "--frontend",
        "--cache",
    };

    internal static bool Matches(IReadOnlyList<string> remaining)
    {
        if (remaining.Count == 0 || HasEarlyHelpOrVersion(remaining))
            return false;
        if (remaining.Contains("--refresh", StringComparer.Ordinal))
            return false;
        var positional = Positionals(remaining);
        if (IsStatus(positional))
            return true;
        if (positional.Count < 2)
            return false;
        if (string.Equals(positional[0], "module", StringComparison.Ordinal))
        {
            return positional[1] is "show" or "audit"
                || (positional[1] == "list" && positional.Count == 2)
                || (positional[1] == "schema" && positional.Count == 2);
        }
        return IsCacheStatus(positional) || IsCompletionScript(positional);
    }

    /// <summary>Cheap prefilter for an explicit help spelling before the argument terminator.
    /// Whether a short <c>-h</c> is help or a command's own option is decided against the stored
    /// surface in <see cref="TryRunHelpAsync"/>.</summary>
    internal static bool MayRequestHelp(IReadOnlyList<string> remaining)
    {
        ArgumentNullException.ThrowIfNull(remaining);
        foreach (var value in remaining)
        {
            if (string.Equals(value, "--", StringComparison.Ordinal))
                return false;
            if (value is "--help" or "-h")
                return true;
        }
        return false;
    }

    /// <summary>Serves an explicit help request from the stored static command surface without
    /// opening product.db, jobs, vault, a plugin host or any module. A missing or corrupt snapshot
    /// renders the minimal built-in root help; a command's shadowed short <c>-h</c> returns
    /// <see langword="null"/> so the active command keeps its option.</summary>
    internal static async Task<int?> TryRunHelpAsync(
        string[] args,
        IReadOnlyList<string> remaining,
        ProductPaths paths,
        string version)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(remaining);
        ArgumentNullException.ThrowIfNull(paths);
        if (!MayRequestHelp(remaining))
            return null;

        var store = CommandSurfaceReadModelStore.ForPaths(paths);
        if (!store.TryRead(out var snapshot, out _) || snapshot is null)
        {
            var bundle = CommandSurfaceReadModelStore.ForBundle(AppContext.BaseDirectory);
            if (!bundle.TryRead(out snapshot, out _) || snapshot is null)
            {
                return await CommandSurfaceReadModel.RunFallbackHelpAsync(remaining, version)
                    .ConfigureAwait(false);
            }
        }
        if (!CommandSurfaceReadModel.IsHelpRequest(remaining, snapshot))
            return null;
        return await CommandSurfaceReadModel.RunHelpAsync(args, snapshot, version)
            .ConfigureAwait(false);
    }

    internal static bool MatchesStatus(IReadOnlyList<string> remaining) =>
        !HasEarlyHelpOrVersion(remaining)
        && !remaining.Contains("--refresh", StringComparer.Ordinal)
        && IsStatus(Positionals(remaining));

    /// <summary>Recognizes the explicit live refresh for status. The launcher strips the flag
    /// before active parsing so the existing status command composes live providers and publishes
    /// a new snapshot; the default status command remains a passive snapshot read.</summary>
    internal static bool IsStatusRefresh(IReadOnlyList<string> args)
    {
        var remaining = CliArguments.Scan(args.ToArray()).Remaining
            .Select(token => token.Text)
            .ToArray();
        return remaining.Contains("--refresh", StringComparer.Ordinal)
            && !HasEarlyHelpOrVersion(remaining)
            && IsStatus(Positionals(remaining));
    }

    internal static string[] StripStatusRefresh(string[] args) =>
        args.Where(token => !string.Equals(token, "--refresh", StringComparison.Ordinal)).ToArray();

    internal static bool MatchesCacheStatus(IReadOnlyList<string> remaining) =>
        !HasEarlyHelpOrVersion(remaining) && IsCacheStatus(Positionals(remaining));

    internal static bool MatchesModuleSchema(IReadOnlyList<string> remaining) =>
        !HasEarlyHelpOrVersion(remaining) && IsModuleSchema(Positionals(remaining));

    internal static bool MatchesCompletionScript(IReadOnlyList<string> remaining) =>
        !HasEarlyHelpOrVersion(remaining) && IsCompletionScript(Positionals(remaining));

    private static bool IsStatus(IReadOnlyList<string> positional) =>
        positional.Count == 1
        && string.Equals(positional[0], "status", StringComparison.Ordinal);

    private static bool IsCacheStatus(IReadOnlyList<string> positional) =>
        positional.Count == 2
        && string.Equals(positional[0], "cache", StringComparison.Ordinal)
        && positional[1] == "status";

    private static bool IsModuleSchema(IReadOnlyList<string> positional) =>
        positional.Count == 2
        && string.Equals(positional[0], "module", StringComparison.Ordinal)
        && positional[1] == "schema";

    private static bool IsCompletionScript(IReadOnlyList<string> positional)
    {
        if (positional.Count != 2
            || !string.Equals(positional[0], "completion", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var shell in CompletionScripts.ShellNames)
        {
            if (string.Equals(shell, positional[1], StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool HasEarlyHelpOrVersion(IReadOnlyList<string> remaining) =>
        remaining.Any(value => value is "--help" or "-h" or "--version");

    private static List<string> Positionals(IReadOnlyList<string> remaining)
    {
        var positional = new List<string>(3);
        var skipValue = false;
        foreach (var value in remaining)
        {
            if (skipValue)
            {
                skipValue = false;
                if (string.Equals(value, "--", StringComparison.Ordinal))
                    break;
                continue;
            }
            if (string.Equals(value, "--", StringComparison.Ordinal))
                break;
            if (value.Length == 0 || value[0] == '-')
            {
                if (ValueOptions.Contains(value))
                    skipValue = true;
                continue;
            }
            positional.Add(value);
        }
        return positional;
    }

    internal static bool CanReadWithoutStore(ProductPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return !File.Exists(paths.Store) || ProductSettingsReadModel.HasReadableModel(paths);
    }

    internal static async Task<int> RunAsync(
        string[] args,
        ProductPaths paths,
        string version)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var remaining = ReadPositionals(args);
        if (MatchesStatus(remaining))
            return await RunStatusAsync(args, paths, version).ConfigureAwait(false);
        if (MatchesCompletionScript(remaining))
            return await RunCompletionScriptAsync(args, version).ConfigureAwait(false);
        var moduleRoot = Environment.GetEnvironmentVariable("RL_MODULES") is { Length: > 0 } configured
            ? Path.GetFullPath(configured)
            : paths.UserModules;
        var bundledRoot = Path.Combine(AppContext.BaseDirectory, "modules");
        var trust = ModuleTrustPolicy.FromEnvironment();
        if (trust.PublicKeyPath is null)
            trust = trust with { PublicKeyPem = OfficialTrust.ModulePublicKeyPem };
        if (trust.RevocationPublicKeyPath is null)
            trust = trust with { RevocationPublicKeyPem = OfficialTrust.RevocationPublicKeyPem };
        if (Environment.GetEnvironmentVariable("RL_MODULE_TRUST_MODE") is null
            && ProductSettingsReadModel.TryReadTrustMode(paths, out var storedTrustMode)
            && storedTrustMode is { Length: > 0 })
        {
            trust = trust with
            {
                Mode = string.Equals(storedTrustMode, "pinned", StringComparison.OrdinalIgnoreCase)
                    ? ModuleTrustMode.Pinned
                    : ModuleTrustMode.Permissive,
            };
        }

        var revocationCache = Path.Combine(paths.Cache, ModuleRevocationFeed.CacheFileName);
        var (revocations, revocationError) = ReadRevocations(trust, revocationCache);
        if (File.Exists(revocationCache) || trust.Mode == ModuleTrustMode.Pinned)
            trust = trust with { RequireRevocation = true };
        if (revocationError is not null)
            Console.Error.WriteLine($"module: revocation: {revocationError}");

        var deployment = new ModuleDeployment(
            moduleRoot,
            trust,
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RL_MODULES"))
                ? [bundledRoot]
                : []);
        if (MatchesModuleInventory(remaining))
        {
            return await RunModuleInventoryAsync(
                args, remaining, deployment, revocations, version).ConfigureAwait(false);
        }

        var services = new ModuleServices();
        var host = new PluginHost(
            new EmptyStore(),
            new AppEvents(),
            new LocalJobs(),
            new SecretServiceVault());
        if (MatchesCacheStatus(remaining))
        {
            host.AddPlugin(
                CompletionCachePlugin.Id,
                new CompletionCachePlugin(new CompletionCache(
                    paths, moduleRoot, bundledRoot, trust, revocationCache)),
                TrustLevel.Trusted);
        }
        else
        {
            host.AddPlugin(
                ModuleManagementPlugin.Id,
                new ModuleManagementPlugin(deployment, services, revocations, readOnly: true),
                TrustLevel.Trusted);
        }
        await host.BuildAsync().ConfigureAwait(false);
        var app = ReCliApplication.Create(host, new ApplicationOptions
        {
            Name = "rl",
            Version = version,
            Parser = CliArguments.ApplicationParser,
        });
        return await app.RunAsync(args).ConfigureAwait(false);
    }

    private static bool MatchesModuleInventory(IReadOnlyList<string> remaining)
    {
        if (HasEarlyHelpOrVersion(remaining))
            return false;
        var positional = Positionals(remaining);
        if (positional.Count < 2 || !string.Equals(positional[0], "module", StringComparison.Ordinal))
            return false;
        return positional[1] switch
        {
            "list" or "audit" => positional.Count == 2,
            "show" => positional.Count == 3,
            _ => false,
        };
    }

    private static async Task<int> RunModuleInventoryAsync(
        string[] args,
        IReadOnlyList<string> remaining,
        ModuleDeployment deployment,
        ModuleRevocationList? revocations,
        string version)
    {
        var positional = Positionals(remaining);
        var details = remaining.Contains("--details", StringComparer.Ordinal);
        var health = remaining.Contains("--health", StringComparer.Ordinal);
        var operation = positional[1] switch
        {
            "list" => "module.list",
            "show" => "module.show",
            _ => "module.audit",
        };
        object input = positional[1] switch
        {
            "list" => new ModuleListInput(details, health),
            "show" => new ModuleShowInput(positional[2]),
            _ => new ModuleAuditInput(),
        };
        var operations = new ModuleManagementOperations(
            deployment, new ModuleServices(), revocations, readOnly: true);
        var result = await operations.ExecuteAsync(
            operation, input, PassiveModuleContext.Instance, CancellationToken.None)
            .ConfigureAwait(false);
        var title = positional[1] switch
        {
            "list" => "List installed launcher modules",
            "show" => "Show one installed module",
            _ => "Verify installed modules against the trust policy",
        };
        var payloadType = positional[1] switch
        {
            "list" => "ModuleListView",
            "show" => "ModuleShowView",
            _ => "ModuleAuditView",
        };
        var machine = args.TakeWhile(arg => arg != "--").Contains("--json", StringComparer.Ordinal);
        var noColor = args.TakeWhile(arg => arg != "--").Contains("--no-color", StringComparer.Ordinal);
        var color = !noColor
            && !Console.IsOutputRedirected
            && Environment.GetEnvironmentVariable("NO_COLOR") is null;
        var width = Console.IsOutputRedirected || Console.IsErrorRedirected
            ? 120
            : Math.Max(40, Console.WindowWidth);
        return await RespectAdapter.RenderPassiveResultAsync(
            result,
            "rl module " + positional[1],
            payloadType,
            title,
            new ApplicationOptions
            {
                Name = "rl",
                Version = version,
                Parser = CliArguments.ApplicationParser,
            },
            machine,
            color,
            width,
            Console.Out,
            CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Minimal passive execution context for read-only inventory operations.</summary>
    private sealed class PassiveModuleContext : IExecutionContext
    {
        internal static readonly PassiveModuleContext Instance = new();

        public PluginId Caller => new("re.modules.management");
        public Microsoft.Extensions.Logging.ILogger Log =>
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        public IJobs Jobs => new LocalJobs();
        public IPrompt Prompt => HeadlessPrompt.Instance;
        public IServiceProvider Services => EmptyServices.Instance;
    }

    private sealed class HeadlessPrompt : IPrompt
    {
        internal static readonly HeadlessPrompt Instance = new();
        public bool IsInteractive => false;
        public Task<bool> ConfirmAsync(
            string question, bool defaultValue = false, CancellationToken ct = default) =>
            Task.FromResult(defaultValue);
        public Task<string?> AskAsync(
            string label, string? defaultValue = null, CancellationToken ct = default) =>
            Task.FromResult(defaultValue);
        public Task<string?> AskSecretAsync(
            string label, string? defaultValue = null, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
        public Task<int?> SelectAsync(
            string label, IReadOnlyList<string> options, CancellationToken ct = default) =>
            Task.FromResult<int?>(null);
        public Task ShowAsync(
            string title, IReadOnlyList<string> lines, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class EmptyServices : IServiceProvider
    {
        internal static readonly EmptyServices Instance = new();
        public object? GetService(Type serviceType) => null;
    }

    /// <summary>Status reads one host-owned snapshot under the catalog store. It never opens
    /// product.db, starts jobs or vault services, composes modules or invokes a provider: a missing
    /// or expired snapshot renders explicit unknown/stale information from this file alone.</summary>
    private static async Task<int> RunStatusAsync(string[] args, ProductPaths paths, string version)
    {
        PlatformStatusSnapshot? snapshot = null;
        string? readError = null;
        if (PlatformStatusReadModelStore.ForPaths(paths)
            .TryRead(out var loaded, out var error))
        {
            snapshot = loaded;
        }
        else
        {
            readError = error;
        }

        var source = PlatformStatusReadModelSource.Create(
            snapshot, readError, DateTimeOffset.UtcNow);
        var host = new PluginHost(
            new EmptyStore(),
            new AppEvents(),
            new LocalJobs(),
            new SecretServiceVault());
        host.AddPlugin(
            PlatformStatusReadModelPlugin.Id,
            new PlatformStatusReadModelPlugin(source),
            TrustLevel.Signed);
        await host.BuildAsync().ConfigureAwait(false);
        var app = ReCliApplication.Create(host, new ApplicationOptions
        {
            Name = "rl",
            Version = version,
            Parser = CliArguments.ApplicationParser,
        });
        return await app.RunAsync(args).ConfigureAwait(false);
    }

    /// <summary>Shell completion scripts contain no catalog names: the active command renders them
    /// from the program name alone. An empty application with the same name and parser serves the
    /// script subcommands without opening the product store or composing installed modules.</summary>
    private static async Task<int> RunCompletionScriptAsync(string[] args, string version)
    {
        var app = new CommandLineApplication(new CommandRegistry(), new ApplicationOptions
        {
            Name = "rl",
            Version = version,
            Parser = CliArguments.ApplicationParser,
        }).AddCompletion();
        return await app.RunAsync(args).ConfigureAwait(false);
    }

    private static string[] ReadPositionals(string[] args)
    {
        var tokens = CliArguments.Scan(args).Remaining.Select(token => token.Text).ToArray();
        return tokens;
    }

    private static (ModuleRevocationList? List, string? Error) ReadRevocations(
        ModuleTrustPolicy trust,
        string revocationCache)
    {
        if (!File.Exists(revocationCache))
            return (null, null);

        ModuleTrustKeySet keys;
        string? keyError;
        if (trust.HasSeparateRevocationAnchor)
            keys = ModuleTrustVerifier.LoadRevocationKeys(trust, out keyError);
        else
            keys = ModuleTrustVerifier.LoadPolicyKeys(trust, out keyError);
        using (keys)
        {
            var list = ModuleRevocationList.LoadWithKeys(
                revocationCache,
                keys.Keys,
                keys.Error ?? keyError,
                TimeSpan.FromDays(trust.OfflineGraceDays),
                DateTimeOffset.UtcNow,
                out var error);
            return (list, error);
        }
    }

    /// <summary>An empty store for pure command-surface plugins. A passive management command
    /// never reaches durable state; any accidental access returns a miss instead of opening
    /// product.db.</summary>
    private sealed class EmptyStore : IStore
    {
        public Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class => Task.FromResult<T?>(null);

        public Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default)
            where T : class => Task.CompletedTask;

        public Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class => Task.FromResult(false);

        public async IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
            [EnumeratorCancellation] CancellationToken ct = default)
            where T : class
        {
            await Task.CompletedTask.ConfigureAwait(false);
            yield break;
        }
    }
}
