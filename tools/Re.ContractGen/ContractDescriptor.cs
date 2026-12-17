using System.Text.Json;
using Re.Modules;

namespace Re.ContractGen;

internal sealed record ContractDescriptorExportSpec(
    string Operation,
    bool Optional,
    IReadOnlyList<ModuleDescriptorImport> Imports);

internal sealed record ContractDescriptorSpec(
    string Publisher,
    string Id,
    string Version,
    string EntrySha256,
    int MinHostApi,
    IReadOnlyList<string> Permissions,
    ModuleDescriptorDeclarations Declarations,
    IReadOnlyList<ModuleDescriptorTarget> Targets,
    IReadOnlyList<ModuleDescriptorRoute> Routes,
    IReadOnlyList<ContractDescriptorExportSpec> Exports,
    ModuleDescriptorLimits Limits,
    IReadOnlyList<ModuleDescriptorFile> Files);

internal static class ContractDescriptorGenerator
{
    internal const string FileName = "ModuleDescriptor.json";

    internal static IReadOnlyList<GeneratedFile> Render(ContractSchema schema)
    {
        var document = BuildDocument(schema);
        return
        [
            new GeneratedFile(FileName, ModuleDescriptorCanonical.Emit(document)),
        ];
    }

    internal static ModuleDescriptorDocument BuildDocument(ContractSchema schema)
    {
        var spec = schema.Descriptor
            ?? throw new ContractSchemaException("schema has no descriptor section");
        var operationIds = schema.Operations.Select(operation => operation.Id)
            .ToHashSet(StringComparer.Ordinal);
        var specs = new Dictionary<string, ContractDescriptorExportSpec>(StringComparer.Ordinal);
        foreach (var export in spec.Exports)
        {
            if (!operationIds.Contains(export.Operation))
            {
                throw new ContractSchemaException(
                    $"schema.descriptor.exports: unknown operation '{export.Operation}'");
            }
            if (!specs.TryAdd(export.Operation, export))
                throw new ContractSchemaException(
                    $"schema.descriptor.exports: duplicate operation '{export.Operation}'");
        }
        var exports = schema.Operations
            .OrderBy(operation => operation.Id, StringComparer.Ordinal)
            .Select(operation =>
            {
                specs.TryGetValue(operation.Id, out var declared);
                return new ModuleDescriptorExport(
                    operation.Id,
                    operation.Input,
                    operation.Output,
                    operation.Effect,
                    operation.Access,
                    declared?.Optional ?? false,
                    new ModuleDescriptorOperationLimits(
                        operation.Limits.MaxInputBytes,
                        operation.Limits.MaxOutputBytes,
                        operation.Limits.MaxCalls),
                    declared?.Imports ?? []);
            })
            .ToArray();
        var document = new ModuleDescriptorDocument(
            spec.Publisher,
            spec.Id,
            spec.Version,
            spec.EntrySha256,
            spec.MinHostApi,
            ModuleDescriptorCanonical.CurrentSignatureVersion,
            ModuleDescriptorCanonical.CurrentPackageFormat,
            spec.Permissions,
            spec.Declarations,
            spec.Targets,
            [new ModuleDescriptorSchema(schema.Id, schema.SchemaVersion, schema.Digest)],
            spec.Routes,
            exports,
            spec.Limits,
            spec.Files);
        var error = ModuleDescriptorCanonical.Validate(document);
        if (error is not null)
            throw new ContractSchemaException("schema.descriptor: " + error);
        return document;
    }

    internal static string Digest(ContractSchema schema) =>
        ModuleDescriptorCanonical.Digest(BuildDocument(schema));
}

internal static class ContractDescriptorParser
{
    private static readonly string[] DescriptorFields =
    [
        "descriptorVersion",
        "publisher",
        "id",
        "version",
        "entrySha256",
        "minHostApi",
        "packageFormat",
        "signatureVersion",
        "permissions",
        "declarations",
        "targets",
        "routes",
        "exports",
        "limits",
        "files",
    ];

