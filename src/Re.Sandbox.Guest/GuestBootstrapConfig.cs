using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Re.Module.Sdk;

namespace Re.Sandbox.Guest;

/// <summary>The host-supplied bootstrap document that starts one guest module runtime. The
/// document is strict and bounded; paths are absolute, normalized and never resolved against the
/// ambient process working directory or environment.</summary>
public sealed record GuestBootstrapConfig
{
    /// <summary>Largest bootstrap document accepted, in UTF-8 bytes.</summary>
    public const int MaxJsonBytes = 1024 * 1024;

    /// <summary>Module identity expected to match <see cref="ILauncherModule.Id"/>.</summary>
    [JsonRequired]
    public required string ModuleId { get; init; }

    /// <summary>Absolute module directory that owns the assembly and its private dependencies.</summary>
    [JsonRequired]
    public required string ModulePath { get; init; }

    /// <summary>Simple assembly file name below <see cref="ModulePath"/>.</summary>
    [JsonRequired]
    public required string Assembly { get; init; }

    /// <summary>Full type name of the <see cref="ILauncherModule"/> entry type.</summary>
    [JsonRequired]
    public required string Entry { get; init; }

    /// <summary>Absolute durable state root used by the guest JSON store.</summary>
    [JsonRequired]
    public required string StateRoot { get; init; }

    /// <summary>Absolute cache root reserved for guest module scratch data.</summary>
    [JsonRequired]
    public required string CacheRoot { get; init; }

    /// <summary>Host-owned module options projected into <see cref="ModuleOptions"/>.</summary>
    [JsonRequired]
    public required GuestModuleOptionsSnapshot ModuleOptions { get; init; }

    /// <summary>Platform snapshot exposed through <see cref="Re.Platform.IPlatformEnvironment"/>.</summary>
    [JsonRequired]
    public required GuestPlatformSnapshot Platform { get; init; }

    /// <summary>Per-user path roots exposed through <see cref="Re.Platform.IPlatformPaths"/>.</summary>
    [JsonRequired]
    public required GuestPathsSnapshot Paths { get; init; }

    /// <summary>Host identity snaphot exposed through <see cref="Re.Platform.IHostInfo"/>.</summary>
    [JsonRequired]
    public required GuestHostInfoSnapshot HostInfo { get; init; }

    /// <summary>Exact host product layout exposed through <see cref="ProductPaths"/>.</summary>
    public GuestProductPathsSnapshot? ProductPaths { get; init; }

    /// <summary>Host kernel workspace paths exposed through <see cref="Re.Kernel.KernelWorkspace"/>.
    /// The paths are only usable when the module's approved root grants include them.</summary>
    public GuestWorkspaceSnapshot? Workspace { get; init; }

    /// <summary>Stable names of optional host services actually present in the live host
    /// composition. Null means the legacy fixture assumption that every core proxy exists.</summary>
    public IReadOnlyList<string>? AvailableServices { get; init; }

    /// <summary>Whether a named host service was reported present in this host composition.</summary>
    public bool HasService(string name) =>
        AvailableServices is null
        || AvailableServices.Contains(name, StringComparer.Ordinal);

    /// <summary>Optional loader provenance recorded on plugins.</summary>
    public GuestOriginSnapshot? Origin { get; init; }

    /// <summary>Parses and validates one bootstrap document. Malformed, missing, duplicate or
    /// unsafe input throws <see cref="GuestBootstrapException"/> without echoing untrusted
    /// content.</summary>
    public static GuestBootstrapConfig Parse(string json) =>
        TryParse(json, out var config, out var error)
            ? config!
            : throw new GuestBootstrapException(error ?? "The bootstrap document is invalid.");

    /// <summary>Attempts to parse and validate one bootstrap document.</summary>
    public static bool TryParse(
        string json,
        out GuestBootstrapConfig? config,
        out string? error)
    {
        config = null;
        error = null;
        if (json is null)
        {
            error = "Bootstrap JSON is missing.";
            return false;
        }

        JsonDocument document;
        try
        {
            document = GuestJson.ParseStrict(json, MaxJsonBytes, maxDepth: 16);
        }
        catch (JsonException)
        {
            error = "Bootstrap is not valid strict JSON or exceeds the bounded size.";
            return false;
        }

        using (document)
        {
            try
            {
                if (!TryReadDocument(document.RootElement, out var parsed, out error))
                    return false;
                config = parsed.ValidateAndNormalize();
                return true;
            }
            catch (GuestBootstrapException exception)
            {
                error = exception.Message;
                return false;
            }
            catch (Exception)
            {
                error = "Bootstrap could not be read.";
                return false;
            }
        }
    }

    /// <summary>Serializes this configuration through the shared camelCase contract options.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, GuestJson.Options);

