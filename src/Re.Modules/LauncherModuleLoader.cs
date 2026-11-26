using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using Re.Abi;
using Re.Application.Doctor;
using Re.Application.Operations;
using Re.Product;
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

    /// <summary>Module-owned doctor probes.</summary>
    public List<IDoctorProbe> DoctorProbes { get; } = [];

    /// <summary>Daemon operation kinds claimed by modules.</summary>
    public Dictionary<string, Func<DaemonRequest, CancellationToken, Task<SubmitResolution>>> DaemonHandlers
        { get; } = new(StringComparer.Ordinal);

    /// <summary>Ecosystem readiness reports contributed by modules, in load order.</summary>
    public List<IEcosystemReadiness> Readiness { get; } = [];

    /// <summary>Game snapshots contributed by modules, in load order.</summary>
    public List<ILauncherGame> LauncherGames { get; } = [];

    /// <summary>Human-readable load failures, surfaced as startup diagnostics.</summary>
    public List<string> Errors { get; } = [];
}

/// <summary>Loads trusted startup modules from a directory of manifests. The platform has no
/// compile-time reference to a module assembly; a module owns its commands, ecosystem plugin and
/// product services.</summary>
public static class LauncherModuleLoader
{
    private const string ManifestName = "module.json";

    /// <summary>The one manifest schema this host understands.</summary>
    private const int ManifestSchemaVersion = 1;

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
        "Re.Platform.Local",
        "Re.Product",
        "Re.Vocab.Core",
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
        ModuleTrustPolicy? trustPolicy = null)
    {
        var result = new LauncherModuleSet();
        if (!Directory.Exists(root))
            return result;

        var manifests = new List<ModuleManifest>();
        foreach (var directory in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
            var manifestPath = Path.Combine(directory, ManifestName);
            if (!File.Exists(manifestPath))
                continue;

            try
            {
                var manifest = JsonSerializer.Deserialize<ModuleManifest>(
                    File.ReadAllText(manifestPath),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (manifest is null
                    || string.IsNullOrWhiteSpace(manifest.Id)
                    || string.IsNullOrWhiteSpace(manifest.Assembly)
                    || string.IsNullOrWhiteSpace(manifest.Entry))
                {
                    result.Errors.Add($"Module manifest '{manifestPath}' is incomplete.");
                    continue;
                }

                if (manifest.SchemaVersion != ManifestSchemaVersion)
                {
                    result.Errors.Add(
                        $"Module '{manifest.Id}' declares manifest schema {manifest.SchemaVersion}; "
                        + $"this host understands schema {ManifestSchemaVersion}.");
                    continue;
                }

                if (manifest.MinHostApi > ModuleContract.Version)
                {
                    result.Errors.Add(
                        $"Module '{manifest.Id}' requires host API {manifest.MinHostApi}; "
                        + $"this host provides API {ModuleContract.Version}.");
                    continue;
                }

                manifests.Add(manifest with { Directory = directory });
            }
            catch (Exception exception) when (exception is IOException or JsonException)
            {
                result.Errors.Add($"Module manifest '{manifestPath}' could not be read: {exception.Message}");
            }
        }

        if (manifests.Count == 0)
            return result;

        var policy = trustPolicy ?? ModuleTrustPolicy.Permissive;
        if (!string.IsNullOrWhiteSpace(policy.ConfigurationError))
            result.Errors.Add(policy.ConfigurationError);

        ECDsa? trustKey = null;
        string? trustKeyError = null;
        if (!string.IsNullOrWhiteSpace(policy.PublicKeyPath))
        {
            if (!ModuleTrustVerifier.TryLoadPublicKey(
                    policy.PublicKeyPath,
                    out trustKey,
                    out trustKeyError))
            {
                result.Errors.Add(trustKeyError!);
            }
        }
        else
        {
            trustKeyError = "no module trust public key is configured (RL_MODULE_TRUST_KEY).";
            if (policy.Mode == ModuleTrustMode.Pinned)
                result.Errors.Add("Module trust is pinned but RL_MODULE_TRUST_KEY is not set.");
        }

        using var trustKeyLifetime = trustKey;
        if (policy.Mode == ModuleTrustMode.Pinned && trustKey is null)
            return result;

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

        var ordered = Order(unique, result.Errors);
        var seenPluginIds = new HashSet<PluginId>();
        var seenProbeIds = new HashSet<string>(StringComparer.Ordinal);
        var seenReadinessIds = new HashSet<string>(StringComparer.Ordinal);
        var seenGameIds = new HashSet<string>(StringComparer.Ordinal);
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

                var trustError = VerifyTrust(manifest, path, policy, trustKey, trustKeyError);
                if (trustError is not null)
                {
                    result.Errors.Add(trustError);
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
                module.Register(builder);
                result.Modules.Add(
                    new LoadedModule(module, builder.Plugins)
                    {
                        Permissions = manifest.Permissions?.ToArray() ?? [],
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
                    result.Plugins.Add((pluginId, plugin));
                }
                result.Groups.AddRange(module.Groups);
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

    /// <summary>Applies the trust policy to one manifest before its assembly is loaded. A missing
    /// signature is fine only in permissive mode; a present digest or signature is always verified,
    /// so a tampered claim fails closed.</summary>
    private static string? VerifyTrust(
        ModuleManifest manifest,
        string assemblyPath,
        ModuleTrustPolicy policy,
        ECDsa? key,
        string? keyError)
    {
        var digest = manifest.Sha256?.Trim();
        var signature = manifest.Signature?.Trim();
        var hasDigest = !string.IsNullOrEmpty(digest);
        var hasSignature = !string.IsNullOrEmpty(signature);

        if (policy.Mode == ModuleTrustMode.Pinned && (!hasDigest || !hasSignature))
            return $"Module '{manifest.Id}' is not signed; pinned trust requires sha256 and signature.";

        if (hasSignature && !hasDigest)
            return $"Module '{manifest.Id}' carries a signature but no sha256 digest.";

        if (hasSignature)
        {
            if (!string.Equals(
                    manifest.SignatureAlgorithm,
                    ModuleTrustVerifier.SignatureAlgorithm,
                    StringComparison.OrdinalIgnoreCase))
            {
                return $"Module '{manifest.Id}' declares signature algorithm "
                    + $"'{manifest.SignatureAlgorithm}'; this host speaks "
                    + $"'{ModuleTrustVerifier.SignatureAlgorithm}'.";
            }

            if (key is null)
            {
                return $"Module '{manifest.Id}' is signed but its signature cannot be verified: "
                    + (keyError ?? "no module trust public key is configured.");
            }

            var payload = new ModuleSignaturePayload(
                manifest.Id,
                manifest.Version,
                digest!,
                manifest.MinHostApi,
                manifest.Permissions ?? []);
            var signatureError = ModuleTrustVerifier.VerifySignature(key, payload, signature);
            if (signatureError is not null)
                return $"Module '{manifest.Id}' signature is invalid: {signatureError}";
        }

        if (hasDigest)
        {
            var digestError = ModuleTrustVerifier.VerifyDigest(assemblyPath, digest);
            if (digestError is not null)
                return $"Module '{manifest.Id}' {digestError}";
        }

        return null;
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
    /// order among independent modules.</summary>
    private static List<ModuleManifest> Order(
        IReadOnlyList<ModuleManifest> manifests,
        List<string> errors)
    {
        var byId = manifests.ToDictionary(manifest => manifest.Id, StringComparer.Ordinal);
        var ordered = new List<ModuleManifest>(manifests.Count);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);

        void Visit(ModuleManifest manifest)
        {
            if (visited.Contains(manifest.Id))
                return;
            if (!visiting.Add(manifest.Id))
            {
                errors.Add($"Module dependency cycle reaches '{manifest.Id}'.");
                return;
            }

            foreach (var dependency in manifest.After ?? [])
            {
                if (!byId.TryGetValue(dependency, out var before))
                {
                    errors.Add(
                        $"Module '{manifest.Id}' requires '{dependency}', which is not installed.");
                    continue;
                }
                Visit(before);
            }

            visiting.Remove(manifest.Id);
            visited.Add(manifest.Id);
            ordered.Add(manifest);
        }

        foreach (var manifest in manifests)
            Visit(manifest);

        return ordered;
    }

    private sealed record ModuleManifest
    {
        public string Id { get; init; } = string.Empty;

        public string Assembly { get; init; } = string.Empty;

        public string Entry { get; init; } = string.Empty;

        public IReadOnlyList<string>? After { get; init; }

        public int SchemaVersion { get; init; } = 1;

        public string Version { get; init; } = "0.0.0";

        public int MinHostApi { get; init; } = 1;

        public IReadOnlyList<string>? Permissions { get; init; }

        public string? Sha256 { get; init; }

        public string? Signature { get; init; }

        public string SignatureAlgorithm { get; init; } = ModuleTrustVerifier.SignatureAlgorithm;

        public string Directory { get; init; } = string.Empty;
    }

    private sealed class ModuleBuilder(ModuleServices services) : IModuleBuilder
    {
        public ModuleServices Services { get; } = services;

        public List<(PluginId Id, IPlugin Plugin)> Plugins { get; } = [];

        public List<IDoctorProbe> DoctorProbes { get; } = [];

        public List<IEcosystemReadiness> Readiness { get; } = [];

        public List<ILauncherGame> LauncherGames { get; } = [];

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
                || name.StartsWith("Microsoft.", StringComparison.Ordinal))
            {
                // Defer to the default context: this is what preserves type identity between the
                // host's interfaces and a module's implementations.
                return null;
            }

            foreach (var resolver in _resolvers)
            {
                var path = resolver.ResolveAssemblyToPath(assemblyName);
                if (path is not null && File.Exists(path))
                    return LoadFromAssemblyPath(path);
            }

            return null;
        }
    }
}