    private static readonly string[] DeclarationFields =
    [
        "schemaVersion",
        "kind",
        "distribution",
        "assembly",
        "entry",
        "execution",
        "contractVersion",
        "after",
        "afterOptional",
        "settings",
        "capabilities",
        "platforms",
        "requires",
        "games",
        "commandRoots",
    ];

    private static readonly string[] RequirementFields = ["id", "range", "optional"];
    private static readonly string[] GameFields = ["id", "name", "storeIds", "executable", "roots", "tools"];
    private static readonly string[] TargetFields = ["runtime", "entry"];
    private static readonly string[] RouteFields = ["route", "operation", "group", "summary", "optional"];
    private static readonly string[] ExportFields = ["operation", "optional", "imports"];
    private static readonly string[] ImportFields = ["operation", "required", "maxCalls", "scopes"];
    private static readonly string[] ScopeFields = ["source", "id"];
    private static readonly string[] LimitFields = ["maxFiles", "maxTotalBytes", "maxSchemaBytes"];
    private static readonly string[] FileFields = ["path", "bytes", "sha256"];

    internal static ContractDescriptorSpec Parse(
        JsonElement element,
        IReadOnlyList<Operation> operations)
    {
        var root = ReadObject(element, "schema.descriptor", DescriptorFields);
        var descriptorVersion = IntValue(
            Required(root, "schema.descriptor", "descriptorVersion"),
            "schema.descriptor.descriptorVersion",
            1,
            1000);
        if (descriptorVersion != ModuleDescriptorCanonical.CurrentDescriptorVersion)
        {
            throw Error(
                "schema.descriptor.descriptorVersion",
                $"unsupported descriptorVersion {descriptorVersion}; expected "
                + ModuleDescriptorCanonical.CurrentDescriptorVersion);
        }
        var packageFormat = OptionalInt(
            root,
            "schema.descriptor",
            "packageFormat",
            ModuleDescriptorCanonical.CurrentPackageFormat,
            1,
            ModuleDescriptorCanonical.MaxFiles);
        if (packageFormat != ModuleDescriptorCanonical.CurrentPackageFormat)
        {
            throw Error(
                "schema.descriptor.packageFormat",
                $"unsupported packageFormat {packageFormat}; expected "
                + ModuleDescriptorCanonical.CurrentPackageFormat);
        }
        var signatureVersion = OptionalInt(
            root,
            "schema.descriptor",
            "signatureVersion",
            ModuleDescriptorCanonical.CurrentSignatureVersion,
            1,
            100);
        if (signatureVersion != ModuleDescriptorCanonical.CurrentSignatureVersion)
        {
            throw Error(
                "schema.descriptor.signatureVersion",
                $"unsupported signatureVersion {signatureVersion}; expected "
                + ModuleDescriptorCanonical.CurrentSignatureVersion);
        }
        var publisher = StringValue(
            Required(root, "schema.descriptor", "publisher"),
            "schema.descriptor.publisher",
            160);
        var id = StringValue(
            Required(root, "schema.descriptor", "id"),
            "schema.descriptor.id",
            64);
        var version = StringValue(
            Required(root, "schema.descriptor", "version"),
            "schema.descriptor.version",
            64);
        var entrySha256 = StringValue(
            Required(root, "schema.descriptor", "entrySha256"),
            "schema.descriptor.entrySha256",
            64);
        var minHostApi = IntValue(
            Required(root, "schema.descriptor", "minHostApi"),
            "schema.descriptor.minHostApi",
            1,
            10_000);
        var permissions = root.TryGetValue("permissions", out var permissionsElement)
            ? StringArray(permissionsElement, "schema.descriptor.permissions", 256, 128)
            : [];
        var declarations = ParseDeclarations(
            Required(root, "schema.descriptor", "declarations"));
        var targets = root.TryGetValue("targets", out var targetsElement)
            ? ParseTargets(targetsElement)
            : [new ModuleDescriptorTarget("managed", declarations.Assembly)];
        var routeList = root.TryGetValue("routes", out var routesElement)
            ? ParseRoutes(routesElement, operations)
            : [];
        var exportList = root.TryGetValue("exports", out var exportsElement)
            ? ParseExports(exportsElement, operations)
            : [];
        var limits = root.TryGetValue("limits", out var limitsElement)
            ? ParseLimits(limitsElement)
            : ModuleDescriptorCanonical.DefaultLimits;
        var files = ParseFiles(Required(root, "schema.descriptor", "files"));
        return new ContractDescriptorSpec(
            publisher,
            id,
            version,
            entrySha256,
            minHostApi,
            permissions,
            declarations,
            targets,
            routeList,
            exportList,
            limits,
            files);
    }

