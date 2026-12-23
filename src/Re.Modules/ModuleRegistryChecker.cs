using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Module.Sdk;
using Re.Modules.Management;

namespace Re.Modules;

/// <summary>One package a source registry offered, as the publication gate saw it.</summary>
internal sealed record ModuleRegistryEntryCheck(
    string Id,
    string Version,
    string Kind,
    string Package,
    string Sha256,
    string Abi,
    string Signature,
    bool Valid,
    string? Error);

/// <summary>The result of checking every offer in one source registry. <c>Packages</c> counts the
/// archives that were present, not only those referenced by an entry.</summary>
internal sealed record ModuleRegistryCheckResult(
    string Directory,
    int Entries,
    int Packages,
    bool Valid,
    IReadOnlyList<ModuleRegistryEntryCheck> Modules,
    string? Error);

/// <summary>The offline publication gate for one child registry. It ties the source entry to the
/// exact archive bytes and to the manifest and assembly inside it: id, version, kind and host API
/// must agree; the archive must carry no host-provided assembly, PDB, XML or host native asset;
/// every managed DLL must reference the host contract major; and the manifest signature must
/// satisfy the supplied trust policy. The checker never loads package code.</summary>
internal static class ModuleRegistryChecker
{
    private const string ProvenanceFile = "provenance.json";
    private const string ManifestFile = "module.json";

    private static readonly JsonSerializerOptions EntryJson = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private static readonly JsonSerializerOptions ProvenanceJson = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static ModuleRegistryCheckResult Check(
        string directory,
        ModuleTrustPolicy policy,
        bool requireSignature,
        IReadOnlySet<string>? installedIds = null,
        DateTimeOffset? now = null)
    {
        var checkedAt = now ?? DateTimeOffset.UtcNow;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var modulesDirectory = Path.Combine(root, "modules");
        var packagesDirectory = Path.Combine(root, "packages");
        if (!Directory.Exists(modulesDirectory))
        {
            return Result(root, [], 0, false,
                $"Registry source '{root}' has no modules/ directory.");
        }

        var entryFiles = Directory
            .EnumerateFiles(modulesDirectory, "*.json", SearchOption.TopDirectoryOnly)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        if (entryFiles.Length == 0)
            return Result(root, [], 0, false, "Registry source has no modules/*.json entries.");

        var entries = new List<(string Path, ModuleRegistryEntry Entry)>();
        var errors = new List<string>();
        foreach (var path in entryFiles)
        {
            if (!TryReadEntry(path, out var entry, out var error))
            {
                errors.Add($"{Path.GetFileName(path)}: {error}");
                continue;
            }

            if (!string.Equals(
                    Path.GetFileNameWithoutExtension(path),
                    entry.Id,
                    StringComparison.Ordinal))
            {
                errors.Add(
                    $"{Path.GetFileName(path)} declares id '{entry.Id}'; the file name must be "
                    + "'<id>.json'.");
            }

            entries.Add((path, entry));
        }

        var entryIds = entries
            .Select(pair => pair.Entry.Id)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.Ordinal);
        var packageOwners = new Dictionary<string, string>(StringComparer.Ordinal);
        var results = new List<ModuleRegistryEntryCheck>();
        var temporaryRoot = Path.Combine(
            Path.GetTempPath(),
            "rl-registry-check-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var (path, entry) in entries)
                results.Add(CheckEntry(
                    root,
                    path,
                    entry,
                    entryIds,
                    installedIds,
                    packageOwners,
                    policy,
                    requireSignature,
                    checkedAt,
                    temporaryRoot));
        }
        finally
        {
            TryDelete(temporaryRoot);
        }

        var orphans = 0;
        if (Directory.Exists(packagesDirectory))
        {
            foreach (var package in Directory
                         .EnumerateFiles(packagesDirectory, "*", SearchOption.TopDirectoryOnly)
                         .Where(IsPackageArchive)
                         .OrderBy(value => value, StringComparer.Ordinal))
            {
                if (packageOwners.ContainsKey(Path.GetFullPath(package)))
                    continue;
                orphans++;
                errors.Add(
                    $"packages/{Path.GetFileName(package)} is not referenced by any modules/*.json "
                    + "entry; remove it or point an entry at it.");
            }
        }