    internal GuestBootstrapConfig ValidateAndNormalize()
    {
        var moduleId = RequireToken(ModuleId, "moduleId", 128);
        var modulePath = NormalizeAbsolutePath("modulePath", ModulePath);
        if (!Directory.Exists(modulePath))
            throw new GuestBootstrapException("Bootstrap modulePath does not exist.");
        var assembly = ValidateAssemblyName(Assembly);
        var assemblyPath = Path.GetFullPath(Path.Combine(modulePath, assembly));
        if (!assemblyPath.StartsWith(modulePath + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !string.Equals(assemblyPath, modulePath, StringComparison.Ordinal))
        {
            throw new GuestBootstrapException("Bootstrap assembly escapes modulePath.");
        }
        if (!File.Exists(assemblyPath))
            throw new GuestBootstrapException("Bootstrap module assembly does not exist below modulePath.");
        var entry = ValidateEntry(Entry);
        var stateRoot = NormalizeAbsolutePath("stateRoot", StateRoot);
        var cacheRoot = NormalizeAbsolutePath("cacheRoot", CacheRoot);
        if (string.Equals(stateRoot, cacheRoot, StringComparison.Ordinal))
            throw new GuestBootstrapException("Bootstrap stateRoot and cacheRoot must be different directories.");
        ValidateModuleOptions(ModuleOptions);
        ValidatePlatform(Platform);
        var paths = ValidatePaths(Paths);
        ValidateHostInfo(HostInfo);
        var productPaths = ProductPaths is null ? null : ValidateProductPaths(ProductPaths);
        var workspace = Workspace is null ? null : ValidateWorkspace(Workspace);
        var availableServices = AvailableServices is null
            ? null
            : ValidateAvailableServices(AvailableServices);
        ValidateOrigin(Origin);

        return this with
        {
            ModuleId = moduleId,
            ModulePath = modulePath,
            Assembly = assembly,
            Entry = entry,
            StateRoot = stateRoot,
            CacheRoot = cacheRoot,
            Paths = paths,
            ProductPaths = productPaths,
            Workspace = workspace,
            AvailableServices = availableServices,
        };
    }

    internal string ResolveAssemblyPath()
    {
        var modulePath = NormalizeAbsolutePath("modulePath", ModulePath);
        var assembly = ValidateAssemblyName(Assembly);
        return Path.GetFullPath(Path.Combine(modulePath, assembly));
    }

    private static bool TryReadDocument(
        JsonElement root,
        out GuestBootstrapConfig config,
        out string? error)
    {
        config = null!;
        error = null;
        if (root.ValueKind != JsonValueKind.Object)
        {
            error = "Bootstrap must be a JSON object.";
            return false;
        }

        var duplicate = GuestJson.FindDuplicateProperty(root);
        if (duplicate is not null)
        {
            error = $"Bootstrap contains duplicate property '{duplicate}'.";
            return false;
        }

        if (!EnsureOnlyFields(
                root,
                ["moduleId", "modulePath", "assembly", "entry", "stateRoot", "cacheRoot",
                 "moduleOptions", "platform", "paths", "hostInfo", "productPaths",
                 "workspace", "availableServices", "origin"],
                "bootstrap",
                out error))
        {
            return false;
        }

        if (!TryReadRequiredString(root, "moduleId", 512, "bootstrap", out var moduleId, out error)
            || !TryReadRequiredString(root, "modulePath", 4096, "bootstrap", out var modulePath, out error)
            || !TryReadRequiredString(root, "assembly", 512, "bootstrap", out var assembly, out error)
            || !TryReadRequiredString(root, "entry", 1024, "bootstrap", out var entry, out error)
            || !TryReadRequiredString(root, "stateRoot", 4096, "bootstrap", out var stateRoot, out error)
            || !TryReadRequiredString(root, "cacheRoot", 4096, "bootstrap", out var cacheRoot, out error))
        {
            return false;
        }

        if (!TryGetRequiredObject(root, "moduleOptions", "bootstrap", out var optionsElement, out error)
            || !TryReadModuleOptions(optionsElement, out var moduleOptions, out error)
            || !TryGetRequiredObject(root, "platform", "bootstrap", out var platformElement, out error)
            || !TryReadPlatform(platformElement, out var platform, out error)
            || !TryGetRequiredObject(root, "paths", "bootstrap", out var pathsElement, out error)
            || !TryReadPaths(pathsElement, out var paths, out error)
            || !TryGetRequiredObject(root, "hostInfo", "bootstrap", out var hostInfoElement, out error)
            || !TryReadHostInfo(hostInfoElement, out var hostInfo, out error))
        {
            return false;
        }

        GuestProductPathsSnapshot? productPaths = null;
        if (root.TryGetProperty("productPaths", out var productElement)
            && productElement.ValueKind != JsonValueKind.Null)
        {
            if (!TryReadProductPaths(productElement, out productPaths, out error))
                return false;
        }

        GuestWorkspaceSnapshot? workspace = null;
        if (root.TryGetProperty("workspace", out var workspaceElement)
            && workspaceElement.ValueKind != JsonValueKind.Null)
        {
            if (!TryReadWorkspace(workspaceElement, out workspace, out error))
                return false;
        }

        List<string>? availableServices = null;
        if (root.TryGetProperty("availableServices", out var servicesElement)
            && servicesElement.ValueKind != JsonValueKind.Null)
        {
            if (servicesElement.ValueKind != JsonValueKind.Array
                || servicesElement.GetArrayLength() > 32)
            {
                error = "Bootstrap availableServices must be a bounded string array.";
                return false;
            }
            availableServices = [];
            foreach (var serviceElement in servicesElement.EnumerateArray())
            {
                if (serviceElement.ValueKind != JsonValueKind.String
                    || serviceElement.GetString() is not { } serviceName)
                {
                    error = "Bootstrap availableServices entries must be strings.";
                    return false;
                }
                availableServices.Add(serviceName);
            }
        }

        GuestOriginSnapshot? origin = null;
        if (root.TryGetProperty("origin", out var originElement)
            && originElement.ValueKind != JsonValueKind.Null)
        {
            if (!TryReadOrigin(originElement, out origin, out error))
                return false;
        }

        config = new GuestBootstrapConfig
        {
            ModuleId = moduleId,
            ModulePath = modulePath,
            Assembly = assembly,
            Entry = entry,
            StateRoot = stateRoot,
            CacheRoot = cacheRoot,
            ModuleOptions = moduleOptions,
            Platform = platform,
            Paths = paths,
            HostInfo = hostInfo,
            ProductPaths = productPaths,
            Workspace = workspace,
            AvailableServices = availableServices,
            Origin = origin,
        };
        return true;
    }

    private static bool TryReadProductPaths(
        JsonElement element,
        out GuestProductPathsSnapshot? productPaths,
        out string? error)
    {
        productPaths = null;
        error = null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            error = "Bootstrap productPaths must be an object.";
            return false;
        }

        if (!EnsureOnlyFields(
                element,
                ["data", "config", "cache", "runtimeRoot", "portableRoot", "profileRoot",
                 "installRoot", "resolveEndpointFromEnvironment"],
                "productPaths",
                out error)
            || !TryReadRequiredString(element, "data", 4096, "productPaths", out var data, out error)
            || !TryReadRequiredString(element, "config", 4096, "productPaths", out var config, out error)
            || !TryReadRequiredString(element, "cache", 4096, "productPaths", out var cache, out error)
            || !TryReadRequiredString(element, "runtimeRoot", 4096, "productPaths", out var runtimeRoot, out error))
        {
            return false;
        }

        if (!TryReadOptionalNullableString(element, "portableRoot", "productPaths", out var portableRoot, out error)
            || !TryReadOptionalNullableString(element, "profileRoot", "productPaths", out var profileRoot, out error)
            || !TryReadOptionalNullableString(element, "installRoot", "productPaths", out var installRoot, out error))
        {
            return false;
        }

        var resolveEndpointFromEnvironment = false;
        if (element.TryGetProperty("resolveEndpointFromEnvironment", out var resolveElement))
        {
            if (resolveElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                error = "Bootstrap productPaths.resolveEndpointFromEnvironment must be a boolean.";
                return false;
            }

            resolveEndpointFromEnvironment = resolveElement.GetBoolean();
        }

        productPaths = new GuestProductPathsSnapshot
        {
            Data = data,
            Config = config,
            Cache = cache,
            RuntimeRoot = runtimeRoot,
            PortableRoot = portableRoot,
            ProfileRoot = profileRoot,
            InstallRoot = installRoot,
            ResolveEndpointFromEnvironment = resolveEndpointFromEnvironment,
        };
        return true;
    }