    private static ModuleDescriptorDeclarations ParseDeclarations(JsonElement element)
    {
        const string basePath = "schema.descriptor.declarations";
        var root = ReadObject(element, basePath, DeclarationFields);
        var schemaVersion = OptionalInt(root, basePath, "schemaVersion", 1, 1, 5);
        var kind = OptionalString(root, basePath, "kind", 32);
        var distribution = OptionalString(root, basePath, "distribution", 32);
        var assembly = StringValue(
            Required(root, basePath, "assembly"),
            basePath + ".assembly",
            260);
        var entry = StringValue(
            Required(root, basePath, "entry"),
            basePath + ".entry",
            260);
        var execution = OptionalString(root, basePath, "execution", 32);
        var contractVersion = OptionalNullableInt(root, basePath, "contractVersion", 0, 10_000);
        var after = OptionalStringArray(root, basePath, "after", 64, 96);
        var afterOptional = OptionalStringArray(root, basePath, "afterOptional", 64, 96);
        var settings = OptionalStringArray(root, basePath, "settings", 256, 128);
        var capabilities = OptionalStringArray(root, basePath, "capabilities", 32, 96);
        var platforms = OptionalStringArray(root, basePath, "platforms", 6, 16);
        var rawRequires = ParseRequirements(root, basePath);
        var requires = ModuleDescriptorCanonical.NormalizeRequirements(
            rawRequires,
            after,
            afterOptional,
            schemaVersion);
        var games = ParseGames(root, basePath);
        var commandRoots = OptionalStringArray(root, basePath, "commandRoots", 32, 64);
        return new ModuleDescriptorDeclarations(
            schemaVersion,
            kind,
            distribution,
            assembly,
            entry,
            execution,
            contractVersion,
            after,
            afterOptional,
            settings,
            capabilities,
            platforms,
            requires,
            games,
            commandRoots);
    }

    private static IReadOnlyList<ModuleDescriptorRequirement> ParseRequirements(
        Dictionary<string, JsonElement> root,
        string basePath)
    {
        var path = basePath + ".requires";
        if (!root.TryGetValue("requires", out var element))
            return [];
        var array = ReadArray(element, path, 64);
        var list = new List<ModuleDescriptorRequirement>(array.Count);
        var index = 0;
        foreach (var item in array)
        {
            var itemPath = $"{path}[{index}]";
            var properties = ReadObject(item, itemPath, RequirementFields);
            var id = StringValue(
                Required(properties, itemPath, "id"),
                itemPath + ".id",
                96);
            var range = OptionalString(properties, itemPath, "range", 128);
            var optional = OptionalBool(properties, itemPath, "optional", defaultValue: false);
            list.Add(new ModuleDescriptorRequirement(id, range, optional));
            index++;
        }
        return list;
    }

