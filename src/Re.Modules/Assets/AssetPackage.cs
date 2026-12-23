using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Application.Diagnostics;
using Re.GameKit;
using Re.Module.Sdk;

namespace Re.Modules.Assets;

/// <summary>One installed data-only package: a theme, locale or diagnostics rule pack with no
/// assembly and no code. <see cref="PayloadJson"/> is the exact entry file the desktop or host
/// uses; the installer validated its shape before the package became visible.</summary>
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
    public const string InvalidLayout = "asset.invalid-layout";
    public const string CodeFile = "asset.code-file";
    public const string AlreadyInstalled = "asset.already-installed";
    public const string NotFound = "asset.not-found";
    public const string UnsafePath = "asset.unsafe-path";
    public const string Revoked = "asset.revoked";
    public const string IdentityMismatch = "asset.identity-mismatch";
    public const string Collision = "asset.collision";
    public const string NotApplicable = "asset.not-applicable";
}

/// <summary>Installs and applies theme/locale/diagnostics packages that contain only JSON data. A
/// package is admitted only after its whole-archive digest matches, its manifest is strict, its
/// payload is the declared shape, and no executable file is present. The desktop reads the applied
/// theme/locale entry through <see cref="Current"/>; diagnostics packs are never applied through
/// the pointer. Nothing here loads code.</summary>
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

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private static readonly ArchiveLimits PackageArchiveLimits = new()
    {
        MaxEntries = 16,
        MaxEntryBytes = 2 * 1024 * 1024,
        MaxTotalBytes = 3 * 1024 * 1024,
        RejectLinks = true,
    };

    private static readonly object AssetLockSync = new();
    private static readonly Dictionary<string, AssetLockEntry> AssetLocks = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private readonly string _root;
    private readonly Action? _beforeReceiptWrite;

    /// <summary>Creates an installer over the product's asset directory.</summary>
    public AssetPackageInstaller(string assetRoot)
        : this(assetRoot, beforeReceiptWrite: null)
    {
    }

    internal AssetPackageInstaller(string assetRoot, Action? beforeReceiptWrite)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetRoot);
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(assetRoot));
        _beforeReceiptWrite = beforeReceiptWrite;
    }

    /// <summary>The directory every installed package lives under.</summary>
    public string Root => _root;

    /// <summary>Verifies, extracts and commits one locally requested package. The archive is not
    /// executed or imported; only its declared JSON entry survives validation.</summary>
    public Task<AssetPackageInfo> InstallAsync(
        string archivePath,
        string expectedSha256,
        bool replace = false,
        CancellationToken ct = default) =>
        InstallAsync(
            archivePath,
            expectedSha256,
            replace,
            DiagnosticAssetOrigins.Local,
            registrySigned: false,
            expectedId: null,
            expectedVersion: null,
            ct);

    /// <summary>Shared install path for local pinned packages and registry-routed packages. A
    /// registry install binds the manifest identity to the signed registry entry and records the
    /// archive digest plus origin in a sidecar receipt outside the payload.</summary>
    internal async Task<AssetPackageInfo> InstallAsync(
        string archivePath,
        string expectedSha256,
        bool replace,
        string origin,
        bool registrySigned,
        string? expectedId,
        string? expectedVersion,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        if (!DiagnosticAssetOrigins.IsKnown(origin))
            throw new ArgumentOutOfRangeException(nameof(origin), "Unknown asset origin.");
        if (!string.Equals(expectedId, null, StringComparison.Ordinal)
            && string.IsNullOrWhiteSpace(expectedId))
        {
            throw new ArgumentException("Expected package id is blank.", nameof(expectedId));
        }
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

        await PreflightArchiveAsync(archive, ct).ConfigureAwait(false);
        Directory.CreateDirectory(_root);
        var staging = Path.Combine(_root, ".staging", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(staging);
        try
        {
            try
            {
                await Archives.ExtractAsync(
                        archive,
                        staging,
                        PackageArchiveLimits,
                        ct: ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException
                or UnauthorizedAccessException or ArchiveLimitException or ArchiveUnsupportedException
                or PathSafetyException or InvalidOperationException)
            {
                throw Refusal(AssetPackageErrorCodes.InvalidManifest,
                    $"Asset package '{archive}' cannot be extracted: {exception.Message}");
            }

            RejectCodeFiles(staging);
            var packageRoot = FindPackageRoot(staging);
            var manifest = ReadManifest(packageRoot);
            if (expectedId is not null
                && (!string.Equals(manifest.Id, expectedId, StringComparison.Ordinal)
                    || !string.Equals(manifest.Version, expectedVersion, StringComparison.Ordinal)))
            {
                throw Refusal(AssetPackageErrorCodes.IdentityMismatch,
                    $"Asset package manifest identifies '{manifest.Id}' {manifest.Version}, "
                    + $"not the requested '{expectedId}' {expectedVersion}.");
            }

            if (manifest.Kind == AssetPackageKinds.Diagnostics)
                ValidateDiagnosticsLayout(staging, packageRoot, manifest.Entry);

            var entryPath = Confined(packageRoot, manifest.Entry);
            if (!File.Exists(entryPath))
                throw Refusal(AssetPackageErrorCodes.InvalidManifest,
                    $"Asset package '{manifest.Id}' declares entry '{manifest.Entry}' but the archive does not contain it.");
            var payload = await ReadPayloadAsync(entryPath, manifest, ct).ConfigureAwait(false);

            var gateKey = _root + "\0" + manifest.Id;
            var gate = RentAssetLock(gateKey);
            var acquired = false;
            string target;
            try
            {
                await gate.Semaphore.WaitAsync(ct).ConfigureAwait(false);
                acquired = true;
                if (origin == DiagnosticAssetOrigins.Local
                    && DiagnosticAssetReceiptStore.Read(_root, manifest.Id) is
                    {
                        Origin: DiagnosticAssetOrigins.Registry,
                    })
                {
                    throw Refusal(AssetPackageErrorCodes.Collision,
                        $"Asset package '{manifest.Id}' cannot be installed locally because a signed "
                        + "registry package with that id is installed.");
                }

                target = Path.Combine(_root, manifest.Id, manifest.Version);
                var existed = Directory.Exists(target);
                if (existed && !replace)
                {
                    throw Refusal(AssetPackageErrorCodes.AlreadyInstalled,
                        $"Asset package '{manifest.Id}' {manifest.Version} is already installed; pass --replace.");
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var backup = target + ".backup-" + Guid.NewGuid().ToString("n");
                var moved = false;
                try
                {
                    if (existed)
                        Directory.Move(target, backup);
                    Directory.Move(packageRoot, target);
                    moved = true;
                    _beforeReceiptWrite?.Invoke();
                    DiagnosticAssetReceiptStore.Write(
                        _root,
                        new DiagnosticAssetReceipt(
                            DiagnosticAssetReceipt.CurrentSchemaVersion,
                            manifest.Id,
                            manifest.Version,
                            manifest.Kind,
                            actual.ToLowerInvariant(),
                            origin,
                            registrySigned,
                            manifest.Entry));
                }
                catch
                {
                    if (moved)
                        TryDelete(target);
                    if (!existed)
                        TryDeleteEmptyDirectory(Path.GetDirectoryName(target)!);
                    if (existed && Directory.Exists(backup))
                    {
                        try
                        {
                            Directory.Move(backup, target);
                        }
                        catch (Exception exception) when (exception is IOException
                            or UnauthorizedAccessException)
                        {
                            // Leave the backup for manual recovery rather than deleting it.
                        }
                    }
                    throw;
                }
                if (existed)
                    TryDelete(backup);
            }
            finally
            {
                if (acquired)
                    gate.Semaphore.Release();
                ReturnAssetLock(gateKey, gate);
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

    private static async Task PreflightArchiveAsync(string archive, CancellationToken ct)
    {
        try
        {
            await Archives.ListAsync(archive, PackageArchiveLimits, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException
            or UnauthorizedAccessException or ArchiveLimitException or ArchiveUnsupportedException
            or PathSafetyException or InvalidOperationException)
        {
            throw Refusal(AssetPackageErrorCodes.InvalidManifest,
                $"Asset package '{archive}' cannot be extracted: {exception.Message}");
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
        if (!IsSafeId(id))
        {
            throw Refusal(
                AssetPackageErrorCodes.UnsafePath,
                $"Asset package id '{id}' is not a safe directory name.");
        }

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_root));
        var directory = Path.GetFullPath(Path.Combine(fullRoot, id));
        if (!string.Equals(Path.GetDirectoryName(directory), fullRoot, PathComparison)
            || PathComparer.Equals(directory, fullRoot))
        {
            throw Refusal(
                AssetPackageErrorCodes.UnsafePath,
                $"Asset package id '{id}' escapes the asset directory.");
        }

        var gateKey = _root + "\0" + id;
        var gate = RentAssetLock(gateKey);
        var acquired = false;
        try
        {
            gate.Semaphore.Wait();
            acquired = true;
            if (!Directory.Exists(directory))
                return false;
            if (IsReparsePoint(directory))
            {
                throw Refusal(
                    AssetPackageErrorCodes.UnsafePath,
                    $"Asset package directory '{directory}' is a symbolic link or reparse point.");
            }
            Directory.Delete(directory, recursive: true);
            DiagnosticAssetReceiptStore.Delete(_root, id);
            if (CurrentId() == id)
                File.Delete(CurrentPath());
            return true;
        }
        finally
        {
            if (acquired)
                gate.Semaphore.Release();
            ReturnAssetLock(gateKey, gate);
        }
    }

    private static AssetLockEntry RentAssetLock(string gateKey)
    {
        lock (AssetLockSync)
        {
            if (!AssetLocks.TryGetValue(gateKey, out var entry))
            {
                entry = new AssetLockEntry();
                AssetLocks.Add(gateKey, entry);
            }
            entry.References++;
            return entry;
        }
    }

    private static void ReturnAssetLock(string gateKey, AssetLockEntry entry)
    {
        var dispose = false;
        lock (AssetLockSync)
        {
            if (--entry.References == 0)
            {
                AssetLocks.Remove(gateKey);
                dispose = true;
            }
        }
        if (dispose)
            entry.Semaphore.Dispose();
    }

    private sealed class AssetLockEntry
    {
        internal readonly SemaphoreSlim Semaphore = new(1, 1);
        internal int References;
    }

    /// <summary>Marks one installed theme/locale package as the desktop's current selection. The
    /// entry file stays immutable; the pointer is the only mutable state. Diagnostics packs are
    /// always active for rule evaluation and cannot be applied as the current asset.</summary>
    public AssetPackageInfo Apply(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var package = List()
            .Where(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal))
            .OrderBy(candidate => candidate.Version, StringComparer.Ordinal)
            .LastOrDefault()
            ?? throw Refusal(AssetPackageErrorCodes.NotFound,
                $"No installed asset package has id '{id}'.");
        if (string.Equals(package.Kind, AssetPackageKinds.Diagnostics, StringComparison.Ordinal))
        {
            throw Refusal(AssetPackageErrorCodes.NotApplicable,
                $"Asset package '{id}' is a diagnostics rule pack and is always active; it cannot "
                + "be applied through the theme/locale pointer.");
        }

        Directory.CreateDirectory(_root);
        var temporary = CurrentPath() + "." + Guid.NewGuid().ToString("n") + ".tmp";
        File.WriteAllText(
            temporary,
            JsonSerializer.Serialize(new CurrentAsset(package.Id, package.Version, package.Kind)));
        File.Move(temporary, CurrentPath(), overwrite: true);
        return package;
    }

    /// <summary>The currently applied theme/locale package, or null when none is selected.</summary>
    public AssetPackageInfo? Current()
    {
        var id = CurrentId();
        if (id is null)
            return null;
        var package = List().FirstOrDefault(candidate =>
            string.Equals(candidate.Id, id, StringComparison.Ordinal));
        return package is { Kind: AssetPackageKinds.Theme or AssetPackageKinds.Locale }
            ? package
            : null;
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

    private static void ValidateDiagnosticsLayout(string staging, string packageRoot, string entry)
    {
        if (!IsSafeDiagnosticsEntry(entry))
        {
            throw Refusal(AssetPackageErrorCodes.InvalidLayout,
                "Diagnostics asset entry must be one safe .json file name other than assets.json.");
        }

        var strictEntries = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
        };
        if (!string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(staging)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(packageRoot)),
                PathComparison))
        {
            var topLevel = Directory.EnumerateFileSystemEntries(staging, "*", strictEntries).ToArray();
            if (topLevel.Length != 1
                || !string.Equals(
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(topLevel[0])),
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(packageRoot)),
                    PathComparison))
            {
                throw Refusal(AssetPackageErrorCodes.InvalidLayout,
                    "Diagnostics asset archive may contain only assets.json and its declared rule-pack entry.");
            }
        }

        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(packageRoot);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var path in Directory.EnumerateFileSystemEntries(directory, "*", strictEntries))
            {
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(path);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    throw Refusal(AssetPackageErrorCodes.InvalidLayout,
                        "Diagnostics asset archive contains an unreadable entry.");
                }
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw Refusal(AssetPackageErrorCodes.InvalidLayout,
                        "Diagnostics asset archive may not contain links.");
                }
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    throw Refusal(AssetPackageErrorCodes.InvalidLayout,
                        "Diagnostics asset archive may not contain directories or extra files.");
                }
                files.Add(Path.GetRelativePath(packageRoot, path).Replace('\\', '/'));
            }
        }

        if (files.Count != 2
            || !files.Contains(AssetPackageManifest.FileName, StringComparer.Ordinal)
            || !files.Contains(entry, StringComparer.Ordinal))
        {
            throw Refusal(AssetPackageErrorCodes.InvalidLayout,
                "Diagnostics asset archive may contain only assets.json and its one declared rule-pack entry.");
        }
    }

    private static bool IsSafeDiagnosticsEntry(string entry) =>
        entry.Length is > 5 and <= 68
        && !string.Equals(entry, AssetPackageManifest.FileName, StringComparison.Ordinal)
        && entry.EndsWith(".json", StringComparison.Ordinal)
        && char.IsAsciiLetterOrDigit(entry[0])
        && entry.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '.' or '_' or '-');

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static AssetPackageManifest ReadManifest(string directory)
    {
        var path = Path.Combine(directory, AssetPackageManifest.FileName);
        if (IsReparsePoint(directory) || IsReparsePoint(path))
        {
            throw Refusal(
                AssetPackageErrorCodes.InvalidManifest,
                $"Asset manifest '{path}' traverses a symbolic link or reparse point.");
        }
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
            || !DiagnosticVersion.IsWellFormed(manifest.Version)
            || manifest.Kind is not (AssetPackageKinds.Theme or AssetPackageKinds.Locale
                or AssetPackageKinds.Diagnostics)
            || string.IsNullOrWhiteSpace(manifest.DisplayName)
            || manifest.DisplayName.Length > 120
            || manifest.DisplayName.Any(char.IsControl)
            || string.IsNullOrWhiteSpace(manifest.Entry)
            || manifest.Entry.Length > 128
            || manifest.Entry.Any(char.IsControl))
        {
            throw Refusal(AssetPackageErrorCodes.InvalidManifest,
                $"Asset manifest '{path}' needs schema 1, a safe id, a semantic version, "
                + "kind theme|locale|diagnostics, a display name and an entry.");
        }

        return manifest;
    }

    private static async Task<string> ReadPayloadAsync(
        string path,
        AssetPackageManifest manifest,
        CancellationToken ct)
    {
        if (string.Equals(manifest.Kind, AssetPackageKinds.Diagnostics, StringComparison.Ordinal))
            return await ReadDiagnosticsPayloadAsync(path, manifest, ct).ConfigureAwait(false);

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

    private static async Task<string> ReadDiagnosticsPayloadAsync(
        string path,
        AssetPackageManifest manifest,
        CancellationToken ct)
    {
        const int limit = DiagnosticRulePackConstants.MaxDocumentBytes;
        var info = new FileInfo(path);
        if (info.Length > limit)
        {
            throw Refusal(AssetPackageErrorCodes.InvalidPayload,
                $"Diagnostics rule pack '{manifest.Entry}' is larger than {limit} bytes.");
        }

        var buffer = new byte[limit + 1];
        var total = 0;
        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 16 * 1024,
                useAsync: true);
            while (total < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
                if (read == 0)
                    break;
                total += read;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw Refusal(AssetPackageErrorCodes.InvalidPayload,
                $"Asset payload '{manifest.Entry}' cannot be read: {exception.Message}");
        }

        if (total > limit)
        {
            throw Refusal(AssetPackageErrorCodes.InvalidPayload,
                $"Diagnostics rule pack '{manifest.Entry}' is larger than {limit} bytes.");
        }

        string json;
        try
        {
            json = StrictUtf8.GetString(buffer, 0, total);
        }
        catch (DecoderFallbackException)
        {
            throw Refusal(AssetPackageErrorCodes.InvalidPayload,
                $"Diagnostics rule pack '{manifest.Entry}' is not valid UTF-8.");
        }

        if (!DiagnosticRulePackValidator.TryValidate(json, out var pack, out var packError))
        {
            throw Refusal(AssetPackageErrorCodes.InvalidPayload,
                $"Diagnostics rule pack '{manifest.Entry}' is invalid: {packError}");
        }
        if (!string.Equals(pack!.Id, manifest.Id, StringComparison.Ordinal)
            || !string.Equals(pack.Version, manifest.Version, StringComparison.Ordinal))
        {
            throw Refusal(AssetPackageErrorCodes.InvalidPayload,
                $"Diagnostics rule pack '{manifest.Entry}' identifies '{pack.Id}' {pack.Version}, "
                + $"not manifest '{manifest.Id}' {manifest.Version}.");
        }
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
        if (!PathSafety.TryRelative(relative, out var normalized))
        {
            throw Refusal(
                AssetPackageErrorCodes.UnsafePath,
                $"Asset entry '{relative}' is not a confined relative path.");
        }

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (IsReparsePoint(fullRoot))
        {
            throw Refusal(
                AssetPackageErrorCodes.UnsafePath,
                $"Asset root '{fullRoot}' is a symbolic link or reparse point.");
        }

        var path = Path.GetFullPath(Path.Combine(
            fullRoot,
            normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (PathComparer.Equals(path, fullRoot)
            || !PathSafety.IsWithin(fullRoot, path))
        {
            throw Refusal(
                AssetPackageErrorCodes.UnsafePath,
                $"Asset entry '{relative}' escapes the package.");
        }

        var current = fullRoot;
        foreach (var segment in normalized.Split('/'))
        {
            current = Path.Combine(current, segment);
            if (IsReparsePoint(current))
            {
                throw Refusal(
                    AssetPackageErrorCodes.UnsafePath,
                    $"Asset entry '{relative}' traverses a symbolic link or reparse point.");
            }
        }

        return path;
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            if (new FileInfo(path).LinkTarget is not null
                || new DirectoryInfo(path).LinkTarget is not null)
            {
                return true;
            }
            if (!File.Exists(path) && !Directory.Exists(path))
                return false;
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception exception) when (
            exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
        {
            return true;
        }
    }

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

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

    private static void TryDeleteEmptyDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)
                && !Directory.EnumerateFileSystemEntries(path).Any())
            {
                Directory.Delete(path, recursive: false);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static AssetPackageException Refusal(string code, string message) => new(code, message);

    private sealed record CurrentAsset(string Id, string Version, string Kind);
}

/// <summary>The data-only package kinds the launcher understands. Themes and locales are applied
/// through the current pointer; diagnostics packs are always active and filtered by their schema.</summary>
public static class AssetPackageKinds
{
    public const string Theme = "theme";
    public const string Locale = "locale";
    public const string Diagnostics = "diagnostics";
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