    private static bool TryReadWorkspace(
        JsonElement element,
        out GuestWorkspaceSnapshot? workspace,
        out string? error)
    {
        workspace = null;
        error = null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            error = "Bootstrap workspace must be an object.";
            return false;
        }

        if (!EnsureOnlyFields(
                element,
                ["root", "storeRoot", "additionalStoreRoots", "storeCapacities"],
                "workspace",
                out error)
            || !TryReadRequiredString(element, "root", 4096, "workspace", out var root, out error)
            || !TryReadOptionalNullableString(element, "storeRoot", "workspace", out var storeRoot, out error))
        {
            return false;
        }

        var additionalStoreRoots = new List<string>();
        if (element.TryGetProperty("additionalStoreRoots", out var additionalElement)
            && additionalElement.ValueKind != JsonValueKind.Null)
        {
            if (additionalElement.ValueKind != JsonValueKind.Array
                || additionalElement.GetArrayLength() > 16)
            {
                error = "Bootstrap workspace.additionalStoreRoots must be a bounded string array.";
                return false;
            }
            foreach (var item in additionalElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String
                    || item.GetString() is not { Length: > 0 and <= 4096 } path
                    || GuestJson.HasControl(path))
                {
                    error = "Bootstrap workspace.additionalStoreRoots contains an invalid path.";
                    return false;
                }
                additionalStoreRoots.Add(path);
            }
        }

        var capacities = new List<GuestStoreCapacitySnapshot>();
        if (element.TryGetProperty("storeCapacities", out var capacitiesElement)
            && capacitiesElement.ValueKind != JsonValueKind.Null)
        {
            if (capacitiesElement.ValueKind != JsonValueKind.Array
                || capacitiesElement.GetArrayLength() > 16)
            {
                error = "Bootstrap workspace.storeCapacities must be a bounded object array.";
                return false;
            }
            foreach (var item in capacitiesElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !EnsureOnlyFields(item, ["root", "capacityBytes"], "workspace.storeCapacities", out error)
                    || !TryReadRequiredString(item, "root", 4096, "workspace.storeCapacities", out var capacityRoot, out error)
                    || !item.TryGetProperty("capacityBytes", out var capacityElement)
                    || capacityElement.ValueKind != JsonValueKind.Number
                    || !capacityElement.TryGetInt64(out var capacityBytes)
                    || capacityBytes < 0)
                {
                    error ??= "Bootstrap workspace.storeCapacities contains an invalid entry.";
                    return false;
                }
                capacities.Add(new GuestStoreCapacitySnapshot
                {
                    Root = capacityRoot,
                    CapacityBytes = capacityBytes,
                });
            }
        }

        workspace = new GuestWorkspaceSnapshot
        {
            Root = root,
            StoreRoot = storeRoot,
            AdditionalStoreRoots = additionalStoreRoots,
            StoreCapacities = capacities,
        };
        return true;
    }

    private static bool TryReadOptionalNullableString(
        JsonElement parent,
        string field,
        string context,
        out string? value,
        out string? error)
    {
        value = null;
        error = null;
        if (!parent.TryGetProperty(field, out var element)
            || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            error = $"Bootstrap {context}.{field} must be a string or null.";
            return false;
        }

        value = element.GetString();
        if (string.IsNullOrEmpty(value)
            || GuestJson.HasControl(value)
            || !GuestJson.TryGetUtf8ByteCount(value, out var bytes)
            || bytes > 4096)
        {
            error = $"Bootstrap {context}.{field} is empty, too long or contains control characters.";
            return false;
        }

        return true;
    }

    private static bool TryReadModuleOptions(
        JsonElement element,
        out GuestModuleOptionsSnapshot options,
        out string? error)
    {
        options = null!;
        error = null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            error = "Bootstrap moduleOptions must be an object.";
            return false;
        }

        if (!EnsureOnlyFields(
                element,
                ["machineReadable", "promptBridge", "isDaemon", "configuration", "declaredSettings"],
                "moduleOptions",
                out error))
        {
            return false;
        }

        var machineReadable = false;
        var promptBridge = false;
        var isDaemon = false;
        if (element.TryGetProperty("machineReadable", out var mrElement))
        {
            if (mrElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                error = "Bootstrap moduleOptions.machineReadable must be a boolean.";
                return false;
            }

            machineReadable = mrElement.GetBoolean();
        }

        if (element.TryGetProperty("promptBridge", out var pbElement))
        {
            if (pbElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                error = "Bootstrap moduleOptions.promptBridge must be a boolean.";
                return false;
            }

            promptBridge = pbElement.GetBoolean();
        }

        if (element.TryGetProperty("isDaemon", out var daemonElement))
        {
            if (daemonElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                error = "Bootstrap moduleOptions.isDaemon must be a boolean.";
                return false;
            }

            isDaemon = daemonElement.GetBoolean();
        }

        var configuration = new Dictionary<string, string>(StringComparer.Ordinal);
        if (element.TryGetProperty("configuration", out var configElement)
            && configElement.ValueKind != JsonValueKind.Null)
        {
            if (!TryReadStringMap(
                    configElement,
                    "moduleOptions.configuration",
                    2048,
                    keyMaxBytes: 256,
                    valueMaxBytes: 256 * 1024,
                    totalValueMaxBytes: 512 * 1024,
                    validateKey: static key => !GuestJson.HasControl(key),
                    out configuration,
                    out error))
            {
                return false;
            }
        }

        var declared = new List<string>();
        if (element.TryGetProperty("declaredSettings", out var declaredElement)
            && declaredElement.ValueKind != JsonValueKind.Null)
        {
            if (!TryReadStringArray(
                    declaredElement,
                    "moduleOptions.declaredSettings",
                    512,
                    itemMaxBytes: 256,
                    out declared,
                    out error))
            {
                return false;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var setting in declared)
            {
                if (!seen.Add(setting))
                {
                    error = $"Bootstrap moduleOptions.declaredSettings repeats '{setting}'.";
                    return false;
                }
            }
        }

        options = new GuestModuleOptionsSnapshot
        {
            MachineReadable = machineReadable,
            PromptBridge = promptBridge,
            IsDaemon = isDaemon,
            Configuration = configuration,
            DeclaredSettings = declared,
        };
        return true;
    }

    private static bool TryReadPlatform(
        JsonElement element,
        out GuestPlatformSnapshot platform,
        out string? error)
    {
        platform = null!;
        error = null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            error = "Bootstrap platform must be an object.";
            return false;
        }

        if (!EnsureOnlyFields(
                element,
                ["isWindows", "isLinux", "specialFolders", "environmentVariables", "userName"],
                "platform",
                out error))
        {
            return false;
        }

        if (!TryReadRequiredBool(element, "isWindows", "platform", out var isWindows, out error)
            || !TryReadRequiredBool(element, "isLinux", "platform", out var isLinux, out error))
        {
            return false;
        }

        if (isWindows && isLinux)
        {
            error = "Bootstrap platform cannot be both Windows and Linux.";
            return false;
        }

        var userName = string.Empty;
        if (element.TryGetProperty("userName", out var userNameElement)
            && userNameElement.ValueKind != JsonValueKind.Null)
        {
            if (userNameElement.ValueKind != JsonValueKind.String)
            {
                error = "Bootstrap platform.userName must be a string.";
                return false;
            }

            userName = userNameElement.GetString()!;
            if (userName.Length > 256 || GuestJson.HasControl(userName))
            {
                error = "Bootstrap platform.userName is too long or contains control characters.";
                return false;
            }
        }

        var folders = new Dictionary<string, string>(StringComparer.Ordinal);
        if (element.TryGetProperty("specialFolders", out var foldersElement)
            && foldersElement.ValueKind != JsonValueKind.Null)
        {
            if (!TryReadStringMap(
                    foldersElement,
                    "platform.specialFolders",
                    128,
                    keyMaxBytes: 128,
                    valueMaxBytes: 4096,
                    totalValueMaxBytes: 128 * 1024,
                    validateKey: static key => Enum.GetNames<Environment.SpecialFolder>().Contains(key, StringComparer.Ordinal),
                    out folders,
                    out error))
            {
                return false;
            }

            foreach (var (folder, value) in folders)
            {
                if (value.Length == 0)
                    continue;
                if (!TryNormalizeAbsolutePath(value, out _))
                {
                    error = $"Bootstrap platform.specialFolders['{folder}'] must be empty or an absolute safe path.";
                    return false;
                }
            }
        }

        var environment = new Dictionary<string, string>(
            isWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (element.TryGetProperty("environmentVariables", out var envElement)
            && envElement.ValueKind != JsonValueKind.Null)
        {
            if (!TryReadStringMap(
                    envElement,
                    "platform.environmentVariables",
                    1024,
                    keyMaxBytes: 128,
                    valueMaxBytes: 32 * 1024,
                    totalValueMaxBytes: 512 * 1024,
                    validateKey: static key => IsValidEnvironmentName(key),
                    out environment,
                    out error))
            {
                return false;
            }

            foreach (var value in environment.Values)
            {
                if (value.Contains('\0', StringComparison.Ordinal))
                {
                    error = "Bootstrap platform.environmentVariables contains a NUL character.";
                    return false;
                }
            }
        }

        platform = new GuestPlatformSnapshot
        {
            IsWindows = isWindows,
            IsLinux = isLinux,
            SpecialFolders = folders,
            EnvironmentVariables = environment,
            UserName = userName,
        };
        return true;
    }

    private static bool TryReadPaths(
        JsonElement element,
        out GuestPathsSnapshot paths,
        out string? error)
    {
        paths = null!;
        error = null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            error = "Bootstrap paths must be an object.";
            return false;
        }

        if (!EnsureOnlyFields(element, ["home", "dataHome", "configHome", "cacheHome"], "paths", out error)
            || !TryReadRequiredString(element, "home", 4096, "paths", out var home, out error)
            || !TryReadRequiredString(element, "dataHome", 4096, "paths", out var dataHome, out error)
            || !TryReadRequiredString(element, "configHome", 4096, "paths", out var configHome, out error)
            || !TryReadRequiredString(element, "cacheHome", 4096, "paths", out var cacheHome, out error))
        {
            return false;
        }

        paths = new GuestPathsSnapshot
        {
            Home = home,
            DataHome = dataHome,
            ConfigHome = configHome,
            CacheHome = cacheHome,
        };
        return true;
    }

    private static bool TryReadHostInfo(
        JsonElement element,
        out GuestHostInfoSnapshot hostInfo,
        out string? error)
    {
        hostInfo = null!;
        error = null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            error = "Bootstrap hostInfo must be an object.";
            return false;
        }

        if (!EnsureOnlyFields(
                element,
                ["executable", "baseDirectory", "productData", "activeRoot", "daemonSocket", "isDaemon"],
                "hostInfo",
                out error)
            || !TryReadRequiredString(element, "executable", 4096, "hostInfo", out var executable, out error)
            || !TryReadRequiredString(element, "baseDirectory", 4096, "hostInfo", out var baseDirectory, out error)
            || !TryReadRequiredString(element, "productData", 4096, "hostInfo", out var productData, out error)
            || !TryReadRequiredString(element, "daemonSocket", 4096, "hostInfo", out var daemonSocket, out error)
            || !TryReadRequiredBool(element, "isDaemon", "hostInfo", out var isDaemon, out error))
        {
            return false;
        }

        string? activeRoot = null;
        if (element.TryGetProperty("activeRoot", out var activeElement)
            && activeElement.ValueKind != JsonValueKind.Null)
        {
            if (activeElement.ValueKind != JsonValueKind.String)
            {
                error = "Bootstrap hostInfo.activeRoot must be a string or null.";
                return false;
            }

            activeRoot = activeElement.GetString();
            if (string.IsNullOrEmpty(activeRoot))
            {
                error = "Bootstrap hostInfo.activeRoot must be non-empty when provided.";
                return false;
            }
        }

        hostInfo = new GuestHostInfoSnapshot
        {
            Executable = executable,
            BaseDirectory = baseDirectory,
            ProductData = productData,
            ActiveRoot = activeRoot,
            DaemonSocket = daemonSocket,
            IsDaemon = isDaemon,
        };
        return true;
    }

    private static bool TryReadOrigin(
        JsonElement element,
        out GuestOriginSnapshot? origin,
        out string? error)
    {
        origin = null;
        error = null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            error = "Bootstrap origin must be an object or null.";
            return false;
        }

        if (!EnsureOnlyFields(
                element,
                ["manifestVersion", "schemaVersion", "generationId", "verification"],
                "origin",
                out error))
        {
            return false;
        }

        var manifestVersion = "0.0.0";
        if (element.TryGetProperty("manifestVersion", out var versionElement)
            && versionElement.ValueKind != JsonValueKind.Null)
        {
            if (versionElement.ValueKind != JsonValueKind.String)
            {
                error = "Bootstrap origin.manifestVersion must be a string.";
                return false;
            }

            manifestVersion = versionElement.GetString()!;
            if (manifestVersion.Length == 0 || manifestVersion.Length > 128 || GuestJson.HasControl(manifestVersion))
            {
                error = "Bootstrap origin.manifestVersion is empty, too long or contains control characters.";
                return false;
            }
        }

        var schemaVersion = ModuleContract.Version;
        if (element.TryGetProperty("schemaVersion", out var schemaElement)
            && schemaElement.ValueKind != JsonValueKind.Null)
        {
            if (schemaElement.ValueKind != JsonValueKind.Number || !schemaElement.TryGetInt32(out schemaVersion)
                || schemaVersion is <= 0 or > 1000)
            {
                error = "Bootstrap origin.schemaVersion must be an integer from 1 to 1000.";
                return false;
            }
        }

        string? generationId = null;
        if (element.TryGetProperty("generationId", out var generationElement)
            && generationElement.ValueKind != JsonValueKind.Null)
        {
            if (generationElement.ValueKind != JsonValueKind.String)
            {
                error = "Bootstrap origin.generationId must be a string or null.";
                return false;
            }

            generationId = generationElement.GetString();
            if (string.IsNullOrEmpty(generationId) || generationId.Length > 256 || GuestJson.HasControl(generationId))
            {
                error = "Bootstrap origin.generationId is invalid.";
                return false;
            }
        }

        string? verification = null;
        if (element.TryGetProperty("verification", out var verificationElement)
            && verificationElement.ValueKind != JsonValueKind.Null)
        {
            if (verificationElement.ValueKind != JsonValueKind.String)
            {
                error = "Bootstrap origin.verification must be a string or null.";
                return false;
            }

            verification = verificationElement.GetString();
            if (string.IsNullOrEmpty(verification) || verification.Length > 128 || GuestJson.HasControl(verification))
            {
                error = "Bootstrap origin.verification is invalid.";
                return false;
            }
        }

        origin = new GuestOriginSnapshot
        {
            ManifestVersion = manifestVersion,
            SchemaVersion = schemaVersion,
            GenerationId = generationId,
            Verification = verification,
        };
        return true;
    }

    private static void ValidateModuleOptions(GuestModuleOptionsSnapshot options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Configuration is null)
            throw new GuestBootstrapException("Bootstrap moduleOptions.configuration is missing.");
        if (options.DeclaredSettings is null)
            throw new GuestBootstrapException("Bootstrap moduleOptions.declaredSettings is missing.");
        if (options.Configuration.Count > 2048)
            throw new GuestBootstrapException("Bootstrap moduleOptions.configuration has too many entries.");
        long total = 0;
        foreach (var (key, value) in options.Configuration)
        {
            if (string.IsNullOrEmpty(key) || key.Length > 256 || GuestJson.HasControl(key))
                throw new GuestBootstrapException("Bootstrap moduleOptions.configuration contains an unsafe key.");
            if (value is null)
                throw new GuestBootstrapException("Bootstrap moduleOptions.configuration contains a null value.");
            if (!GuestJson.TryGetUtf8ByteCount(value, out var bytes) || bytes > 256 * 1024)
                throw new GuestBootstrapException("Bootstrap moduleOptions.configuration value is too large.");
            total += bytes;
        }

        if (total > 512 * 1024)
            throw new GuestBootstrapException("Bootstrap moduleOptions.configuration is too large.");
        if (options.DeclaredSettings.Count > 512)
            throw new GuestBootstrapException("Bootstrap moduleOptions.declaredSettings has too many entries.");
        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var setting in options.DeclaredSettings)
        {
            if (string.IsNullOrEmpty(setting) || setting.Length > 256 || GuestJson.HasControl(setting))
                throw new GuestBootstrapException("Bootstrap moduleOptions.declaredSettings contains an unsafe name.");
            if (!declared.Add(setting))
                throw new GuestBootstrapException($"Bootstrap moduleOptions.declaredSettings repeats '{setting}'.");
        }
    }

    private static void ValidatePlatform(GuestPlatformSnapshot platform)
    {
        ArgumentNullException.ThrowIfNull(platform);
        if (platform.IsWindows && platform.IsLinux)
            throw new GuestBootstrapException("Bootstrap platform cannot be both Windows and Linux.");
        if (platform.UserName is null || platform.UserName.Length > 256 || GuestJson.HasControl(platform.UserName))
            throw new GuestBootstrapException("Bootstrap platform.userName is invalid.");
        if (platform.SpecialFolders is null || platform.EnvironmentVariables is null)
            throw new GuestBootstrapException("Bootstrap platform snapshot is incomplete.");
        if (platform.SpecialFolders.Count > 128)
            throw new GuestBootstrapException("Bootstrap platform.specialFolders has too many entries.");
        foreach (var (folder, value) in platform.SpecialFolders)
        {
            if (!Enum.GetNames<Environment.SpecialFolder>().Contains(folder, StringComparer.Ordinal))
                throw new GuestBootstrapException($"Bootstrap platform.specialFolders contains unknown folder '{folder}'.");
            if (value is null)
                throw new GuestBootstrapException("Bootstrap platform.specialFolders contains a null value.");
            if (value.Length > 0 && !TryNormalizeAbsolutePath(value, out _))
                throw new GuestBootstrapException($"Bootstrap platform.specialFolders['{folder}'] is unsafe.");
        }

        if (platform.EnvironmentVariables.Count > 1024)
            throw new GuestBootstrapException("Bootstrap platform.environmentVariables has too many entries.");
        long total = 0;
        foreach (var (key, value) in platform.EnvironmentVariables)
        {
            if (!IsValidEnvironmentName(key))
                throw new GuestBootstrapException("Bootstrap platform.environmentVariables contains an unsafe name.");
            if (value is null || value.Contains('\0', StringComparison.Ordinal))
                throw new GuestBootstrapException("Bootstrap platform.environmentVariables contains an invalid value.");
            if (!GuestJson.TryGetUtf8ByteCount(value, out var bytes) || bytes > 32 * 1024)
                throw new GuestBootstrapException("Bootstrap platform.environmentVariables value is too large.");
            total += bytes;
        }

        if (total > 512 * 1024)
            throw new GuestBootstrapException("Bootstrap platform.environmentVariables is too large.");
    }

    private static GuestPathsSnapshot ValidatePaths(GuestPathsSnapshot paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return paths.WithNormalized(
            NormalizeAbsolutePath("paths.home", paths.Home),
            NormalizeAbsolutePath("paths.dataHome", paths.DataHome),
            NormalizeAbsolutePath("paths.configHome", paths.ConfigHome),
            NormalizeAbsolutePath("paths.cacheHome", paths.CacheHome));
    }

    private static void ValidateHostInfo(GuestHostInfoSnapshot hostInfo)
    {
        ArgumentNullException.ThrowIfNull(hostInfo);
        ValidateBoundedString("hostInfo.executable", hostInfo.Executable, 4096);
        NormalizeAbsolutePath("hostInfo.baseDirectory", hostInfo.BaseDirectory);
        NormalizeAbsolutePath("hostInfo.productData", hostInfo.ProductData);
        if (hostInfo.ActiveRoot is not null)
            NormalizeAbsolutePath("hostInfo.activeRoot", hostInfo.ActiveRoot);
        ValidateBoundedString("hostInfo.daemonSocket", hostInfo.DaemonSocket, 4096);
    }

    private static GuestProductPathsSnapshot ValidateProductPaths(GuestProductPathsSnapshot paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return paths with
        {
            Data = NormalizeAbsolutePath("productPaths.data", paths.Data),
            Config = NormalizeAbsolutePath("productPaths.config", paths.Config),
            Cache = NormalizeAbsolutePath("productPaths.cache", paths.Cache),
            RuntimeRoot = NormalizeAbsolutePath("productPaths.runtimeRoot", paths.RuntimeRoot),
            PortableRoot = paths.PortableRoot is null
                ? null
                : NormalizeAbsolutePath("productPaths.portableRoot", paths.PortableRoot),
            ProfileRoot = paths.ProfileRoot is null
                ? null
                : NormalizeAbsolutePath("productPaths.profileRoot", paths.ProfileRoot),
            InstallRoot = paths.InstallRoot is null
                ? null
                : NormalizeAbsolutePath("productPaths.installRoot", paths.InstallRoot),
        };
    }

    private static GuestWorkspaceSnapshot ValidateWorkspace(GuestWorkspaceSnapshot workspace)
    {
        var root = NormalizeAbsolutePath("workspace.root", workspace.Root);
        var storeRoot = workspace.StoreRoot is null
            ? null
            : NormalizeAbsolutePath("workspace.storeRoot", workspace.StoreRoot);
        if (workspace.AdditionalStoreRoots.Count > 16)
            throw new GuestBootstrapException("Bootstrap workspace.additionalStoreRoots has too many entries.");
        var additional = workspace.AdditionalStoreRoots
            .Select(path => NormalizeAbsolutePath("workspace.additionalStoreRoots", path))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (workspace.StoreCapacities.Count > 16)
            throw new GuestBootstrapException("Bootstrap workspace.storeCapacities has too many entries.");
        var capacities = new List<GuestStoreCapacitySnapshot>(workspace.StoreCapacities.Count);
        foreach (var capacity in workspace.StoreCapacities)
        {
            if (capacity.CapacityBytes < 0)
                throw new GuestBootstrapException("Bootstrap workspace.storeCapacities has a negative capacity.");
            capacities.Add(new GuestStoreCapacitySnapshot
            {
                Root = NormalizeAbsolutePath("workspace.storeCapacities.root", capacity.Root),
                CapacityBytes = capacity.CapacityBytes,
            });
        }
        return workspace with
        {
            Root = root,
            StoreRoot = storeRoot,
            AdditionalStoreRoots = additional,
            StoreCapacities = capacities,
        };
    }

    private static IReadOnlyList<string> ValidateAvailableServices(IReadOnlyList<string> services)
    {
        if (services.Count > 32)
            throw new InvalidDataException("Guest bootstrap availableServices exceeds 32 entries.");
        var result = new List<string>(services.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var service in services)
        {
            if (string.IsNullOrWhiteSpace(service)
                || service.Length > 128
                || !service.All(character =>
                    character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '.'))
            {
                throw new InvalidDataException(
                    "Guest bootstrap availableServices contains an invalid service name.");
            }
            if (seen.Add(service))
                result.Add(service);
        }
        return result;
    }

    private static void ValidateOrigin(GuestOriginSnapshot? origin)
    {
        if (origin is null)
            return;
        ValidateBoundedString("origin.manifestVersion", origin.ManifestVersion, 128);
        if (origin.SchemaVersion is <= 0 or > 1000)
            throw new GuestBootstrapException("Bootstrap origin.schemaVersion is out of range.");
        if (origin.GenerationId is not null)
            ValidateBoundedString("origin.generationId", origin.GenerationId, 256);
        if (origin.Verification is not null)
            ValidateBoundedString("origin.verification", origin.Verification, 128);
    }

    private static string RequireToken(string value, string field, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length > maxLength || GuestJson.HasControl(value))
            throw new GuestBootstrapException($"Bootstrap {field} is empty, too long or contains control characters.");
        foreach (var character in value)
        {
            if (!IsTokenCharacter(character))
                throw new GuestBootstrapException($"Bootstrap {field} contains an unsupported character.");
        }

        return value;
    }

    private static bool IsTokenCharacter(char character) =>
        character is >= 'a' and <= 'z'
            or >= 'A' and <= 'Z'
            or >= '0' and <= '9'
            or '.' or '_' or '-' or ':';

    private static string ValidateAssemblyName(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 256 || GuestJson.HasControl(value))
            throw new GuestBootstrapException("Bootstrap assembly is empty, too long or contains control characters.");
        if (value.Contains('/', StringComparison.Ordinal)
            || value.Contains('\\', StringComparison.Ordinal)
            || value is "." or ".."
            || !value.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFileName(value), value, StringComparison.Ordinal))
        {
            throw new GuestBootstrapException("Bootstrap assembly must be a simple .dll file name below modulePath.");
        }

        return value;
    }

    private static string ValidateEntry(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 1024 || GuestJson.HasControl(value)
            || value.Any(char.IsWhiteSpace))
        {
            throw new GuestBootstrapException("Bootstrap entry must be a non-empty type name without whitespace.");
        }

        return value;
    }

    private static string NormalizeAbsolutePath(string label, string value)
    {
        if (!TryNormalizeAbsolutePath(value, out var normalized))
            throw new GuestBootstrapException($"Bootstrap {label} must be an absolute safe path.");
        return normalized!;
    }

    private static bool TryNormalizeAbsolutePath(string? value, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrEmpty(value) || value.Length > 4096 || GuestJson.HasControl(value))
            return false;
        if (!GuestJson.TryGetUtf8ByteCount(value, out var bytes) || bytes > 4096)
            return false;
        foreach (var segment in value.Split(['/', '\\'], StringSplitOptions.None))
        {
            if (segment is "." or "..")
                return false;
        }

        if (!Path.IsPathFullyQualified(value))
            return false;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root) || string.Equals(full, root, StringComparison.Ordinal))
            return false;
        normalized = full;
        return true;
    }

    private static bool IsValidEnvironmentName(string key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 128)
            return false;
        if (key[0] is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '_'))
            return false;
        for (var index = 1; index < key.Length; index++)
        {
            var character = key[index];
            if (character is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z')
                or (>= '0' and <= '9') or '_'))
            {
                return false;
            }
        }

        return true;
    }

    private static void ValidateBoundedString(string label, string? value, int maxBytes)
    {
        if (string.IsNullOrEmpty(value) || GuestJson.HasControl(value)
            || !GuestJson.TryGetUtf8ByteCount(value, out var bytes) || bytes > maxBytes)
        {
            throw new GuestBootstrapException($"Bootstrap {label} is empty, too long or contains control characters.");
        }
    }

    private static bool TryGetRequiredObject(
        JsonElement parent,
        string field,
        string context,
        out JsonElement value,
        out string? error)
    {
        if (!parent.TryGetProperty(field, out value) || value.ValueKind != JsonValueKind.Object)
        {
            error = $"Bootstrap {context}.{field} must be an object.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryReadRequiredString(
        JsonElement parent,
        string field,
        int maxBytes,
        string context,
        out string value,
        out string? error)
    {
        value = string.Empty;
        if (!parent.TryGetProperty(field, out var element) || element.ValueKind != JsonValueKind.String)
        {
            error = $"Bootstrap {context}.{field} must be a string.";
            return false;
        }

        value = element.GetString()!;
        if (value.Length == 0 || GuestJson.HasControl(value)
            || !GuestJson.TryGetUtf8ByteCount(value, out var bytes) || bytes > maxBytes)
        {
            error = $"Bootstrap {context}.{field} is empty, too long or contains control characters.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryReadRequiredBool(
        JsonElement parent,
        string field,
        string context,
        out bool value,
        out string? error)
    {
        if (!parent.TryGetProperty(field, out var element)
            || element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            value = false;
            error = $"Bootstrap {context}.{field} must be a boolean.";
            return false;
        }

        value = element.GetBoolean();
        error = null;
        return true;
    }

    private static bool TryReadStringMap(
        JsonElement element,
        string context,
        int maxEntries,
        int keyMaxBytes,
        int valueMaxBytes,
        long totalValueMaxBytes,
        Func<string, bool> validateKey,
        out Dictionary<string, string> map,
        out string? error)
    {
        map = new Dictionary<string, string>(StringComparer.Ordinal);
        error = null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            error = $"Bootstrap {context} must be an object.";
            return false;
        }

        var count = 0;
        long total = 0;
        var comparer = context.Contains("environmentVariables", StringComparison.Ordinal)
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        map = new Dictionary<string, string>(comparer);
        foreach (var property in element.EnumerateObject())
        {
            if (++count > maxEntries)
            {
                error = $"Bootstrap {context} has too many entries.";
                return false;
            }

            if (property.Name.Length == 0
                || !GuestJson.TryGetUtf8ByteCount(property.Name, out var keyBytes)
                || keyBytes > keyMaxBytes
                || !validateKey(property.Name))
            {
                error = $"Bootstrap {context} contains an invalid key.";
                return false;
            }

            if (property.Value.ValueKind != JsonValueKind.String)
            {
                error = $"Bootstrap {context} values must be strings.";
                return false;
            }

            var value = property.Value.GetString()!;
            if (!GuestJson.TryGetUtf8ByteCount(value, out var valueBytes) || valueBytes > valueMaxBytes)
            {
                error = $"Bootstrap {context} contains a value that is too large.";
                return false;
            }

            total += valueBytes;
            if (total > totalValueMaxBytes)
            {
                error = $"Bootstrap {context} is too large.";
                return false;
            }

            if (!map.TryAdd(property.Name, value))
            {
                error = $"Bootstrap {context} repeats key '{property.Name}'.";
                return false;
            }
        }

        return true;
    }

    private static bool TryReadStringArray(
        JsonElement element,
        string context,
        int maxItems,
        int itemMaxBytes,
        out List<string> items,
        out string? error)
    {
        items = [];
        error = null;
        if (element.ValueKind != JsonValueKind.Array)
        {
            error = $"Bootstrap {context} must be an array.";
            return false;
        }

        if (element.GetArrayLength() > maxItems)
        {
            error = $"Bootstrap {context} has too many entries.";
            return false;
        }

        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                error = $"Bootstrap {context} entries must be strings.";
                return false;
            }

            var text = item.GetString()!;
            if (text.Length == 0 || GuestJson.HasControl(text)
                || !GuestJson.TryGetUtf8ByteCount(text, out var bytes) || bytes > itemMaxBytes)
            {
                error = $"Bootstrap {context} contains an invalid entry.";
                return false;
            }

            items.Add(text);
        }

        return true;
    }

    private static bool EnsureOnlyFields(
        JsonElement obj,
        ReadOnlySpan<string> allowed,
        string context,
        out string? error)
    {
        foreach (var property in obj.EnumerateObject())
        {
            var known = false;
            foreach (var name in allowed)
            {
                if (string.Equals(property.Name, name, StringComparison.Ordinal))
                {
                    known = true;
                    break;
                }
            }

            if (!known)
            {
                error = $"Bootstrap {context} contains unknown field '{property.Name}'.";
                return false;
            }
        }

        error = null;
        return true;
    }
}

