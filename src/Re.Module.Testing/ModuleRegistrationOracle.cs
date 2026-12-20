using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Re.Abi;
using Re.Accounts;
using Re.Application.Doctor;
using Re.Cli;
using Re.Contracts.Commands;
using Re.Host;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Sharing;

namespace Re.Module.Testing;

/// <summary>A registration capture exceeded one of the oracle's explicit bounds. The exception
/// names the JSON path in the capture document and the bound that was exceeded; capture never
/// truncates values or drops collection entries to fit.</summary>
public sealed class ModuleRegistrationBoundException : InvalidOperationException
{
    /// <summary>Creates a bound failure for <paramref name="jsonPath"/>.</summary>
    public ModuleRegistrationBoundException(
        string jsonPath, string bound, long limit, long actual)
        : base($"Registration capture exceeded '{bound}' at {jsonPath}: {actual} > {limit}.")
    {
        ArgumentNullException.ThrowIfNull(jsonPath);
        ArgumentNullException.ThrowIfNull(bound);
        JsonPath = jsonPath;
        Bound = bound;
        Limit = limit;
        Actual = actual;
    }

    /// <summary>The JSON path in the capture document where the bound failed.</summary>
    public string JsonPath { get; }

    /// <summary>The name of the exceeded bound.</summary>
    public string Bound { get; }

    /// <summary>The maximum accepted count or length.</summary>
    public long Limit { get; }

    /// <summary>The observed count or length.</summary>
    public long Actual { get; }
}

/// <summary>An immutable, deterministic canonical snapshot of one or more modules' complete
/// registration graph as observed through <see cref="ModuleTestHost"/> and the real CLI surface.
/// <see cref="CanonicalJson"/> is bounded, ordinal-sorted, and excludes timestamps, generation ids,
/// random ids, live objects and deployment values.</summary>
public sealed record ModuleRegistrationSnapshot(
    int SchemaVersion,
    IReadOnlyList<string> ModuleIds,
    string CanonicalJson)
{
    /// <inheritdoc />
    public override string ToString() => CanonicalJson;
}

/// <summary>Test/build-time parity oracle for module registration. It runs the module through the
/// real <see cref="ModuleTestHost"/>, records every module and plugin declaration made through
/// <see cref="IModuleConfiguration"/> and <see cref="IPluginBuilder"/>, observes direct service
/// registry registrations, then serializes the observed graph as canonical JSON. It is deliberately
/// not a production loader path: no runtime bridge, contract bump or module <c>Configure</c>
/// change is involved.</summary>
public static class ModuleRegistrationOracle
{
    /// <summary>The schema version of the canonical JSON document.</summary>
    public const int SchemaVersion = 1;

    private const int MaxModules = 64;
    private const int MaxTextLength = 1024;
    private const int MaxTypeNameLength = 512;
    private const int MaxValueDepth = 3;
    private const int MaxValueProperties = 24;
    private const int MaxValueEntries = 64;
    private const int MaxValueCollection = 128;
    private const int MaxStringListItems = 256;
    private const int MaxExamplesPerCommand = 128;
    private const int MaxGroupsPerModule = 256;
    private const int MaxPluginsPerModule = 256;
    private const int MaxCommandsPerPlugin = 1024;
    private const int MaxParamsPerCommand = 128;
    private const int MaxExportsPerPlugin = 512;
    private const int MaxImportsPerPlugin = 512;
    private const int MaxComponentsPerPlugin = 256;
    private const int MaxDeclaredPointsPerPlugin = 256;
    private const int MaxDiagnosticsPerPlugin = 2048;
    private const int MaxRegistryItemsPerModule = 1024;
    private const int MaxInterfaces = 256;
    private const int MaxExtensionPoints = 1024;
    private const int MaxContributionsPerPoint = 4096;
    private const int MaxVerdictsPerPoint = 4096;
    private const int MaxCliCommands = 4096;
    private const int MaxDynamicCommands = 4096;
    private const int MaxCliDiagnostics = 1024;
    private const int MaxManifestBytes = 256 * 1024;
    private const int MaxManifestDepth = 64;
    private const int MaxManifestGames = 128;
    private const int MaxStoreIdsPerGame = 128;
    private const int MaxDirectRegistryChanges = 4096;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions CanonicalValueOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    /// <summary>Captures one module through the real host and test CLI path. Manifest metadata
    /// (settings, permissions, capabilities and declarative contributions) is included when
    /// <see cref="ModuleTestHostOptions.ManifestPath"/> names the module's manifest.</summary>
    public static Task<ModuleRegistrationSnapshot> CaptureAsync(
        ILauncherModule module,
        ModuleTestHostOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(module);
        return CaptureAsync(new[] { module }, options, ct);
    }

    /// <summary>Captures a set of modules loaded together through the real host and test CLI
    /// path. Module contributions are attributed to the module that registered them; extension
    /// points and the CLI surface are captured once for the whole observed composition. A
    /// manifest named by <see cref="ModuleTestHostOptions.ManifestPath"/> is attached only when
    /// its id matches one captured module (or when one module is captured).</summary>
    public static async Task<ModuleRegistrationSnapshot> CaptureAsync(
        IReadOnlyList<ILauncherModule> modules,
        ModuleTestHostOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(modules);
        if (modules.Count == 0)
            throw new ArgumentException("At least one module is required.", nameof(modules));
        for (var index = 0; index < modules.Count; index++)
            ArgumentNullException.ThrowIfNull(modules[index], $"{nameof(modules)}[{index}]");
        EnsureCount(modules.Count, MaxModules, "$.modules", nameof(MaxModules));

        options ??= new ModuleTestHostOptions();
        var observation = new DirectRegistryObservation();
        var effectiveOptions = PrepareOptions(options, observation);
        var recorders = new List<ModuleRecorder>(modules.Count);
        var wrappers = new List<CapturingModule>(modules.Count);
        foreach (var module in modules)
        {
            var recorder = new ModuleRecorder();
            recorders.Add(recorder);
            wrappers.Add(new CapturingModule(module, recorder, observation));
        }

        await using var host = await ModuleTestHost.StartAsync(
            wrappers.Cast<ILauncherModule>().ToArray(), effectiveOptions, ct)
            .ConfigureAwait(false);

        var hostSnapshot = host.Host.SnapshotRegistration();
        var pluginById = hostSnapshot.Plugins.ToDictionary(
            plugin => plugin.Id.Value, StringComparer.Ordinal);
        var moduleOptions = host.Services.Find<ModuleOptions>();
        var declaredSettings = moduleOptions is null
            ? []
            : moduleOptions.DeclaredSettings.Order(StringComparer.Ordinal).ToArray();
        var sortedRecorders = recorders
            .OrderBy(recorder => recorder.Id, StringComparer.Ordinal)
            .ThenBy(
                recorder => string.Join(
                    '\u001f', recorder.PluginIds.Order(StringComparer.Ordinal)),
                StringComparer.Ordinal)
            .ToList();

        var modulePluginIds = recorders
            .SelectMany(recorder => recorder.PluginIds)
            .ToHashSet(StringComparer.Ordinal);
        var modulePlugins = hostSnapshot.Plugins
            .Where(plugin => modulePluginIds.Contains(plugin.Id.Value))
            .ToList();
        var extensionPoints = BuildExtensionPoints(
            modulePlugins, hostSnapshot.ExtensionPoints, "$.extensionPoints");
        var cliSurface = CaptureSurface(host.Surface, "$.cliSurface");

        var captures = new List<ModuleCapture>(sortedRecorders.Count);
        for (var index = 0; index < sortedRecorders.Count; index++)
        {
            var recorder = sortedRecorders[index];
            var modulePath = IndexPath("$.modules", index);
            ManifestCapture? manifest = null;
            if (!string.IsNullOrWhiteSpace(options.ManifestPath))
            {
                var parsed = ReadManifest(options.ManifestPath, modulePath + ".manifest");
                if (parsed is not null
                    && (sortedRecorders.Count == 1
                        || string.Equals(parsed.Id, recorder.Id, StringComparison.Ordinal)))
                {
                    manifest = parsed;
                }
            }
            captures.Add(recorder.Build(
                pluginById, declaredSettings, manifest, modulePath));
        }

        var document = new CaptureDocument(
            SchemaVersion,
            captures,
            extensionPoints,
            cliSurface);
        var json = JsonSerializer.Serialize(document, SerializerOptions) + "\n";
        var moduleIds = captures.Select(module => module.Id).ToArray();
        return new ModuleRegistrationSnapshot(SchemaVersion, moduleIds, json);
    }

    private static ModuleTestHostOptions PrepareOptions(
        ModuleTestHostOptions options, DirectRegistryObservation observation)
    {
        var services = options.Services?.Fork() ?? new ModuleServices();
        var inner = services.Find<IGameStatusRegistry>() ?? new GameStatusRegistry();
        services.ReplaceForHost<IGameStatusRegistry>(
            new ObservingGameStatusRegistry(inner, observation));
        return options with { Services = services };
    }

    private static ModuleRegistrationBoundException Boundary(
        string jsonPath, string bound, long limit, long actual) =>
        new(jsonPath, bound, limit, actual);

    private static void EnsureCount(
        int actual, int limit, string path, string bound)
    {
        if (actual > limit)
            throw Boundary(path, bound, limit, actual);
    }

    private static string IndexPath(string path, int index) => $"{path}[{index}]";

    private static string BoundText(string? value, string path)
    {
        if (value is null)
            return string.Empty;
        if (value.Length > MaxTextLength)
            throw Boundary(path, nameof(MaxTextLength), MaxTextLength, value.Length);
        return value;
    }

    private static string? BoundOptionalText(string? value, string path) =>
        value is null ? null : BoundText(value, path);

    private static string TypeName(Type type, string path)
    {
        var name = BuildTypeName(type, path);
        if (name.Length > MaxTypeNameLength)
            throw Boundary(path, nameof(MaxTypeNameLength), MaxTypeNameLength, name.Length);
        return name;
    }

