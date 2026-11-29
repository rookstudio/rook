using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using Re.Abi;
using Re.Accounts;
using Re.Application.Doctor;
using Re.Application.Operations;
using Re.Product;
using Re.Product.Sharing;
using Re.Module.Sdk;
using Re.Modules;

namespace Re.Modules;

/// <summary>One module after registration, with the plugin identities it contributed.</summary>
public sealed record LoadedModule(
    ILauncherModule Module,
    IReadOnlyList<(PluginId Id, IPlugin Plugin)> Plugins)
{
    /// <summary>The permissions the manifest declared, preserved for consumers that gate actions
    /// on them. The loader does not interpret the names; trust is still assigned, not claimed.</summary>
    public IReadOnlyList<string> Permissions { get; init; } = [];

    /// <summary>The descriptive capability names the manifest declared. Not a permission grant and
    /// not enforced by the host.</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>What the loader actually verified before executing the module.</summary>
    public ModuleVerification Verification { get; init; } = ModuleVerification.Unsigned;
}

/// <summary>Everything a startup module scan produced. Errors are values, never a reason to keep the
/// platform from starting: a broken game module leaves the core usable.</summary>
public sealed class LauncherModuleSet
{
    /// <summary>Modules in their declared dependency order.</summary>
    public List<LoadedModule> Modules { get; } = [];

    /// <summary>Every plugin contributed by a module, in load order.</summary>
    public List<(PluginId Id, IPlugin Plugin)> Plugins { get; } = [];

    /// <summary>Module-owned help groups.</summary>
    public List<ModuleCommandGroup> Groups { get; } = [];

    /// <summary>Root command names contributed by game modules, for the launcher's home page.</summary>
    public HashSet<string> GameCommandRoots { get; } = new(StringComparer.Ordinal);

    /// <summary>Module-owned doctor probes.</summary>
    public List<IDoctorProbe> DoctorProbes { get; } = [];

    /// <summary>Daemon operation kinds claimed by modules.</summary>
    public Dictionary<string, Func<DaemonRequest, CancellationToken, Task<SubmitResolution>>> DaemonHandlers
        { get; } = new(StringComparer.Ordinal);

    /// <summary>Ecosystem readiness reports contributed by modules, in load order.</summary>
    public List<IEcosystemReadiness> Readiness { get; } = [];

    /// <summary>Game snapshots contributed by modules, in load order.</summary>
    public List<ILauncherGame> LauncherGames { get; } = [];

    /// <summary>Account providers contributed by modules, in load order. The composition applies
    /// them to the seeded registry after the load succeeds; validation loads never mutate it.</summary>
    public List<IAccountProvider> AccountProviders { get; } = [];

    /// <summary>Shared-profile adapters contributed by modules, in load order. The composition
    /// applies them to the seeded registry after the load succeeds.</summary>
    public List<IShareGame> ShareGames { get; } = [];

    /// <summary>Human-readable load failures, surfaced as startup diagnostics.</summary>
    public List<string> Errors { get; } = [];

    private readonly Dictionary<PluginId, ModuleVerification> _pluginVerification = new();

    /// <summary>The trust evidence the loader established for the module that contributed
    /// <paramref name="pluginId"/>. A plugin the loader did not record reads as unsigned.</summary>
    public ModuleVerification VerificationOf(PluginId pluginId) =>
        _pluginVerification.TryGetValue(pluginId, out var verification)
            ? verification
            : ModuleVerification.Unsigned;

    /// <summary>Maps a contributed plugin to the trust tier the composition should claim:
    /// <see cref="TrustLevel.Signed"/> only when the module's signature actually verified,
    /// otherwise <see cref="TrustLevel.Unsigned"/>. Digest-only is not a publisher identity.</summary>
    public TrustLevel TrustLevelOf(PluginId pluginId) =>
        VerificationOf(pluginId) is ModuleVerification.Signed or ModuleVerification.SignedEntryOnly
            ? TrustLevel.Signed
            : TrustLevel.Unsigned;

    internal void RecordPluginVerification(PluginId pluginId, ModuleVerification verification) =>
        _pluginVerification.TryAdd(pluginId, verification);
}

