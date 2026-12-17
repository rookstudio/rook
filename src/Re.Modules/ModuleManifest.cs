using System.Text.Json;
using Re.GameKit;
using System.Text.Json.Serialization;
using Re.Module.Sdk;

namespace Re.Modules;

/// <summary>The manifest fields the loader, trust audit and local package management share. The
/// reader is the one place that defines defaults, required identity fields and exception handling,
/// so a manifest cannot pass one surface and fail another for a parser reason.</summary>
internal sealed record ModuleManifest
{
    /// <summary>The manifest file name below one module directory.</summary>
    public const string FileName = "module.json";

    /// <summary>The newest manifest schema this host understands. Schema 3 adds
    /// <see cref="Contributes"/>, the declarative catalog a surface reads without loading the
    /// assembly; schema 4 adds typed, versioned <see cref="Requires"/> dependencies.</summary>
    public const int CurrentSchemaVersion = 4;

    /// <summary>The oldest manifest schema this host still understands.</summary>
    public const int MinimumSchemaVersion = 1;

    /// <summary>The schema that introduced optional ordering.</summary>
    public const int OptionalOrderingSchemaVersion = 2;

    /// <summary>The manifest schema that introduced typed, versioned requirements.</summary>
    public const int RequirementsSchemaVersion = 4;

    /// <summary>The current package envelope format. Format 2 binds the canonical descriptor
    /// signature payload and is the only format emitted by updated packers; the constant lives
    /// with the canonical descriptor emitter so signing and reading cannot drift.</summary>
    public const int CurrentPackageFormat = ModuleDescriptorCanonical.CurrentPackageFormat;

    /// <summary>The package format this manifest declares. Older manifests default to format 2
    /// so existing manifests remain parseable until the coordinated Stage 3 cut enforces the
    /// exact version; a mismatching explicit value is refused.</summary>
    public int PackageFormat { get; init; } = CurrentPackageFormat;

    public string Id { get; init; } = string.Empty;

    public string Assembly { get; init; } = string.Empty;

    public string Entry { get; init; } = string.Empty;

    public IReadOnlyList<string>? After { get; init; }

    /// <summary>Ordering hints, not dependencies. Schema 2 only: each id that is present is ordered
    /// before this module, while an absent id is ignored and never skips this module.</summary>
    public IReadOnlyList<string>? AfterOptional { get; init; }

    /// <summary>Typed dependencies introduced by schema 4. <see cref="After"/> and
    /// <see cref="AfterOptional"/> remain the legacy spelling; the loader normalizes all three
    /// through <see cref="Requirements"/>.</summary>
    public IReadOnlyList<ModuleRequirement>? Requires { get; init; }

    public int SchemaVersion { get; init; } = MinimumSchemaVersion;

    /// <summary>What the module is for: <c>"game"</c> for a playable ecosystem, <c>"extension"</c>
    /// or absent for account providers, tools and shared services. A game module must contribute a
    /// game status, so no surface can silently omit it.</summary>
    public string? Kind { get; init; }

    /// <summary>True when the manifest declares a playable ecosystem.</summary>
    [JsonIgnore]
    public bool IsGame => string.Equals(Kind, ModuleKinds.Game, StringComparison.OrdinalIgnoreCase);

    /// <summary>How this module ships: <c>bundled</c> beside the launcher, or <c>registry</c> as a
    /// separate package discovered through the official registry. Missing means bundled, so every
    /// existing manifest keeps its current distribution.</summary>
    public string? Distribution { get; init; }

    /// <summary>True when the module is published separately rather than included with the base
    /// launcher.</summary>
    [JsonIgnore]
    public bool IsRegistryOnly => string.Equals(
        Distribution, ModuleDistributions.Registry, StringComparison.OrdinalIgnoreCase);

    /// <summary>Where the module's commands run: <c>in-process</c> (absent or empty) inside the
    /// host, or <c>isolated</c> in a worker process. An unknown value is refused by
    /// <see cref="ModuleCompatibility"/> before any assembly is loaded.</summary>
    public string? Execution { get; init; }