    private static IReadOnlyList<ModuleDescriptorGame> ParseGames(
        Dictionary<string, JsonElement> root,
        string basePath)
    {
        var path = basePath + ".games";
        if (!root.TryGetValue("games", out var element))
            return [];
        var array = ReadArray(element, path, 32);
        var list = new List<ModuleDescriptorGame>(array.Count);
        var index = 0;
        foreach (var item in array)
        {
            var itemPath = $"{path}[{index}]";
            var properties = ReadObject(item, itemPath, GameFields);
            var id = StringValue(Required(properties, itemPath, "id"), itemPath + ".id", 96);
            var name = StringValue(Required(properties, itemPath, "name"), itemPath + ".name", 120);
            Dictionary<string, string>? storeIds = null;
            if (properties.TryGetValue("storeIds", out var storesElement)
                && storesElement.ValueKind != JsonValueKind.Null)
            {
                if (storesElement.ValueKind != JsonValueKind.Object)
                    throw Error(itemPath + ".storeIds", "expected an object");
                storeIds = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var store in storesElement.EnumerateObject())
                {
                    if (storeIds.Count >= 16)
                        throw Error(itemPath + ".storeIds", "more than 16 store ids");
                    var value = StringValue(
                        store.Value,
                        itemPath + ".storeIds." + store.Name,
                        128);
                    if (!storeIds.TryAdd(store.Name, value))
                    {
                        throw Error(
                            itemPath + ".storeIds",
                            $"duplicate key '{store.Name}'");
                    }
                }
            }
            var executable = OptionalString(properties, itemPath, "executable", 512);
            var roots = OptionalNullableStringArray(properties, itemPath, "roots", 32, 512);
            var tools = OptionalNullableStringArray(properties, itemPath, "tools", 32, 512);
            list.Add(new ModuleDescriptorGame(id, name, storeIds, executable, roots, tools));
            index++;
        }
        return list;
    }

    private static IReadOnlyList<ModuleDescriptorTarget> ParseTargets(JsonElement element)
    {
        const string path = "schema.descriptor.targets";
        var array = ReadArray(element, path, ModuleDescriptorCanonical.MaxTargets);
        var list = new List<ModuleDescriptorTarget>(array.Count);
        var index = 0;
        foreach (var item in array)
        {
            var itemPath = $"{path}[{index}]";
            var properties = ReadObject(item, itemPath, TargetFields);
            var runtime = StringValue(
                Required(properties, itemPath, "runtime"),
                itemPath + ".runtime",
                32);
            var entry = StringValue(
                Required(properties, itemPath, "entry"),
                itemPath + ".entry",
                260);
            list.Add(new ModuleDescriptorTarget(runtime, entry));
            index++;
        }
        return list;
    }

    private static IReadOnlyList<ModuleDescriptorRoute> ParseRoutes(
        JsonElement element,
        IReadOnlyList<Operation> operations)
    {
        const string path = "schema.descriptor.routes";
        var array = ReadArray(element, path, ModuleDescriptorCanonical.MaxRoutes);
        var operationIds = operations.Select(operation => operation.Id)
            .ToHashSet(StringComparer.Ordinal);
        var list = new List<ModuleDescriptorRoute>(array.Count);
        var index = 0;
        foreach (var item in array)
        {
            var itemPath = $"{path}[{index}]";
            var properties = ReadObject(item, itemPath, RouteFields);
            var route = StringValue(Required(properties, itemPath, "route"), itemPath + ".route", 192);
            var operation = StringValue(
                Required(properties, itemPath, "operation"),
                itemPath + ".operation",
                192);
            if (!operationIds.Contains(operation))
            {
                throw Error(
                    itemPath + ".operation",
                    $"operation '{operation}' is not declared by this schema");
            }
            var group = OptionalString(properties, itemPath, "group", 160);
            var summary = OptionalString(properties, itemPath, "summary", 160);
            var optional = OptionalBool(properties, itemPath, "optional", defaultValue: false);
            list.Add(new ModuleDescriptorRoute(route, operation, group, summary, optional));
            index++;
        }
        return list;
    }

    private static IReadOnlyList<ContractDescriptorExportSpec> ParseExports(
        JsonElement element,
        IReadOnlyList<Operation> operations)
    {
        const string path = "schema.descriptor.exports";
        var array = ReadArray(element, path, ModuleDescriptorCanonical.MaxExports);
        var operationIds = operations.Select(operation => operation.Id)
            .ToHashSet(StringComparer.Ordinal);
        var list = new List<ContractDescriptorExportSpec>(array.Count);
        var index = 0;
        foreach (var item in array)
        {
            var itemPath = $"{path}[{index}]";
            var properties = ReadObject(item, itemPath, ExportFields);
            var operation = StringValue(
                Required(properties, itemPath, "operation"),
                itemPath + ".operation",
                192);
            if (!operationIds.Contains(operation))
            {
                throw Error(
                    itemPath + ".operation",
                    $"operation '{operation}' is not declared by this schema");
            }
            var optional = OptionalBool(properties, itemPath, "optional", defaultValue: false);
            var imports = properties.TryGetValue("imports", out var importsElement)
                ? ParseImports(importsElement, itemPath + ".imports")
                : [];
            list.Add(new ContractDescriptorExportSpec(operation, optional, imports));
            index++;
        }
        return list;
    }

    private static IReadOnlyList<ModuleDescriptorImport> ParseImports(
        JsonElement element,
        string path)
    {
        var array = ReadArray(element, path, ModuleDescriptorCanonical.MaxImports);
        var list = new List<ModuleDescriptorImport>(array.Count);
        var index = 0;
        foreach (var item in array)
        {
            var itemPath = $"{path}[{index}]";
            var properties = ReadObject(item, itemPath, ImportFields);
            var operation = StringValue(
                Required(properties, itemPath, "operation"),
                itemPath + ".operation",
                192);
            var required = OptionalBool(properties, itemPath, "required", defaultValue: false);
            var maxCalls = OptionalInt(
                properties,
                itemPath,
                "maxCalls",
                1,
                1,
                ModuleDescriptorCanonical.MaxCalls);
            var scopes = properties.TryGetValue("scopes", out var scopesElement)
                ? ParseScopes(scopesElement, itemPath + ".scopes")
                : [];
            list.Add(new ModuleDescriptorImport(operation, required, maxCalls, scopes));
            index++;
        }
        return list;
    }

    private static IReadOnlyList<ModuleDescriptorScope> ParseScopes(
        JsonElement element,
        string path)
    {
        var array = ReadArray(element, path, ModuleDescriptorCanonical.MaxScopes);
        var list = new List<ModuleDescriptorScope>(array.Count);
        var index = 0;
        foreach (var item in array)
        {
            var itemPath = $"{path}[{index}]";
            var properties = ReadObject(item, itemPath, ScopeFields);
            var source = StringValue(
                Required(properties, itemPath, "source"),
                itemPath + ".source",
                128);
            var id = StringValue(
                Required(properties, itemPath, "id"),
                itemPath + ".id",
                128);
            list.Add(new ModuleDescriptorScope(source, id));
            index++;
        }
        return list;
    }

    private static ModuleDescriptorLimits ParseLimits(JsonElement element)
    {
        const string path = "schema.descriptor.limits";
        var root = ReadObject(element, path, LimitFields);
        var maxFiles = OptionalInt(
            root,
            path,
            "maxFiles",
            ModuleDescriptorCanonical.MaxFiles,
            1,
            ModuleDescriptorCanonical.MaxFiles);
        var maxTotalBytes = OptionalLong(
            root,
            path,
            "maxTotalBytes",
            ModuleDescriptorCanonical.MaxTotalBytes,
            1,
            ModuleDescriptorCanonical.MaxTotalBytes);
        var maxSchemaBytes = OptionalInt(
            root,
            path,
            "maxSchemaBytes",
            ModuleDescriptorCanonical.MaxSchemaBytes,
            1,
            ModuleDescriptorCanonical.MaxSchemaBytes);
        return new ModuleDescriptorLimits(maxFiles, maxTotalBytes, maxSchemaBytes);
    }

    private static IReadOnlyList<ModuleDescriptorFile> ParseFiles(JsonElement element)
    {
        const string path = "schema.descriptor.files";
        var array = ReadArray(element, path, ModuleDescriptorCanonical.MaxFiles);
        var list = new List<ModuleDescriptorFile>(array.Count);
        var index = 0;
        foreach (var item in array)
        {
            var itemPath = $"{path}[{index}]";
            var properties = ReadObject(item, itemPath, FileFields);
            var filePath = StringValue(
                Required(properties, itemPath, "path"),
                itemPath + ".path",
                512);
            var bytes = LongValue(
                Required(properties, itemPath, "bytes"),
                itemPath + ".bytes",
                0,
                ModuleDescriptorCanonical.MaxTotalBytes);
            var sha256 = StringValue(
                Required(properties, itemPath, "sha256"),
                itemPath + ".sha256",
                64);
            list.Add(new ModuleDescriptorFile(filePath, bytes, sha256));
            index++;
        }
        return list;
    }

    private static Dictionary<string, JsonElement> ReadObject(
        JsonElement element,
        string path,
        params string[] allowedFields)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw Error(path, "expected an object");
        var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (Array.IndexOf(allowedFields, property.Name) < 0)
                throw Error(path, $"unknown field '{property.Name}'");
            if (!properties.TryAdd(property.Name, property.Value))
                throw Error(path, $"duplicate key '{property.Name}'");
        }
        return properties;
    }

    private static List<JsonElement> ReadArray(JsonElement element, string path, int maximum)
    {
        if (element.ValueKind != JsonValueKind.Array)
            throw Error(path, "expected an array");
        var count = element.GetArrayLength();
        if (count > maximum)
            throw Error(path, $"too many entries ({count} > {maximum})");
        return element.EnumerateArray().ToList();
    }

    private static JsonElement Required(
        Dictionary<string, JsonElement> properties,
        string path,
        string name)
    {
        if (!properties.TryGetValue(name, out var value))
            throw Error(path, $"missing required field '{name}'");
        return value;
    }

    private static string StringValue(JsonElement element, string path, int maxLength)
    {
        if (element.ValueKind != JsonValueKind.String)
            throw Error(path, "expected a string");
        var value = element.GetString();
        if (value is null)
            throw Error(path, "expected a string");
        if (value.Length > maxLength)
            throw Error(path, $"string exceeds {maxLength} characters");
        return value;
    }

    private static string? OptionalString(
        Dictionary<string, JsonElement> properties,
        string path,
        string name,
        int maxLength)
    {
        if (!properties.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        return StringValue(value, path + "." + name, maxLength);
    }

    private static IReadOnlyList<string> OptionalStringArray(
        Dictionary<string, JsonElement> properties,
        string path,
        string name,
        int maximumCount,
        int maximumLength)
    {
        if (!properties.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return [];
        return StringArray(value, path + "." + name, maximumCount, maximumLength);
    }

    private static IReadOnlyList<string>? OptionalNullableStringArray(
        Dictionary<string, JsonElement> properties,
        string path,
        string name,
        int maximumCount,
        int maximumLength)
    {
        if (!properties.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        return StringArray(value, path + "." + name, maximumCount, maximumLength);
    }

    private static IReadOnlyList<string> StringArray(
        JsonElement element,
        string path,
        int maximumCount,
        int maximumLength)
    {
        var items = ReadArray(element, path, maximumCount);
        var list = new List<string>(items.Count);
        var index = 0;
        foreach (var item in items)
        {
            list.Add(StringValue(item, $"{path}[{index}]", maximumLength));
            index++;
        }
        return list;
    }

    private static bool OptionalBool(
        Dictionary<string, JsonElement> properties,
        string path,
        string name,
        bool defaultValue)
    {
        if (!properties.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return defaultValue;
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw Error(path + "." + name, "expected a boolean");
        return value.GetBoolean();
    }

    private static int OptionalInt(
        Dictionary<string, JsonElement> properties,
        string path,
        string name,
        int defaultValue,
        int min,
        int max)
    {
        if (!properties.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return defaultValue;
        return IntValue(value, path + "." + name, min, max);
    }

    private static long OptionalLong(
        Dictionary<string, JsonElement> properties,
        string path,
        string name,
        long defaultValue,
        long min,
        long max)
    {
        if (!properties.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return defaultValue;
        return LongValue(value, path + "." + name, min, max);
    }

    private static int? OptionalNullableInt(
        Dictionary<string, JsonElement> properties,
        string path,
        string name,
        int min,
        int max)
    {
        if (!properties.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        return IntValue(value, path + "." + name, min, max);
    }

    private static int IntValue(JsonElement element, string path, int min, int max)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var value))
            throw Error(path, "expected an integer");
        if (value < min || value > max)
            throw Error(path, $"{value} is outside the allowed bounds {min}..{max}");
        return value;
    }

    private static long LongValue(JsonElement element, string path, long min, long max)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt64(out var value))
            throw Error(path, "expected an integer");
        if (value < min || value > max)
            throw Error(path, $"{value} is outside the allowed bounds {min}..{max}");
        return value;
    }

    private static ContractSchemaException Error(string path, string message) =>
        new($"{path}: {message}");
}