/// <summary>Loads trusted startup modules from a directory of manifests. The platform has no
/// compile-time reference to a module assembly; a module owns its commands, ecosystem plugin and
/// product services.</summary>
public static class LauncherModuleLoader
{
    /// <summary>The platform assemblies a module must share with the host. Loading a second copy
    /// would make <see cref="IPlugin"/> a different runtime type and silently break registration.</summary>
    private static readonly HashSet<string> SharedAssemblies = new(StringComparer.Ordinal)
    {
        "Re.Abi",
        "Re.Accounts",
        "Re.Application",
        "Re.Cli",
        "Re.Cli.UiKit",
        "Re.Contracts.Commands",
        "Re.Contracts.Games",
        "Re.Host",
        "Re.Kernel",
        "Re.Kernel.Contracts",
        "Re.Modules",
        "Re.Module.Contracts",
        "Re.Module.Sdk",
        "Re.Platform.Local",
        "Re.Product",
        "Re.Vocab.Core",
        "SkiaSharp",
        "Respect.CommandLine",
        "Respect.CommandLine.Abstractions",
        "Respect.CommandLine.Completion",
        "Spectre.Console",
        "Spectre.Console.Ansi",
    };

    /// <summary>Loads every module under <paramref name="root"/>; a missing directory is the
    /// supported platform-only composition. <paramref name="trustPolicy"/> defaults to permissive,
    /// which keeps existing unsigned installations loading unchanged.</summary>
    public static LauncherModuleSet Load(
        string root,
        ModuleServices services,
        ModuleTrustPolicy? trustPolicy = null,
        DateTimeOffset? now = null,
        IReadOnlySet<string>? availableModuleIds = null,
        ModuleRevocationList? revocations = null) =>
        Load([root], services, trustPolicy, now, availableModuleIds, revocations);

    /// <summary>Loads every module under each root in order. Bundled roots belong before the
    /// writable user root; a duplicate id keeps the first manifest and reports the later one.</summary>
    public static LauncherModuleSet Load(
        IReadOnlyList<string> roots,
        ModuleServices services,
        ModuleTrustPolicy? trustPolicy = null,
        DateTimeOffset? now = null,
        IReadOnlySet<string>? availableModuleIds = null,
        ModuleRevocationList? revocations = null)
    {
        if (services.Find<AccountProviderRegistry>() is null)
            services.Provide(new AccountProviderRegistry());
        if (services.Find<ShareGameRegistry>() is null)
            services.Provide(new ShareGameRegistry());

        var result = new LauncherModuleSet();
        var manifests = new List<ModuleManifest>();
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;

            foreach (var directory in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
            {
                var manifestPath = Path.Combine(directory, ModuleManifest.FileName);
                if (!File.Exists(manifestPath))
                    continue;

                if (!ModuleManifestReader.TryRead(directory, out var manifest, out var error))
                {
                    result.Errors.Add(error);
                    continue;
                }

                manifests.Add(manifest);
            }
        }

        if (manifests.Count == 0)
            return result;

        var policy = trustPolicy ?? ModuleTrustPolicy.Permissive;
        if (!string.IsNullOrWhiteSpace(policy.ConfigurationError))
            result.Errors.Add(policy.ConfigurationError);

        ECDsa? trustKey = ModuleTrustVerifier.LoadPolicyKey(policy, out var trustKeyError);
        var keyConfigured = !string.IsNullOrWhiteSpace(policy.PublicKeyPath)
            || !string.IsNullOrWhiteSpace(policy.PublicKeyPem);
        if (trustKeyError is not null && (keyConfigured || policy.Mode == ModuleTrustMode.Pinned))
            result.Errors.Add(trustKeyError);
        if (policy.Mode == ModuleTrustMode.Pinned && !keyConfigured)
            result.Errors.Add("Module trust is pinned but RL_MODULE_TRUST_KEY is not set.");

        using var trustKeyLifetime = trustKey;
        if (policy.Mode == ModuleTrustMode.Pinned && trustKey is null)
            return result;

        if (revocations is not null)
        {
            if (revocations.Stale)
            {
                result.Errors.Add(
                    $"Module revocation list '{revocations.Source}' expired more than "
                    + $"{policy.OfflineGraceDays} days ago; refusing modules until it is refreshed.");
                if (policy.Mode == ModuleTrustMode.Pinned)
                    return result;
            }
        }
        else if (!string.IsNullOrWhiteSpace(policy.RevocationPath))
        {
            revocations = ModuleRevocationList.Load(
                policy.RevocationPath,
                trustKey,
                trustKeyError,
                TimeSpan.FromDays(policy.OfflineGraceDays),
                now ?? DateTimeOffset.UtcNow,
                out var revocationError);
            if (revocationError is not null)
            {
                result.Errors.Add(revocationError);
                if (policy.Mode == ModuleTrustMode.Pinned)
                    return result;
            }
            else if (revocations!.Stale)
            {
                result.Errors.Add(
                    $"Module revocation list '{policy.RevocationPath}' expired more than "
                    + $"{policy.OfflineGraceDays} days ago; refusing modules until it is refreshed.");
                if (policy.Mode == ModuleTrustMode.Pinned)
                    return result;
            }
        }

        var unique = new List<ModuleManifest>(manifests.Count);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var manifest in manifests)
        {
            if (seenIds.Add(manifest.Id))
                unique.Add(manifest);
            else
                result.Errors.Add(
                    $"Module '{manifest.Id}' is installed twice; the first manifest stays.");
        }