    /// <summary>True when the manifest asks for out-of-process command execution.</summary>
    [JsonIgnore]
    public bool IsIsolated =>
        string.Equals(
            ModuleExecution.Normalize(Execution),
            ModuleExecution.Isolated,
            StringComparison.Ordinal);

    public string Version { get; init; } = "1.0.0";

    public int MinHostApi { get; init; } = 1;

    /// <summary>The contract version the manifest claims the module was built against. Optional and
    /// descriptive only: the loader reads the assembly's <c>Re.Module.Contracts</c> reference from PE
    /// metadata, and that reference remains authoritative.</summary>
    public int? ContractVersion { get; init; }

    public IReadOnlyList<string>? Permissions { get; init; }

    /// <summary>Deployment setting names this module may read through <c>ModuleOptions</c>. The
    /// host exposes only keys listed here; absent or empty means none.</summary>
    public IReadOnlyList<string>? Settings { get; init; }

    /// <summary>Operating systems this module supports: <c>linux</c>, <c>windows</c>,
    /// <c>macos</c>, <c>freebsd</c>, <c>android</c> or <c>ios</c>. Absent or empty means every
    /// platform. The signed registry carries the same field for discovery; this local copy is
    /// checked again before an assembly is loaded.</summary>
    public IReadOnlyList<string>? Platforms { get; init; }

    /// <summary>Module-owned capability names this manifest declares for non-executing surfaces
    /// such as <c>module list</c>. Names are lowercase <c>domain:name</c> tokens; they are
    /// descriptive, not permission grants, and the host does not enforce them.</summary>
    public IReadOnlyList<string>? Capabilities { get; init; }

    /// <summary>Declarative catalog contributions. Schema 3; absent on older manifests. A game
    /// module that declares games is checked against its runtime <c>AddGame</c> set.</summary>
    public ModuleContributions? Contributes { get; init; }

    public string? Sha256 { get; init; }

    public string? Signature { get; init; }

    public string SignatureAlgorithm { get; init; } = ModuleTrustVerifier.SignatureAlgorithm;

    /// <summary>Which canonical text the signature covers: 1 (or absent) signs the identity and the
    /// entry assembly digest only; 2 additionally signs every file named in <see cref="Files"/>; 3
    /// also signs the manifest declarations the loader acts on; 4 also signs the normalized
    /// dependency graph; 5 also signs the declared operating-system platforms; 6 signs the
    /// domain-separated canonical JSON descriptor shared with <c>Re.ContractGen</c>. Pinned trust
    /// admits version 4 and later and requires version 5 when platforms are declared; the pre-cut
    /// host accepts versions 1 through 6 until the coordinated Stage 3 cut.</summary>
    public int SignatureVersion { get; init; } = ModuleSignaturePayload.EntryOnlyVersion;

    /// <summary>Every file a signature-version-2 through 6 signature covers, with its declared
    /// SHA-256 and, for version 6, its declared byte size. Absent or empty for signature version
    /// 1. Sorted by ordinal path when the publisher writes it.</summary>
    public IReadOnlyList<ModuleSignedFile>? Files { get; init; }

    /// <summary>The directory the manifest was read from. Never accepted from the manifest file.</summary>
    [JsonIgnore]
    public string Directory { get; init; } = string.Empty;

    /// <summary>The declarations a signature binds. They are derived only from manifest fields,
    /// never from the filesystem, so the loader and verifier construct the exact same canonical
    /// text.</summary>
    public ModuleSignatureDeclarations SignatureDeclarations() => new(
        SchemaVersion,
        Kind,
        Distribution,
        Assembly,
        Entry,
        Execution,
        ContractVersion,
        After?.ToArray() ?? [],
        SchemaVersion >= 2 ? AfterOptional?.ToArray() ?? [] : [],
        Settings?.ToArray() ?? [],
        Capabilities?.ToArray() ?? [])
    {
        Games = Contributes?.Games?.ToArray() ?? [],
        CommandRoots = Contributes?.CommandRoots?.ToArray() ?? [],
        Platforms = Platforms?.ToArray() ?? [],
        Requires = Requirements(),
    };