    private static string BuildTypeName(Type type, string path)
    {
        if (type.IsArray)
            return BuildTypeName(type.GetElementType()!, path) + "[]";
        if (type.IsByRef)
            return BuildTypeName(type.GetElementType()!, path) + "&";
        if (type.IsGenericParameter)
            return type.Name;
        if (!type.IsGenericType)
            return type.FullName ?? type.Name;
        var definition = type.GetGenericTypeDefinition();
        var name = definition.FullName ?? definition.Name;
        var tick = name.IndexOf('`', StringComparison.Ordinal);
        if (tick >= 0)
            name = name[..tick];
        return name
            + "<"
            + string.Join(", ", type.GetGenericArguments().Select(argument => BuildTypeName(argument, path)))
            + ">";
    }

    private static string RawTypeKey(Type type) => type.FullName ?? type.Name;

    private static string EnumText(Enum value)
    {
        var type = value.GetType();
        if (!type.IsDefined(typeof(FlagsAttribute), inherit: false))
        {
            return Enum.GetName(type, value)
                ?? Convert.ToUInt64(value, CultureInfo.InvariantCulture)
                    .ToString(CultureInfo.InvariantCulture);
        }
        var raw = Convert.ToUInt64(value, CultureInfo.InvariantCulture);
        if (raw == 0)
            return Enum.GetName(type, value) ?? "0";
        var parts = new List<string>();
        foreach (var name in Enum.GetNames(type).OrderBy(item => item, StringComparer.Ordinal))
        {
            var member = (Enum)Enum.Parse(type, name);
            var bits = Convert.ToUInt64(member, CultureInfo.InvariantCulture);
            if (bits != 0 && (raw & bits) == bits)
                parts.Add(name);
        }
        return parts.Count == 0
            ? raw.ToString(CultureInfo.InvariantCulture)
            : string.Join(", ", parts);
    }

    private static List<TOut> ProjectSorted<TIn, TOut>(
        IEnumerable<TIn> source,
        Comparison<TIn> comparison,
        int limit,
        string path,
        string boundName,
        Func<TIn, string, TOut> project)
    {
        var items = source.ToList();
        items.Sort(comparison);
        EnsureCount(items.Count, limit, path, boundName);
        var result = new List<TOut>(items.Count);
        for (var index = 0; index < items.Count; index++)
            result.Add(project(items[index], IndexPath(path, index)));
        return result;
    }

    private static List<string> ProjectSortedTexts(
        IEnumerable<string?> source, int limit, string path, string boundName)
    {
        var items = source.ToList();
        items.Sort(StringComparer.Ordinal);
        EnsureCount(items.Count, limit, path, boundName);
        var result = new List<string>(items.Count);
        for (var index = 0; index < items.Count; index++)
            result.Add(BoundText(items[index], IndexPath(path, index)));
        return result;
    }

    private static List<string> ProjectOrderedTexts(
        IEnumerable<string?> source, int limit, string path, string boundName)
    {
        var items = source.ToList();
        EnsureCount(items.Count, limit, path, boundName);
        var result = new List<string>(items.Count);
        for (var index = 0; index < items.Count; index++)
            result.Add(BoundText(items[index], IndexPath(path, index)));
        return result;
    }

    private static List<string> ProjectSortedTypes(
        IEnumerable<Type> source, int limit, string path, string boundName)
    {
        var items = source.ToList();
        items.Sort((left, right) =>
            string.CompareOrdinal(RawTypeKey(left), RawTypeKey(right)));
        EnsureCount(items.Count, limit, path, boundName);
        var result = new List<string>(items.Count);
        for (var index = 0; index < items.Count; index++)
            result.Add(TypeName(items[index], IndexPath(path, index)));
        return result;
    }

    private static List<ExtensionPointCapture> BuildExtensionPoints(
        IReadOnlyList<HostPluginRegistration> plugins,
        IReadOnlyList<HostExtensionPointRegistration> hostPoints,
        string path)
    {
        var pointById = hostPoints.ToDictionary(point => point.Id.Value, StringComparer.Ordinal);
        var contributionTypes = new Dictionary<string, Type>(StringComparer.Ordinal);
        var contributionsByPoint =
            new Dictionary<string, List<HostStaticContribution>>(StringComparer.Ordinal);

        foreach (var plugin in plugins)
        {
            foreach (var declaration in plugin.DeclaredExtensionPoints)
            {
                contributionTypes.TryAdd(
                    declaration.Id.Value, declaration.ContributionType);
            }
            foreach (var contribution in plugin.StaticContributions)
            {
                var point = contribution.Point.Value;
                contributionTypes.TryAdd(point, contribution.ContributionType);
                if (!contributionsByPoint.TryGetValue(point, out var list))
                    contributionsByPoint[point] = list = [];
                list.Add(contribution);
            }
        }

        var pointIds = new SortedSet<string>(contributionTypes.Keys, StringComparer.Ordinal);
        pointIds.UnionWith(contributionsByPoint.Keys);
        EnsureCount(pointIds.Count, MaxExtensionPoints, path, nameof(MaxExtensionPoints));
        var pluginIds = plugins.Select(plugin => plugin.Id.Value).ToHashSet(StringComparer.Ordinal);
        var captures = new List<ExtensionPointCapture>(pointIds.Count);
        var pointIndex = 0;
        foreach (var pointId in pointIds)
        {
            var pointPath = IndexPath(path, pointIndex++);
            pointById.TryGetValue(pointId, out var hostPoint);
            contributionsByPoint.TryGetValue(pointId, out var contributions);
            var contributionList = ProjectSorted(
                contributions ?? [],
                CompareHostContributions,
                MaxContributionsPerPoint,
                pointPath + ".contributions",
                nameof(MaxContributionsPerPoint),
                (contribution, contributionPath) =>
                    ToContributionCapture(contribution, contributionPath));

            var rawVerdicts = new List<ContributionStatus>();
            if (hostPoint is not null)
            {
                foreach (var verdict in hostPoint.Verdicts)
                {
                    if (pluginIds.Contains(verdict.Source.Value))
                        rawVerdicts.Add(verdict);
                }
            }
            var verdicts = ProjectSorted(
                rawVerdicts,
                CompareContributionStatuses,
                MaxVerdictsPerPoint,
                pointPath + ".verdicts",
                nameof(MaxVerdictsPerPoint),
                (verdict, verdictPath) => ToVerdictCapture(verdict, verdictPath));

            var contributionType = hostPoint is null
                ? contributionTypes[pointId]
                : hostPoint.ContributionType;
            captures.Add(new ExtensionPointCapture(
                BoundText(pointId, pointPath + ".id"),
                hostPoint is not null,
                TypeName(contributionType, pointPath + ".contributionType"),
                hostPoint is null
                    ? null
                    : ToPolicyCapture(hostPoint.Policy),
                hostPoint is null
                    ? null
                    : BoundText(hostPoint.DeclaredBy.Value, pointPath + ".declaredBy"),
                hostPoint is null ? null : EnumText(hostPoint.Status),
                contributionList,
                verdicts));
        }
        return captures;
    }

    private static int CompareHostContributions(
        HostStaticContribution left, HostStaticContribution right)
    {
        var result = left.DeclarationIndex.CompareTo(right.DeclarationIndex);
        if (result != 0)
            return result;
        result = string.CompareOrdinal(left.Source.Value, right.Source.Value);
        if (result != 0)
            return result;
        result = string.CompareOrdinal(
            RawTypeKey(left.ContributionType), RawTypeKey(right.ContributionType));
        if (result != 0)
            return result;
        result = left.Meta.Priority.CompareTo(right.Meta.Priority);
        if (result != 0)
            return result;
        result = string.CompareOrdinal(
            left.Meta.Description ?? string.Empty, right.Meta.Description ?? string.Empty);
        if (result != 0)
            return result;
        return left.IsLazy.CompareTo(right.IsLazy);
    }

    private static int CompareContributionStatuses(
        ContributionStatus left, ContributionStatus right)
    {
        var result = string.CompareOrdinal(left.Source.Value, right.Source.Value);
        if (result != 0)
            return result;
        result = string.CompareOrdinal(left.Point.Value, right.Point.Value);
        if (result != 0)
            return result;
        result = left.Verdict.CompareTo(right.Verdict);
        if (result != 0)
            return result;
        result = string.CompareOrdinal(
            left.ReasonCode ?? string.Empty, right.ReasonCode ?? string.Empty);
        return result != 0
            ? result
            : string.CompareOrdinal(left.Reason ?? string.Empty, right.Reason ?? string.Empty);
    }

