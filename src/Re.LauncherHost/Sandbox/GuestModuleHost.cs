using System.Collections.Immutable;
using Re.Abi;
using Re.Accounts;
using Re.Application.Launching;
using Re.Application.Reconciliation;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform;
using Re.Product;
using Re.Platform.Local;
using Re.Platform.Local.Sandbox;
using Re.Kernel;
using Re.Sandbox.Guest;

namespace Re.LauncherHost;

/// <summary>Host-owned guest module cataloger and launcher-lifecycle bridge. It applies the
/// composition's host-owned placement policy to the loader's verified admission role, runs guest
/// registration synchronously during generation loading, resolves host-owned grant paths and
/// produces the host shim module.</summary>
internal sealed class GuestModuleHost : IModuleGuestHost
{
    private readonly ISandboxModuleDispatcher _dispatcher;
    private readonly ModuleServices _services;
    private readonly ProductPaths _paths;
    private readonly IPrompt? _prompt;
    private readonly IGuestGrantConsent _grantConsent;
    private readonly ModulePlacementPolicy _placementPolicy;
    private readonly IPlatformEnvironment _environment;
    private readonly IPlatformPaths _platformPaths;
    private readonly IHostInfo _hostInfo;
    private readonly IReadOnlyDictionary<string, string> _configuration;
    private readonly bool _machineReadable;
    private readonly bool _promptBridge;
    private readonly bool _isDaemon;
    private readonly IModuleUnsandboxedGrantStore? _unsandboxedGrants;
    private readonly string _profileScope;
    private readonly TimeProvider _time;
    private readonly Func<bool> _guestAvailable;

    internal GuestModuleHost(
        ISandboxModuleDispatcher dispatcher,
        ModuleServices services,
        ProductPaths paths,
        IPrompt? prompt = null,
        IGuestGrantConsent? grantConsent = null,
        ModulePlacementPolicy placementPolicy = ModulePlacementPolicy.OfficialGuest,
        IModuleUnsandboxedGrantStore? unsandboxedGrants = null,
        string? profileScope = null,
        TimeProvider? time = null,
        Func<bool>? guestAvailable = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _prompt = prompt;
        _grantConsent = grantConsent ?? new PromptSandboxGrantConsent(paths, prompt);
        _placementPolicy = placementPolicy;
        _unsandboxedGrants = unsandboxedGrants;
        _profileScope = string.IsNullOrWhiteSpace(profileScope)
            ? ModuleUnsandboxedGrantIdentity.ScopeFor(paths)
            : profileScope;
        _time = time ?? TimeProvider.System;
        _guestAvailable = guestAvailable
            ?? (() => ModuleGuestPlacementCapability.IsGuestRuntimeAvailable);
        _environment = services.Find<IPlatformEnvironment>() ?? new SystemPlatformEnvironment();
        _platformPaths = services.Find<IPlatformPaths>() ?? SystemPlatformPaths.FromEnvironment();
        _hostInfo = services.Find<IHostInfo>()
            ?? throw new InvalidOperationException(
                "The guest module host requires the host identity service.");
        var options = services.Find<ModuleOptions>()
            ?? new ModuleOptions(false, null, new Dictionary<string, string>(StringComparer.Ordinal));
        _configuration = options.Configuration;
        _machineReadable = options.MachineReadable;
        _promptBridge = options.PromptBridge;
        _isDaemon = options.IsDaemon;
    }

    public ModulePlacementDecision DecidePlacement(
        ModuleManifest manifest,
        ModulePlacementRole role,
        string snapshotDirectory) =>
        DecidePlacement(manifest, role, snapshotDirectory, developmentAuthorityFree: false);

    public ModulePlacementDecision DecidePlacement(
        ModuleManifest manifest,
        ModulePlacementRole role,
        string snapshotDirectory,
        bool developmentAuthorityFree) =>
        DecidePlacement(
            manifest,
            role,
            snapshotDirectory,
            new ModuleTrustCheck(null, ModuleVerification.Unsigned),
            developmentAuthorityFree);