    /// <summary>Every dependency in one normalized, de-duplicated form. A schema-4
    /// <see cref="Requires"/> entry carries its range; legacy <see cref="After"/> and
    /// <see cref="AfterOptional"/> entries become required or optional <c>*</c> requirements.</summary>
    public IReadOnlyList<ModuleRequirement> Requirements()
    {
        var requirements = ModuleDescriptorCanonical.NormalizeRequirements(
            (Requires ?? [])
                .Where(requirement => requirement is not null)
                .Select(requirement => new ModuleDescriptorRequirement(
                    requirement.Id,
                    requirement.Range,
                    requirement.Optional))
                .ToArray(),
            After ?? [],
            AfterOptional ?? [],
            SchemaVersion);
        return requirements
            .Select(requirement => new ModuleRequirement(
                requirement.Id,
                requirement.Range,
                requirement.Optional))
            .ToArray();
    }
}

/// <summary>One typed module dependency. A null or empty range means <c>*</c>; optional
/// requirements order a present module but never skip the dependent when it is absent.</summary>
public sealed record ModuleRequirement(string Id, string? Range, bool Optional = false);

/// <summary>Reads one <c>module.json</c> with the shared completeness, schema, host-API and
/// capability rules. Every surface uses this reader, so install cannot accept a manifest that the
/// next startup would reject.</summary>
internal static class ModuleManifestReader
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>Reads and validates the manifest directly below <paramref name="directory"/>.</summary>
    public static bool TryRead(
        string directory,
        out ModuleManifest manifest,
        out string error)
    {
        var path = Path.Combine(directory, ModuleManifest.FileName);
        try
        {
            var parsed = JsonSerializer.Deserialize<ModuleManifest>(
                RegularFile.ReadAllText(path),
                Json);
            if (parsed is null
                || string.IsNullOrWhiteSpace(parsed.Id)
                || string.IsNullOrWhiteSpace(parsed.Assembly)
                || string.IsNullOrWhiteSpace(parsed.Entry))
            {
                manifest = new ModuleManifest();
                error = $"Module manifest '{path}' is incomplete; id, assembly and entry are required.";
                return false;
            }

            var compatibility = ModuleCompatibility.Check(parsed);
            if (compatibility is not null)
            {
                manifest = new ModuleManifest();
                error = compatibility;
                return false;
            }

            manifest = parsed with { Directory = directory };
            error = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or JsonException
            or UnauthorizedAccessException)
        {
            manifest = new ModuleManifest();
            error = $"Module manifest '{path}' could not be read: {exception.Message}";
            return false;
        }
    }
}

/// <summary>The distribution values a manifest can declare.</summary>
internal static class ModuleDistributions
{
    public const string Bundled = "bundled";
    public const string Registry = "registry";
}

/// <summary>The execution modes a manifest can declare. Missing or empty means in-process, so
/// every manifest written before the field existed keeps its current behavior.</summary>
public static class ModuleExecution
{
    /// <summary>Commands run inside the host process; the default when the field is absent.</summary>
    public const string InProcess = "in-process";

    /// <summary>Commands are intended to run in a separate worker process.</summary>
    public const string Isolated = "isolated";

    /// <summary>Canonicalizes a declared mode: trimmed and lowercased, with absent or empty
    /// collapsed to <see cref="InProcess"/>. An unknown value is returned unchanged rather than
    /// silently coerced into a supported mode.</summary>
    public static string Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? InProcess : value.Trim().ToLowerInvariant();

    /// <summary>True when the declared mode is supported; absent or empty counts as
    /// <see cref="InProcess"/>.</summary>
    public static bool IsKnown(string? value) =>
        Normalize(value) is InProcess or Isolated;
}