/// <summary>The module options projection sent in a bootstrap document.</summary>
public sealed record GuestModuleOptionsSnapshot
{
    /// <summary>Whether the surface is machine-readable.</summary>
    public bool MachineReadable { get; init; }

    /// <summary>Whether the machine surface has a prompt channel.</summary>
    public bool PromptBridge { get; init; }

    /// <summary>Whether the host process is the long-lived daemon.</summary>
    public bool IsDaemon { get; init; }

    /// <summary>Deployment settings; the runtime filters them to <see cref="DeclaredSettings"/>.</summary>
    public IReadOnlyDictionary<string, string> Configuration { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Setting names the module manifest declared.</summary>
    public IReadOnlyList<string> DeclaredSettings { get; init; } = [];
}

/// <summary>The platform snapshot sent in a bootstrap document.</summary>
public sealed record GuestPlatformSnapshot
{
    /// <summary>True on Windows.</summary>
    public bool IsWindows { get; init; }

    /// <summary>True on Linux.</summary>
    public bool IsLinux { get; init; }

    /// <summary>Well-known folders keyed by <see cref="Environment.SpecialFolder"/> name.</summary>
    public IReadOnlyDictionary<string, string> SpecialFolders { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The safe host environment subset exposed to the module.</summary>
    public IReadOnlyDictionary<string, string> EnvironmentVariables { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The host user name.</summary>
    public string UserName { get; init; } = string.Empty;
}

/// <summary>The raw per-user paths sent in a bootstrap document.</summary>
public sealed record GuestPathsSnapshot
{
    /// <summary>The current user's home directory.</summary>
    public required string Home { get; init; }

    /// <summary>Durable application data root.</summary>
    public required string DataHome { get; init; }

    /// <summary>Configuration root.</summary>
    public required string ConfigHome { get; init; }

    /// <summary>Rebuildable cache root.</summary>
    public required string CacheHome { get; init; }

    internal GuestPathsSnapshot WithNormalized(
        string home, string dataHome, string configHome, string cacheHome) =>
        this with
        {
            Home = home,
            DataHome = dataHome,
            ConfigHome = configHome,
            CacheHome = cacheHome,
        };
}

/// <summary>The host identity snapshot sent in a bootstrap document.</summary>
public sealed record GuestHostInfoSnapshot
{
    /// <summary>The running launcher executable or command name.</summary>
    public required string Executable { get; init; }

    /// <summary>The application base directory.</summary>
    public required string BaseDirectory { get; init; }

    /// <summary>The durable product-data root for the active profile.</summary>
    public required string ProductData { get; init; }

    /// <summary>The portable or developer root, when active.</summary>
    public string? ActiveRoot { get; init; }

    /// <summary>The daemon endpoint used by the active profile.</summary>
    public required string DaemonSocket { get; init; }

    /// <summary>True when the host process is the operation daemon.</summary>
    public bool IsDaemon { get; init; }
}

/// <summary>The host product layout sent in a bootstrap document. Values are absolute paths or
/// null for the layouts that omit the corresponding roots.</summary>
public sealed record GuestProductPathsSnapshot
{
    /// <summary>Durable product data root.</summary>
    public required string Data { get; init; }

    /// <summary>User configuration root.</summary>
    public required string Config { get; init; }

    /// <summary>Rebuildable cache root.</summary>
    public required string Cache { get; init; }

    /// <summary>Ephemeral runtime root.</summary>
    public required string RuntimeRoot { get; init; }

    /// <summary>Portable installation root, when active.</summary>
    public string? PortableRoot { get; init; }

    /// <summary>Developer profile root, when active.</summary>
    public string? ProfileRoot { get; init; }

    /// <summary>Installed bundle root, when active.</summary>
    public string? InstallRoot { get; init; }

    /// <summary>Whether daemon endpoint resolution should honor ambient endpoint overrides.</summary>
    public bool ResolveEndpointFromEnvironment { get; init; }
}

/// <summary>Host kernel workspace layout projected into a guest worker. The module still needs an
/// approved root grant for each path it accesses.</summary>
public sealed record GuestWorkspaceSnapshot
{
    /// <summary>Host kernel workspace root.</summary>
    public required string Root { get; init; }

    /// <summary>Explicit content-store root override, when composed.</summary>
    public string? StoreRoot { get; init; }

    /// <summary>Additional content-store roots in lookup order.</summary>
    public IReadOnlyList<string> AdditionalStoreRoots { get; init; } = [];

    /// <summary>Soft byte targets for content-store roots.</summary>
    public IReadOnlyList<GuestStoreCapacitySnapshot> StoreCapacities { get; init; } = [];
}

/// <summary>Soft byte target for one content-store root.</summary>
public sealed record GuestStoreCapacitySnapshot
{
    /// <summary>Absolute content-store root path.</summary>
    public required string Root { get; init; }

    /// <summary>Soft target in bytes.</summary>
    public long CapacityBytes { get; init; }
}

/// <summary>Optional loader provenance for the loaded module generation.</summary>
public sealed record GuestOriginSnapshot
{
    /// <summary>The manifest version string.</summary>
    public string ManifestVersion { get; init; } = "0.0.0";

    /// <summary>The manifest schema version.</summary>
    public int SchemaVersion { get; init; } = ModuleContract.Version;

    /// <summary>The loader generation identifier.</summary>
    public string? GenerationId { get; init; }

    /// <summary>The verification evidence token.</summary>
    public string? Verification { get; init; }
}