    public ModulePlacementDecision DecidePlacement(
        ModuleManifest manifest,
        ModulePlacementRole role,
        string snapshotDirectory,
        ModuleTrustCheck trust,
        bool developmentAuthorityFree)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(snapshotDirectory);
        ArgumentNullException.ThrowIfNull(trust);
        var hasGrants = File.Exists(
            Path.Combine(snapshotDirectory, ModuleSandboxGrantsFile.FileName));
        var grantId = role is not (ModulePlacementRole.HostRelease or ModulePlacementRole.Bundled)
            && _placementPolicy is not (ModulePlacementPolicy.ForceGuest
                or ModulePlacementPolicy.InProcess)
            && _unsandboxedGrants is not null
            ? FindMatchingGrant(manifest, snapshotDirectory, trust, includeTrust: true)
            : null;
        return ModulePlacementRules.Decide(
            _placementPolicy,
            role,
            hasGrants,
            manifest.Id,
            hasValidUnsandboxedGrant: grantId is not null,
            grantId: grantId,
            developmentAuthorityFree: developmentAuthorityFree,
            guestAvailable: _guestAvailable());
    }

    public bool AdmitsExternalInProcessModule(ModuleManifest manifest, string directory)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(directory);
        if (_placementPolicy == ModulePlacementPolicy.ForceGuest)
            return false;
        var hasGrants = File.Exists(
            Path.Combine(directory, ModuleSandboxGrantsFile.FileName));
        var decision = ModulePlacementRules.Decide(
            _placementPolicy,
            ModulePlacementRole.PublisherRegistry,
            hasGrants,
            manifest.Id,
            hasValidUnsandboxedGrant: false,
            guestAvailable: _guestAvailable());
        return decision.Kind == ModulePlacementDecisionKind.InProcess;
    }

    public bool AllowsHostComponents(
        ModuleManifest manifest,
        ModulePlacementRole role,
        string snapshotDirectory,
        bool placementGrantAuthorized,
        bool developmentAuthorityFree,
        bool guestPlacement)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(snapshotDirectory);
        if (_placementPolicy == ModulePlacementPolicy.ForceGuest)
        {
            return role is ModulePlacementRole.HostRelease or ModulePlacementRole.Bundled;
        }
        return role is ModulePlacementRole.HostRelease
                or ModulePlacementRole.Bundled
                or ModulePlacementRole.OfficialAddon
            || placementGrantAuthorized
            || _placementPolicy == ModulePlacementPolicy.InProcess
            || !guestPlacement;
    }

    public bool AllowsGrantCandidate(ModuleManifest manifest, string directory)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(directory);
        if (_placementPolicy is ModulePlacementPolicy.ForceGuest
                or ModulePlacementPolicy.InProcess
            || _unsandboxedGrants is null)
        {
            return false;
        }
        return FindMatchingGrant(
            manifest,
            directory,
            new ModuleTrustCheck(null, ModuleVerification.Unsigned),
            includeTrust: false) is not null;
    }

    private string? FindMatchingGrant(
        ModuleManifest manifest,
        string directory,
        ModuleTrustCheck trust,
        bool includeTrust)
    {
        if (_unsandboxedGrants is null
            || !ModuleUnsandboxedGrantIdentity.TryCreate(
                manifest,
                directory,
                trust,
                out var identity,
                out _)
            || identity is null)
        {
            return null;
        }
        var scoped = identity with { ProfileScope = _profileScope };
        var read = _unsandboxedGrants
            .ReadAsync(_profileScope, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        if (read.Error is not null || read.Record is null)
            return null;
        return read.Record
            .FindActive(scoped, _time.GetUtcNow(), includeTrust)
            ?.GrantId;
    }

    public ILauncherModule CreateGuestModule(
        ModuleManifest manifest,
        string snapshotDirectory,
        string snapshotAssemblyPath,
        ModuleTrustCheck trust,
        string generationId,
        IReadOnlyList<IStoreIntegration> stores)
    {
        var session = CreateSession(
            manifest,
            snapshotDirectory,
            snapshotAssemblyPath,
            trust,
            generationId,
            stores);
        GuestRegistrationResult registration;
        try
        {
            registration = Task.Run(() => session.RegisterAsync(CancellationToken.None))
                .GetAwaiter()
                .GetResult();
        }
        catch (GuestModuleFailure exception)
        {
            throw new InvalidOperationException(
                $"{exception.Code}: {exception.Message}", exception);
        }
        catch (OperationCanceledException exception)
        {
            throw new InvalidOperationException("Guest module registration was cancelled.", exception);
        }
        return new GuestModuleShim(manifest, session, registration);
    }

    private GuestModuleSession CreateSession(
        ModuleManifest manifest,
        string snapshotDirectory,
        string snapshotAssemblyPath,
        ModuleTrustCheck trust,
        string generationId,
        IReadOnlyList<IStoreIntegration> stores)
    {
        var moduleDirectory = Path.GetFullPath(snapshotDirectory);
        if (!string.Equals(
                Path.GetFullPath(snapshotAssemblyPath),
                Path.GetFullPath(Path.Combine(moduleDirectory, manifest.Assembly)),
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "The guest module assembly path is outside its verified snapshot.");
        }
        if (!ModuleSandboxGrantsReader.TryRead(moduleDirectory, out var grants, out var grantsError))
            throw new InvalidOperationException(
                $"sandbox grants could not be read: {grantsError}");
        grants ??= ModuleSandboxGrants.Empty;

        var declaredSettings = (manifest.Settings ?? [])
            .Where(setting => !string.IsNullOrWhiteSpace(setting))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var declaredSet = declaredSettings.ToHashSet(StringComparer.Ordinal);
        var configuration = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var setting in declaredSettings)
        {
            if (GuestHttpCredentialBindings.IsSecretSettingName(setting))
                continue;
            if (_configuration.TryGetValue(setting, out var value)
                && !string.IsNullOrWhiteSpace(value))
            {
                configuration[setting] = value.Trim();
            }
        }

        var httpCredentials = GuestHttpCredentialBindings.Resolve(grants, declaredSet, _configuration);
        var launchCredentials = GuestLaunchCredentialBindings.Resolve(
            grants,
            declaredSet,
            _configuration);

        // A writable game install cannot also be nested under a read-only library mount.
        // Project only its manifest data; the exact directory still goes through root consent.
        var installs = new List<StoreApp>();
        foreach (var binding in grants.Launchables)
        {
            if (binding.GameRoot is not { } name || binding.Store is not { } kind
                || binding.AppId is not { } id) continue;
            var key = kind.Replace('-', '_').ToUpperInvariant() + "_ROOT";
            if (configuration.ContainsKey("RL_" + key) || configuration.ContainsKey("RELIB_" + key))
                continue;
            var store = stores.FirstOrDefault(candidate => candidate.Kind == kind);
            if (store?.FindApp(id) is not { Installed: true, InstallDirectory: { } path } app
                || app.Kind != kind || app.Id != id
                || !GuestSandboxRules.TryResolveNoSymlink(path, out var full) || !Directory.Exists(full)
                || !store.LibraryContentRoots.Any(root => full.StartsWith(
                    Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
                continue;
            var setting = "RL_" + name.Replace('-', '_').ToUpperInvariant();
            if (!declaredSet.Contains(setting) || configuration.TryGetValue(setting, out var existing) && existing != full)
                continue;
            configuration[setting] = full;
            if (!installs.Any(candidate => candidate.Kind == kind && candidate.Id == id))
                installs.Add(app with { InstallDirectory = full });
        }

        var resolvedRoots = new Dictionary<string, string>(StringComparer.Ordinal);
        var resolvedAdditionalRoots = new Dictionary<string, IReadOnlyList<string>>(
            StringComparer.Ordinal);
        foreach (var grant in grants.Roots)
        {
            if (!string.Equals(grant.Access, "read", StringComparison.Ordinal)
                && !string.Equals(grant.Access, "write", StringComparison.Ordinal))
            {
                continue;
            }
            var resolved = ResolveRoot(grant.Name, declaredSet, configuration);
            if (grant is { Name: "system-jvms", Role: "runtime", Access: "read" }
                && OperatingSystem.IsLinux() && Directory.Exists("/usr/lib/jvm"))
                resolved = "/usr/lib/jvm";
            if (resolved is null && grant.Access == "read" && grant.Role == "library"
                && grant.Name.EndsWith("-root", StringComparison.Ordinal))
            {
                var kind = grant.Name[..^5];
                var key = kind.Replace('-', '_').ToUpperInvariant() + "_ROOT";
                var setting = "RL_" + key;
                if (!installs.Any(app => app.Kind == kind)
                    && declaredSet.Contains(setting) && !configuration.ContainsKey("RELIB_" + key)
                    && stores.FirstOrDefault(store => store.Kind == kind)?.LibraryContentRoots is { Count: > 0 } roots)
                {
                    // Same exact paths enter the grant fingerprint, worker and game settings.
                    // Never infer a write grant or expose the client's parent directory.
                    resolved = roots[0];
                    configuration[setting] = resolved;
                    if (roots.Count > 1)
                        resolvedAdditionalRoots[grant.Name] = roots.Skip(1).ToArray();
                }
            }
            if (resolved is null)
                continue;
            // A fresh profile can admit a game before the first kernel session creates its
            // own directories. Never create an external store or a user-supplied game path.
            if (grant.Access == "write" && grant.Name is "kernel-store" or "kernel-world" or "kernel-stage"
                && Path.GetDirectoryName(resolved) == _paths.KernelWorkspace
                && !Directory.Exists(resolved) && GuestSandboxRules.TryResolveNoSymlink(resolved))
                Directory.CreateDirectory(resolved);
            resolvedRoots[grant.Name] = resolved;
            if (string.Equals(grant.Name, "kernel-store", StringComparison.Ordinal)
                && _services.Find<KernelWorkspace>() is { } workspace)
            {
                var additional = ResolveAdditionalStoreRoots(resolved, workspace);
                if (additional.Count > 0)
                    resolvedAdditionalRoots[grant.Name] = additional;
            }
        }

        var stateRoot = Path.GetFullPath(
            Path.Combine(_paths.Data, "module-state", manifest.Id));
        var cacheRoot = Path.GetFullPath(
            Path.Combine(_paths.Cache, "module-cache", manifest.Id));
        Directory.CreateDirectory(stateRoot);
        Directory.CreateDirectory(cacheRoot);

        var resolvedWritableRoots = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var grant in grants.State)
            resolvedWritableRoots[grant.Name] = stateRoot;
        foreach (var grant in grants.Cache)
            resolvedWritableRoots[grant.Name] = cacheRoot;

        _grantConsent.EnsureApproved(
            manifest,
            moduleDirectory,
            grants,
            resolvedRoots,
            resolvedWritableRoots,
            resolvedAdditionalRoots);

        var launch = new SandboxGuestModule(
            manifest.Id,
            moduleDirectory,
            manifest.Assembly,
            manifest.Entry,
            grants,
            resolvedRoots,
            resolvedWritableRoots,
            ImmutableArray.Create(stateRoot, cacheRoot))
        {
            ResolvedAdditionalRoots = resolvedAdditionalRoots,
        };

        var specialFolders = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var folder in Enum.GetValues<Environment.SpecialFolder>())
        {
            var value = _environment.GetFolderPath(folder);
            if (IsSafeAbsolutePath(value))
                specialFolders[folder.ToString()] = Path.GetFullPath(value);
        }

        var environmentVariables = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in configuration)
        {
            if (GuestEnvironmentRules.IsValidKey(pair.Key))
                environmentVariables[pair.Key] = pair.Value;
        }

        var bootstrap = new GuestBootstrapConfig
        {
            ModuleId = manifest.Id,
            ModulePath = moduleDirectory,
            Assembly = manifest.Assembly,
            Entry = manifest.Entry,
            StateRoot = stateRoot,
            CacheRoot = cacheRoot,
            ModuleOptions = new GuestModuleOptionsSnapshot
            {
                MachineReadable = _machineReadable,
                PromptBridge = _promptBridge,
                IsDaemon = _isDaemon,
                Configuration = configuration,
                DeclaredSettings = declaredSettings,
            },
            Platform = new GuestPlatformSnapshot
            {
                IsWindows = _environment.IsWindows,
                IsLinux = _environment.IsLinux,
                SpecialFolders = specialFolders,
                EnvironmentVariables = environmentVariables,
                UserName = _environment.UserName ?? string.Empty,
            },
            Paths = new GuestPathsSnapshot
            {
                Home = RequireAbsolutePath(_platformPaths.Home, "platform path home"),
                DataHome = RequireAbsolutePath(_platformPaths.DataHome, "platform path data"),
                ConfigHome = RequireAbsolutePath(_platformPaths.ConfigHome, "platform path config"),
                CacheHome = RequireAbsolutePath(_platformPaths.CacheHome, "platform path cache"),
            },
            HostInfo = new GuestHostInfoSnapshot
            {
                Executable = RequireBounded(_hostInfo.Executable, "host executable"),
                BaseDirectory = RequireAbsolutePath(_hostInfo.BaseDirectory, "host base directory"),
                ProductData = RequireAbsolutePath(_hostInfo.ProductData, "host product data"),
                ActiveRoot = _hostInfo.ActiveRoot is { Length: > 0 } activeRoot
                    ? RequireAbsolutePath(activeRoot, "host active root")
                    : null,
                DaemonSocket = RequireBounded(_hostInfo.DaemonSocket, "host daemon socket"),
                IsDaemon = _hostInfo.IsDaemon,
            },
            ProductPaths = new GuestProductPathsSnapshot
            {
                // Modules conventionally derive their writable area from <Data>/<id> and
                // <Cache>/<id>. A guest only owns its two per-module roots, so point the shared
                // layout at the module-state/module-cache parents; <Data>/<id> then resolves to
                // the host-granted state root and sibling module directories stay inaccessible.
                Data = RequireAbsolutePath(
                    Path.GetDirectoryName(stateRoot),
                    "product data"),
                Config = RequireAbsolutePath(_paths.Config, "product config"),
                Cache = RequireAbsolutePath(
                    Path.GetDirectoryName(cacheRoot),
                    "product cache"),
                RuntimeRoot = RequireAbsolutePath(_paths.RuntimeRoot, "product runtime"),
                PortableRoot = _paths.PortableRoot is { Length: > 0 } portableRoot
                    ? RequireAbsolutePath(portableRoot, "portable root")
                    : null,
                ProfileRoot = _paths.ProfileRoot is { Length: > 0 } profileRoot
                    ? RequireAbsolutePath(profileRoot, "profile root")
                    : null,
                InstallRoot = _paths.InstallRoot is { Length: > 0 } installRoot
                    ? RequireAbsolutePath(installRoot, "install root")
                    : null,
                ResolveEndpointFromEnvironment = _paths.ResolveEndpointFromEnvironment,
            },
            Workspace = BuildWorkspaceSnapshot(),
            StoreInstalls = installs,
            AvailableServices = DescribeAvailableServices(grants),
            Origin = new GuestOriginSnapshot
            {
                ManifestVersion = manifest.Version,
                SchemaVersion = manifest.SchemaVersion,
                GenerationId = generationId,
                Verification = trust.Verification.ToString(),
            },
        };

        var ownedGameIds = (manifest.Contributes?.Games ?? [])
            .Select(game => game.Id)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.Ordinal);
        var hostServices = new GuestHostServiceBridge(
            _services,
            grants,
            resolvedRoots,
            ownedGameIds,
            _prompt,
            _promptBridge,
            moduleId: manifest.Id,
            resolvedWritableRoots: resolvedWritableRoots,
            writableRoots: [stateRoot, cacheRoot],
            snapshotDirectory: moduleDirectory,
            declaredCapabilities: (manifest.Capabilities ?? [])
                .ToHashSet(StringComparer.Ordinal),
            httpCredentials: httpCredentials,
            launchCredentials: launchCredentials,
            resolvedAdditionalRoots: resolvedAdditionalRoots);
        return new GuestModuleSession(
            manifest,
            bootstrap,
            launch,
            _dispatcher,
            trust.Verification.ToString(),
            hostServices);
    }

    private GuestWorkspaceSnapshot? BuildWorkspaceSnapshot()
    {
        if (_services.Find<KernelWorkspace>() is not { } workspace)
            return null;
        return new GuestWorkspaceSnapshot
        {
            Root = RequireAbsolutePath(workspace.Root, "workspace root"),
            StoreRoot = workspace.StoreRoot is { Length: > 0 } storeRoot
                ? RequireAbsolutePath(storeRoot, "workspace store root")
                : null,
            AdditionalStoreRoots = (workspace.AdditionalStoreRoots ?? [])
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => RequireAbsolutePath(path, "workspace additional store root"))
                .ToArray(),
            StoreCapacities = (workspace.StoreCapacities ?? [])
                .Select(capacity => new GuestStoreCapacitySnapshot
                {
                    Root = RequireAbsolutePath(capacity.Root, "workspace store capacity root"),
                    CapacityBytes = capacity.CapacityBytes,
                })
                .ToArray(),
        };
    }

    private IReadOnlyList<string> DescribeAvailableServices(ModuleSandboxGrants grants)
    {
        var services = new List<string>();
        if (grants.State.Count > 0 || grants.Cache.Count > 0)
            services.Add("import-staging");
        if (_services.Find<ISelectedFileAccess>() is not null)
            services.Add("selected-file");
        if (_services.Find<IProcessQuery>() is not null)
            services.Add("process-query");
        if (_services.Find<IProcessSessions>() is not null)
            services.Add("process-sessions");
        if (_services.Find<IPlayStats>() is not null)
            services.Add("play-stats");
        if (_services.Find<ISettingsService>() is not null)
            services.Add("settings");
        if (_services.Find<ILaunchSessionOutputs>() is not null)
            services.Add("launch-session-outputs");
        if (_services.Find<IContentReferences>() is not null)
            services.Add("content-references");
        if (_services.Find<IGameLaunchGate>() is not null)
            services.Add("game-launch-gate");
        if (_services.Find<IGameUpdateGate>() is not null)
            services.Add("game-update-gate");
        if (_services.Find<IContentUpdateGate>() is not null)
            services.Add("content-update-gate");
        if (_services.Find<IExternalPlaySessions>() is not null)
            services.Add("external-play-sessions");
        if (_services.Find<IExternalHandoff>() is not null)
            services.Add("external-handoff");
        if (_services.Find<IAccountDirectory>() is not null)
            services.Add("account.directory");
        if (_services.Find<IAccountSessionBroker>() is not null)
        {
            services.Add("account.session-broker");
            services.Add("account.session-file");
        }
        if (_services.Find<IJavaRuntimeProbe>() is not null)
            services.Add("java-runtime-probe");
        if (_services.Find<ILaunchWorkflow>() is not null)
            services.Add("launch-workflow");
        if (_services.Find<IAccountLaunchWorkflow>() is not null
            && _services.Find<IAccountDirectory>() is not null
            && _services.Find<IAccountSessionBroker>() is not null
            && _services.Find<ILaunchWorkflow>() is not null)
        {
            services.Add("account-launch-workflow");
        }
        if (_services.Find<IReconciliationWorkflow>() is not null)
            services.Add("reconciliation-workflow");
        return services;
    }

    private static IReadOnlyList<string> ResolveAdditionalStoreRoots(
        string primary,
        KernelWorkspace workspace)
    {
        if (!LinuxSandboxPlanner.TryValidateRoot(
                primary,
                out var normalizedPrimary,
                out var primaryDetail))
        {
            throw new GuestModuleFailure(
                "sandbox.grant-denied",
                $"kernel-store root is unavailable: {primaryDetail}");
        }

        IReadOnlyList<string> storeRoots;
        try
        {
            storeRoots = workspace.StoreRoots;
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new GuestModuleFailure(
                "sandbox.grant-denied",
                "kernel-store additional roots are invalid: " + exception.Message);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal) { normalizedPrimary };
        var additional = new List<string>();
        foreach (var root in storeRoots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;
            if (!LinuxSandboxPlanner.TryValidateRoot(root, out var normalized, out var detail))
            {
                throw new GuestModuleFailure(
                    "sandbox.grant-denied",
                    $"kernel-store additional root '{root}' is invalid: {detail}");
            }
            if (seen.Add(normalized))
                additional.Add(normalized);
        }
        return additional;
    }

    private string? ResolveRoot(
        string name,
        IReadOnlySet<string> declaredSettings,
        IReadOnlyDictionary<string, string> configuration)
    {
        switch (name)
        {
            case "product-data":
                return _paths.Data;
            case "product-config":
                return _paths.Config;
            case "product-cache":
                return _paths.Cache;
            case "product-runtime":
                return _paths.RuntimeRoot;
            case "product-profile":
                return _paths.ProfileRoot;
            case "product-install":
                return _paths.InstallRoot;
        }

        if (_services.Find<KernelWorkspace>() is { } workspace)
        {
            switch (name)
            {
                case "kernel-workspace":
                    return workspace.Root;
                case "kernel-world":
                    return workspace.World;
                case "kernel-stage":
                    return workspace.Stage;
                case "kernel-store":
                    return workspace.Store;
            }
        }

        switch (name)
        {
            case "home":
            case "user-profile":
                return _platformPaths.Home;
            case "data-home":
                return _platformPaths.DataHome;
            case "config-home":
                return _platformPaths.ConfigHome;
            case "cache-home":
                return _platformPaths.CacheHome;
            case "local-app-data":
                return EnvironmentFolder(Environment.SpecialFolder.LocalApplicationData);
            case "application-data":
                return EnvironmentFolder(Environment.SpecialFolder.ApplicationData);
            case "program-files":
                return EnvironmentFolder(Environment.SpecialFolder.ProgramFiles);
            case "program-files-x86":
                return EnvironmentFolder(Environment.SpecialFolder.ProgramFilesX86);
        }

        var setting = name.StartsWith("relib-", StringComparison.Ordinal)
            ? "RELIB_" + name[6..].Replace('-', '_').ToUpperInvariant()
            : "RL_" + name.Replace('-', '_').ToUpperInvariant();
        if (declaredSettings.Contains(setting)
            && configuration.TryGetValue(setting, out var value)
            && !string.IsNullOrWhiteSpace(value))
        {
            return value.Trim();
        }
        return null;
    }

    private string? EnvironmentFolder(Environment.SpecialFolder folder)
    {
        var path = _environment.GetFolderPath(folder);
        return IsSafeAbsolutePath(path) ? Path.GetFullPath(path!) : null;
    }

    private static bool IsSafeAbsolutePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Contains('\0', StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(value))
        {
            return false;
        }
        var segments = value.Split(['/', '\\'], StringSplitOptions.None);
        return !segments.Any(segment => segment is "." or "..");
    }

    private static string RequireAbsolutePath(string? value, string label)
    {
        if (!IsSafeAbsolutePath(value))
            throw new InvalidOperationException($"The guest module {label} is not a safe absolute path.");
        return Path.GetFullPath(value!);
    }

    private static string RequireBounded(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 4096 || value.Any(char.IsControl))
            throw new InvalidOperationException($"The guest module {label} is empty or invalid.");
        return value;
    }
}