/// <summary>The operating-system vocabulary shared by manifests and signed registry offers.</summary>
internal static class ModulePlatforms
{
    internal const string Linux = "linux";
    internal const string Windows = "windows";
    internal const string MacOs = "macos";
    internal const string FreeBsd = "freebsd";
    internal const string Android = "android";
    internal const string Ios = "ios";

    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        Linux, Windows, MacOs, FreeBsd, Android, Ios,
    };

    /// <summary>The platform token for this process.</summary>
    internal static string Current =>
        OperatingSystem.IsLinux() ? Linux
        : OperatingSystem.IsWindows() ? Windows
        : OperatingSystem.IsMacOS() ? MacOs
        : OperatingSystem.IsFreeBSD() ? FreeBsd
        : OperatingSystem.IsAndroid() ? Android
        : OperatingSystem.IsIOS() ? Ios
        : "unknown";

    /// <summary>An empty declaration is intentionally universal; an unknown current platform
    /// matches only an empty declaration.</summary>
    internal static bool Supports(IReadOnlyList<string>? platforms) =>
        platforms is not { Count: > 0 }
        || platforms.Contains(Current, StringComparer.Ordinal);

    /// <summary>Validates a platform list without consulting the current process.</summary>
    internal static string? Validate(IReadOnlyList<string>? platforms)
    {
        if (platforms is null)
            return null;
        if (platforms.Count > Known.Count)
            return "declares duplicate or too many platforms.";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var platform in platforms)
        {
            if (!Known.Contains(platform))
                return $"declares unknown platform '{platform}'.";
            if (!seen.Add(platform))
                return $"declares platform '{platform}' twice.";
        }
        return null;
    }

    internal static string Display(IReadOnlyList<string>? platforms) =>
        platforms is { Count: > 0 }
            ? string.Join(", ", platforms)
            : "all";
}

