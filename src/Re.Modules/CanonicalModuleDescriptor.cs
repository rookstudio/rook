using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Re.Modules;

/// <summary>One closed, normalized static module descriptor. The shape is the single canonical
/// descriptor format shared by the schema IR generator (<c>tools/Re.ContractGen</c>), module
/// signing and signature verification. No other code builds the canonical JSON by hand.</summary>
internal sealed record ModuleDescriptorDocument(
    string Publisher,
    string Id,
    string Version,
    string EntrySha256,
    int MinHostApi,
    int SignatureVersion,
    int PackageFormat,
    IReadOnlyList<string> Permissions,
    ModuleDescriptorDeclarations Declarations,
    IReadOnlyList<ModuleDescriptorTarget> Targets,
    IReadOnlyList<ModuleDescriptorSchema> Schemas,
    IReadOnlyList<ModuleDescriptorRoute> Routes,
    IReadOnlyList<ModuleDescriptorExport> Exports,
    ModuleDescriptorLimits Limits,
    IReadOnlyList<ModuleDescriptorFile> Files);

internal sealed record ModuleDescriptorDeclarations(
    int SchemaVersion,
    string? Kind,
    string? Distribution,
    string Assembly,
    string Entry,
    string? Execution,
    int? ContractVersion,
    IReadOnlyList<string> After,
    IReadOnlyList<string> AfterOptional,
    IReadOnlyList<string> Settings,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string> Platforms,
    IReadOnlyList<ModuleDescriptorRequirement> Requires,
    IReadOnlyList<ModuleDescriptorGame> Games,
    IReadOnlyList<string> CommandRoots);

internal sealed record ModuleDescriptorRequirement(
    string Id,
    string? Range,
    bool Optional = false);

internal sealed record ModuleDescriptorGame(
    string Id,
    string Name,
    IReadOnlyDictionary<string, string>? StoreIds,
    string? Executable,
    IReadOnlyList<string>? Roots,
    IReadOnlyList<string>? Tools);

internal sealed record ModuleDescriptorTarget(string Runtime, string Entry);

internal sealed record ModuleDescriptorSchema(string Id, int SchemaVersion, string Digest);

internal sealed record ModuleDescriptorRoute(
    string Route,
    string Operation,
    string? Group = null,
    string? Summary = null,
    bool Optional = false);

internal sealed record ModuleDescriptorImport(
    string Operation,
    bool Required,
    int MaxCalls,
    IReadOnlyList<ModuleDescriptorScope> Scopes);

internal sealed record ModuleDescriptorScope(string Source, string Id);

internal sealed record ModuleDescriptorLimits(
    int MaxFiles,
    long MaxTotalBytes,
    int MaxSchemaBytes);

internal sealed record ModuleDescriptorOperationLimits(
    int MaxInputBytes,
    int MaxOutputBytes,
    int MaxCalls);

internal sealed record ModuleDescriptorExport(
    string Operation,
    string Input,
    string Output,
    string Effect,
    string Access,
    bool Optional,
    ModuleDescriptorOperationLimits Limits,
    IReadOnlyList<ModuleDescriptorImport> Imports);

internal sealed record ModuleDescriptorFile(string Path, long Bytes, string Sha256);

internal static class ModuleDescriptorCanonical
{
    internal const int CurrentDescriptorVersion = 1;
    internal const int CurrentPackageFormat = 2;
    internal const int CurrentSignatureVersion = 6;
    internal const string SignatureDomain = "rook.module.descriptor.v6\n";

    internal const int MaxFiles = 4096;
    internal const long MaxTotalBytes = 256L * 1024 * 1024;
    internal const int MaxSchemaBytes = 1_048_576;
    internal const int MaxPayloadBytes = 1_048_576;
    internal const int MaxCalls = 64;
    internal const int MaxExports = 64;
    internal const int MaxRoutes = 256;
    internal const int MaxSchemas = 64;
    internal const int MaxTargets = 8;
    internal const int MaxImports = 32;
    internal const int MaxScopes = 16;

    internal static readonly ModuleDescriptorLimits DefaultLimits = new(
        MaxFiles: MaxFiles,
        MaxTotalBytes: MaxTotalBytes,
        MaxSchemaBytes: MaxSchemaBytes);

    internal static readonly ModuleDescriptorOperationLimits DefaultOperationLimits = new(
        MaxInputBytes: MaxPayloadBytes,
        MaxOutputBytes: MaxPayloadBytes,
        MaxCalls: MaxCalls);

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static readonly string[] Effects =
        ["pure", "read", "write", "network", "process", "secret", "prompt"];

    internal static readonly string[] AccessLabels = ["public", "private", "draft"];

    private static readonly string[] KnownPlatforms =
        ["linux", "windows", "macos", "freebsd", "android", "ios"];