    private static CliSurfaceCapture CaptureSurface(ReCliSurface surface, string path)
    {
        var commands = ProjectSorted(
            surface.Commands,
            (left, right) =>
            {
                var result = string.CompareOrdinal(
                    left.CommandId.Value, right.CommandId.Value);
                if (result != 0)
                    return result;
                result = string.CompareOrdinal(left.RespectId.Value, right.RespectId.Value);
                return result != 0
                    ? result
                    : string.CompareOrdinal(left.PluginId.Value, right.PluginId.Value);
            },
            MaxCliCommands,
            path + ".commands",
            nameof(MaxCliCommands),
            (command, commandPath) => new CliCommandCapture(
                BoundText(command.PluginId.Value, commandPath + ".plugin"),
                BoundText(command.CommandId.Value, commandPath + ".id"),
                BoundText(command.RespectId.Value, commandPath + ".route"),
                ProjectOrderedTexts(
                    command.Path, MaxStringListItems, commandPath + ".path",
                    nameof(MaxStringListItems)),
                ToDeclarationCapture(command.Declaration, commandPath + ".declaration")));

        var dynamicCommands = ProjectSorted(
            surface.DynamicCommands,
            (left, right) =>
            {
                var result = string.CompareOrdinal(
                    left.Declaration.Id.Value, right.Declaration.Id.Value);
                if (result != 0)
                    return result;
                result = string.CompareOrdinal(left.Source.Id, right.Source.Id);
                if (result != 0)
                    return result;
                result = string.CompareOrdinal(left.Source.CommandRoot, right.Source.CommandRoot);
                return result != 0
                    ? result
                    : string.CompareOrdinal(left.RespectId.Value, right.RespectId.Value);
            },
            MaxDynamicCommands,
            path + ".dynamicCommands",
            nameof(MaxDynamicCommands),
            (command, commandPath) => new CliDynamicCommandCapture(
                BoundText(command.Source.Id, commandPath + ".source"),
                BoundText(command.Source.CommandRoot, commandPath + ".sourceRoot"),
                BoundText(command.Declaration.Id.Value, commandPath + ".id"),
                BoundText(command.RespectId.Value, commandPath + ".route"),
                ProjectOrderedTexts(
                    command.Path, MaxStringListItems, commandPath + ".path",
                    nameof(MaxStringListItems)),
                ToDeclarationCapture(command.Declaration, commandPath + ".declaration")));

        var diagnostics = ProjectSorted(
            surface.Diagnostics,
            (left, right) =>
            {
                var result = string.CompareOrdinal(left.Code, right.Code);
                if (result != 0)
                    return result;
                result = string.CompareOrdinal(
                    EnumText(left.Severity), EnumText(right.Severity));
                if (result != 0)
                    return result;
                result = string.CompareOrdinal(left.Message, right.Message);
                if (result != 0)
                    return result;
                return string.CompareOrdinal(left.Target ?? string.Empty, right.Target ?? string.Empty);
            },
            MaxCliDiagnostics,
            path + ".diagnostics",
            nameof(MaxCliDiagnostics),
            (diagnostic, diagnosticPath) => new CliDiagnosticCapture(
                BoundText(diagnostic.Code, diagnosticPath + ".code"),
                EnumText(diagnostic.Severity),
                BoundText(diagnostic.Message, diagnosticPath + ".message"),
                BoundOptionalText(diagnostic.Target, diagnosticPath + ".target")));

        return new CliSurfaceCapture(commands, dynamicCommands, diagnostics);
    }

    private static PluginCapture CapturePlugin(HostPluginRegistration plugin, string path)
    {
        var commands = ProjectSorted(
            plugin.Commands,
            (left, right) =>
            {
                var result = string.CompareOrdinal(
                    left.Declaration.Id.Value, right.Declaration.Id.Value);
                return result != 0
                    ? result
                    : string.CompareOrdinal(
                        RawTypeKey(left.CommandType), RawTypeKey(right.CommandType));
            },
            MaxCommandsPerPlugin,
            path + ".commands",
            nameof(MaxCommandsPerPlugin),
            (command, commandPath) => ToCommandCapture(command, commandPath));

        var exports = ProjectSortedTypes(
            plugin.Exports,
            MaxExportsPerPlugin,
            path + ".exports",
            nameof(MaxExportsPerPlugin));

        var imports = ProjectSorted(
            plugin.Imports,
            (left, right) =>
            {
                var result = string.CompareOrdinal(
                    RawTypeKey(left.ServiceType), RawTypeKey(right.ServiceType));
                if (result != 0)
                    return result;
                result = left.Policy.CompareTo(right.Policy);
                return result != 0 ? result : left.Available.CompareTo(right.Available);
            },
            MaxImportsPerPlugin,
            path + ".imports",
            nameof(MaxImportsPerPlugin),
            (import, importPath) => new ImportCapture(
                TypeName(import.ServiceType, importPath + ".service"),
                EnumText(import.Policy),
                import.Available));

        var components = ProjectSorted(
            plugin.Components,
            (left, right) =>
            {
                var result = string.CompareOrdinal(left.Id, right.Id);
                if (result != 0)
                    return result;
                result = string.CompareOrdinal(
                    RawTypeKey(left.ComponentType), RawTypeKey(right.ComponentType));
                return result != 0
                    ? result
                    : left.CurrentVersion.CompareTo(right.CurrentVersion);
            },
            MaxComponentsPerPlugin,
            path + ".components",
            nameof(MaxComponentsPerPlugin),
            (component, componentPath) => new ComponentCapture(
                BoundText(component.Id, componentPath + ".id"),
                TypeName(component.ComponentType, componentPath + ".type"),
                component.CurrentVersion,
                component.Repair,
                component.SilentRepair,
                component.HasMigration));

        var declared = ProjectSorted(
            plugin.DeclaredExtensionPoints,
            (left, right) =>
            {
                var result = string.CompareOrdinal(left.Id.Value, right.Id.Value);
                return result != 0
                    ? result
                    : string.CompareOrdinal(
                        RawTypeKey(left.ContributionType), RawTypeKey(right.ContributionType));
            },
            MaxDeclaredPointsPerPlugin,
            path + ".declaredExtensionPoints",
            nameof(MaxDeclaredPointsPerPlugin),
            (declaration, declarationPath) => new ExtensionPointDeclarationCapture(
                BoundText(declaration.Id.Value, declarationPath + ".id"),
                TypeName(declaration.ContributionType, declarationPath + ".contributionType"),
                ToPolicyCapture(declaration.Policy)));

        var permissions = ProjectSortedTexts(
            plugin.GrantedPermissions.Select(permission => permission.Value),
            MaxStringListItems,
            path + ".grantedPermissions",
            nameof(MaxStringListItems));

        var diagnostics = ProjectSorted(
            plugin.Diagnostics,
            CompareContributionStatuses,
            MaxDiagnosticsPerPlugin,
            path + ".diagnostics",
            nameof(MaxDiagnosticsPerPlugin),
            (diagnostic, diagnosticPath) => ToVerdictCapture(diagnostic, diagnosticPath));

        return new PluginCapture(
            BoundText(plugin.Id.Value, path + ".id"),
            TypeName(plugin.PluginType, path + ".type"),
            EnumText(plugin.Trust),
            EnumText(plugin.State),
            commands,
            exports,
            imports,
            components,
            declared,
            permissions,
            diagnostics);
    }

    private static CommandCapture ToCommandCapture(
        HostCommandRegistration command, string path) =>
        new(
            BoundText(command.Declaration.Id.Value, path + ".id"),
            BoundText(command.CommandType.Name, path + ".name"),
            TypeName(command.CommandType, path + ".type"),
            TypeName(command.InputType, path + ".inputType"),
            TypeName(command.OutputType, path + ".outputType"),
            BoundOptionalText(command.Declaration.PayloadType, path + ".payloadName"),
            command.PayloadType is null
                ? null
                : TypeName(command.PayloadType, path + ".payloadContract"),
            command.CompleterConfigType is null
                ? null
                : TypeName(command.CompleterConfigType, path + ".completerConfigType"),
            ToDeclarationCapture(command.Declaration, path + ".declaration"));

    private static CommandDeclarationCapture ToDeclarationCapture(
        CommandDeclaration declaration, string path)
    {
        var paramPath = path + ".params";
        EnsureCount(declaration.Params.Count, MaxParamsPerCommand, paramPath, nameof(MaxParamsPerCommand));
        var parameters = new List<ParamCapture>(declaration.Params.Count);
        for (var index = 0; index < declaration.Params.Count; index++)
        {
            parameters.Add(ToParamCapture(
                declaration.Params[index], IndexPath(paramPath, index)));
        }
        List<string>? examples = null;
        if (declaration.Examples is not null)
        {
            examples = ProjectOrderedTexts(
                declaration.Examples,
                MaxExamplesPerCommand,
                path + ".examples",
                nameof(MaxExamplesPerCommand));
        }
        return new CommandDeclarationCapture(
            BoundText(declaration.Id.Value, path + ".id"),
            BoundOptionalText(declaration.Summary, path + ".summary"),
            EnumText(declaration.Stability),
            parameters,
            BoundOptionalText(declaration.Description, path + ".description"),
            examples,
            EnumText(declaration.Execution),
            BoundOptionalText(declaration.Preflight, path + ".preflight"),
            BoundOptionalText(declaration.PayloadType, path + ".payloadType"),
            EnumText(declaration.Visibility));
    }

    private static ParamCapture ToParamCapture(ParamDeclaration parameter, string path) =>
        new(
            BoundText(parameter.Name, path + ".name"),
            EnumText(parameter.Kind),
            EnumText(parameter.WireType),
            parameter.Required,
            parameter.Position,
            BoundOptionalText(parameter.LongName, path + ".longName"),
            BoundOptionalText(parameter.ShortName, path + ".shortName"),
            BoundOptionalText(parameter.Help, path + ".help"),
            BoundOptionalText(parameter.CompleterTypeName, path + ".completerTypeName"),
            parameter.Dependencies is null
                ? null
                : ProjectOrderedTexts(
                    parameter.Dependencies, MaxStringListItems, path + ".dependencies",
                    nameof(MaxStringListItems)),
            BoundOptionalText(parameter.IdTypeName, path + ".idTypeName"),
            parameter.EnumValues is null
                ? null
                : ProjectOrderedTexts(
                    parameter.EnumValues, MaxStringListItems, path + ".enumValues",
                    nameof(MaxStringListItems)),
            EnumText(parameter.Effect),
            parameter.Requires is null
                ? null
                : ProjectOrderedTexts(
                    parameter.Requires, MaxStringListItems, path + ".requires",
                    nameof(MaxStringListItems)),
            EnumText(parameter.Control));

    private static PolicyCapture ToPolicyCapture(ExtensionPointPolicy policy) =>
        new(
            EnumText(policy.Cardinality),
            EnumText(policy.Ordering),
            EnumText(policy.Conflict),
            EnumText(policy.MinimumTrust),
            EnumText(policy.Wire));

    private static ContributionCapture ToContributionCapture(
        HostStaticContribution contribution, string path)
    {
        var valueType = contribution.IsLazy
            ? TypeName(contribution.ContributionType, path + ".valueType")
            : contribution.Value is null
                ? TypeName(contribution.ContributionType, path + ".valueType")
                : TypeName(contribution.Value.GetType(), path + ".valueType");
        return new ContributionCapture(
            BoundText(contribution.Point.Value, path + ".point"),
            TypeName(contribution.ContributionType, path + ".contributionType"),
            BoundText(contribution.Source.Value, path + ".source"),
            contribution.DeclarationIndex,
            contribution.IsLazy,
            contribution.Meta.Priority,
            BoundOptionalText(contribution.Meta.Description, path + ".description"),
            valueType,
            contribution.IsLazy
                ? null
                : DescribeValue(contribution.Value, path + ".value"));
    }