/// <summary>The one compatibility check for a parsed manifest. The loader, audit, install, verify
/// and list paths all reach this before any assembly is loaded.</summary>
internal static class ModuleCompatibility
{
    /// <summary>Returns a named reason when this host cannot run the manifest, otherwise null.</summary>
    public static string? Check(ModuleManifest manifest)
    {
        if (manifest.SchemaVersion is < ModuleManifest.MinimumSchemaVersion
            or > ModuleManifest.CurrentSchemaVersion)
        {
            return $"Module '{manifest.Id}' declares manifest schema {manifest.SchemaVersion}; "
                + $"this host supports schemas {ModuleManifest.MinimumSchemaVersion} through "
                + $"{ModuleManifest.CurrentSchemaVersion}.";
        }

        if (manifest.PackageFormat != ModuleManifest.CurrentPackageFormat)
        {
            return $"Module '{manifest.Id}' declares package format {manifest.PackageFormat}; "
                + $"this host supports package format {ModuleManifest.CurrentPackageFormat}.";
        }

        if (manifest.SignatureVersion is < ModuleSignaturePayload.EntryOnlyVersion
            or > ModuleSignaturePayload.JsonDescriptorVersion)
        {
            return $"Module '{manifest.Id}' declares signature version {manifest.SignatureVersion}; "
                + $"supported versions are {ModuleSignaturePayload.EntryOnlyVersion} through "
                + $"{ModuleSignaturePayload.JsonDescriptorVersion}.";
        }

        if (ModuleSignaturePayload.CoversFiles(manifest.SignatureVersion))
        {
            if (manifest.Files is null || manifest.Files.Count == 0)
            {
                return $"Module '{manifest.Id}' declares signature version "
                    + $"{manifest.SignatureVersion} but no files list.";
            }

            if (!manifest.Files.Any(file => file is not null && string.Equals(
                    file.Path,
                    manifest.Assembly,
                    StringComparison.Ordinal)))
            {
                return $"Module '{manifest.Id}' signature version "
                    + $"{manifest.SignatureVersion} does not list its entry assembly "
                    + $"'{manifest.Assembly}'.";
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in manifest.Files)
            {
                if (file is null || string.IsNullOrEmpty(file.Path)
                    || HasControl(file.Path) || !seen.Add(file.Path))
                {
                    return $"Module '{manifest.Id}' files list contains an empty, control-bearing "
                        + $"or duplicate path '{file?.Path}'.";
                }
                if (manifest.SignatureVersion >= ModuleSignaturePayload.JsonDescriptorVersion
                    && file.Bytes is null)
                {
                    return $"Module '{manifest.Id}' declares signature version "
                        + $"{manifest.SignatureVersion} but file '{file.Path}' has no byte size; "
                        + "signature version 6 binds every file size.";
                }
                if (file.Bytes is < 0)
                {
                    return $"Module '{manifest.Id}' file '{file.Path}' declares a negative byte size.";
                }
            }
        }
        else if (manifest.Files is not null)
        {
            return $"Module '{manifest.Id}' declares a files list but signature version "
                + $"{ModuleSignaturePayload.EntryOnlyVersion} signs only the entry assembly.";
        }

        if (manifest.MinHostApi < 1)
        {
            return $"Module '{manifest.Id}' declares host API {manifest.MinHostApi}; "
                + "the minimum supported host API is 1.";
        }

        if (manifest.MinHostApi > ModuleContract.Version)
        {
            return $"Module '{manifest.Id}' requires host API {manifest.MinHostApi}; "
                + $"this host provides API {ModuleContract.Version}.";
        }

        if (ModulePlatforms.Validate(manifest.Platforms) is { } platformError)
            return $"Module '{manifest.Id}' {platformError}";

        if (!ModulePlatforms.Supports(manifest.Platforms))
        {
            return $"Module '{manifest.Id}' supports {ModulePlatforms.Display(manifest.Platforms)}; "
                + $"this host is {ModulePlatforms.Current}.";
        }

        if (!string.IsNullOrWhiteSpace(manifest.Kind)
            && !ModuleKinds.IsKnown(manifest.Kind))
        {
            return $"Module '{manifest.Id}' declares kind '{manifest.Kind}'; supported kinds "
                + $"are '{ModuleKinds.Game}' and '{ModuleKinds.Extension}'.";
        }

        var identityError = ValidateIdentity(manifest);
        if (identityError is not null)
            return identityError;

        var dependencyError = ValidateDependencies(manifest);
        if (dependencyError is not null)
            return dependencyError;

        if (manifest.Contributes is not null
            && !string.IsNullOrWhiteSpace(manifest.Signature)
            && manifest.SignatureVersion < ModuleSignaturePayload.ManifestAndFilesVersion)
        {
            return $"Module '{manifest.Id}' declares contributes under signature version "
                + $"{manifest.SignatureVersion}; the catalog requires signature version "
                + $"{ModuleSignaturePayload.ManifestAndFilesVersion}.";
        }

        if (manifest.Requires is not null && manifest.SchemaVersion < ModuleManifest.RequirementsSchemaVersion)
        {
            return $"Module '{manifest.Id}' declares requires but uses schema "
                + $"{manifest.SchemaVersion}; requires requires schema "
                + $"{ModuleManifest.RequirementsSchemaVersion}.";
        }

        if (manifest.Contributes is not null && manifest.SchemaVersion < 3)
        {
            return $"Module '{manifest.Id}' declares contributes but uses schema "
                + $"{manifest.SchemaVersion}; contributes requires schema 3.";
        }

        var contributionError = ValidateContributions(manifest);
        if (contributionError is not null)
            return contributionError;

        if (manifest.IsGame && manifest.SchemaVersion >= 3
            && (manifest.Contributes?.Games is not { Count: > 0 }))
        {
            return $"Game module '{manifest.Id}' uses schema 3 or later without contributes.games; "
                + "a schema-3+ game must declare its catalog entry.";
        }

        if (!string.IsNullOrWhiteSpace(manifest.Distribution)
            && !string.Equals(manifest.Distribution, ModuleDistributions.Bundled, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(manifest.Distribution, ModuleDistributions.Registry, StringComparison.OrdinalIgnoreCase))
        {
            return $"Module '{manifest.Id}' declares distribution '{manifest.Distribution}'; supported "
                + $"values are '{ModuleDistributions.Bundled}' and '{ModuleDistributions.Registry}'.";
        }

        if (!ModuleExecution.IsKnown(manifest.Execution))
        {
            return $"Module '{manifest.Id}' declares execution '{manifest.Execution}'; supported "
                + $"values are '{ModuleExecution.InProcess}' and '{ModuleExecution.Isolated}'.";
        }

        return ValidateCapabilities(manifest);
    }

    private static string? ValidateIdentity(ModuleManifest manifest)
    {
        foreach (var (label, value, maximum) in new[]
        {
            ("id", manifest.Id, 64),
            ("assembly", manifest.Assembly, 260),
            ("entry", manifest.Entry, 260),
        })
        {
            if (value.Length > maximum || HasControl(value))
                return $"Module '{manifest.Id}' has an invalid {label}.";
            if (label == "id" && !IsContributionToken(value))
                return $"Module '{manifest.Id}' has an invalid id.";
        }

        var settings = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(manifest.Version)
            || manifest.Version.Length > 64
            || HasControl(manifest.Version))
        {
            return $"Module '{manifest.Id}' has an invalid version.";
        }

        foreach (var setting in manifest.Settings ?? [])
        {
            if (string.IsNullOrWhiteSpace(setting) || setting.Length > 128
                || HasControl(setting) || HasCanonicalDelimiter(setting)
                || !settings.Add(setting))
            {
                return $"Module '{manifest.Id}' has an invalid settings entry or a duplicate.";
            }
        }

        var permissions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var permission in manifest.Permissions ?? [])
        {
            if (string.IsNullOrWhiteSpace(permission) || permission.Length > 128
                || HasControl(permission) || HasCanonicalDelimiter(permission)
                || !permissions.Add(permission))
            {
                return $"Module '{manifest.Id}' has an invalid permissions entry or a duplicate.";
            }
        }