        errors.AddRange(results
            .Where(result => !result.Valid)
            .Select(result => $"{result.Id}: {result.Error}"));
        var packages = Directory.Exists(packagesDirectory)
            ? Directory.EnumerateFiles(packagesDirectory, "*", SearchOption.TopDirectoryOnly)
                .Count(IsPackageArchive)
            : 0;
        return new ModuleRegistryCheckResult(
            root,
            entries.Count,
            packages,
            errors.Count == 0,
            results,
            errors.Count == 0 ? null : string.Join(Environment.NewLine, errors));
    }

    private static ModuleRegistryEntryCheck CheckEntry(
        string root,
        string entryPath,
        ModuleRegistryEntry entry,
        HashSet<string> entryIds,
        IReadOnlySet<string>? installedIds,
        Dictionary<string, string> packageOwners,
        ModuleTrustPolicy policy,
        bool requireSignature,
        DateTimeOffset now,
        string temporaryRoot)
    {
        var errors = new List<string>();
        var packagePath = string.Empty;
        var archiveSha = string.Empty;
        var abiText = "not checked";
        var signature = "not verified";

        if (entry.Package is null || string.IsNullOrWhiteSpace(entry.Package.Url))
        {
            errors.Add("entry has no package.url.");
            return Failed(entry, entryPath, errors);
        }

        var url = entry.Package.Url.Trim();
        if (Uri.TryCreate(url, UriKind.Absolute, out var absolute)
            && absolute.Scheme is "http" or "https" or "file")
        {
            errors.Add(
                $"package.url '{url}' is absolute; a source registry must reference a local "
                + "archive so the publication gate can verify its bytes.");
            return Failed(entry, entryPath, errors);
        }

        try
        {
            packagePath = Path.GetFullPath(Path.Combine(root, url));
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            errors.Add($"package.url '{url}' is not a usable path: {exception.Message}");
            return Failed(entry, entryPath, errors);
        }

        if (!IsUnder(root, packagePath))
        {
            errors.Add($"package.url '{url}' escapes the registry directory.");
            return Failed(entry, entryPath, errors);
        }

        if (!File.Exists(packagePath))
        {
            errors.Add($"package archive '{url}' is missing.");
            return Failed(entry, entryPath, errors);
        }

        try
        {
            if ((File.GetAttributes(packagePath) & FileAttributes.ReparsePoint) != 0)
            {
                errors.Add($"package archive '{url}' is a symbolic link or junction.");
                return Failed(entry, entryPath, errors);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            errors.Add($"package archive '{url}' could not be inspected: {exception.Message}");
            return Failed(entry, entryPath, errors);
        }

        if (packageOwners.TryGetValue(packagePath, out var owner))
        {
            errors.Add($"package archive '{url}' is already referenced by '{owner}'.");
            return Failed(entry, entryPath, errors);
        }

        packageOwners[packagePath] = entry.Id;
        try
        {
            archiveSha = ModuleTrustVerifier.ComputeSha256(packagePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            errors.Add($"package archive '{url}' could not be read: {exception.Message}");
            return Failed(entry, entryPath, errors);
        }

        if (!string.IsNullOrWhiteSpace(entry.Package.Sha256)
            && !string.Equals(
                entry.Package.Sha256,
                archiveSha,
                StringComparison.OrdinalIgnoreCase))
        {
            errors.Add(
                $"package archive sha256 is {archiveSha}, but the entry declares "
                + $"{entry.Package.Sha256}.");
        }

        entry = entry with
        {
            Package = new ModuleRegistryPackage(entry.Package.Url, archiveSha),
        };
        if (!ValidateEntryMetadata(entry, entryPath, now, out var entryError))
            errors.Add(entryError!);

        var packageRoot = Path.Combine(
            temporaryRoot,
            Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(packageRoot);
            ModuleManagementOperations.ExtractPackageArchive(packagePath, packageRoot);
            var moduleRoot = FindModuleRoot(packageRoot);
            if (moduleRoot is null)
            {
                errors.Add("archive must contain module.json at its root or inside one top-level directory.");
                return Failed(entry, entryPath, errors);
            }

            var directoryName = Path.GetFileName(Path.TrimEndingDirectorySeparator(moduleRoot));
            if (string.Equals(moduleRoot, packageRoot, StringComparison.Ordinal))
            {
                errors.Add(
                    $"archive must carry a top-level '{entry.Id}/' directory so staging cannot "
                    + "route it under a different id.");
            }
            else if (!string.Equals(directoryName, entry.Id, StringComparison.Ordinal))
            {
                errors.Add(
                    $"archive top-level directory is '{directoryName}', expected '{entry.Id}'.");
            }

            if (!ModuleManifestReader.TryRead(moduleRoot, out var manifest, out var manifestError))
            {
                errors.Add(manifestError);
                return Failed(entry, entryPath, errors);
            }

            if (!string.Equals(manifest.Id, entry.Id, StringComparison.Ordinal))
                errors.Add($"manifest id is '{manifest.Id}', entry id is '{entry.Id}'.");
            if (!string.Equals(manifest.Version, entry.Version, StringComparison.Ordinal))
                errors.Add(
                    $"manifest version is '{manifest.Version}', entry version is '{entry.Version}'.");
            var manifestKind = manifest.IsGame ? ModuleKinds.Game : ModuleKinds.Extension;
            if (!string.Equals(entry.Kind, manifestKind, StringComparison.Ordinal))
                errors.Add($"manifest kind is '{manifestKind}', entry kind is '{entry.Kind}'.");
            if (manifest.MinHostApi != entry.MinHostApi)
            {
                errors.Add(
                    $"manifest minHostApi is {manifest.MinHostApi}, entry minHostApi is "
                    + $"{entry.MinHostApi}.");
            }

            var manifestPlatforms = (manifest.Platforms ?? [])
                .Order(StringComparer.Ordinal)
                .ToArray();
            var entryPlatforms = (entry.Platforms ?? [])
                .Order(StringComparer.Ordinal)
                .ToArray();
            if (!manifestPlatforms.SequenceEqual(entryPlatforms, StringComparer.Ordinal))
            {
                errors.Add(
                    $"manifest platforms [{string.Join(", ", manifestPlatforms)}] differ from "
                    + $"registry platforms [{string.Join(", ", entryPlatforms)}].");
            }
            if (!manifest.IsRegistryOnly)
            {
                errors.Add(
                    "manifest distribution is not 'registry'; a registry package must not be "
                    + "the bundled copy.");
            }

            var requirements = manifest.Requirements();
            var declared = requirements
                .Where(requirement => !requirement.Optional)
                .Select(requirement => requirement.Id)
                .ToHashSet(StringComparer.Ordinal);
            var offered = (entry.Dependencies ?? [])
                .Select(dependency => dependency.Id)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var dependency in declared.Where(id => !offered.Contains(id)))
            {
                errors.Add(
                    $"manifest requires '{dependency}', but the registry entry does not offer a "
                    + "dependency range for it.");
            }

            var assemblyPath = Path.Combine(moduleRoot, manifest.Assembly);
            if (!IsUnder(moduleRoot, assemblyPath) || !File.Exists(assemblyPath))
            {
                errors.Add($"entry assembly '{manifest.Assembly}' is missing or escapes the package.");
            }
            else
            {
                var inspection = ModulePackageInspector.InspectDirectory(
                    moduleRoot,
                    verifyTrust: false);
                if (inspection.EntryAbi is { } abi)
                    abiText = abi.Admitted ? abi.ActualText : "incompatible";
                if (!inspection.Valid)
                {
                    errors.Add(
                        inspection.Error ?? "package failed the shared data-only inspector.");
                }
            }

            foreach (var file in Directory.EnumerateFiles(
                         moduleRoot, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);
                var extension = Path.GetExtension(name);
                if (extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)
                    && ModulePackagingPolicy.IsHostProvided(
                        Path.GetFileNameWithoutExtension(name)))
                {
                    errors.Add(
                        $"package carries host-owned assembly '{name}'; host-provided "
                        + "dependencies must use the host copy.");
                }

                if (ModulePackagingPolicy.IsHostNative(name))
                    errors.Add($"package carries host native asset '{name}'.");

                if (extension.Equals(".pdb", StringComparison.OrdinalIgnoreCase)
                    || extension.Equals(".xml", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"package carries build metadata '{name}'.");
                }
            }

            CheckProvenance(moduleRoot, manifest.Id, errors);

            var available = new HashSet<string>(StringComparer.Ordinal);
            available.UnionWith(entryIds);
            available.UnionWith(installedIds ?? new HashSet<string>());
            available.UnionWith(declared);
            var verification = ModuleTrustAudit.VerifyPackage(
                moduleRoot,
                policy,
                available,
                now);
            signature = verification.Verification.ToString();
            if (!verification.Valid)
            {
                errors.Add(verification.Error ?? "package failed trust verification.");
            }
            else if (requireSignature
                && verification.Verification != ModuleVerification.Signed)
            {
                errors.Add(
                    $"package is {verification.Verification.ToString().ToLowerInvariant()}; "
                    + "the official registry requires a version-6 signature.");
            }
        }
        catch (Exception exception) when (exception is InvalidDataException
            or IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            errors.Add($"package archive could not be read: {exception.Message}");
        }
        finally
        {
            TryDelete(packageRoot);
        }

        return new ModuleRegistryEntryCheck(
            entry.Id,
            entry.Version,
            entry.Kind,
            packagePath,
            archiveSha,
            abiText,
            signature,
            errors.Count == 0,
            errors.Count == 0 ? null : string.Join(Environment.NewLine, errors));

        ModuleRegistryEntryCheck Failed(
            ModuleRegistryEntry value,
            string path,
            IReadOnlyList<string> messages) =>
            new(
                value.Id,
                value.Version,
                value.Kind,
                path,
                archiveSha,
                abiText,
                signature,
                false,
                string.Join(Environment.NewLine, messages));
    }

    private static bool TryReadEntry(
        string path,
        out ModuleRegistryEntry entry,
        out string? error)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<ModuleRegistryEntry>(
                File.ReadAllText(path),
                EntryJson);
            if (parsed is null)
            {
                entry = new ModuleRegistryEntry("", "", "", "", "", new ModuleRegistryPackage("", ""));
                error = "entry is empty.";
                return false;
            }

            entry = parsed;
            error = null;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException)
        {
            entry = new ModuleRegistryEntry("", "", "", "", "", new ModuleRegistryPackage("", ""));
            error = exception.Message;
            return false;
        }
    }

    private static bool ValidateEntryMetadata(
        ModuleRegistryEntry entry,
        string path,
        DateTimeOffset now,
        out string? error)
    {
        var document = new ModuleRegistryDocument(
            SchemaVersion: ModuleRegistry.CurrentSchemaVersion,
            Name: "registry source check",
            IssuedAt: now.AddDays(-1),
            ExpiresAt: now.AddDays(1),
            Modules: [entry]);
        var json = JsonSerializer.Serialize(document);
        var loaded = ModuleRegistry.Load(
            json,
            path,
            keys: null,
            allowUnsigned: true,
            offlineGraceDays: 0,
            now,
            out error);
        return loaded is not null;
    }

    private static void CheckProvenance(
        string moduleRoot,
        string moduleId,
        List<string> errors)
    {
        var path = Path.Combine(moduleRoot, ProvenanceFile);
        if (!File.Exists(path))
        {
            errors.Add($"package has no {ProvenanceFile}; rebuild it with 'rl module pack'.");
            return;
        }

        Provenance? provenance;
        try
        {
            provenance = JsonSerializer.Deserialize<Provenance>(
                File.ReadAllText(path),
                ProvenanceJson);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException)
        {
            errors.Add($"{ProvenanceFile} could not be read: {exception.Message}");
            return;
        }

        if (provenance is null
            || provenance.SchemaVersion != 1
            || !string.Equals(provenance.ModuleId, moduleId, StringComparison.Ordinal)
            || provenance.Assemblies is null)
        {
            errors.Add($"{ProvenanceFile} is not a schema-1 manifest for '{moduleId}'.");
            return;
        }

        var declared = provenance.Assemblies
            .Where(assembly => !string.IsNullOrWhiteSpace(assembly.Name))
            .ToDictionary(assembly => assembly.Name!, StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(
                     moduleRoot, "*.dll", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(file);
            if (!declared.TryGetValue(name, out var assembly))
            {
                errors.Add($"{ProvenanceFile} does not list '{name}'.");
                continue;
            }

            var actual = ModuleTrustVerifier.ComputeSha256(file);
            if (!string.Equals(actual, assembly.Sha256, StringComparison.OrdinalIgnoreCase))
                errors.Add($"{ProvenanceFile} digest for '{name}' does not match the file.");
        }

        foreach (var name in declared.Keys)
        {
            if (!File.Exists(Path.Combine(moduleRoot, name)))
                errors.Add($"{ProvenanceFile} lists missing assembly '{name}'.");
        }
    }

    private static string? FindModuleRoot(string directory)
    {
        if (File.Exists(Path.Combine(directory, ManifestFile)))
            return directory;
        var children = Directory.EnumerateDirectories(directory).ToArray();
        return children.Length == 1
            && File.Exists(Path.Combine(children[0], ManifestFile))
                ? children[0]
                : null;
    }

    private static bool IsPackageArchive(string path) =>
        path.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    private static bool IsUnder(string root, string path)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))
            + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(path);
        return fullPath.StartsWith(fullRoot, StringComparison.Ordinal);
    }

    private static ModuleRegistryCheckResult Result(
        string directory,
        IReadOnlyList<ModuleRegistryEntryCheck> modules,
        int packages,
        bool valid,
        string? error) =>
        new(directory, modules.Count, packages, valid, modules, error);

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A temporary tree is recoverable; the checker result is already decided.
        }
    }

    private sealed record Provenance(
        int SchemaVersion,
        string? ModuleId,
        IReadOnlyList<ProvenanceAssembly>? Assemblies);

    private sealed record ProvenanceAssembly(string? Name, string? Sha256, string? Kind);
}
