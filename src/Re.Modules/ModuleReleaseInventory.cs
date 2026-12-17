using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using Re.GameKit;

namespace Re.Modules;

/// <summary>One protected release-inventory entry. Schema version 2 binds the module identity,
/// explicit release role and runner, policy version, canonical v6 descriptor digest, sealed file
/// tree, and the normalized transitive dependency closure. A release claim is an exact match
/// against this entry, never a manifest flag, directory name or publisher signature.
/// </summary>
internal sealed record ModuleReleaseInventoryEntry(
    string Id,
    string Version,
    string Role,
    string Runner,
    int PolicyVersion,
    string Assembly,
    string Entry,
    string DescriptorDigest,
    string TreeDigest,
    int Files,
    long Bytes,
    IReadOnlyList<string> Dependencies)
{
    internal const string HostRole = "host";
    internal const string GuestRole = "guest";
    internal const string DataRole = "data";
    internal const string ManagedRunner = "managed";
    internal const string DataRunner = "data";
}

/// <summary>The generated protected release inventory for one launcher release image. Schema
/// version 2 changed the wire shape from schema 1 and is strict: the root object has exactly
/// <c>schemaVersion</c>, <c>policyVersion</c>, <c>releaseId</c>, <c>rid</c>, <c>entries</c> and
/// <c>digest</c>; every entry has exactly <c>id</c>, <c>version</c>, <c>role</c>,
/// (<c>host</c>, <c>guest</c>, <c>data</c>), <c>runner</c> (<c>managed</c>, <c>data</c>),
/// <c>policyVersion</c>, <c>assembly</c>, <c>entry</c>, <c>descriptorDigest</c> (canonical v6
/// descriptor), <c>treeDigest</c>, <c>files</c>, <c>bytes</c> and canonical sorted
/// <c>dependencies</c> pins of the form <c>id@version#descriptorDigest</c>. Reads enforce exact
/// fields, bounds, lowercase hex digests, sorted unique entries, role/runner/policy consistency,
/// transitive dependency closure and digest integrity. <see cref="Generate"/> is build-time only;
/// runtime reads use <see cref="ModuleReleaseAuthority"/> and never derive an inventory from a
/// directory scan.</summary>
internal sealed record ModuleReleaseInventory(
    int SchemaVersion,
    int PolicyVersion,
    string ReleaseId,
    string Rid,
    IReadOnlyList<ModuleReleaseInventoryEntry> Entries,
    string Digest)
{
    internal const int CurrentSchemaVersion = 2;
    internal const int CurrentPolicyVersion = 1;
    internal const string FileName = "release-inventory.json";
    internal const int MaximumEntries = 256;
    internal const int MaximumDependencies = 256;
    internal const long MaximumInventoryBytes = 2L * 1024 * 1024;

    private static readonly string[] RootFields =
    [
        "schemaVersion",
        "policyVersion",
        "releaseId",
        "rid",
        "entries",
        "digest",
    ];

    private static readonly string[] EntryFields =
    [
        "id",
        "version",
        "role",
        "runner",
        "policyVersion",
        "assembly",
        "entry",
        "descriptorDigest",
        "treeDigest",
        "files",
        "bytes",
        "dependencies",
    ];

    internal static ModuleReleaseInventory Generate(
        string modulesRoot,
        string releaseId,
        string rid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modulesRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(releaseId);
        ArgumentException.ThrowIfNullOrWhiteSpace(rid);
        if (!IsIdentifier(releaseId, 128))
            throw new ArgumentException(
                $"Release id '{releaseId}' is not a canonical identifier.",
                nameof(releaseId));
        if (!IsIdentifier(rid, 64))
            throw new ArgumentException(
                $"RID '{rid}' is not a canonical identifier.",
                nameof(rid));
        var root = Path.GetFullPath(modulesRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Module root '{root}' does not exist.");

        var inspected = new List<ModulePackageInspection>();
        foreach (var directory in Directory
                     .EnumerateDirectories(root)
                     .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal))
        {
            if (!File.Exists(Path.Combine(directory, ModuleManifest.FileName)))
                continue;
            var inspection = ModulePackageInspector.InspectDirectory(directory, verifyTrust: false);
            if (!inspection.Valid
                || inspection.Descriptor is null
                || inspection.Tree is null
                || string.IsNullOrEmpty(inspection.CanonicalDescriptorDigest))
            {
                throw new InvalidDataException(
                    $"Module '{Path.GetFileName(directory)}' cannot enter the release inventory: "
                    + inspection.Error);
            }

            inspected.Add(inspection);
        }

        if (inspected.Count == 0)
            throw new InvalidDataException($"Module root '{root}' contains no release modules.");
        if (inspected.Count > MaximumEntries)
            throw new InvalidDataException(
                $"Module root '{root}' contains more than {MaximumEntries} release modules.");

        inspected.Sort((left, right) =>
            StringComparer.Ordinal.Compare(left.Descriptor!.Id, right.Descriptor!.Id));
        var duplicate = inspected
            .GroupBy(inspection => inspection.Descriptor!.Id, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
            throw new InvalidDataException(
                $"Module root '{root}' contains duplicate release id '{duplicate.Key}'.");

        var byId = inspected.ToDictionary(
            inspection => inspection.Descriptor!.Id,
            StringComparer.Ordinal);
        var direct = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var inspection in inspected)
        {
            var id = inspection.Descriptor!.Id;
            var edges = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var requirement in inspection.Dependencies)
            {
                if (string.Equals(requirement.Id, id, StringComparison.Ordinal))
                    throw new InvalidDataException(
                        $"Module '{id}' cannot depend on itself.");
                if (!byId.ContainsKey(requirement.Id))
                {
                    if (requirement.Optional)
                        continue;
                    throw new InvalidDataException(
                        $"Module '{id}' requires '{requirement.Id}', which is not present in the "
                        + "release inventory.");
                }
                edges.Add(requirement.Id);
            }
            direct[id] = edges;
        }

        var closures = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        foreach (var inspection in inspected)
            ResolveClosure(inspection.Descriptor!.Id);

        var entries = new List<ModuleReleaseInventoryEntry>(inspected.Count);
        foreach (var inspection in inspected)
        {
            var descriptor = inspection.Descriptor!;
            var tree = inspection.Tree!;
            var dependencies = closures[descriptor.Id]
                .Select(id => byId[id].Descriptor!)
                .Select(target => DependencyPin(
                    target.Id,
                    target.Version,
                    byId[target.Id].CanonicalDescriptorDigest))
                .OrderBy(pin => pin, StringComparer.Ordinal)
                .ToArray();
            entries.Add(new ModuleReleaseInventoryEntry(
                descriptor.Id,
                descriptor.Version,
                ModuleReleaseInventoryEntry.HostRole,
                ModuleReleaseInventoryEntry.ManagedRunner,
                CurrentPolicyVersion,
                descriptor.Assembly,
                descriptor.Entry,
                inspection.CanonicalDescriptorDigest,
                tree.Digest,
                tree.Files.Count,
                tree.TotalBytes,
                dependencies));
        }

        var digest = ComputeDigest(
            CurrentSchemaVersion,
            CurrentPolicyVersion,
            releaseId,
            rid,
            entries);
        var inventory = new ModuleReleaseInventory(
            CurrentSchemaVersion,
            CurrentPolicyVersion,
            releaseId,
            rid,
            entries,
            digest);
        if (!ValidateInventory(inventory, out var error))
            throw new InvalidDataException($"Generated release inventory is invalid: {error}");
        return inventory;

        SortedSet<string> ResolveClosure(string id)
        {
            if (closures.TryGetValue(id, out var cached))
                return cached;
            if (!visiting.Add(id))
                throw new InvalidDataException(
                    $"Release dependency cycle involves module '{id}'.");
            var result = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var target in direct[id])
            {
                result.Add(target);
                result.UnionWith(ResolveClosure(target));
            }
            visiting.Remove(id);
            closures[id] = result;
            return result;
        }
    }

    internal byte[] WriteBytes()
    {
        var body = CanonicalBody(
            SchemaVersion,
            PolicyVersion,
            ReleaseId,
            Rid,
            Entries);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SchemaVersion);
            writer.WriteNumber("policyVersion", PolicyVersion);
            writer.WriteString("releaseId", ReleaseId);
            writer.WriteString("rid", Rid);
            writer.WritePropertyName("entries");
            writer.WriteStartArray();
            foreach (var entry in Entries)
                WriteEntry(writer, entry);
            writer.WriteEndArray();
            writer.WriteString("digest", Convert.ToHexStringLower(SHA256.HashData(body)));
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    internal void Write(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        AtomicFile.Write(path, WriteBytes());
    }

    internal static bool TryRead(
        string path,
        out ModuleReleaseInventory inventory,
        out string? error)
    {
        inventory = new ModuleReleaseInventory(
            CurrentSchemaVersion,
            CurrentPolicyVersion,
            string.Empty,
            string.Empty,
            [],
            string.Empty);
        error = null;
        try
        {
            if (!File.Exists(path))
            {
                error = $"Release inventory '{path}' does not exist.";
                return false;
            }

            var info = new FileInfo(path);
            if (info.Length < 0 || info.Length > MaximumInventoryBytes)
            {
                error = $"Release inventory '{path}' exceeds the {MaximumInventoryBytes}-byte bound.";
                return false;
            }

            var text = RegularFile.ReadAllText(path, (int)MaximumInventoryBytes);
            using var document = JsonDocument.Parse(
                text,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = 6,
                });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("inventory root must be an object.");

            int? earlySchemaVersion = null;
            foreach (var property in root.EnumerateObject())
            {
                if (!string.Equals(property.Name, "schemaVersion", StringComparison.Ordinal))
                    continue;
                if (earlySchemaVersion is not null)
                    throw new InvalidDataException(
                        "inventory root contains duplicate field 'schemaVersion'.");
                earlySchemaVersion = ReadInt32(property.Value, "schemaVersion");
            }
            if (earlySchemaVersion is null)
                throw new InvalidDataException(
                    "inventory is missing required field 'schemaVersion'.");
            if (earlySchemaVersion != CurrentSchemaVersion)
            {
                throw new InvalidDataException(
                    $"unsupported schemaVersion {earlySchemaVersion}; this host requires "
                    + $"schemaVersion {CurrentSchemaVersion}.");
            }

            var rootFields = ExactProperties(root, RootFields, "inventory root");
            var schemaVersion = ReadInt32(rootFields["schemaVersion"], "schemaVersion");
            var policyVersion = ReadInt32(rootFields["policyVersion"], "policyVersion");
            var releaseId = ReadString(rootFields["releaseId"], "releaseId");
            var rid = ReadString(rootFields["rid"], "rid");
            var digest = ReadString(rootFields["digest"], "digest");
            var entriesElement = rootFields["entries"];
            if (entriesElement.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("inventory field 'entries' must be an array.");
            if (entriesElement.GetArrayLength() > MaximumEntries)
            {
                throw new InvalidDataException(
                    $"inventory entries exceed the {MaximumEntries}-entry bound.");
            }

            var entries = new List<ModuleReleaseInventoryEntry>();
            foreach (var element in entriesElement.EnumerateArray())
            {
                var fields = ExactProperties(element, EntryFields, "inventory entry");
                var dependenciesElement = fields["dependencies"];
                if (dependenciesElement.ValueKind != JsonValueKind.Array)
                {
                    throw new InvalidDataException(
                        "inventory entry field 'dependencies' must be an array.");
                }
                if (dependenciesElement.GetArrayLength() > MaximumDependencies)
                {
                    throw new InvalidDataException(
                        $"inventory entry dependencies exceed the {MaximumDependencies}-entry bound.");
                }
                var dependencies = new List<string>();
                foreach (var dependency in dependenciesElement.EnumerateArray())
                {
                    dependencies.Add(ReadString(dependency, "inventory dependency"));
                }

                entries.Add(new ModuleReleaseInventoryEntry(
                    ReadString(fields["id"], "inventory entry id"),
                    ReadString(fields["version"], "inventory entry version"),
                    ReadString(fields["role"], "inventory entry role"),
                    ReadString(fields["runner"], "inventory entry runner"),
                    ReadInt32(fields["policyVersion"], "inventory entry policyVersion"),
                    ReadString(fields["assembly"], "inventory entry assembly"),
                    ReadString(fields["entry"], "inventory entry entry"),
                    ReadString(fields["descriptorDigest"], "inventory entry descriptorDigest"),
                    ReadString(fields["treeDigest"], "inventory entry treeDigest"),
                    ReadInt32(fields["files"], "inventory entry files"),
                    ReadInt64(fields["bytes"], "inventory entry bytes"),
                    dependencies));
            }

            var candidate = new ModuleReleaseInventory(
                schemaVersion,
                policyVersion,
                releaseId,
                rid,
                entries,
                digest);
            if (!ValidateInventory(candidate, out var validationError))
                throw new InvalidDataException(validationError ?? "inventory validation failed.");
            inventory = candidate;
            return true;
        }
        catch (InvalidDataException exception)
        {
            error = $"Release inventory '{path}' is invalid: {exception.Message}";
            return false;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or InvalidOperationException
            or FormatException
            or OverflowException
            or ArgumentException)
        {
            error = $"Release inventory '{path}' could not be read: {exception.Message}";
            return false;
        }
    }

    internal static string ComputeDigest(
        int schemaVersion,
        int policyVersion,
        string releaseId,
        string rid,
        IReadOnlyList<ModuleReleaseInventoryEntry> entries) =>
        Convert.ToHexStringLower(
            SHA256.HashData(CanonicalBody(
                schemaVersion,
                policyVersion,
                releaseId,
                rid,
                entries)));

    private static bool ValidateInventory(
        ModuleReleaseInventory inventory,
        out string? error)
    {
        error = null;
        if (inventory.SchemaVersion != CurrentSchemaVersion)
        {
            error = $"unsupported schemaVersion {inventory.SchemaVersion}; this host requires "
                + $"schemaVersion {CurrentSchemaVersion}.";
            return false;
        }
        if (inventory.PolicyVersion != CurrentPolicyVersion)
        {
            error = $"unsupported policyVersion {inventory.PolicyVersion}; this host requires "
                + $"policyVersion {CurrentPolicyVersion}.";
            return false;
        }
        if (!IsIdentifier(inventory.ReleaseId, 128))
        {
            error = $"invalid releaseId '{inventory.ReleaseId}'.";
            return false;
        }
        if (!IsIdentifier(inventory.Rid, 64))
        {
            error = $"invalid RID '{inventory.Rid}'.";
            return false;
        }
        if (inventory.Entries is null || inventory.Entries.Count == 0)
        {
            error = "inventory has no entries.";
            return false;
        }
        if (inventory.Entries.Count > MaximumEntries)
        {
            error = $"inventory entries exceed the {MaximumEntries}-entry bound.";
            return false;
        }

        var byId = new Dictionary<string, ModuleReleaseInventoryEntry>(StringComparer.Ordinal);
        var parsedDependencies = new Dictionary<string, List<(string Id, string Version, string Digest)>>(
            StringComparer.Ordinal);
        string? previousId = null;
        foreach (var entry in inventory.Entries)
        {
            if (entry is null)
            {
                error = "inventory contains a null entry.";
                return false;
            }
            if (!IsIdentifier(entry.Id, 128))
            {
                error = $"invalid module id '{entry.Id}'.";
                return false;
            }
            if (!byId.TryAdd(entry.Id, entry))
            {
                error = $"duplicate module id '{entry.Id}'.";
                return false;
            }
            if (previousId is not null)
            {
                var comparison = StringComparer.Ordinal.Compare(previousId, entry.Id);
                if (comparison > 0)
                {
                    error = $"entries are not in canonical sorted order ('{entry.Id}' follows "
                        + $"'{previousId}').";
                    return false;
                }
            }
            previousId = entry.Id;

            if (!IsVersion(entry.Version))
            {
                error = $"module '{entry.Id}' has invalid version '{entry.Version}'.";
                return false;
            }
            if (!string.Equals(entry.Role, ModuleReleaseInventoryEntry.HostRole, StringComparison.Ordinal)
                && !string.Equals(entry.Role, ModuleReleaseInventoryEntry.GuestRole, StringComparison.Ordinal)
                && !string.Equals(entry.Role, ModuleReleaseInventoryEntry.DataRole, StringComparison.Ordinal))
            {
                error = $"module '{entry.Id}' has invalid role '{entry.Role}'.";
                return false;
            }
            if (!string.Equals(entry.Runner, ModuleReleaseInventoryEntry.ManagedRunner, StringComparison.Ordinal)
                && !string.Equals(entry.Runner, ModuleReleaseInventoryEntry.DataRunner, StringComparison.Ordinal))
            {
                error = $"module '{entry.Id}' has invalid runner '{entry.Runner}'.";
                return false;
            }
            if (entry.PolicyVersion != inventory.PolicyVersion
                || entry.PolicyVersion != CurrentPolicyVersion)
            {
                error = $"module '{entry.Id}' policyVersion {entry.PolicyVersion} does not match "
                    + $"inventory policyVersion {inventory.PolicyVersion}.";
                return false;
            }

            var isData = string.Equals(
                entry.Role,
                ModuleReleaseInventoryEntry.DataRole,
                StringComparison.Ordinal);
            if (isData)
            {
                if (!string.Equals(
                        entry.Runner,
                        ModuleReleaseInventoryEntry.DataRunner,
                        StringComparison.Ordinal))
                {
                    error = $"module '{entry.Id}' role 'data' requires runner 'data'.";
                    return false;
                }
                if (entry.Entry.Length != 0 || entry.Assembly.Length != 0)
                {
                    error = $"module '{entry.Id}' role 'data' cannot declare an assembly or entry.";
                    return false;
                }
            }
            else
            {
                if (!string.Equals(
                        entry.Runner,
                        ModuleReleaseInventoryEntry.ManagedRunner,
                        StringComparison.Ordinal))
                {
                    error = $"module '{entry.Id}' role '{entry.Role}' requires runner 'managed'.";
                    return false;
                }
                if (string.IsNullOrWhiteSpace(entry.Assembly)
                    || entry.Assembly.Length > 260
                    || HasControl(entry.Assembly)
                    || !ModuleDescriptorCanonical.IsSafeRelativePath(entry.Assembly))
                {
                    error = $"module '{entry.Id}' has invalid assembly '{entry.Assembly}'.";
                    return false;
                }
                if (string.IsNullOrWhiteSpace(entry.Entry)
                    || entry.Entry.Length > 260
                    || HasControl(entry.Entry))
                {
                    error = $"module '{entry.Id}' has invalid entry '{entry.Entry}'.";
                    return false;
                }
            }

            if (!IsHexDigest(entry.DescriptorDigest))
            {
                error = $"module '{entry.Id}' has invalid descriptorDigest "
                    + $"'{entry.DescriptorDigest}' (expected 64 lowercase hex characters).";
                return false;
            }
            if (!IsHexDigest(entry.TreeDigest))
            {
                error = $"module '{entry.Id}' has invalid treeDigest "
                    + $"'{entry.TreeDigest}' (expected 64 lowercase hex characters).";
                return false;
            }
            if (entry.Files < 1 || entry.Files > ModuleFileTree.MaximumFiles)
            {
                error = $"module '{entry.Id}' file count {entry.Files} is outside "
                    + $"1..{ModuleFileTree.MaximumFiles}.";
                return false;
            }
            if (entry.Bytes < 0 || entry.Bytes > ModuleFileTree.MaximumBytes)
            {
                error = $"module '{entry.Id}' byte count {entry.Bytes} is outside "
                    + $"0..{ModuleFileTree.MaximumBytes}.";
                return false;
            }
            if (entry.Dependencies is null)
            {
                error = $"module '{entry.Id}' dependencies are missing.";
                return false;
            }
            if (entry.Dependencies.Count > MaximumDependencies)
            {
                error = $"module '{entry.Id}' dependencies exceed the "
                    + $"{MaximumDependencies}-entry bound.";
                return false;
            }

            var parsed = new List<(string Id, string Version, string Digest)>();
            var seenDependencies = new HashSet<string>(StringComparer.Ordinal);
            string? previousDependency = null;
            foreach (var dependency in entry.Dependencies)
            {
                if (!TryParseDependency(
                        dependency,
                        out var dependencyId,
                        out var dependencyVersion,
                        out var dependencyDigest))
                {
                    error = $"module '{entry.Id}' has invalid dependency pin '{dependency}'.";
                    return false;
                }
                if (!seenDependencies.Add(dependency))
                {
                    error = $"module '{entry.Id}' contains duplicate dependency "
                        + $"'{dependency}'.";
                    return false;
                }
                if (previousDependency is not null)
                {
                    var comparison = StringComparer.Ordinal.Compare(
                        previousDependency,
                        dependency);
                    if (comparison > 0)
                    {
                        error = $"module '{entry.Id}' dependencies are not in canonical sorted "
                            + $"order ('{dependency}' follows '{previousDependency}').";
                        return false;
                    }
                }
                previousDependency = dependency;
                if (string.Equals(dependencyId, entry.Id, StringComparison.Ordinal))
                {
                    error = $"module '{entry.Id}' cannot depend on itself.";
                    return false;
                }
                parsed.Add((dependencyId, dependencyVersion, dependencyDigest));
            }
            parsedDependencies[entry.Id] = parsed;
        }

        foreach (var entry in inventory.Entries)
        {
            var pins = new HashSet<string>(entry.Dependencies, StringComparer.Ordinal);
            foreach (var dependency in parsedDependencies[entry.Id])
            {
                if (!byId.TryGetValue(dependency.Id, out var target))
                {
                    error = $"dependency closure: module '{entry.Id}' depends on "
                        + $"'{dependency.Id}', which is not listed.";
                    return false;
                }
                if (!string.Equals(target.Version, dependency.Version, StringComparison.Ordinal)
                    || !string.Equals(
                        target.DescriptorDigest,
                        dependency.Digest,
                        StringComparison.Ordinal))
                {
                    error = $"dependency closure: module '{entry.Id}' pins "
                        + $"'{dependency.Id}@{dependency.Version}#{dependency.Digest}', which does "
                        + "not match the listed entry.";
                    return false;
                }
                foreach (var transitive in target.Dependencies)
                {
                    if (!pins.Contains(transitive))
                    {
                        error = $"dependency closure: module '{entry.Id}' is missing transitive "
                            + $"dependency '{transitive}'.";
                        return false;
                    }
                }
            }
        }

        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in inventory.Entries)
        {
            if (!Visit(entry.Id))
            {
                error = $"dependency cycle involves module '{entry.Id}'.";
                return false;
            }
        }

        if (!IsHexDigest(inventory.Digest))
        {
            error = $"inventory digest '{inventory.Digest}' is not 64 lowercase hex characters.";
            return false;
        }
        var expected = ComputeDigest(
            inventory.SchemaVersion,
            inventory.PolicyVersion,
            inventory.ReleaseId,
            inventory.Rid,
            inventory.Entries);
        if (!string.Equals(expected, inventory.Digest, StringComparison.Ordinal))
        {
            error = $"digest mismatch: expected {expected}, got {inventory.Digest}.";
            return false;
        }
        return true;

        bool Visit(string id)
        {
            if (state.TryGetValue(id, out var status))
            {
                if (status == 1)
                    return false;
                if (status == 2)
                    return true;
            }
            state[id] = 1;
            foreach (var dependency in parsedDependencies[id])
            {
                if (!Visit(dependency.Id))
                    return false;
            }
            state[id] = 2;
            return true;
        }
    }

    private static string DependencyPin(string id, string version, string descriptorDigest) =>
        $"{id}@{version}#{descriptorDigest}";

    private static bool TryParseDependency(
        string? value,
        out string id,
        out string version,
        out string digest)
    {
        id = string.Empty;
        version = string.Empty;
        digest = string.Empty;
        if (string.IsNullOrEmpty(value) || value.Length > 512)
            return false;
        var at = value.IndexOf('@');
        if (at <= 0)
            return false;
        var hash = value.IndexOf('#', at + 1);
        if (hash <= at + 1 || hash == value.Length - 1)
            return false;
        id = value[..at];
        version = value[(at + 1)..hash];
        digest = value[(hash + 1)..];
        return IsIdentifier(id, 128) && IsVersion(version) && IsHexDigest(digest);
    }

    private static Dictionary<string, JsonElement> ExactProperties(
        JsonElement element,
        IReadOnlyList<string> expected,
        string label)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{label} must be an object.");
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!values.TryAdd(property.Name, property.Value))
                throw new InvalidDataException(
                    $"{label} contains duplicate field '{property.Name}'.");
        }
        foreach (var name in expected)
        {
            if (!values.ContainsKey(name))
                throw new InvalidDataException($"{label} is missing required field '{name}'.");
        }
        foreach (var name in values.Keys)
        {
            if (!expected.Contains(name, StringComparer.Ordinal))
                throw new InvalidDataException($"{label} contains unknown field '{name}'.");
        }
        return values;
    }

    private static string ReadString(JsonElement value, string label)
    {
        if (value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"{label} must be a string.");
        return value.GetString()
            ?? throw new InvalidDataException($"{label} must not be null.");
    }

    private static int ReadInt32(JsonElement value, string label)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var result))
            throw new InvalidDataException($"{label} must be a 32-bit integer.");
        return result;
    }

    private static long ReadInt64(JsonElement value, string label)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var result))
            throw new InvalidDataException($"{label} must be a 64-bit integer.");
        return result;
    }

    private static bool IsIdentifier(string? value, int maximum)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length > maximum
            || value[0] is < 'a' or > 'z')
        {
            return false;
        }
        var afterSeparator = false;
        for (var index = 1; index < value.Length; index++)
        {
            var character = value[index];
            if (character is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                afterSeparator = false;
                continue;
            }
            if (character is '.' or '/' or '-')
            {
                if (afterSeparator)
                    return false;
                afterSeparator = true;
                continue;
            }
            return false;
        }
        return !afterSeparator;
    }

    private static bool IsVersion(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 64)
            return false;
        var dash = value.IndexOf('-');
        var core = dash >= 0 ? value[..dash] : value;
        if (dash >= 0)
        {
            var suffix = value[(dash + 1)..];
            if (suffix.Length == 0)
                return false;
            foreach (var character in suffix)
            {
                if (!(character is (>= '0' and <= '9')
                        or (>= 'a' and <= 'z')
                        or (>= 'A' and <= 'Z')
                        or '.'
                        or '-'))
                {
                    return false;
                }
            }
        }
        var parts = core.Split('.');
        if (parts.Length != 3)
            return false;
        foreach (var part in parts)
        {
            if (part.Length == 0)
                return false;
            foreach (var character in part)
            {
                if (character is not (>= '0' and <= '9'))
                    return false;
            }
        }
        return true;
    }

    private static bool IsHexDigest(string? value)
    {
        if (value is not { Length: 64 })
            return false;
        foreach (var character in value)
        {
            if (!(character is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
                return false;
        }
        return true;
    }

    private static bool HasControl(string? value) =>
        value is not null && value.Any(char.IsControl);

    private static byte[] CanonicalBody(
        int schemaVersion,
        int policyVersion,
        string releaseId,
        string rid,
        IEnumerable<ModuleReleaseInventoryEntry> entries)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", schemaVersion);
            writer.WriteNumber("policyVersion", policyVersion);
            writer.WriteString("releaseId", releaseId);
            writer.WriteString("rid", rid);
            writer.WritePropertyName("entries");
            writer.WriteStartArray();
            foreach (var entry in entries)
                WriteEntry(writer, entry);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteEntry(Utf8JsonWriter writer, ModuleReleaseInventoryEntry entry)
    {
        writer.WriteStartObject();
        writer.WriteString("id", entry.Id);
        writer.WriteString("version", entry.Version);
        writer.WriteString("role", entry.Role);
        writer.WriteString("runner", entry.Runner);
        writer.WriteNumber("policyVersion", entry.PolicyVersion);
        writer.WriteString("assembly", entry.Assembly);
        writer.WriteString("entry", entry.Entry);
        writer.WriteString("descriptorDigest", entry.DescriptorDigest);
        writer.WriteString("treeDigest", entry.TreeDigest);
        writer.WriteNumber("files", entry.Files);
        writer.WriteNumber("bytes", entry.Bytes);
        writer.WritePropertyName("dependencies");
        writer.WriteStartArray();
        foreach (var dependency in entry.Dependencies)
            writer.WriteStringValue(dependency);
        writer.WriteEndArray();
        writer.WriteEndObject();
    }
}