        return null;
    }

    private static string? ValidateDependencies(ModuleManifest manifest)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var total = 0;
        foreach (var (label, dependencies) in new[]
        {
            ("after", manifest.After),
            ("afterOptional", manifest.AfterOptional),
        })
        {
            if (dependencies is null)
                continue;
            total += dependencies.Count;
            foreach (var dependency in dependencies)
            {
                if (!IsContributionToken(dependency))
                    return $"Module '{manifest.Id}' has an invalid {label} id '{dependency}'.";
                if (string.Equals(dependency, manifest.Id, StringComparison.Ordinal))
                    return $"Module '{manifest.Id}' cannot depend on itself.";
                if (!seen.Add(dependency))
                    return $"Module '{manifest.Id}' declares '{dependency}' more than once across its "
                        + "dependency lists.";
            }
        }

        foreach (var requirement in manifest.Requires ?? [])
        {
            total++;
            if (requirement is null || !IsContributionToken(requirement.Id))
            {
                return $"Module '{manifest.Id}' has an invalid requires id '{requirement?.Id}'.";
            }
            if (string.Equals(requirement.Id, manifest.Id, StringComparison.Ordinal))
                return $"Module '{manifest.Id}' cannot depend on itself.";
            if (!seen.Add(requirement.Id))
                return $"Module '{manifest.Id}' declares '{requirement.Id}' more than once across its "
                    + "dependency lists.";
            if (!ModuleVersionRange.TryParse(requirement.Range, out _, out var rangeError))
            {
                return $"Module '{manifest.Id}' dependency '{requirement.Id}' has an invalid range: "
                    + rangeError;
            }
        }

        return total <= 64
            ? null
            : $"Module '{manifest.Id}' declares more than 64 dependency entries.";
    }

    private static bool HasCanonicalDelimiter(string? value) =>
        value is not null && value.IndexOfAny([',', '=', '\t']) >= 0;

    private static string? ValidateContributions(ModuleManifest manifest)
    {
        var commandRootSet = new HashSet<string>(StringComparer.Ordinal);
        var commandRoots = manifest.Contributes?.CommandRoots;
        if (commandRoots is not null)
        {
            if (commandRoots.Count > 32)
                return $"Module '{manifest.Id}' declares {commandRoots.Count} command roots; "
                    + "the maximum is 32.";
            foreach (var root in commandRoots)
            {
                if (!IsContributionToken(root) || root.Length > 64)
                    return $"Module '{manifest.Id}' has an invalid command root '{root}'.";
                if (!commandRootSet.Add(root))
                    return $"Module '{manifest.Id}' declares command root '{root}' twice.";
            }
        }
        var games = manifest.Contributes?.Games;
        if (games is null || games.Count == 0)
            return null;
        if (games.Count > 32)
            return $"Module '{manifest.Id}' declares {games.Count} games; the maximum is 32.";

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var game in games)
        {
            if (game is null || !IsContributionToken(game.Id))
            {
                return $"Module '{manifest.Id}' has an invalid contributed game id '{game?.Id}'.";
            }
            if (!seen.Add(game.Id))
                return $"Module '{manifest.Id}' declares game '{game.Id}' twice.";
            if (string.IsNullOrWhiteSpace(game.Name)
                || game.Name.Length > 120
                || HasControl(game.Name))
            {
                return $"Module '{manifest.Id}' game '{game.Id}' needs a display name "
                    + "without control characters.";
            }
            if (game.StoreIds is { Count: > 16 })
                return $"Module '{manifest.Id}' game '{game.Id}' declares more than 16 store ids.";
            foreach (var (store, value) in game.StoreIds ?? new Dictionary<string, string>())
            {
                if (!ModuleDescriptorCanonical.IsStoreToken(store) || string.IsNullOrWhiteSpace(value)
                    || value.Length > 128 || HasControl(value)
                    || HasCanonicalDelimiter(value))
                {
                    return $"Module '{manifest.Id}' game '{game.Id}' has an invalid store id entry.";
                }
            }
            if (game.Executable is { Length: > 512 } || HasControl(game.Executable))
                return $"Module '{manifest.Id}' game '{game.Id}' has an invalid executable.";
            if (game.Roots is { Count: > 32 } || game.Tools is { Count: > 32 })
                return $"Module '{manifest.Id}' game '{game.Id}' declares too many roots or tools.";
            foreach (var root in game.Roots ?? [])
            {
                if (string.IsNullOrWhiteSpace(root) || root.Length > 512 || HasControl(root)
                    || HasCanonicalDelimiter(root))
                {
                    return $"Module '{manifest.Id}' game '{game.Id}' has an invalid root.";
                }
                if (commandRootSet.Contains(root))
                {
                    return $"Module '{manifest.Id}' declares root '{root}' in both "
                        + "contributes.commandRoots and contributes.games.";
                }
            }
            foreach (var tool in game.Tools ?? [])
            {
                if (string.IsNullOrWhiteSpace(tool) || tool.Length > 512 || HasControl(tool)
                    || HasCanonicalDelimiter(tool))
                {
                    return $"Module '{manifest.Id}' game '{game.Id}' has an invalid tool.";
                }
            }
        }

        return null;
    }

    private static bool IsContributionToken(string? value) =>
        value is { Length: > 0 and <= 96 }
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.' or ':');

    private static bool HasControl(string? value) =>
        value is not null && value.Any(char.IsControl);

    private static string? ValidateCapabilities(ModuleManifest manifest)
    {
        var capabilities = manifest.Capabilities;
        if (capabilities is null || capabilities.Count == 0)
            return null;

        if (capabilities.Count > 32)
            return $"Module '{manifest.Id}' declares {capabilities.Count} capabilities; "
                + "the maximum is 32.";

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var capability in capabilities)
        {
            if (!IsCapabilityToken(capability))
            {
                return $"Module '{manifest.Id}' capability '{capability}' is invalid; "
                    + "use a lowercase 'domain:name' token of at most 96 characters.";
            }

            if (!seen.Add(capability))
            {
                return $"Module '{manifest.Id}' declares capability '{capability}' twice.";
            }
        }

        return null;
    }

    private static bool IsCapabilityToken(string? value)
    {
        if (value is null || value.Length is < 3 or > 96)
            return false;

        var separator = value.IndexOf(':');
        if (separator <= 0
            || separator == value.Length - 1
            || value.IndexOf(':', separator + 1) >= 0)
        {
            return false;
        }

        return IsCapabilitySegment(value[..separator], 48)
            && IsCapabilitySegment(value[(separator + 1)..], 47);
    }

    private static bool IsCapabilitySegment(string value, int maximumLength)
    {
        if (value.Length is 0 || value.Length > maximumLength
            || !char.IsAsciiLetterLower(value[0]))
        {
            return false;
        }

        var previousWasSeparator = false;
        foreach (var character in value)
        {
            if (char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character))
            {
                previousWasSeparator = false;
            }
            else if (character is '.' or '-')
            {
                if (previousWasSeparator)
                    return false;
                previousWasSeparator = true;
            }
            else
            {
                return false;
            }
        }

        return !previousWasSeparator;
    }
}