    private static DiagnosticVerdictCapture ToVerdictCapture(
        ContributionStatus verdict, string path) =>
        new(
            BoundText(verdict.Point.Value, path + ".point"),
            BoundText(verdict.Source.Value, path + ".source"),
            EnumText(verdict.Verdict),
            BoundOptionalText(verdict.ReasonCode, path + ".reasonCode"),
            BoundOptionalText(verdict.Reason, path + ".reason"));

    private static JsonNode? DescribeValue(object? value, string path, int depth = 0)
    {
        if (value is null)
            return null;
        switch (value)
        {
            case string text:
                return JsonValue.Create(BoundText(text, path));
            case bool boolean:
                return JsonValue.Create(boolean);
            case char character:
                return JsonValue.Create(character.ToString());
            case sbyte number:
                return JsonValue.Create(number);
            case byte number:
                return JsonValue.Create(number);
            case short number:
                return JsonValue.Create(number);
            case ushort number:
                return JsonValue.Create(number);
            case int number:
                return JsonValue.Create(number);
            case uint number:
                return JsonValue.Create(number);
            case long number:
                return JsonValue.Create(number);
            case ulong number:
                return JsonValue.Create(number);
            case decimal number:
                return JsonValue.Create(number);
            case float number when float.IsFinite(number):
                return JsonValue.Create(number);
            case double number when double.IsFinite(number):
                return JsonValue.Create(number);
            case float number:
                return NonFinite(number);
            case double number:
                return NonFinite(number);
            case Enum enumValue:
                return JsonValue.Create(EnumText(enumValue));
            case Guid:
                return new JsonObject { ["kind"] = "guid" };
            case DateTime or DateTimeOffset:
                return new JsonObject { ["kind"] = "timestamp" };
            case TimeSpan span:
                return new JsonObject { ["kind"] = "duration", ["ticks"] = span.Ticks };
            case Type typeValue:
                return new JsonObject
                {
                    ["kind"] = "type",
                    ["name"] = TypeName(typeValue, path + ".name"),
                };
            case Delegate:
                return new JsonObject
                {
                    ["kind"] = "delegate",
                    ["type"] = TypeName(value.GetType(), path + ".type"),
                };
        }

        if (depth >= MaxValueDepth)
            throw Boundary(path, nameof(MaxValueDepth), MaxValueDepth, depth + 1);

        if (value is IDictionary nonGeneric)
            return DescribeNonGenericDictionary(nonGeneric, path, depth);

        var type = value.GetType();
        if (IsGenericDictionary(type))
            return DescribeGenericDictionary((IEnumerable)value, path, depth);

        if (value is IEnumerable enumerable)
            return DescribeEnumerable(enumerable, IsUnorderedCollection(type), path, depth);

        if (!IsProjectableValueType(type))
            return OpaqueType(type, path);

        var properties = type
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.CanRead
                && property.GetMethod is { IsPublic: true }
                && property.GetIndexParameters().Length == 0)
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .ToList();
        EnsureCount(
            properties.Count, MaxValueProperties, path, nameof(MaxValueProperties));
        var projected = new JsonObject();
        foreach (var property in properties)
        {
            if (IsSensitiveName(property.Name))
                continue;
            var propertyValue = property.GetValue(value);
            var propertyName = JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            projected[propertyName] = DescribeValue(
                propertyValue, path + "." + propertyName, depth + 1);
        }
        return projected.Count == 0 ? OpaqueType(type, path) : projected;
    }

    private static JsonNode NonFinite(float value) => new JsonObject
    {
        ["kind"] = "non-finite",
        ["value"] = float.IsNaN(value)
            ? "NaN"
            : float.IsPositiveInfinity(value) ? "PositiveInfinity" : "NegativeInfinity",
    };

    private static JsonNode NonFinite(double value) => new JsonObject
    {
        ["kind"] = "non-finite",
        ["value"] = double.IsNaN(value)
            ? "NaN"
            : double.IsPositiveInfinity(value) ? "PositiveInfinity" : "NegativeInfinity",
    };

    private static JsonObject OpaqueType(Type type, string path) => new()
    {
        ["kind"] = "opaque",
        ["type"] = TypeName(type, path),
    };

    private static JsonNode DescribeNonGenericDictionary(
        IDictionary dictionary, string path, int depth)
    {
        EnsureCount(dictionary.Count, MaxValueEntries, path, nameof(MaxValueEntries));
        var entries = new List<(string SortKey, JsonNode? Key, JsonNode? Value)>();
        var index = 0;
        foreach (DictionaryEntry entry in dictionary)
        {
            var entryPath = IndexPath(path, index++);
            var key = DescribeValue(entry.Key, entryPath + ".key", depth + 1);
            var value = DescribeValue(entry.Value, entryPath + ".value", depth + 1);
            entries.Add((
                CanonicalText(key) + "\u001f" + CanonicalText(value), key, value));
        }
        entries.Sort((left, right) => string.CompareOrdinal(left.SortKey, right.SortKey));
        return ToDictionaryArray(entries);
    }

    private static JsonNode DescribeGenericDictionary(
        IEnumerable dictionary, string path, int depth)
    {
        var entries = new List<(string SortKey, JsonNode? Key, JsonNode? Value)>();
        var index = 0;
        foreach (var item in dictionary)
        {
            if (item is null)
                continue;
            if (entries.Count >= MaxValueEntries)
                throw Boundary(path, nameof(MaxValueEntries), MaxValueEntries, index + 1);
            var itemType = item.GetType();
            var keyProperty = itemType.GetProperty("Key");
            var valueProperty = itemType.GetProperty("Value");
            if (keyProperty is null || valueProperty is null)
                throw new InvalidOperationException(
                    $"Dictionary entry '{TypeName(itemType, path)}' lost its Key/Value pair.");
            var entryPath = IndexPath(path, index++);
            var key = DescribeValue(
                keyProperty.GetValue(item), entryPath + ".key", depth + 1);
            var value = DescribeValue(
                valueProperty.GetValue(item), entryPath + ".value", depth + 1);
            entries.Add((
                CanonicalText(key) + "\u001f" + CanonicalText(value), key, value));
        }
        entries.Sort((left, right) => string.CompareOrdinal(left.SortKey, right.SortKey));
        return ToDictionaryArray(entries);
    }

    private static JsonArray ToDictionaryArray(
        List<(string SortKey, JsonNode? Key, JsonNode? Value)> entries)
    {
        var array = new JsonArray();
        foreach (var (_, key, value) in entries)
        {
            var entry = new JsonObject();
            entry["key"] = key;
            entry["value"] = value;
            array.Add(entry);
        }
        return array;
    }

    private static JsonArray DescribeEnumerable(
        IEnumerable enumerable, bool unordered, string path, int depth)
    {
        var items = new List<(string SortKey, JsonNode? Node)>();
        var index = 0;
        foreach (var item in enumerable)
        {
            if (items.Count >= MaxValueCollection)
                throw Boundary(
                    path, nameof(MaxValueCollection), MaxValueCollection, index + 1);
            var node = DescribeValue(item, IndexPath(path, index++), depth + 1);
            items.Add((CanonicalText(node), node));
        }
        if (unordered)
        {
            items.Sort((left, right) => string.CompareOrdinal(left.SortKey, right.SortKey));
        }
        var array = new JsonArray();
        foreach (var (_, node) in items)
            array.Add(node);
        return array;
    }

    private static string CanonicalText(JsonNode? node) =>
        node is null ? "null" : node.ToJsonString(CanonicalValueOptions);

    private static bool IsGenericDictionary(Type type)
    {
        if (typeof(IDictionary).IsAssignableFrom(type))
            return false;
        foreach (var candidate in type.GetInterfaces())
        {
            if (!candidate.IsGenericType)
                continue;
            var definition = candidate.GetGenericTypeDefinition();
            if (definition == typeof(IDictionary<,>)
                || definition == typeof(IReadOnlyDictionary<,>))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsUnorderedCollection(Type type)
    {
        if (type.IsArray)
            return false;
        foreach (var candidate in type.GetInterfaces())
        {
            if (!candidate.IsGenericType)
                continue;
            var definition = candidate.GetGenericTypeDefinition();
            if (definition == typeof(ISet<>)
                || definition == typeof(IReadOnlySet<>)
                || (definition.FullName ?? string.Empty)
                    .StartsWith("System.Collections.Immutable.IImmutableSet`", StringComparison.Ordinal))
            {
                return true;
            }
        }
        var ns = type.Namespace ?? string.Empty;
        var name = type.Name;
        return (ns == "System.Collections.Generic"
                && (name.StartsWith("HashSet`", StringComparison.Ordinal)
                    || name.StartsWith("SortedSet`", StringComparison.Ordinal)))
            || (ns == "System.Collections.Frozen"
                && name.StartsWith("FrozenSet`", StringComparison.Ordinal))
            || (ns == "System.Collections.Immutable"
                && (name.StartsWith("ImmutableHashSet`", StringComparison.Ordinal)
                    || name.StartsWith("ImmutableSortedSet`", StringComparison.Ordinal)))
            || (ns == "System.Collections.Concurrent"
                && name.StartsWith("ConcurrentBag`", StringComparison.Ordinal));
    }

    private static bool IsProjectableValueType(Type type)
    {
        if (type.IsValueType)
        {
            return type.Namespace is { } valueNamespace
                && valueNamespace.StartsWith("Re.", StringComparison.Ordinal);
        }
        if (type.GetMethod(
                "<Clone>$",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) is not null)
        {
            return true;
        }
        return type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false);
    }

    private static bool IsSensitiveName(string name)
    {
        var lower = name.ToLowerInvariant();
        return lower.Contains("secret", StringComparison.Ordinal)
            || lower.Contains("password", StringComparison.Ordinal)
            || lower.Contains("credential", StringComparison.Ordinal)
            || lower.Contains("token", StringComparison.Ordinal)
            || lower.Contains("apikey", StringComparison.Ordinal)
            || lower.Contains("api_key", StringComparison.Ordinal)
            || lower.Contains("privatekey", StringComparison.Ordinal)
            || lower.Contains("accesskey", StringComparison.Ordinal)
            || lower.Contains("connectionstring", StringComparison.Ordinal)
            || lower.Contains("path", StringComparison.Ordinal)
            || lower.Contains("directory", StringComparison.Ordinal)
            || lower.Contains("root", StringComparison.Ordinal)
            || lower.Contains("socket", StringComparison.Ordinal)
            || lower.Contains("endpoint", StringComparison.Ordinal);
    }

    private static List<string> ReadStringList(
        JsonElement root, string property, string path)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty(property, out var element)
            || element.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        var raw = new List<string>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } text)
                raw.Add(text);
        }
        return ProjectSortedTexts(
            raw, MaxStringListItems, path, nameof(MaxStringListItems));
    }

    private static string? ReadString(JsonElement root, string property, string path) =>
        root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
            ? BoundOptionalText(value.GetString(), path)
            : null;

    private static int? ReadInt(JsonElement root, string property, string path)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty(property, out var value)
            || value.ValueKind != JsonValueKind.Number)
        {
            return null;
        }
        if (!value.TryGetInt32(out var number))
            throw new InvalidOperationException(
                $"Manifest field '{property}' at {path} is not a 32-bit integer.");
        return number;
    }

    private static ManifestCapture? ReadManifest(string? manifestPath, string capturePath)
    {
        if (string.IsNullOrWhiteSpace(manifestPath))
            return null;
        var path = Directory.Exists(manifestPath)
            ? Path.Combine(manifestPath, "module.json")
            : manifestPath;
        if (!File.Exists(path))
            return null;
        var info = new FileInfo(path);
        if (info.Length > MaxManifestBytes)
            throw Boundary(
                capturePath, nameof(MaxManifestBytes), MaxManifestBytes, info.Length);
        var text = File.ReadAllText(path, Encoding.UTF8);
        if (text.Length > MaxManifestBytes)
            throw Boundary(
                capturePath, nameof(MaxManifestBytes), MaxManifestBytes, text.Length);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                MaxDepth = MaxManifestDepth,
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false,
            });
        }
        catch (JsonException exception) when (
            exception.Message.Contains("depth", StringComparison.OrdinalIgnoreCase))
        {
            throw Boundary(
                capturePath, nameof(MaxManifestDepth), MaxManifestDepth, MaxManifestDepth + 1);
        }

        using (document)
        {
            var root = document.RootElement;
            ManifestContributesCapture? contributes = null;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("contributes", out var contributesElement)
                && contributesElement.ValueKind == JsonValueKind.Object)
            {
                var contributesPath = capturePath + ".contributes";
                var rawGames = new List<RawManifestGame>();
                if (contributesElement.TryGetProperty("games", out var gamesElement)
                    && gamesElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var game in gamesElement.EnumerateArray())
                    {
                        if (game.ValueKind != JsonValueKind.Object)
                            continue;
                        var rawStoreIds = new List<(string Provider, string Id)>();
                        if (game.TryGetProperty("storeIds", out var storeIdsElement)
                            && storeIdsElement.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var entry in storeIdsElement.EnumerateObject())
                            {
                                var id = entry.Value.ValueKind == JsonValueKind.String
                                    ? entry.Value.GetString() ?? string.Empty
                                    : entry.Value.GetRawText();
                                rawStoreIds.Add((entry.Name, id));
                            }
                        }
                        rawStoreIds.Sort((left, right) =>
                        {
                            var result = string.CompareOrdinal(left.Provider, right.Provider);
                            return result != 0
                                ? result
                                : string.CompareOrdinal(left.Id, right.Id);
                        });
                        rawGames.Add(new RawManifestGame(
                            ReadRawString(game, "id"),
                            ReadRawString(game, "name"),
                            ReadRawString(game, "executable"),
                            ReadStringList(game, "roots", contributesPath + ".games.roots"),
                            ReadStringList(game, "tools", contributesPath + ".games.tools"),
                            rawStoreIds));
                    }
                }
                rawGames.Sort((left, right) =>
                {
                    var result = string.CompareOrdinal(left.Id ?? string.Empty, right.Id ?? string.Empty);
                    if (result != 0)
                        return result;
                    result = string.CompareOrdinal(left.Name ?? string.Empty, right.Name ?? string.Empty);
                    return result != 0
                        ? result
                        : string.CompareOrdinal(left.Executable ?? string.Empty, right.Executable ?? string.Empty);
                });
                EnsureCount(
                    rawGames.Count, MaxManifestGames, contributesPath + ".games",
                    nameof(MaxManifestGames));
                var games = new List<ManifestGameCapture>(rawGames.Count);
                for (var index = 0; index < rawGames.Count; index++)
                {
                    var gamePath = IndexPath(contributesPath + ".games", index);
                    var raw = rawGames[index];
                    EnsureCount(
                        raw.StoreIds.Count, MaxStoreIdsPerGame, gamePath + ".storeIds",
                        nameof(MaxStoreIdsPerGame));
                    var storeIds = new List<ManifestStoreIdCapture>(raw.StoreIds.Count);
                    for (var storeIndex = 0; storeIndex < raw.StoreIds.Count; storeIndex++)
                    {
                        var storePath = IndexPath(gamePath + ".storeIds", storeIndex);
                        storeIds.Add(new ManifestStoreIdCapture(
                            BoundText(raw.StoreIds[storeIndex].Provider, storePath + ".provider"),
                            BoundText(raw.StoreIds[storeIndex].Id, storePath + ".id")));
                    }
                    games.Add(new ManifestGameCapture(
                        BoundOptionalText(raw.Id, gamePath + ".id"),
                        BoundOptionalText(raw.Name, gamePath + ".name"),
                        BoundOptionalText(raw.Executable, gamePath + ".executable"),
                        raw.Roots,
                        raw.Tools,
                        storeIds));
                }
                contributes = new ManifestContributesCapture(
                    ReadStringList(
                        contributesElement, "commandRoots", contributesPath + ".commandRoots"),
                    games);
            }

            return new ManifestCapture(
                ReadString(root, "id", capturePath + ".id"),
                ReadString(root, "kind", capturePath + ".kind"),
                ReadString(root, "distribution", capturePath + ".distribution"),
                ReadString(root, "version", capturePath + ".version"),
                ReadString(root, "execution", capturePath + ".execution"),
                ReadInt(root, "schemaVersion", capturePath + ".schemaVersion"),
                ReadInt(root, "minHostApi", capturePath + ".minHostApi"),
                ReadInt(root, "packageFormat", capturePath + ".packageFormat"),
                ReadString(root, "assembly", capturePath + ".assembly"),
                ReadString(root, "entry", capturePath + ".entry"),
                ReadStringList(root, "settings", capturePath + ".settings"),
                ReadStringList(root, "permissions", capturePath + ".permissions"),
                ReadStringList(root, "capabilities", capturePath + ".capabilities"),
                ReadStringList(root, "platforms", capturePath + ".platforms"),
                contributes);
        }
    }

    private static string? ReadRawString(JsonElement root, string property) =>
        root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private sealed record RawManifestGame(
        string? Id,
        string? Name,
        string? Executable,
        List<string> Roots,
        List<string> Tools,
        List<(string Provider, string Id)> StoreIds);

    private sealed class CapturingModule(
        ILauncherModule inner,
        ModuleRecorder recorder,
        DirectRegistryObservation observation) : ILauncherModule
    {
        public string Id => inner.Id;

        public IReadOnlyList<ModuleCommandGroup> Groups => inner.Groups;

        public void Configure(IModuleConfiguration builder)
        {
            recorder.Begin(inner);
            var services = builder.Services;
            var registryBefore = services.Find<DynamicCommandSourceRegistry>();
            var sourcesBefore = registryBefore?.Sources.ToHashSet(
                ReferenceEqualityComparer.Instance);
            var providedBefore = services.Find<IDynamicCommandSource>();
            var registryStateBefore = CaptureRegistryState(services);

            observation.Begin(recorder);
            try
            {
                inner.Configure(new ModuleRegistrationObserverConfiguration(builder, recorder));
            }
            finally
            {
                observation.End();
            }
            recorder.RecordGroups(inner.Groups);
            recorder.RecordRegistryDiff(
                registryStateBefore, CaptureRegistryState(services));

            var registryAfter = services.Find<DynamicCommandSourceRegistry>();
            var seen = new HashSet<IDynamicCommandSource>(ReferenceEqualityComparer.Instance);
            if (registryAfter is not null)
            {
                var compareBeforeSources = ReferenceEquals(registryBefore, registryAfter)
                    ? sourcesBefore
                    : null;
                foreach (var source in registryAfter.Sources)
                {
                    if (compareBeforeSources is not null && compareBeforeSources.Contains(source))
                        continue;
                    if (seen.Add(source))
                        recorder.AddDynamicSource(source, registered: true);
                }
            }
            var providedAfter = services.Find<IDynamicCommandSource>();
            if (providedAfter is not null
                && !ReferenceEquals(providedAfter, providedBefore)
                && seen.Add(providedAfter))
            {
                recorder.AddDynamicSource(providedAfter, registered: false);
            }
        }
    }

    private sealed class DirectRegistryObservation
    {
        public ModuleRecorder? Current { get; private set; }

        public void Begin(ModuleRecorder recorder) => Current = recorder;

        public void End() => Current = null;

        public void GameStatus(IGameStatus game) => Current?.AddDirectGameStatus(game);

        public void GameStatusRemoved(string gameId) =>
            Current?.AddDirectGameStatusRemoved(gameId);

        public void GameStatusProvider(IGameStatusProvider provider) =>
            Current?.AddDirectGameStatusProvider(provider);

        public void GameStatusProviderRemoved(IGameStatusProvider provider) =>
            Current?.AddDirectGameStatusProviderRemoved(provider);
    }

    private sealed class ObservingGameStatusRegistry(
        IGameStatusRegistry inner,
        DirectRegistryObservation observation) : IGameStatusRegistry
    {
        public long Revision => inner.Revision;

        public event EventHandler? Changed
        {
            add => inner.Changed += value;
            remove => inner.Changed -= value;
        }

        public void Add(IGameStatus game)
        {
            inner.Add(game);
            observation.GameStatus(game);
        }

        public IPluginAttachment Register(IGameStatus game)
        {
            var handle = inner.Register(game);
            observation.GameStatus(game);
            return handle;
        }

        public void AddProvider(IGameStatusProvider provider)
        {
            inner.AddProvider(provider);
            observation.GameStatusProvider(provider);
        }

        public bool Remove(string gameId)
        {
            var removed = inner.Remove(gameId);
            if (removed)
                observation.GameStatusRemoved(gameId);
            return removed;
        }

        public bool RemoveProvider(IGameStatusProvider provider)
        {
            var removed = inner.RemoveProvider(provider);
            if (removed)
                observation.GameStatusProviderRemoved(provider);
            return removed;
        }

        public Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default) =>
            inner.ListAsync(ct);

        public IReadOnlyList<GameStatusConflict> ListConflicts() => inner.ListConflicts();

        public IReadOnlyCollection<string> StaticIds => inner.StaticIds;
    }

    private sealed record RegistryEntry(string Id, Type Type, object Instance);

    private sealed record RegistryState(
        IReadOnlyList<RegistryEntry> ServerBrowsers,
        IReadOnlyList<RegistryEntry> NetplayGames,
        IReadOnlyList<RegistryEntry> PartySources,
        IReadOnlyList<RegistryEntry> PartyJoiners,
        IReadOnlyList<RegistryEntry> LaunchExtensions,
        IReadOnlyList<RegistryEntry> StoreIntegrations,
        IReadOnlyList<RegistryEntry> ShareGames,
        IReadOnlyList<RegistryEntry> AccountProviders,
        IReadOnlyList<RegistryEntry> ContentSortProviders);

    private static RegistryState CaptureRegistryState(ModuleServices services)
    {
        static List<RegistryEntry> Entries<T>(
            IEnumerable<T>? items, Func<T, string> id, Func<T, object> instance)
            where T : class
        {
            if (items is null)
                return [];
            var result = new List<RegistryEntry>();
            foreach (var item in items)
                result.Add(new RegistryEntry(id(item), item.GetType(), instance(item)));
            return result;
        }

        return new RegistryState(
            Entries(
                services.Find<ServerBrowserRegistry>()?.List(),
                browser => browser.GameId, browser => browser),
            Entries(
                services.Find<NetplayGameRegistry>()?.Games,
                game => game.GameId, game => game),
            Entries(
                services.Find<PartyInviteRegistry>()?.SourcesSnapshot,
                source => source.SourceId, source => source),
            Entries(
                services.Find<PartyInviteRegistry>()?.JoinersSnapshot,
                joiner => joiner.SourceId, joiner => joiner),
            Entries(
                services.Find<LaunchExtensionRegistry>()?.List(),
                extension => extension.Id, extension => extension),
            Entries(
                services.Find<StoreIntegrationRegistry>()?.List(),
                integration => integration.Kind, integration => integration),
            Entries(
                services.Find<ShareGameRegistry>()?.Games,
                game => game.GameId, game => game),
            Entries(
                services.Find<AccountProviderRegistry>()?.List(),
                provider => provider.Id, provider => provider),
            Entries(
                services.Find<ContentSortProviderRegistry>()?.List(),
                provider => provider.GameId, provider => provider));
    }

    private sealed record RegistryReplacement(RegistryEntry Previous, RegistryEntry Current);

    private sealed record RegistryDelta(
        IReadOnlyList<RegistryEntry> Added,
        IReadOnlyList<RegistryEntry> Removed,
        IReadOnlyList<RegistryReplacement> Replaced);

    private static RegistryDelta DiffRegistry(
        IReadOnlyList<RegistryEntry> before,
        IReadOnlyList<RegistryEntry> after,
        StringComparer idComparer)
    {
        var beforeById = new Dictionary<string, RegistryEntry>(idComparer);
        foreach (var entry in before)
            beforeById[entry.Id] = entry;
        var afterById = new Dictionary<string, RegistryEntry>(idComparer);
        foreach (var entry in after)
            afterById[entry.Id] = entry;

        var added = new List<RegistryEntry>();
        var replaced = new List<RegistryReplacement>();
        foreach (var current in after)
        {
            if (!beforeById.TryGetValue(current.Id, out var previous))
            {
                added.Add(current);
            }
            else if (!ReferenceEquals(previous.Instance, current.Instance))
            {
                replaced.Add(new RegistryReplacement(previous, current));
            }
        }
        var removed = before
            .Where(entry => !afterById.ContainsKey(entry.Id))
            .ToList();
        return new RegistryDelta(added, removed, replaced);
    }

    private sealed record DirectRegistryChange(
        string Registry,
        string Change,
        string Id,
        Type? Type,
        Type? PreviousType);

    private sealed class ModuleRecorder : IModuleRegistrationObserver
    {
        private readonly List<(PluginId Id, Type Type)> _plugins = [];
        private readonly List<ModuleCommandGroup> _groups = [];
        private readonly List<(IGameStatus Game, PluginId? Owner)> _games = [];
        private readonly List<IAccountProvider> _accountProviders = [];
        private readonly List<IShareGame> _shareGames = [];
        private readonly List<IContentSortProvider> _contentSortProviders = [];
        private readonly List<ILaunchExtension> _launchExtensions = [];
        private readonly List<IStoreIntegration> _storeIntegrations = [];
        private readonly List<string> _daemonHandlers = [];
        private readonly List<IDoctorProbe> _doctorProbes = [];
        private readonly List<(PluginId Plugin, Type Type)> _attachments = [];
        private readonly List<(IDynamicCommandSource Source, bool Registered)> _dynamicSources = [];
        private readonly List<DirectRegistryChange> _directRegistryChanges = [];

        public string Id { get; private set; } = string.Empty;

        public IEnumerable<string> PluginIds => _plugins.Select(plugin => plugin.Id.Value);

        public void Begin(ILauncherModule inner) => Id = inner.Id;

        public void RecordGroups(IReadOnlyList<ModuleCommandGroup> groups)
        {
            _groups.AddRange(groups);
        }

        public void Plugin(PluginId id, IPlugin plugin) =>
            _plugins.Add((id, plugin.GetType()));

        public void DoctorProbe(IDoctorProbe probe) => _doctorProbes.Add(probe);

        public void Game(IGameStatus game, PluginId? owner) => _games.Add((game, owner));

        public void Attachment(PluginId plugin, IPluginAttachment attachment) =>
            _attachments.Add((plugin, attachment.GetType()));

        public void AccountProvider(IAccountProvider provider) =>
            _accountProviders.Add(provider);

        public void ShareGame(IShareGame game) => _shareGames.Add(game);

        public void ContentSortProvider(IContentSortProvider provider) =>
            _contentSortProviders.Add(provider);

        public void LaunchExtension(ILaunchExtension extension) =>
            _launchExtensions.Add(extension);

        public void StoreIntegration(IStoreIntegration integration) =>
            _storeIntegrations.Add(integration);

        public void DaemonKind(string kind) => _daemonHandlers.Add(kind);

        public void AddDynamicSource(IDynamicCommandSource source, bool registered) =>
            _dynamicSources.Add((source, registered));

        public void AddDirectGameStatus(IGameStatus game) =>
            _directRegistryChanges.Add(new DirectRegistryChange(
                "gameStatuses", "added", game.Id, game.GetType(), null));

        public void AddDirectGameStatusRemoved(string gameId) =>
            _directRegistryChanges.Add(new DirectRegistryChange(
                "gameStatuses", "removed", gameId, null, null));

        public void AddDirectGameStatusProvider(IGameStatusProvider provider) =>
            _directRegistryChanges.Add(new DirectRegistryChange(
                "gameStatusProviders",
                "added",
                RawTypeKey(provider.GetType()),
                provider.GetType(),
                null));

        public void AddDirectGameStatusProviderRemoved(IGameStatusProvider provider) =>
            _directRegistryChanges.Add(new DirectRegistryChange(
                "gameStatusProviders",
                "removed",
                RawTypeKey(provider.GetType()),
                provider.GetType(),
                null));

        public void RecordRegistryDiff(RegistryState before, RegistryState after)
        {
            AddDelta(
                "serverBrowsers",
                DiffRegistry(before.ServerBrowsers, after.ServerBrowsers, StringComparer.Ordinal));
            AddDelta(
                "netplayGames",
                DiffRegistry(
                    before.NetplayGames, after.NetplayGames, StringComparer.OrdinalIgnoreCase));
            AddDelta(
                "partySources",
                DiffRegistry(before.PartySources, after.PartySources, StringComparer.Ordinal));
            AddDelta(
                "partyJoiners",
                DiffRegistry(before.PartyJoiners, after.PartyJoiners, StringComparer.Ordinal));
            AddDelta(
                "launchExtensions",
                DiffRegistry(
                    before.LaunchExtensions, after.LaunchExtensions, StringComparer.Ordinal));
            AddDelta(
                "storeIntegrations",
                DiffRegistry(
                    before.StoreIntegrations, after.StoreIntegrations, StringComparer.Ordinal));
            AddDelta(
                "shareGames",
                DiffRegistry(before.ShareGames, after.ShareGames, StringComparer.Ordinal));
            AddDelta(
                "accountProviders",
                DiffRegistry(
                    before.AccountProviders, after.AccountProviders, StringComparer.Ordinal));
            AddDelta(
                "contentSortProviders",
                DiffRegistry(
                    before.ContentSortProviders,
                    after.ContentSortProviders,
                    StringComparer.Ordinal));
        }

        private void AddDelta(string registry, RegistryDelta delta)
        {
            foreach (var entry in delta.Added)
            {
                _directRegistryChanges.Add(new DirectRegistryChange(
                    registry, "added", entry.Id, entry.Type, null));
            }
            foreach (var entry in delta.Removed)
            {
                _directRegistryChanges.Add(new DirectRegistryChange(
                    registry, "removed", entry.Id, entry.Type, null));
            }
            foreach (var replacement in delta.Replaced)
            {
                _directRegistryChanges.Add(new DirectRegistryChange(
                    registry,
                    "replaced",
                    replacement.Current.Id,
                    replacement.Current.Type,
                    replacement.Previous.Type));
            }
        }

        public ModuleCapture Build(
            IReadOnlyDictionary<string, HostPluginRegistration> pluginById,
            IReadOnlyList<string> declaredSettings,
            ManifestCapture? manifest,
            string path)
        {
            var id = BoundText(Id, path + ".id");
            var groupsPath = path + ".groups";
            var groups = ProjectSorted(
                _groups,
                (left, right) =>
                {
                    var result = string.CompareOrdinal(left.Name ?? string.Empty, right.Name ?? string.Empty);
                    if (result != 0)
                        return result;
                    result = string.CompareOrdinal(
                        left.Summary ?? string.Empty, right.Summary ?? string.Empty);
                    return result != 0 ? result : left.Rank.CompareTo(right.Rank);
                },
                MaxGroupsPerModule,
                groupsPath,
                nameof(MaxGroupsPerModule),
                (group, groupPath) => new GroupCapture(
                    BoundText(group.Name, groupPath + ".name"),
                    BoundText(group.Summary, groupPath + ".summary"),
                    group.Rank));

            var plugins = ProjectSorted(
                _plugins,
                (left, right) =>
                {
                    var result = string.CompareOrdinal(left.Id.Value, right.Id.Value);
                    return result != 0
                        ? result
                        : string.CompareOrdinal(RawTypeKey(left.Type), RawTypeKey(right.Type));
                },
                MaxPluginsPerModule,
                path + ".plugins",
                nameof(MaxPluginsPerModule),
                (plugin, pluginPath) =>
                {
                    if (!pluginById.TryGetValue(plugin.Id.Value, out var hostPlugin))
                    {
                        throw new InvalidOperationException(
                            $"Module '{id}' registered plugin '{plugin.Id.Value}' but the host did not record it.");
                    }
                    return CapturePlugin(hostPlugin, pluginPath);
                });

            var games = ProjectSorted(
                _games,
                (left, right) =>
                {
                    var result = string.CompareOrdinal(left.Game.Id, right.Game.Id);
                    if (result != 0)
                        return result;
                    result = string.CompareOrdinal(
                        left.Owner?.Value ?? string.Empty, right.Owner?.Value ?? string.Empty);
                    return result != 0
                        ? result
                        : string.CompareOrdinal(
                            RawTypeKey(left.Game.GetType()), RawTypeKey(right.Game.GetType()));
                },
                MaxRegistryItemsPerModule,
                path + ".games",
                nameof(MaxRegistryItemsPerModule),
                (game, gamePath) => ToGameCapture(game.Game, game.Owner, gamePath));

            var accountProviders = ProjectSorted(
                _accountProviders,
                (left, right) =>
                {
                    var result = string.CompareOrdinal(left.Id, right.Id);
                    return result != 0
                        ? result
                        : string.CompareOrdinal(
                            RawTypeKey(left.GetType()), RawTypeKey(right.GetType()));
                },
                MaxRegistryItemsPerModule,
                path + ".accountProviders",
                nameof(MaxRegistryItemsPerModule),
                (provider, providerPath) => ToAccountProviderCapture(provider, providerPath));

            var shareGames = ProjectSorted(
                _shareGames,
                (left, right) =>
                {
                    var result = string.CompareOrdinal(left.GameId, right.GameId);
                    return result != 0
                        ? result
                        : string.CompareOrdinal(
                            RawTypeKey(left.GetType()), RawTypeKey(right.GetType()));
                },
                MaxRegistryItemsPerModule,
                path + ".shareGames",
                nameof(MaxRegistryItemsPerModule),
                (game, gamePath) => ToShareGameCapture(game, gamePath));

            var contentSortProviders = ProjectSorted(
                _contentSortProviders,
                (left, right) =>
                {
                    var result = string.CompareOrdinal(left.GameId, right.GameId);
                    return result != 0
                        ? result
                        : string.CompareOrdinal(
                            RawTypeKey(left.GetType()), RawTypeKey(right.GetType()));
                },
                MaxRegistryItemsPerModule,
                path + ".contentSortProviders",
                nameof(MaxRegistryItemsPerModule),
                (provider, providerPath) => new ContentSortProviderCapture(
                    BoundText(provider.GameId, providerPath + ".gameId"),
                    TypeName(provider.GetType(), providerPath + ".type")));

            var launchExtensions = ProjectSorted(
                _launchExtensions,
                (left, right) =>
                {
                    var result = string.CompareOrdinal(left.Id, right.Id);
                    return result != 0
                        ? result
                        : string.CompareOrdinal(
                            RawTypeKey(left.GetType()), RawTypeKey(right.GetType()));
                },
                MaxRegistryItemsPerModule,
                path + ".launchExtensions",
                nameof(MaxRegistryItemsPerModule),
                (extension, extensionPath) => new LaunchExtensionCapture(
                    BoundText(extension.Id, extensionPath + ".id"),
                    TypeName(extension.GetType(), extensionPath + ".type")));

            var storeIntegrations = ProjectSorted(
                _storeIntegrations,
                (left, right) =>
                {
                    var result = string.CompareOrdinal(left.Kind, right.Kind);
                    return result != 0
                        ? result
                        : string.CompareOrdinal(
                            RawTypeKey(left.GetType()), RawTypeKey(right.GetType()));
                },
                MaxRegistryItemsPerModule,
                path + ".storeIntegrations",
                nameof(MaxRegistryItemsPerModule),
                (integration, integrationPath) => new StoreIntegrationCapture(
                    BoundText(integration.Kind, integrationPath + ".kind"),
                    TypeName(integration.GetType(), integrationPath + ".type"),
                    BoundText(integration.DisplayName, integrationPath + ".displayName"),
                    BoundText(
                        integration.InstallEvidenceKind,
                        integrationPath + ".installEvidenceKind")));

            var daemonHandlers = ProjectSortedTexts(
                _daemonHandlers,
                MaxRegistryItemsPerModule,
                path + ".daemonHandlers",
                nameof(MaxRegistryItemsPerModule));

            var doctorProbes = ProjectSorted(
                _doctorProbes,
                (left, right) =>
                {
                    var result = string.CompareOrdinal(left.Id, right.Id);
                    if (result != 0)
                        return result;
                    result = left.Area.CompareTo(right.Area);
                    return result != 0
                        ? result
                        : string.CompareOrdinal(
                            RawTypeKey(left.GetType()), RawTypeKey(right.GetType()));
                },
                MaxRegistryItemsPerModule,
                path + ".doctorProbes",
                nameof(MaxRegistryItemsPerModule),
                (probe, probePath) =>
                {
                    var interfaces = ProjectSortedTypes(
                        probe.GetType().GetInterfaces(),
                        MaxInterfaces,
                        probePath + ".interfaces",
                        nameof(MaxInterfaces));
                    return new DoctorProbeCapture(
                        BoundText(probe.Id, probePath + ".id"),
                        EnumText(probe.Area),
                        TypeName(probe.GetType(), probePath + ".type"),
                        interfaces);
                });

            var attachments = ProjectSorted(
                _attachments,
                (left, right) =>
                {
                    var result = string.CompareOrdinal(left.Plugin.Value, right.Plugin.Value);
                    return result != 0
                        ? result
                        : string.CompareOrdinal(
                            RawTypeKey(left.Type), RawTypeKey(right.Type));
                },
                MaxRegistryItemsPerModule,
                path + ".attachments",
                nameof(MaxRegistryItemsPerModule),
                (attachment, attachmentPath) => new AttachmentCapture(
                    BoundText(attachment.Plugin.Value, attachmentPath + ".plugin"),
                    TypeName(attachment.Type, attachmentPath + ".type")));

            var dynamicSources = ProjectSorted(
                _dynamicSources,
                (left, right) =>
                {
                    var result = string.CompareOrdinal(left.Source.Id, right.Source.Id);
                    if (result != 0)
                        return result;
                    result = string.CompareOrdinal(
                        left.Source.CommandRoot, right.Source.CommandRoot);
                    if (result != 0)
                        return result;
                    result = string.CompareOrdinal(
                        RawTypeKey(left.Source.GetType()), RawTypeKey(right.Source.GetType()));
                    return result != 0 ? result : left.Registered.CompareTo(right.Registered);
                },
                MaxRegistryItemsPerModule,
                path + ".dynamicSources",
                nameof(MaxRegistryItemsPerModule),
                (source, sourcePath) => new DynamicSourceCapture(
                    BoundText(source.Source.Id, sourcePath + ".id"),
                    BoundText(source.Source.CommandRoot, sourcePath + ".commandRoot"),
                    TypeName(source.Source.GetType(), sourcePath + ".type"),
                    source.Registered));

            var directPath = path + ".directRegistrations";
            var direct = ProjectSorted(
                _directRegistryChanges,
                (left, right) =>
                {
                    var result = string.CompareOrdinal(left.Registry, right.Registry);
                    if (result != 0)
                        return result;
                    result = string.CompareOrdinal(left.Change, right.Change);
                    if (result != 0)
                        return result;
                    result = string.CompareOrdinal(left.Id, right.Id);
                    if (result != 0)
                        return result;
                    result = string.CompareOrdinal(
                        left.PreviousType is null ? string.Empty : RawTypeKey(left.PreviousType),
                        right.PreviousType is null ? string.Empty : RawTypeKey(right.PreviousType));
                    return result != 0
                        ? result
                        : string.CompareOrdinal(
                            left.Type is null ? string.Empty : RawTypeKey(left.Type),
                            right.Type is null ? string.Empty : RawTypeKey(right.Type));
                },
                MaxDirectRegistryChanges,
                directPath,
                nameof(MaxDirectRegistryChanges),
                (change, changePath) => new DirectRegistrationChangeCapture(
                    BoundText(change.Registry, changePath + ".registry"),
                    BoundText(change.Change, changePath + ".change"),
                    change.Registry == "gameStatusProviders" && change.Type is not null
                        ? TypeName(change.Type, changePath + ".id")
                        : BoundText(change.Id, changePath + ".id"),
                    change.Type is null
                        ? null
                        : TypeName(change.Type, changePath + ".type"),
                    change.PreviousType is null
                        ? null
                        : TypeName(change.PreviousType, changePath + ".previousType")));

            return new ModuleCapture(
                id,
                groups,
                manifest,
                ProjectSortedTexts(
                    declaredSettings, MaxStringListItems, path + ".settings",
                    nameof(MaxStringListItems)),
                manifest?.Permissions ?? [],
                manifest?.Capabilities ?? [],
                plugins,
                games,
                accountProviders,
                shareGames,
                contentSortProviders,
                launchExtensions,
                storeIntegrations,
                daemonHandlers,
                doctorProbes,
                attachments,
                dynamicSources,
                direct);
        }

        private static GameCapture ToGameCapture(
            IGameStatus game, PluginId? owner, string path)
        {
            var interfaces = game.GetType()
                .GetInterfaces()
                .Where(candidate => candidate != typeof(IGameStatus))
                .ToList();
            var capabilities = ProjectSortedTypes(
                interfaces, MaxInterfaces, path + ".capabilities", nameof(MaxInterfaces));
            return new GameCapture(
                BoundText(game.Id, path + ".id"),
                BoundText(game.DisplayName, path + ".displayName"),
                TypeName(game.GetType(), path + ".type"),
                owner is null ? null : BoundText(owner.Value.Value, path + ".owner"),
                capabilities);
        }

        private static AccountProviderCapture ToAccountProviderCapture(
            IAccountProvider provider, string path)
        {
            var capabilities = ProjectSortedTexts(
                provider.Capabilities ?? [],
                MaxStringListItems,
                path + ".capabilities",
                nameof(MaxStringListItems));
            return new AccountProviderCapture(
                BoundText(provider.Id, path + ".id"),
                TypeName(provider.GetType(), path + ".type"),
                BoundText(provider.DisplayName, path + ".displayName"),
                capabilities);
        }

        private static ShareGameCapture ToShareGameCapture(IShareGame game, string path)
        {
            SharePayloadContractCapture? contract = null;
            if (game is IShareGamePayloadContract holder
                && holder.PayloadContract is { } payloadContract)
            {
                contract = new SharePayloadContractCapture(
                    payloadContract.NormalizedReferences,
                    BoundOptionalText(
                        payloadContract.AcceptedGap,
                        path + ".payloadContract.acceptedGap"));
            }
            return new ShareGameCapture(
                BoundText(game.GameId, path + ".gameId"),
                TypeName(game.GetType(), path + ".type"),
                BoundText(game.DisplayName, path + ".displayName"),
                contract);
        }
    }

    private sealed record CaptureDocument(
        int SchemaVersion,
        IReadOnlyList<ModuleCapture> Modules,
        IReadOnlyList<ExtensionPointCapture> ExtensionPoints,
        CliSurfaceCapture CliSurface);

    private sealed record ModuleCapture(
        string Id,
        IReadOnlyList<GroupCapture> Groups,
        ManifestCapture? Manifest,
        IReadOnlyList<string> Settings,
        IReadOnlyList<string> Permissions,
        IReadOnlyList<string> Capabilities,
        IReadOnlyList<PluginCapture> Plugins,
        IReadOnlyList<GameCapture> Games,
        IReadOnlyList<AccountProviderCapture> AccountProviders,
        IReadOnlyList<ShareGameCapture> ShareGames,
        IReadOnlyList<ContentSortProviderCapture> ContentSortProviders,
        IReadOnlyList<LaunchExtensionCapture> LaunchExtensions,
        IReadOnlyList<StoreIntegrationCapture> StoreIntegrations,
        IReadOnlyList<string> DaemonHandlers,
        IReadOnlyList<DoctorProbeCapture> DoctorProbes,
        IReadOnlyList<AttachmentCapture> Attachments,
        IReadOnlyList<DynamicSourceCapture> DynamicSources,
        IReadOnlyList<DirectRegistrationChangeCapture> DirectRegistrations);

    private sealed record DirectRegistrationChangeCapture(
        string Registry,
        string Change,
        string Id,
        string? Type,
        string? PreviousType);

    private sealed record GroupCapture(string Name, string Summary, int Rank);

    private sealed record ManifestCapture(
        string? Id,
        string? Kind,
        string? Distribution,
        string? Version,
        string? Execution,
        int? SchemaVersion,
        int? MinHostApi,
        int? PackageFormat,
        string? Assembly,
        string? Entry,
        IReadOnlyList<string> Settings,
        IReadOnlyList<string> Permissions,
        IReadOnlyList<string> Capabilities,
        IReadOnlyList<string> Platforms,
        ManifestContributesCapture? Contributes);

    private sealed record ManifestContributesCapture(
        IReadOnlyList<string> CommandRoots,
        IReadOnlyList<ManifestGameCapture> Games);

    private sealed record ManifestGameCapture(
        string? Id,
        string? Name,
        string? Executable,
        IReadOnlyList<string> Roots,
        IReadOnlyList<string> Tools,
        IReadOnlyList<ManifestStoreIdCapture> StoreIds);

    private sealed record ManifestStoreIdCapture(string Provider, string Id);

    private sealed record PluginCapture(
        string Id,
        string Type,
        string Trust,
        string State,
        IReadOnlyList<CommandCapture> Commands,
        IReadOnlyList<string> Exports,
        IReadOnlyList<ImportCapture> Imports,
        IReadOnlyList<ComponentCapture> Components,
        IReadOnlyList<ExtensionPointDeclarationCapture> DeclaredExtensionPoints,
        IReadOnlyList<string> GrantedPermissions,
        IReadOnlyList<DiagnosticVerdictCapture> Diagnostics);

    private sealed record CommandCapture(
        string Id,
        string Name,
        string Type,
        string InputType,
        string OutputType,
        string? PayloadName,
        string? PayloadContract,
        string? CompleterConfigType,
        CommandDeclarationCapture Declaration);

    private sealed record CommandDeclarationCapture(
        string Id,
        string? Summary,
        string Stability,
        IReadOnlyList<ParamCapture> Params,
        string? Description,
        IReadOnlyList<string>? Examples,
        string Execution,
        string? Preflight,
        string? PayloadType,
        string Visibility);

    private sealed record ParamCapture(
        string Name,
        string Kind,
        string WireType,
        bool Required,
        int? Position,
        string? LongName,
        string? ShortName,
        string? Help,
        string? CompleterTypeName,
        IReadOnlyList<string>? Dependencies,
        string? IdTypeName,
        IReadOnlyList<string>? EnumValues,
        string Effect,
        IReadOnlyList<string>? Requires,
        string Control);

    private sealed record ImportCapture(string Service, string Policy, bool Available);

    private sealed record ComponentCapture(
        string Id,
        string Type,
        int Version,
        bool Repair,
        bool SilentRepair,
        bool HasMigration);

    private sealed record ExtensionPointDeclarationCapture(
        string Id,
        string ContributionType,
        PolicyCapture Policy);

    private sealed record PolicyCapture(
        string Cardinality,
        string Ordering,
        string Conflict,
        string MinimumTrust,
        string Wire);

    private sealed record ContributionCapture(
        string Point,
        string ContributionType,
        string Source,
        int DeclarationIndex,
        bool Lazy,
        int Priority,
        string? Description,
        string ValueType,
        JsonNode? Value);

    private sealed record DiagnosticVerdictCapture(
        string Point,
        string Source,
        string Verdict,
        string? ReasonCode,
        string? Reason);

    private sealed record ExtensionPointCapture(
        string Id,
        bool KnownToHost,
        string ContributionType,
        PolicyCapture? Policy,
        string? DeclaredBy,
        string? State,
        IReadOnlyList<ContributionCapture> Contributions,
        IReadOnlyList<DiagnosticVerdictCapture> Verdicts);

    private sealed record GameCapture(
        string Id,
        string DisplayName,
        string Type,
        string? Owner,
        IReadOnlyList<string> Capabilities);

    private sealed record AccountProviderCapture(
        string Id,
        string Type,
        string DisplayName,
        IReadOnlyList<string> Capabilities);

    private sealed record ShareGameCapture(
        string GameId,
        string Type,
        string DisplayName,
        SharePayloadContractCapture? PayloadContract);

    private sealed record SharePayloadContractCapture(
        bool NormalizedReferences,
        string? AcceptedGap);

    private sealed record ContentSortProviderCapture(string GameId, string Type);

    private sealed record LaunchExtensionCapture(string Id, string Type);

    private sealed record StoreIntegrationCapture(
        string Kind,
        string Type,
        string DisplayName,
        string InstallEvidenceKind);

    private sealed record DoctorProbeCapture(
        string Id,
        string Area,
        string Type,
        IReadOnlyList<string> Interfaces);

    private sealed record AttachmentCapture(string Plugin, string Type);

    private sealed record DynamicSourceCapture(
        string Id,
        string CommandRoot,
        string Type,
        bool Registered);

    private sealed record CliSurfaceCapture(
        IReadOnlyList<CliCommandCapture> Commands,
        IReadOnlyList<CliDynamicCommandCapture> DynamicCommands,
        IReadOnlyList<CliDiagnosticCapture> Diagnostics);

    private sealed record CliCommandCapture(
        string Plugin,
        string Id,
        string Route,
        IReadOnlyList<string> Path,
        CommandDeclarationCapture Declaration);

    private sealed record CliDynamicCommandCapture(
        string Source,
        string SourceRoot,
        string Id,
        string Route,
        IReadOnlyList<string> Path,
        CommandDeclarationCapture Declaration);

    private sealed record CliDiagnosticCapture(
        string Code,
        string Severity,
        string Message,
        string? Target);
}