        var ordered = Order(unique, result.Errors, availableModuleIds);
        var seenPluginIds = new HashSet<PluginId>();
        var seenProbeIds = new HashSet<string>(StringComparer.Ordinal);
        var seenReadinessIds = new HashSet<string>(StringComparer.Ordinal);
        var seenGameIds = new HashSet<string>(StringComparer.Ordinal);
        var seenAccountProviderIds = new HashSet<string>(StringComparer.Ordinal);
        var seenShareGameIds = new HashSet<string>(StringComparer.Ordinal);
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var manifest in ordered)
        {
            var path = ModuleAssemblyPath(manifest, result.Errors);
            if (path is not null)
                paths[manifest.Id] = path;
        }

        var context = new ModuleLoadContext([.. paths.Values]);

        foreach (var manifest in ordered)
        {
            if (!paths.TryGetValue(manifest.Id, out var path))
                continue;
            try
            {
                if (!File.Exists(path))
                {
                    result.Errors.Add($"Module '{manifest.Id}' assembly '{path}' is missing.");
                    continue;
                }

                var trust = ModuleTrustVerifier.VerifyManifest(
                    manifest.Id,
                    manifest.Version,
                    manifest.Assembly,
                    manifest.Sha256,
                    manifest.Signature,
                    manifest.SignatureAlgorithm,
                    manifest.MinHostApi,
                    manifest.Permissions,
                    manifest.Directory,
                    policy,
                    trustKey,
                    trustKeyError,
                    manifest.SignatureVersion,
                    manifest.Files,
                    revocations);
                if (trust.Error is not null)
                {
                    result.Errors.Add(trust.Error);
                    continue;
                }

                var assembly = context.LoadFromAssemblyPath(path);
                var contract = assembly.GetCustomAttribute<LauncherModuleContractAttribute>();
                if (contract is null || contract.Version != ModuleContract.Version)
                {
                    result.Errors.Add(
                        $"Module '{manifest.Id}' speaks contract "
                        + $"{contract?.Version.ToString() ?? "none"}; this host speaks "
                        + $"{ModuleContract.Version}.");
                    continue;
                }

                if (assembly.GetType(manifest.Entry, throwOnError: false) is not { } entry
                    || !typeof(ILauncherModule).IsAssignableFrom(entry)
                    || Activator.CreateInstance(entry) is not ILauncherModule module)
                {
                    result.Errors.Add(
                        $"Module '{manifest.Id}' entry '{manifest.Entry}' is not a constructible "
                        + $"{nameof(ILauncherModule)}.");
                    continue;
                }

                if (!string.Equals(manifest.Id, module.Id, StringComparison.Ordinal))
                {
                    result.Errors.Add(
                        $"Module '{manifest.Id}' declares identity '{module.Id}'; the manifest and "
                        + "the module must agree.");
                    continue;
                }

                var builder = new ModuleBuilder(services);
                var sharedOptions = services.Find<ModuleOptions>();
                if (sharedOptions is not null)
                    services.ReplaceForHost(sharedOptions.WithSettings(manifest.Settings));
                try
                {
                    module.Register(builder);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    result.Errors.Add(
                        $"Module '{manifest.Id}' registration failed: {exception.Message}");
                    continue;
                }
                finally
                {
                    if (sharedOptions is not null)
                        services.ReplaceForHost(sharedOptions);
                }
                if (manifest.IsGame
                    && builder.Readiness.Count == 0
                    && builder.LauncherGames.Count == 0)
                {
                    result.Errors.Add(
                        $"Game module '{manifest.Id}' declares kind 'game' but contributes no "
                        + "ecosystem readiness or launcher game; the GUI cannot list it. Add "
                        + "AddReadiness(...) or AddLauncherGame(...).");
                }
                result.Modules.Add(
                    new LoadedModule(module, builder.Plugins)
                    {
                        Permissions = manifest.Permissions?.ToArray() ?? [],
                        Capabilities = manifest.Capabilities?.ToArray() ?? [],
                        Verification = trust.Verification,
                    });
                foreach (var (pluginId, plugin) in builder.Plugins)
                {
                    if (!seenPluginIds.Add(pluginId))
                    {
                        result.Errors.Add(
                            $"Plugin '{pluginId.Value}' is declared twice; the later declaration "
                            + "is ignored.");
                        continue;
                    }
                    result.RecordPluginVerification(pluginId, trust.Verification);
                    result.Plugins.Add((pluginId, plugin));
                }
                var commandGroups = module.Groups;
                result.Groups.AddRange(commandGroups);
                if (manifest.IsGame)
                    result.GameCommandRoots.UnionWith(commandGroups.Select(group => group.Name));
                foreach (var probe in builder.DoctorProbes)
                {
                    if (!seenProbeIds.Add(probe.Id))
                    {
                        result.Errors.Add(
                            $"Doctor probe '{probe.Id}' is declared twice; the later declaration "
                            + "is ignored.");
                        continue;
                    }
                    result.DoctorProbes.Add(probe);
                }
                foreach (var readiness in builder.Readiness)
                {
                    if (!seenReadinessIds.Add(readiness.Id))
                    {
                        result.Errors.Add(
                            $"Ecosystem readiness '{readiness.Id}' is declared twice; the later "
                            + "declaration is ignored.");
                        continue;
                    }
                    result.Readiness.Add(readiness);
                }
                foreach (var game in builder.LauncherGames)
                {
                    if (!seenGameIds.Add(game.Id))
                    {
                        result.Errors.Add(
                            $"Launcher game '{game.Id}' is declared twice; the later declaration "
                            + "is ignored.");
                        continue;
                    }
                    result.LauncherGames.Add(game);
                }
                foreach (var provider in builder.AccountProviders)
                {
                    if (string.IsNullOrWhiteSpace(provider.Id))
                    {
                        result.Errors.Add(
                            $"Module '{manifest.Id}' registers an account provider with an empty id.");
                        continue;
                    }
                    if (!seenAccountProviderIds.Add(provider.Id))
                    {
                        result.Errors.Add(
                            $"Account provider '{provider.Id}' is declared twice; the later "
                            + "declaration is ignored.");
                        continue;
                    }
                    result.AccountProviders.Add(provider);
                }
                foreach (var game in builder.ShareGames)
                {
                    if (string.IsNullOrWhiteSpace(game.GameId))
                    {
                        result.Errors.Add(
                            $"Module '{manifest.Id}' registers a share adapter with an empty game id.");
                        continue;
                    }
                    if (!seenShareGameIds.Add(game.GameId))
                    {
                        result.Errors.Add(
                            $"Share adapter for game '{game.GameId}' is declared twice; the later "
                            + "declaration is ignored.");
                        continue;
                    }
                    result.ShareGames.Add(game);
                }
                foreach (var (kind, handler) in builder.DaemonHandlers)
                {
                    if (!result.DaemonHandlers.TryAdd(kind, handler))
                        result.Errors.Add(
                            $"Module '{manifest.Id}' claims daemon kind '{kind}' twice; "
                            + "the first claimant stays.");
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                result.Errors.Add(
                    $"Module '{manifest.Id}' failed to load: "
                    + $"{exception.GetType().Name}: {exception.Message}");
            }
        }

        return result;
    }

    /// <summary>Resolves a manifest assembly inside its own module directory. A manifest is a
    /// trusted startup input, but a path that escapes its directory is a packaging mistake worth
    /// refusing before any code loads.</summary>
    private static string? ModuleAssemblyPath(ModuleManifest manifest, List<string> errors)
    {
        var directory = Path.GetFullPath(manifest.Directory);
        var path = Path.GetFullPath(Path.Combine(directory, manifest.Assembly));
        var prefix = directory.EndsWith(Path.DirectorySeparatorChar)
            ? directory
            : directory + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.Ordinal))
        {
            errors.Add(
                $"Module '{manifest.Id}' assembly '{manifest.Assembly}' escapes its module directory.");
            return null;
        }
        return path;
    }

    /// <summary>Topologically sorts modules by their <c>after</c> declarations, preserving manifest
    /// order among independent modules. A module whose declared dependency is neither installed nor
    /// provided by the caller is reported and skipped, never loaded; dependents of a skipped module
    /// are skipped for the same reason.</summary>
    private static List<ModuleManifest> Order(
        IReadOnlyList<ModuleManifest> manifests,
        List<string> errors,
        IReadOnlySet<string>? availableModuleIds = null)
    {
        var byId = manifests.ToDictionary(manifest => manifest.Id, StringComparer.Ordinal);
        var ordered = new List<ModuleManifest>(manifests.Count);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var skipped = new HashSet<string>(StringComparer.Ordinal);

        bool Visit(ModuleManifest manifest)
        {
            if (visited.Contains(manifest.Id))
                return true;
            if (skipped.Contains(manifest.Id))
                return false;
            if (!visiting.Add(manifest.Id))
            {
                errors.Add($"Module dependency cycle reaches '{manifest.Id}'.");
                return false;
            }

            var loadable = true;
            foreach (var dependency in manifest.After ?? [])
            {
                if (!byId.TryGetValue(dependency, out var before))
                {
                    if (availableModuleIds?.Contains(dependency) == true)
                        continue;
                    errors.Add(
                        $"Module '{manifest.Id}' requires '{dependency}', which is not installed.");
                    loadable = false;
                    break;
                }

                if (!Visit(before))
                {
                    errors.Add(
                        $"Module '{manifest.Id}' requires '{dependency}', which could not be loaded.");
                    loadable = false;
                    break;
                }
            }

            visiting.Remove(manifest.Id);
            if (!loadable)
            {
                skipped.Add(manifest.Id);
                return false;
            }

            visited.Add(manifest.Id);
            ordered.Add(manifest);
            return true;
        }

        foreach (var manifest in manifests)
            Visit(manifest);

        return ordered;
    }


    private sealed class ModuleBuilder(ModuleServices services) : IModuleBuilder
    {
        public ModuleServices Services { get; } = services;

        public List<(PluginId Id, IPlugin Plugin)> Plugins { get; } = [];

        public List<IDoctorProbe> DoctorProbes { get; } = [];

        public List<IEcosystemReadiness> Readiness { get; } = [];

        public List<ILauncherGame> LauncherGames { get; } = [];

        public List<IAccountProvider> AccountProviders { get; } = [];

        public List<IShareGame> ShareGames { get; } = [];

        public Dictionary<string, Func<DaemonRequest, CancellationToken, Task<SubmitResolution>>>
            DaemonHandlers { get; } = new(StringComparer.Ordinal);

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
            if (!DaemonHandlers.TryAdd(kind, handler))
                throw new InvalidOperationException(
                    $"Daemon operation kind '{kind}' is already claimed in this module.");
        }
    }

    /// <summary>One load context for every module: modules share their own dependencies (for example
    /// an account bridge used by two games) while platform assemblies stay the host's single copy.</summary>
    private sealed class ModuleLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver[] _resolvers;
        private readonly Dictionary<string, Assembly> _loadedModules = new(StringComparer.Ordinal);

        public ModuleLoadContext(IReadOnlyList<string> modulePaths)
            : base("rl.modules", isCollectible: false)
        {
            _resolvers = modulePaths
                .Where(path => File.Exists(path))
                .Select(path => new AssemblyDependencyResolver(Path.GetFullPath(path)))
                .ToArray();
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var name = assemblyName.Name;
            if (name is null)
                return null;

            if (SharedAssemblies.Contains(name)
                || name.StartsWith("System.", StringComparison.Ordinal)
                || name.StartsWith("Microsoft.", StringComparison.Ordinal)
                || name.StartsWith("SQLitePCLRaw.", StringComparison.Ordinal))
            {
                // Defer to the default context: this is what preserves type identity between the
                // host's interfaces and a module's implementations.
                return null;
            }

            // Two module folders may both carry Re.Steam (or another game library). Sharing the
            // first loaded copy is what keeps one runtime type identity; loading the second path
            // would put two assemblies with the same name into this context.
            if (_loadedModules.TryGetValue(name, out var loaded))
                return loaded;

            foreach (var resolver in _resolvers)
            {
                var path = resolver.ResolveAssemblyToPath(assemblyName);
                if (path is not null && File.Exists(path))
                {
                    var assembly = LoadFromAssemblyPath(path);
                    _loadedModules[name] = assembly;
                    return assembly;
                }
            }

            return null;
        }
    }
}