    /// <summary>The canonical UTF-8 descriptor bytes without the signature domain prefix. Keys are
    /// emitted in ordinal order, there is no whitespace, lists and object maps are normalized to
    /// one deterministic order, and numeric values are integers. The digest is the SHA-256 of
    /// these bytes.</summary>
    internal static byte[] EmitBytes(ModuleDescriptorDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        ThrowIfInvalid(document);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
            WriteDocument(writer, document);
        return buffer.WrittenSpan.ToArray();
    }

    internal static string Emit(ModuleDescriptorDocument document) =>
        Utf8NoBom.GetString(EmitBytes(document));

    internal static string Digest(ModuleDescriptorDocument document) =>
        Convert.ToHexStringLower(SHA256.HashData(EmitBytes(document)));

    /// <summary>The bytes a version-6 module signature covers: the domain-separation prefix
    /// followed by the canonical descriptor JSON.</summary>
    internal static byte[] EmitSignedBytes(ModuleDescriptorDocument document)
    {
        var descriptor = EmitBytes(document);
        return [.. Encoding.UTF8.GetBytes(SignatureDomain), .. descriptor];
    }

    internal static string EmitSigned(ModuleDescriptorDocument document) =>
        Utf8NoBom.GetString(EmitSignedBytes(document));

    internal static void ThrowIfInvalid(ModuleDescriptorDocument document)
    {
        var error = Validate(document);
        if (error is not null)
            throw new InvalidOperationException("Module descriptor is invalid: " + error);
    }

    /// <summary>Validates the closed descriptor shape and every bound the host enforces. Returns a
    /// named reason or null when the document is valid.</summary>
    internal static string? Validate(ModuleDescriptorDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Publisher is null)
            return "publisher is missing.";
        if (document.Publisher.Length > 160 || HasControl(document.Publisher))
            return "publisher is control-bearing or longer than 160 characters.";
        if (!IsModuleToken(document.Id, 64))
            return $"id '{document.Id}' is not a module token.";
        if (string.IsNullOrWhiteSpace(document.Version) || document.Version.Length > 64
            || HasControl(document.Version))
            return $"version '{document.Version}' is invalid.";
        if (!IsHexDigest(document.EntrySha256))
            return $"entrySha256 '{document.EntrySha256}' is not a 64-character hex digest.";
        if (document.MinHostApi < 1 || document.MinHostApi > 10_000)
            return $"minHostApi {document.MinHostApi} is outside 1..10000.";
        if (document.SignatureVersion != CurrentSignatureVersion)
            return $"descriptor signature version {document.SignatureVersion} is not {CurrentSignatureVersion}.";
        if (document.PackageFormat != CurrentPackageFormat)
            return $"descriptor package format {document.PackageFormat} is not {CurrentPackageFormat}.";
        if (document.Permissions is null)
            return "permissions are missing.";
        if (document.Targets is null)
            return "targets are missing.";
        if (document.Schemas is null)
            return "schemas are missing.";
        if (document.Routes is null)
            return "routes are missing.";
        if (document.Exports is null)
            return "exports are missing.";
        if (document.Files is null)
            return "files list is missing.";

        var permissions = ValidateNames(document.Permissions, "permissions", 256);
        if (permissions is not null)
            return permissions;

