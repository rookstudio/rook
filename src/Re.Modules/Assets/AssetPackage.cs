using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.GameKit;
using Re.Module.Sdk;

namespace Re.Modules.Assets;

/// <summary>One installed data-only package: a theme or locale with no assembly and no code.
/// <see cref="PayloadJson"/> is the exact entry file the desktop applies; the installer validated
/// its shape before the package became visible.</summary>
public sealed record AssetPackageInfo(
    string Id,
    string Version,
    string Kind,
    string DisplayName,
    string Root,
    string Entry,
    string PayloadJson)
{
    /// <summary>The directory that owns the package, suitable for a surface that shows a path.</summary>
    public string Directory => Root;
}

/// <summary>Stable refusal codes for data-only package installation.</summary>
public static class AssetPackageErrorCodes
{
    public const string DigestMismatch = "asset.digest-mismatch";
    public const string InvalidManifest = "asset.invalid-manifest";
    public const string InvalidPayload = "asset.invalid-payload";
    public const string CodeFile = "asset.code-file";
    public const string AlreadyInstalled = "asset.already-installed";
    public const string NotFound = "asset.not-found";
    public const string UnsafePath = "asset.unsafe-path";
}

/// <summary>Installs and applies theme/locale packages that contain only JSON data. A package is
/// admitted only after its whole-archive digest matches, its manifest is strict, its payload is
/// the declared shape, and no executable file is present. The desktop reads the applied entry
/// through <see cref="Current"/>; nothing here loads code.</summary>
public sealed class AssetPackageInstaller
{
    private const int MaximumPayloadBytes = 1024 * 1024;
    private const int MaximumStrings = 2000;
    private const int MaximumStringLength = 512;

    private static readonly HashSet<string> ForbiddenExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dll", ".exe", ".so", ".dylib", ".js", ".mjs", ".cjs", ".wasm", ".bat", ".cmd", ".ps1",
    };

    private static readonly HashSet<string> ThemeKeys = new(StringComparer.Ordinal)
    {
        "primary", "onPrimary", "primaryContainer", "onPrimaryContainer",
        "secondary", "onSecondary", "secondaryContainer", "onSecondaryContainer",
        "tertiary", "onTertiary", "tertiaryContainer", "onTertiaryContainer",
        "error", "onError", "errorContainer", "onErrorContainer",
        "surface", "onSurface", "surfaceDim", "surfaceBright",
        "surfaceContainerLowest", "surfaceContainerLow", "surfaceContainer",
        "surfaceContainerHigh", "surfaceContainerHighest", "onSurfaceVariant",
        "outline", "outlineVariant", "shadow", "scrim",
        "inverseSurface", "onInverseSurface", "inversePrimary", "surfaceTint",
    };

    private static readonly JsonSerializerOptions StrictJson = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private readonly string _root;

    /// <summary>Creates an installer over the product's asset directory.</summary>
    public AssetPackageInstaller(string assetRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetRoot);
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(assetRoot));
    }

    /// <summary>The directory every installed package lives under.</summary>
    public string Root => _root;

    /// <summary>Verifies, extracts and commits one package. The archive is not executed or
    /// imported; only its declared JSON entry survives validation.</summary>
    public async Task<AssetPackageInfo> InstallAsync(
        string archivePath,
        string expectedSha256,
        bool replace = false,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        var archive = Path.GetFullPath(archivePath);
        if (!File.Exists(archive))
            throw Refusal(AssetPackageErrorCodes.NotFound, $"Asset package '{archive}' does not exist.");

        string actual;
        try
        {
            actual = await AtomicFile.Sha256Async(archive, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw Refusal(AssetPackageErrorCodes.NotFound,
                $"Asset package '{archive}' cannot be read: {exception.Message}");
        }

        if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw Refusal(AssetPackageErrorCodes.DigestMismatch,
                $"Asset package '{archive}' hashes to {actual}; the request pins {expectedSha256}.");
        }

        Directory.CreateDirectory(_root);
        var staging = Path.Combine(_root, ".staging", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(staging);
        try
        {
            try
            {
                await Archives.ExtractAsync(archive, staging, ct: ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException
                or UnauthorizedAccessException or ArchiveLimitException or ArchiveUnsupportedException)
            {
                throw Refusal(AssetPackageErrorCodes.InvalidManifest,
                    $"Asset package '{archive}' cannot be extracted: {exception.Message}");
            }

            RejectCodeFiles(staging);
            var packageRoot = FindPackageRoot(staging);
            var manifest = ReadManifest(packageRoot);
            var entryPath = Confined(packageRoot, manifest.Entry);
            if (!File.Exists(entryPath))
                throw Refusal(AssetPackageErrorCodes.InvalidManifest,
                    $"Asset package '{manifest.Id}' declares entry '{manifest.Entry}' but the archive does not contain it.");
            var payload = await ReadPayloadAsync(entryPath, manifest, ct).ConfigureAwait(false);

            var target = Path.Combine(_root, manifest.Id, manifest.Version);
            if (Directory.Exists(target))
            {
                if (!replace)
                    throw Refusal(AssetPackageErrorCodes.AlreadyInstalled,
                        $"Asset package '{manifest.Id}' {manifest.Version} is already installed; pass --replace.");
                var backup = target + ".backup-" + Guid.NewGuid().ToString("n");
                Directory.Move(target, backup);
                try
                {
                    Directory.Move(packageRoot, target);
                }
                catch
                {
                    Directory.Move(backup, target);
                    throw;
                }
                finally
                {
                    TryDelete(backup);
                }
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                Directory.Move(packageRoot, target);
            }

            return new AssetPackageInfo(
                manifest.Id,
                manifest.Version,
                manifest.Kind,
                manifest.DisplayName,
                target,
                manifest.Entry,
                payload);
        }
        finally
        {
            TryDelete(staging);
        }
    }

    /// <summary>Lists every valid installed package, newest version last within an id.</summary>
    public IReadOnlyList<AssetPackageInfo> List()
    {
        if (!Directory.Exists(_root))
            return [];

        var packages = new List<AssetPackageInfo>();
        foreach (var idDirectory in Directory.EnumerateDirectories(_root)
                     .Where(path => !Path.GetFileName(path).StartsWith(".", StringComparison.Ordinal))
                     .Order(StringComparer.Ordinal))
        {
            foreach (var versionDirectory in Directory.EnumerateDirectories(idDirectory)
                         .Order(StringComparer.Ordinal))
            {
                if (!File.Exists(Path.Combine(versionDirectory, AssetPackageManifest.FileName)))
                    continue;
                try
                {
                    var manifest = ReadManifest(versionDirectory);
                    var entry = Confined(versionDirectory, manifest.Entry);
                    if (!File.Exists(entry))
                        continue;
                    packages.Add(new AssetPackageInfo(
                        manifest.Id,
                        manifest.Version,
                        manifest.Kind,
                        manifest.DisplayName,
                        versionDirectory,
                        manifest.Entry,
                        RegularFile.ReadAllText(entry)));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                    or JsonException or AssetPackageException)
                {
                    // A corrupt package is not listed; removing and reinstalling is the repair.
                }
            }
        }

        return packages;
    }

    /// <summary>Removes every installed version of one package id.</summary>
    public bool Remove(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var directory = Path.Combine(_root, id);
        if (!Directory.Exists(directory))
            return false;
        Directory.Delete(directory, recursive: true);
        if (CurrentId() == id)
            File.Delete(CurrentPath());
        return true;
    }

    /// <summary>Marks one installed package as the desktop's current theme/locale. The entry file
    /// stays immutable; the pointer is the only mutable state.</summary>
    public AssetPackageInfo Apply(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var package = List()
            .Where(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal))
            .OrderBy(candidate => candidate.Version, StringComparer.Ordinal)
            .LastOrDefault()
            ?? throw Refusal(AssetPackageErrorCodes.NotFound,
                $"No installed asset package has id '{id}'.");

        Directory.CreateDirectory(_root);
        var temporary = CurrentPath() + "." + Guid.NewGuid().ToString("n") + ".tmp";
        File.WriteAllText(
            temporary,
            JsonSerializer.Serialize(new CurrentAsset(package.Id, package.Version, package.Kind)));
        File.Move(temporary, CurrentPath(), overwrite: true);
        return package;
    }

    /// <summary>The currently applied package, or null when none is selected.</summary>
    public AssetPackageInfo? Current()
    {
        var id = CurrentId();
        if (id is null)
            return null;
        return List().FirstOrDefault(package =>
            string.Equals(package.Id, id, StringComparison.Ordinal));
    }

    private string CurrentPath() => Path.Combine(_root, "current.json");

    private string? CurrentId()
    {
        try
        {
            if (!File.Exists(CurrentPath()))
                return null;
            var current = JsonSerializer.Deserialize<CurrentAsset>(RegularFile.ReadAllText(CurrentPath()));
            return string.IsNullOrWhiteSpace(current?.Id) ? null : current.Id;
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            return null;
        }
    }

    private static void RejectCodeFiles(string root)
    {
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (ForbiddenExtensions.Contains(Path.GetExtension(path)))
            {
                throw Refusal(AssetPackageErrorCodes.CodeFile,
                    $"Asset package contains executable file '{Path.GetRelativePath(root, path)}'; "
                    + "data-only packages may not ship code.");
            }
        }
    }

    private static string FindPackageRoot(string staging)
    {
        if (File.Exists(Path.Combine(staging, AssetPackageManifest.FileName)))
            return staging;
        var candidates = Directory.EnumerateDirectories(staging)
            .Where(directory => File.Exists(Path.Combine(directory, AssetPackageManifest.FileName)))
            .ToArray();
        return candidates.Length == 1
            ? candidates[0]
            : throw Refusal(AssetPackageErrorCodes.InvalidManifest,
                "Asset package must contain one assets.json at its root or one top-level directory.");
    }

    private static AssetPackageManifest ReadManifest(string directory)
    {
        var path = Path.Combine(directory, AssetPackageManifest.FileName);
        AssetPackageManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<AssetPackageManifest>(
                RegularFile.ReadAllText(path), StrictJson);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or JsonException)
        {
            throw Refusal(AssetPackageErrorCodes.InvalidManifest,
                $"Asset manifest '{path}' is not valid: {exception.Message}");
        }

        if (manifest is null
            || manifest.SchemaVersion != AssetPackageManifest.CurrentSchemaVersion
            || !IsSafeId(manifest.Id)
            || !ModuleVersion.TryParse(manifest.Version, out _, out _)
            || manifest.Kind is not (AssetPackageKinds.Theme or AssetPackageKinds.Locale)
            || string.IsNullOrWhiteSpace(manifest.DisplayName)
            || manifest.DisplayName.Length > 120
            || string.IsNullOrWhiteSpace(manifest.Entry))
        {
            throw Refusal(AssetPackageErrorCodes.InvalidManifest,
                $"Asset manifest '{path}' needs schema 1, a safe id, a semantic version, "
                + "kind theme|locale, a display name and an entry.");
        }

        return manifest;
    }

    private static async Task<string> ReadPayloadAsync(
        string path,
        AssetPackageManifest manifest,
        CancellationToken ct)
    {
        var info = new FileInfo(path);
        if (info.Length > MaximumPayloadBytes)
            throw Refusal(AssetPackageErrorCodes.InvalidPayload,
                $"Asset payload '{manifest.Entry}' is larger than {MaximumPayloadBytes} bytes.");

        string json;
        try
        {
            json = await RegularFile.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw Refusal(AssetPackageErrorCodes.InvalidPayload,
                $"Asset payload '{manifest.Entry}' cannot be read: {exception.Message}");
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw Refusal(AssetPackageErrorCodes.InvalidPayload,
                $"Asset payload '{manifest.Entry}' must be a JSON object.");

        if (manifest.Kind == AssetPackageKinds.Theme)
            ValidateTheme(root, manifest.Entry);
        else
            ValidateLocale(root, manifest.Entry);
        return json;
    }

    private static void ValidateTheme(JsonElement root, string entry)
    {
        if (!root.TryGetProperty("colors", out var colors) || colors.ValueKind != JsonValueKind.Object)
            throw Refusal(AssetPackageErrorCodes.InvalidPayload,
                $"Theme '{entry}' needs a colors object.");
        var count = 0;
        foreach (var property in colors.EnumerateObject())
        {
            count++;
            if (!ThemeKeys.Contains(property.Name))
                throw Refusal(AssetPackageErrorCodes.InvalidPayload,
                    $"Theme '{entry}' uses unknown color token '{property.Name}'.");
            if (property.Value.ValueKind != JsonValueKind.String
                || !IsColor(property.Value.GetString()))
            {
                throw Refusal(AssetPackageErrorCodes.InvalidPayload,
                    $"Theme '{entry}' color '{property.Name}' must be #RRGGBB or #AARRGGBB.");
            }
        }

        if (count == 0)
            throw Refusal(AssetPackageErrorCodes.InvalidPayload,
                $"Theme '{entry}' needs at least one color.");
    }

    private static void ValidateLocale(JsonElement root, string entry)
    {
        if (!root.TryGetProperty("locale", out var locale)
            || locale.ValueKind != JsonValueKind.String
            || !IsLocale(locale.GetString()!))
        {
            throw Refusal(AssetPackageErrorCodes.InvalidPayload,
                $"Locale '{entry}' needs a BCP-47 locale such as 'de-DE'.");
        }

        if (!root.TryGetProperty("strings", out var strings)
            || strings.ValueKind != JsonValueKind.Object)
        {
            throw Refusal(AssetPackageErrorCodes.InvalidPayload,
                $"Locale '{entry}' needs a strings object.");
        }

        var count = 0;
        foreach (var property in strings.EnumerateObject())
        {
            count++;
            if (count > MaximumStrings
                || property.Name.Length > MaximumStringLength
                || property.Value.ValueKind != JsonValueKind.String
                || property.Value.GetString()!.Length > MaximumStringLength)
            {
                throw Refusal(AssetPackageErrorCodes.InvalidPayload,
                    $"Locale '{entry}' has an invalid or oversized string entry.");
            }
        }

        if (count == 0)
            throw Refusal(AssetPackageErrorCodes.InvalidPayload,
                $"Locale '{entry}' needs at least one string.");
    }

    private static string Confined(string root, string relative)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var path = Path.GetFullPath(Path.Combine(fullRoot, relative));
        if (!path.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw Refusal(AssetPackageErrorCodes.UnsafePath,
                $"Asset entry '{relative}' escapes the package.");
        return path;
    }

    private static bool IsSafeId(string id) =>
        id.Length is > 0 and <= 64
        && char.IsAsciiLetterOrDigit(id[0])
        && id.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.');

    private static bool IsColor(string? value)
    {
        if (value is not { Length: 7 or 9 } || value[0] != '#')
            return false;
        for (var index = 1; index < value.Length; index++)
        {
            if (!Uri.IsHexDigit(value[index]))
                return false;
        }
        return true;
    }

    private static bool IsLocale(string value)
    {
        var parts = value.Split('-');
        if (parts.Length is < 1 or > 3 || parts[0].Length is < 2 or > 3
            || !parts[0].All(char.IsAsciiLetter))
        {
            return false;
        }
        return parts.Skip(1).All(part =>
            part.Length is >= 2 and <= 8 && part.All(char.IsAsciiLetterOrDigit));
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static AssetPackageException Refusal(string code, string message) => new(code, message);

    private sealed record CurrentAsset(string Id, string Version, string Kind);
}

/// <summary>The two data-only package kinds the desktop can apply.</summary>
public static class AssetPackageKinds
{
    public const string Theme = "theme";
    public const string Locale = "locale";
}

/// <summary>The strict on-disk manifest at the package root.</summary>
internal sealed record AssetPackageManifest
{
    public const string FileName = "assets.json";
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; }
    public string Id { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Entry { get; init; } = string.Empty;
}

/// <summary>A data-only package refusal with a stable code.</summary>
public sealed class AssetPackageException(string code, string message) : Exception(message)
{
    /// <summary>The stable machine code.</summary>
    public string Code { get; } = code;
}