        var declarations = document.Declarations;
        if (declarations is null)
            return "declarations are missing.";
        if (declarations.After is null || declarations.AfterOptional is null
            || declarations.Requires is null || declarations.Settings is null
            || declarations.Capabilities is null || declarations.Platforms is null
            || declarations.Games is null || declarations.CommandRoots is null)
            return "declaration lists are missing.";
        if (declarations.SchemaVersion != 5)
            return $"declaration schemaVersion {declarations.SchemaVersion} is not the required 5.";
        var normalizedKind = NormalizeVerbose(declarations.Kind);
        if (normalizedKind is not ("" or "game" or "extension"))
            return $"declaration kind '{declarations.Kind}' is unsupported.";
        var normalizedDistribution = NormalizeVerbose(declarations.Distribution);
        if (normalizedDistribution is not ("" or "bundled" or "registry"))
            return $"declaration distribution '{declarations.Distribution}' is unsupported.";
        var normalizedExecution = NormalizeExecution(declarations.Execution);
        if (normalizedExecution != "in-process")
            return $"declaration execution '{declarations.Execution}' is unsupported; only in-process is accepted.";
        var identity = ValidateIdentity(declarations);
        if (identity is not null)
            return identity;
        if (declarations.ContractVersion is < 0)
            return $"declaration contractVersion {declarations.ContractVersion} must be positive.";
        if (declarations.After.Count > 64 || declarations.AfterOptional.Count > 64
            || declarations.Requires.Count > 64)
            return "declaration dependency lists exceed 64 entries.";
        var dependencyError = ValidateDependencies(declarations, document.Id);
        if (dependencyError is not null)
            return dependencyError;
        var settings = ValidateNames(declarations.Settings, "settings", 256);
        if (settings is not null)
            return settings;
        if (declarations.Capabilities.Count > 32)
            return "declaration capabilities exceed 32 entries.";
        var capabilitySeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var capability in declarations.Capabilities)
        {
            if (!IsCapability(capability))
                return $"declaration capability '{capability}' is invalid.";
            if (!capabilitySeen.Add(capability))
                return $"declaration capability '{capability}' is duplicated.";
        }
        if (declarations.Platforms.Count > KnownPlatforms.Length)
            return "declaration platforms exceed the known platform count.";
        var platformSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var platform in declarations.Platforms)
        {
            if (Array.IndexOf(KnownPlatforms, platform) < 0)
                return $"declaration platform '{platform}' is unknown.";
            if (!platformSeen.Add(platform))
                return $"declaration platform '{platform}' is duplicated.";
        }
        var games = ValidateGames(declarations);
        if (games is not null)
            return games;
        if (declarations.CommandRoots.Count > 32)
            return "declaration commandRoots exceed 32 entries.";
        var rootSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in declarations.CommandRoots)
        {
            if (!IsModuleToken(root, 64))
                return $"command root '{root}' is not a module token.";
            if (!rootSeen.Add(root))
                return $"command root '{root}' is duplicated.";
        }
        foreach (var game in declarations.Games)
        {
            foreach (var root in game.Roots ?? [])
            {
                if (rootSeen.Contains(root))
                    return $"game root '{root}' duplicates a command root.";
            }
        }

        if (document.Targets.Count > MaxTargets)
            return $"targets exceed {MaxTargets} entries.";
        var targetSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var target in document.Targets)
        {
            if (target is null)
                return "targets contains a null entry.";
            if (!IsLowerToken(target.Runtime, 32))
                return $"target runtime '{target.Runtime}' is not a lowercase token.";
            if (!IsSafeRelativePath(target.Entry))
                return $"target entry '{target.Entry}' is not a safe relative path.";
            if (!targetSeen.Add(target.Runtime + "\0" + target.Entry))
                return $"target '{target.Runtime}:{target.Entry}' is duplicated.";
        }

        if (document.Schemas.Count > MaxSchemas)
            return $"schemas exceed {MaxSchemas} entries.";
        var schemaSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var schema in document.Schemas)
        {
            if (schema is null)
                return "schemas contains a null entry.";
            if (schema.Id is null || schema.Id.Length is 0 or > 128 || HasControl(schema.Id))
                return $"schema id '{schema.Id}' is invalid.";
            if (schema.SchemaVersion < 1 || schema.SchemaVersion > 1000)
                return $"schema '{schema.Id}' version {schema.SchemaVersion} is outside 1..1000.";
            if (!IsHexDigest(schema.Digest))
                return $"schema '{schema.Id}' digest is not a 64-character hex digest.";
            if (!schemaSeen.Add(schema.Id))
                return $"schema '{schema.Id}' is duplicated.";
        }

        if (document.Routes.Count > MaxRoutes)
            return $"routes exceed {MaxRoutes} entries.";
        var routeSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var route in document.Routes)
        {
            if (route is null)
                return "routes contains a null entry.";
            if (route.Route is null || route.Route.Length is 0 or > 192 || HasControl(route.Route)
                || string.IsNullOrWhiteSpace(route.Route))
                return $"route '{route.Route}' is invalid.";
            if (!IsOperationId(route.Operation))
                return $"route '{route.Route}' operation '{route.Operation}' is not canonical.";
            if (route.Group is { Length: > 160 } || HasControl(route.Group))
                return $"route '{route.Route}' group is invalid.";
            if (route.Summary is { Length: > 160 } || HasControl(route.Summary))
                return $"route '{route.Route}' summary is invalid.";
            if (!routeSeen.Add(route.Route))
                return $"route '{route.Route}' is duplicated.";
        }

        if (document.Exports.Count > MaxExports)
            return $"exports exceed {MaxExports} entries.";
        var exportSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var export in document.Exports)
        {
            if (export is null)
                return "exports contains a null entry.";
            if (!IsOperationId(export.Operation))
                return $"export operation '{export.Operation}' is not canonical.";
            if (!exportSeen.Add(export.Operation))
                return $"export operation '{export.Operation}' is duplicated.";
            if (export.Input is null || export.Input.Length is 0 or > 64 || HasControl(export.Input))
                return $"export '{export.Operation}' input type is invalid.";
            if (export.Output is null || export.Output.Length is 0 or > 64 || HasControl(export.Output))
                return $"export '{export.Operation}' output type is invalid.";
            if (Array.IndexOf(Effects, export.Effect) < 0)
                return $"export '{export.Operation}' effect '{export.Effect}' is unsupported.";
            if (Array.IndexOf(AccessLabels, export.Access) < 0)
                return $"export '{export.Operation}' access '{export.Access}' is unsupported.";
            if (export.Limits is null)
                return $"export '{export.Operation}' limits are missing.";
            var limitError = ValidateLimits(export.Limits, "export '" + export.Operation + "'");
            if (limitError is not null)
                return limitError;
            if (export.Imports is null)
                return $"export '{export.Operation}' imports are missing.";
            if (export.Imports.Count > MaxImports)
                return $"export '{export.Operation}' imports exceed {MaxImports} entries.";
            var importSeen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var import in export.Imports)
            {
                if (import is null)
                    return $"export '{export.Operation}' imports contains a null entry.";
                if (!IsOperationId(import.Operation))
                    return $"export '{export.Operation}' import '{import.Operation}' is not canonical.";
                if (!importSeen.Add(import.Operation))
                    return $"export '{export.Operation}' imports '{import.Operation}' twice.";
                if (import.MaxCalls is < 1 or > MaxCalls)
                    return $"export '{export.Operation}' import '{import.Operation}' maxCalls "
                        + $"{import.MaxCalls} is outside 1..{MaxCalls}.";
                if (import.Scopes is null)
                    return $"export '{export.Operation}' import '{import.Operation}' scopes are missing.";
                if (import.Scopes.Count > MaxScopes)
                    return $"export '{export.Operation}' import '{import.Operation}' scopes "
                        + $"exceed {MaxScopes} entries.";
                var scopeSeen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var scope in import.Scopes)
                {
                    if (scope is null)
                        return $"export '{export.Operation}' import '{import.Operation}' scopes contains a null entry.";
                    if (scope.Source is null || scope.Source.Length is 0 or > 128
                        || HasControl(scope.Source)
                        || string.IsNullOrWhiteSpace(scope.Source))
                        return $"export '{export.Operation}' import '{import.Operation}' scope source is invalid.";
                    if (scope.Id is null || scope.Id.Length is 0 or > 128
                        || HasControl(scope.Id) || string.IsNullOrWhiteSpace(scope.Id))
                        return $"export '{export.Operation}' import '{import.Operation}' scope id is invalid.";
                    if (!scopeSeen.Add(scope.Source + "\0" + scope.Id))
                        return $"export '{export.Operation}' import '{import.Operation}' scope is duplicated.";
                }
            }
        }

        var limits = document.Limits;
        if (limits is null)
            return "limits are missing.";
        if (limits.MaxFiles is < 1 or > MaxFiles)
            return $"descriptor limit maxFiles {limits.MaxFiles} is outside 1..{MaxFiles}.";
        if (limits.MaxTotalBytes is < 1 or > MaxTotalBytes)
            return $"descriptor limit maxTotalBytes {limits.MaxTotalBytes} is outside 1..{MaxTotalBytes}.";
        if (limits.MaxSchemaBytes is < 1 or > MaxSchemaBytes)
            return $"descriptor limit maxSchemaBytes {limits.MaxSchemaBytes} is outside 1..{MaxSchemaBytes}.";

        if (document.Files.Count == 0)
            return "files list is empty.";
        if (document.Files.Count > limits.MaxFiles)
            return $"files list exceeds maxFiles {limits.MaxFiles}.";
        long totalBytes = 0;
        var fileSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in document.Files)
        {
            if (file is null)
                return "files list contains a null entry.";
            if (!IsSafeRelativePath(file.Path) || file.Path.Length > 512)
                return $"file '{file.Path}' is not a safe relative path.";
            if (!fileSeen.Add(file.Path))
                return $"file '{file.Path}' is duplicated.";
            if (file.Bytes < 0 || file.Bytes > MaxTotalBytes)
                return $"file '{file.Path}' size {file.Bytes} is outside 0..{MaxTotalBytes}.";
            totalBytes += file.Bytes;
            if (totalBytes > limits.MaxTotalBytes)
                return $"files total size exceeds maxTotalBytes {limits.MaxTotalBytes}.";
            if (!IsHexDigest(file.Sha256))
                return $"file '{file.Path}' sha256 '{file.Sha256}' is not a 64-character hex digest.";
        }

        var entry = document.Files.FirstOrDefault(file =>
            string.Equals(file.Path, declarations.Assembly, StringComparison.Ordinal));
        if (entry is null)
            return $"files list does not include the entry assembly '{declarations.Assembly}'.";
        if (!string.Equals(entry.Sha256, document.EntrySha256, StringComparison.OrdinalIgnoreCase))
            return "entrySha256 does not match the entry assembly file digest.";

        return null;
    }

    /// <summary>Normalizes raw requires/after/afterOptional declarations into the one dependency
    /// list bound by the descriptor. Shared with the manifest reader so signing and verification
    /// cannot normalize the same manifest differently.</summary>
    internal static IReadOnlyList<ModuleDescriptorRequirement> NormalizeRequirements(
        IReadOnlyList<ModuleDescriptorRequirement>? requires,
        IReadOnlyList<string>? after,
        IReadOnlyList<string>? afterOptional,
        int schemaVersion)
    {
        var requirements = new List<ModuleDescriptorRequirement>();
        foreach (var requirement in requires ?? [])
        {
            if (requirement is null)
                continue;
            requirements.Add(new ModuleDescriptorRequirement(
                requirement.Id,
                NormalizeRange(requirement.Range),
                requirement.Optional));
        }
        foreach (var id in after ?? [])
        {
            if (!string.IsNullOrWhiteSpace(id))
                requirements.Add(new ModuleDescriptorRequirement(id, "*", Optional: false));
        }
        if (schemaVersion >= 2)
        {
            foreach (var id in afterOptional ?? [])
            {
                if (!string.IsNullOrWhiteSpace(id))
                    requirements.Add(new ModuleDescriptorRequirement(id, "*", Optional: true));
            }
        }
        return requirements
            .OrderBy(requirement => requirement.Id, StringComparer.Ordinal)
            .ThenBy(requirement => requirement.Range ?? "*", StringComparer.Ordinal)
            .ThenBy(requirement => requirement.Optional)
            .ToArray();
    }

    internal static string NormalizeRange(string? range) =>
        string.IsNullOrWhiteSpace(range) ? "*" : range.Trim();

    private static string? ValidateIdentity(ModuleDescriptorDeclarations declarations)
    {
        foreach (var (label, value, maximum) in new[]
        {
            ("assembly", declarations.Assembly, 260),
            ("entry", declarations.Entry, 260),
        })
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > maximum || HasControl(value))
                return $"declaration {label} '{value}' is invalid.";
        }
        return null;
    }

    private static string? ValidateDependencies(
        ModuleDescriptorDeclarations declarations,
        string moduleId)
    {
        var ordering = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (label, list) in new[]
        {
            ("after", declarations.After),
            ("afterOptional", declarations.AfterOptional),
        })
        {
            foreach (var id in list)
            {
                if (!IsModuleToken(id, 96))
                    return $"declaration {label} id '{id}' is invalid.";
                if (string.Equals(id, moduleId, StringComparison.Ordinal))
                    return $"declaration {label} depends on itself.";
                if (!ordering.Add(id))
                    return $"declaration dependency '{id}' is duplicated.";
            }
        }
        var normalized = new HashSet<string>(StringComparer.Ordinal);
        foreach (var requirement in declarations.Requires)
        {
            if (requirement is null)
                return "declaration requires contains a null entry.";
            if (!IsModuleToken(requirement.Id, 96))
                return $"declaration requires id '{requirement.Id}' is invalid.";
            if (string.Equals(requirement.Id, moduleId, StringComparison.Ordinal))
                return "declaration requires depends on itself.";
            if (!normalized.Add(requirement.Id))
                return $"declaration requires dependency '{requirement.Id}' is duplicated.";
            var range = NormalizeRange(requirement.Range);
            if (range.Length > 128 || HasControl(range))
                return $"declaration requirement '{requirement.Id}' range is invalid.";
        }
        return null;
    }

    private static string? ValidateGames(ModuleDescriptorDeclarations declarations)
    {
        if (declarations.Games.Count > 32)
            return "declaration games exceed 32 entries.";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var game in declarations.Games)
        {
            if (game is null)
                return "declaration games contains a null entry.";
            if (!IsModuleToken(game.Id, 96))
                return $"declaration game id '{game.Id}' is invalid.";
            if (!seen.Add(game.Id))
                return $"declaration game '{game.Id}' is duplicated.";
            if (string.IsNullOrWhiteSpace(game.Name) || game.Name.Length > 120
                || HasControl(game.Name))
                return $"declaration game '{game.Id}' name is invalid.";
            if (game.StoreIds is { Count: > 16 })
                return $"declaration game '{game.Id}' storeIds exceed 16 entries.";
            foreach (var (store, value) in game.StoreIds ?? new Dictionary<string, string>())
            {
                if (!IsStoreToken(store))
                    return $"declaration game '{game.Id}' store '{store}' is invalid.";
                if (string.IsNullOrWhiteSpace(value) || value.Length > 128 || HasControl(value)
                    || value.IndexOfAny([',', '=', '\t']) >= 0)
                    return $"declaration game '{game.Id}' store value for '{store}' is invalid.";
            }
            if (game.Executable is { Length: > 512 } || HasControl(game.Executable))
                return $"declaration game '{game.Id}' executable is invalid.";
            if (game.Roots is { Count: > 32 } || game.Tools is { Count: > 32 })
                return $"declaration game '{game.Id}' roots or tools exceed 32 entries.";
            foreach (var root in game.Roots ?? [])
            {
                if (string.IsNullOrWhiteSpace(root) || root.Length > 512 || HasControl(root)
                    || root.IndexOfAny([',', '=', '\t']) >= 0)
                    return $"declaration game '{game.Id}' root '{root}' is invalid.";
            }
            foreach (var tool in game.Tools ?? [])
            {
                if (string.IsNullOrWhiteSpace(tool) || tool.Length > 512 || HasControl(tool)
                    || tool.IndexOfAny([',', '=', '\t']) >= 0)
                    return $"declaration game '{game.Id}' tool '{tool}' is invalid.";
            }
        }
        return null;
    }

    private static string? ValidateNames(
        IReadOnlyList<string> values,
        string label,
        int maximum)
    {
        if (values is null)
            return $"{label} are missing.";
        if (values.Count > maximum)
            return $"{label} exceed {maximum} entries.";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 128 || HasControl(value)
                || value.IndexOfAny([',', '=', '\t']) >= 0)
                return $"{label} entry '{value}' is invalid.";
            if (!seen.Add(value))
                return $"{label} entry '{value}' is duplicated.";
        }
        return null;
    }

    private static string? ValidateLimits(ModuleDescriptorOperationLimits limits, string label)
    {
        if (limits.MaxInputBytes is < 1 or > MaxPayloadBytes)
            return $"{label} maxInputBytes {limits.MaxInputBytes} is outside 1..{MaxPayloadBytes}.";
        if (limits.MaxOutputBytes is < 1 or > MaxPayloadBytes)
            return $"{label} maxOutputBytes {limits.MaxOutputBytes} is outside 1..{MaxPayloadBytes}.";
        if (limits.MaxCalls is < 1 or > MaxCalls)
            return $"{label} maxCalls {limits.MaxCalls} is outside 1..{MaxCalls}.";
        return null;
    }

    private static void WriteDocument(Utf8JsonWriter writer, ModuleDescriptorDocument document)
    {
        writer.WriteStartObject();
        WriteDeclarations(writer, document.Declarations);
        writer.WriteNumber("descriptorVersion", CurrentDescriptorVersion);
        writer.WriteString("entrySha256", NormalizeDigest(document.EntrySha256));
        WriteExports(writer, document.Exports);
        WriteFiles(writer, document.Files);
        writer.WriteString("id", document.Id);
        writer.WritePropertyName("limits");
        writer.WriteStartObject();
        writer.WriteNumber("maxFiles", document.Limits.MaxFiles);
        writer.WriteNumber("maxSchemaBytes", document.Limits.MaxSchemaBytes);
        writer.WriteNumber("maxTotalBytes", document.Limits.MaxTotalBytes);
        writer.WriteEndObject();
        writer.WriteNumber("minHostApi", document.MinHostApi);
        writer.WriteNumber("packageFormat", document.PackageFormat);
        WriteStrings(writer, "permissions", document.Permissions);
        writer.WriteString("publisher", document.Publisher);
        WriteRoutes(writer, document.Routes);
        WriteSchemas(writer, document.Schemas);
        writer.WriteNumber("signatureVersion", document.SignatureVersion);
        WriteTargets(writer, document.Targets);
        writer.WriteString("version", document.Version);
        writer.WriteEndObject();
    }

    private static void WriteDeclarations(Utf8JsonWriter writer, ModuleDescriptorDeclarations declarations)
    {
        writer.WritePropertyName("declarations");
        writer.WriteStartObject();
        WriteStrings(writer, "after", declarations.After);
        WriteStrings(writer, "afterOptional", declarations.AfterOptional);
        writer.WriteString("assembly", declarations.Assembly);
        WriteStrings(writer, "capabilities", declarations.Capabilities);
        WriteStrings(
            writer,
            "commandRoots",
            declarations.CommandRoots.Distinct(StringComparer.Ordinal));
        if (declarations.ContractVersion is { } contractVersion)
            writer.WriteNumber("contractVersion", contractVersion);
        else
            writer.WriteNull("contractVersion");
        writer.WriteString("distribution", NormalizeVerbose(declarations.Distribution));
        writer.WriteString("entry", declarations.Entry);
        writer.WriteString("execution", NormalizeExecution(declarations.Execution));
        writer.WritePropertyName("games");
        writer.WriteStartArray();
        foreach (var game in declarations.Games
                     .OrderBy(item => item.Id, StringComparer.Ordinal)
                     .ThenBy(item => item.Name, StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            if (game.Executable is null)
                writer.WriteNull("executable");
            else
                writer.WriteString("executable", game.Executable);
            writer.WriteString("id", game.Id);
            writer.WriteString("name", game.Name);
            WriteNullableStrings(writer, "roots", game.Roots);
            if (game.StoreIds is null)
            {
                writer.WriteNull("storeIds");
            }
            else
            {
                writer.WritePropertyName("storeIds");
                writer.WriteStartObject();
                foreach (var pair in game.StoreIds.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                    writer.WriteString(pair.Key, pair.Value);
                writer.WriteEndObject();
            }
            WriteNullableStrings(writer, "tools", game.Tools);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteString("kind", NormalizeVerbose(declarations.Kind));
        WriteStrings(writer, "platforms", declarations.Platforms);
        writer.WritePropertyName("requires");
        writer.WriteStartArray();
        foreach (var requirement in declarations.Requires
                     .OrderBy(item => item.Id, StringComparer.Ordinal)
                     .ThenBy(item => NormalizeRange(item.Range), StringComparer.Ordinal)
                     .ThenBy(item => item.Optional))
        {
            writer.WriteStartObject();
            writer.WriteString("id", requirement.Id);
            writer.WriteBoolean("optional", requirement.Optional);
            writer.WriteString("range", NormalizeRange(requirement.Range));
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteNumber("schemaVersion", declarations.SchemaVersion);
        WriteStrings(writer, "settings", declarations.Settings);
        writer.WriteEndObject();
    }

    private static void WriteTargets(Utf8JsonWriter writer, IReadOnlyList<ModuleDescriptorTarget> targets)
    {
        writer.WritePropertyName("targets");
        writer.WriteStartArray();
        foreach (var target in targets
                     .OrderBy(item => item.Runtime, StringComparer.Ordinal)
                     .ThenBy(item => item.Entry, StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("entry", target.Entry);
            writer.WriteString("runtime", target.Runtime);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static void WriteSchemas(Utf8JsonWriter writer, IReadOnlyList<ModuleDescriptorSchema> schemas)
    {
        writer.WritePropertyName("schemas");
        writer.WriteStartArray();
        foreach (var schema in schemas
                     .OrderBy(item => item.Id, StringComparer.Ordinal)
                     .ThenBy(item => item.SchemaVersion)
                     .ThenBy(item => item.Digest, StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("digest", NormalizeDigest(schema.Digest));
            writer.WriteString("id", schema.Id);
            writer.WriteNumber("schemaVersion", schema.SchemaVersion);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static void WriteRoutes(Utf8JsonWriter writer, IReadOnlyList<ModuleDescriptorRoute> routes)
    {
        writer.WritePropertyName("routes");
        writer.WriteStartArray();
        foreach (var route in routes
                     .OrderBy(item => item.Route, StringComparer.Ordinal)
                     .ThenBy(item => item.Operation, StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            if (route.Group is null)
                writer.WriteNull("group");
            else
                writer.WriteString("group", route.Group);
            writer.WriteString("operation", route.Operation);
            writer.WriteBoolean("optional", route.Optional);
            writer.WriteString("route", route.Route);
            if (route.Summary is null)
                writer.WriteNull("summary");
            else
                writer.WriteString("summary", route.Summary);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static void WriteExports(Utf8JsonWriter writer, IReadOnlyList<ModuleDescriptorExport> exports)
    {
        writer.WritePropertyName("exports");
        writer.WriteStartArray();
        foreach (var export in exports.OrderBy(item => item.Operation, StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("access", export.Access);
            writer.WriteString("effect", export.Effect);
            writer.WritePropertyName("imports");
            writer.WriteStartArray();
            foreach (var import in export.Imports
                         .OrderBy(item => item.Operation, StringComparer.Ordinal)
                         .ThenBy(item => item.Required)
                         .ThenBy(item => item.MaxCalls))
            {
                writer.WriteStartObject();
                writer.WriteNumber("maxCalls", import.MaxCalls);
                writer.WriteString("operation", import.Operation);
                writer.WriteBoolean("required", import.Required);
                writer.WritePropertyName("scopes");
                writer.WriteStartArray();
                foreach (var scope in import.Scopes
                             .OrderBy(item => item.Source, StringComparer.Ordinal)
                             .ThenBy(item => item.Id, StringComparer.Ordinal))
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", scope.Id);
                    writer.WriteString("source", scope.Source);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteString("input", export.Input);
            writer.WritePropertyName("limits");
            writer.WriteStartObject();
            writer.WriteNumber("maxCalls", export.Limits.MaxCalls);
            writer.WriteNumber("maxInputBytes", export.Limits.MaxInputBytes);
            writer.WriteNumber("maxOutputBytes", export.Limits.MaxOutputBytes);
            writer.WriteEndObject();
            writer.WriteString("operation", export.Operation);
            writer.WriteBoolean("optional", export.Optional);
            writer.WriteString("output", export.Output);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static void WriteFiles(Utf8JsonWriter writer, IReadOnlyList<ModuleDescriptorFile> files)
    {
        writer.WritePropertyName("files");
        writer.WriteStartArray();
        foreach (var file in files.OrderBy(item => item.Path, StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteNumber("bytes", file.Bytes);
            writer.WriteString("path", file.Path);
            writer.WriteString("sha256", NormalizeDigest(file.Sha256));
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static void WriteStrings(
        Utf8JsonWriter writer,
        string property,
        IEnumerable<string> values)
    {
        writer.WritePropertyName(property);
        writer.WriteStartArray();
        foreach (var value in values.OrderBy(item => item, StringComparer.Ordinal))
            writer.WriteStringValue(value);
        writer.WriteEndArray();
    }

    private static void WriteNullableStrings(
        Utf8JsonWriter writer,
        string property,
        IReadOnlyList<string>? values)
    {
        if (values is null)
        {
            writer.WriteNull(property);
            return;
        }
        WriteStrings(writer, property, values);
    }

    internal static string NormalizeVerbose(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToLowerInvariant();

    internal static string NormalizeExecution(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "in-process" : value.Trim().ToLowerInvariant();

    internal static bool IsSafeRelativePath(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 512 || HasControl(value))
            return false;
        if (value[0] is '/' or '\\')
            return false;
        if (value.Contains('\\', StringComparison.Ordinal) || value.Contains(':', StringComparison.Ordinal))
            return false;
        foreach (var segment in value.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
                return false;
        }
        return true;
    }

    internal static bool IsHexDigest(string? value)
    {
        if (value is null || value.Length != 64)
            return false;
        foreach (var character in value)
        {
            if (character is not ((>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F')))
                return false;
        }
        return true;
    }

    internal static bool IsModuleToken(string? value, int maximum) =>
        value is { Length: > 0 }
        && value.Length <= maximum
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.' or ':');

    internal static bool IsStoreToken(string? value) =>
        value is { Length: > 0 and <= 32 }
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.');

    private static string NormalizeDigest(string value) => value.ToLowerInvariant();

    private static bool IsLowerToken(string? value, int maximum)
    {
        if (value is null || value.Length is 0 || value.Length > maximum)
            return false;
        if (value[0] is < 'a' or > 'z')
            return false;
        foreach (var character in value)
        {
            if (character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '-')
                continue;
            return false;
        }
        return true;
    }

    private static bool IsOperationId(string? value)
    {
        if (value is null || value.Length is 0 or > 192)
            return false;
        var slash = value.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0 || slash != value.LastIndexOf('/'))
            return false;
        var at = value.IndexOf('@', slash + 1);
        if (at <= slash + 1 || at != value.LastIndexOf('@'))
            return false;
        var owner = value[..slash];
        var name = value[(slash + 1)..at];
        var major = value[(at + 1)..];
        if (!IsSegmentList(owner) || !IsSegmentList(name))
            return false;
        if (major.Length is 0 or > 6 || major[0] is < '1' or > '9')
            return false;
        return major.All(character => character is >= '0' and <= '9');
    }

    private static bool IsSegmentList(string value)
    {
        if (value.Length == 0 || value[0] is < 'a' or > 'z')
            return false;
        var previousSeparator = false;
        foreach (var character in value)
        {
            if (character is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                previousSeparator = false;
                continue;
            }
            if (character is '.' or '-')
            {
                if (previousSeparator)
                    return false;
                previousSeparator = true;
                continue;
            }
            return false;
        }
        return !previousSeparator;
    }

    private static bool IsCapability(string? value)
    {
        if (value is null || value.Length is < 3 or > 96)
            return false;
        var separator = value.IndexOf(':', StringComparison.Ordinal);
        if (separator <= 0 || separator == value.Length - 1
            || value.IndexOf(':', separator + 1) >= 0)
            return false;
        return IsCapabilitySegment(value[..separator], 48)
            && IsCapabilitySegment(value[(separator + 1)..], 47);
    }

    private static bool IsCapabilitySegment(string value, int maximumLength)
    {
        if (value.Length is 0 || value.Length > maximumLength
            || value[0] is < 'a' or > 'z')
            return false;
        var previousSeparator = false;
        foreach (var character in value)
        {
            if (character is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                previousSeparator = false;
            }
            else if (character is '.' or '-')
            {
                if (previousSeparator)
                    return false;
                previousSeparator = true;
            }
            else
            {
                return false;
            }
        }
        return !previousSeparator;
    }

    private static bool HasControl(string? value) =>
        value is not null && value.Any(char.IsControl);
}
