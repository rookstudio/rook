using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.GameKit;
using Re.Module.Sdk;

namespace Re.Modules;

/// <summary>One exact official add-on entry in the update-key-signed snapshot. The entry binds the
/// module identity, explicit <c>official-addon</c> role, entry assembly and digest, canonical v6
/// descriptor digest, sealed file tree (digest, file count, byte count), transitive dependency
/// closure pins and minimum host API. A store directory is admitted only by an exact match to this
/// entry; a manifest flag, registry row, publisher signature or directory name never substitutes.</summary>
internal sealed record OfficialAddonInventoryEntry(
    string Id,
    string Version,
    string Role,
    string Assembly,
    string Entry,
    string PackageDigest,
    string DescriptorDigest,
    string TreeDigest,
    int Files,
    long Bytes,
    IReadOnlyList<string> Dependencies,
    int MinHostApi)
{
    internal const string OfficialAddonRole = "official-addon";
}

/// <summary>The strict, canonical, update-key-signed official add-on snapshot. Schema version 1 is
/// exact: the root has <c>schemaVersion</c>, <c>kind</c> (<c>rook.official-addons</c>),
/// <c>channel</c>, <c>generation</c>, <c>issuedAt</c>, <c>expiresAt</c>,
/// <c>hostContractVersion</c>, <c>rid</c>, <c>entries</c> and <c>digest</c>; every entry has
/// exactly <c>id</c>, <c>version</c>, <c>role</c> (<c>official-addon</c>), <c>assembly</c>,
/// <c>entry</c>, <c>packageDigest</c>, <c>descriptorDigest</c>, <c>treeDigest</c>,
/// <c>files</c>, <c>bytes</c>, <c>dependencies</c> and <c>minHostApi</c>. Reads enforce exact
/// fields, duplicate-key freedom, canonical bytes, bounds, lowercase digests, sorted unique entries
/// and pins, role, dependency closure, host contract/RID compatibility and digest integrity. The
/// detached update-key signature lives beside the snapshot as raw signature bytes (<c>.sig</c>,
/// or a rotation <c>.sig.next</c>); this record never embeds an anchor or grants execution.</summary>
internal sealed record OfficialAddonInventory(
    int SchemaVersion,
    string Kind,
    string Channel,
    long Generation,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    int HostContractVersion,
    string Rid,
    IReadOnlyList<OfficialAddonInventoryEntry> Entries,
    string Digest)
{
    internal const int CurrentSchemaVersion = 1;
    internal const string KindValue = "rook.official-addons";
    internal const string FileName = "inventory.v1.json";
    internal const string SignatureSuffix = ".sig";
    internal const string NextSignatureSuffix = ".sig.next";
    internal const string SignatureDomain = "rook.official-addons.v1\n";
    internal const int MaximumEntries = 256;
    internal const int MaximumDependencies = 256;
    internal const long MaximumInventoryBytes = 2L * 1024 * 1024;
    internal const int MaximumSignatureBytes = 16 * 1024;
    internal const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly byte[] SignatureDomainBytes = Encoding.UTF8.GetBytes(SignatureDomain);

    private static readonly string[] RootFields =
    [
        "schemaVersion",
        "kind",
        "channel",
        "generation",
        "issuedAt",
        "expiresAt",
        "hostContractVersion",
        "rid",
        "entries",
        "digest",
    ];

    private static readonly string[] EntryFields =
    [
        "id",
        "version",
        "role",
        "assembly",
        "entry",
        "packageDigest",
        "descriptorDigest",
        "treeDigest",
        "files",
        "bytes",
        "dependencies",
        "minHostApi",
    ];

    /// <summary>Builds a snapshot from an explicit allowlist of prepared package directories. It
    /// never scans a root or discovers directories implicitly; every directory is inspected
    /// data-only, must carry a valid signature-version-6 manifest under the pinned module trust
    /// policy, and contributes exactly one entry.</summary>
    internal static OfficialAddonInventory GenerateFromDirectories(
        IReadOnlyList<string> moduleDirectories,
        string channel,
        long generation,
        DateTimeOffset issuedAt,
        DateTimeOffset expiresAt,
        string rid,
        IReadOnlySet<string>? reservedIds = null,
        ModuleReleaseInventory? hostReleaseInventory = null,
        ModuleTrustPolicy? trustPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(moduleDirectories);
        if (!IsChannel(channel))
            throw new ArgumentException($"Channel '{channel}' is not a canonical channel token.", nameof(channel));
        if (generation < 1)
            throw new ArgumentOutOfRangeException(nameof(generation), "Generation must be at least 1.");
        if (!IsTimestampValid(issuedAt, expiresAt))
            throw new ArgumentException("issuedAt and expiresAt must form an ordered UTC timestamp pair.", nameof(expiresAt));
        if (!IsRid(rid))
            throw new ArgumentException($"RID '{rid}' is not a canonical path-safe RID token.", nameof(rid));
        if (trustPolicy is null
            || trustPolicy.Mode != ModuleTrustMode.Pinned
            || !trustPolicy.HasConfiguredKey
            || !string.IsNullOrWhiteSpace(trustPolicy.ConfigurationError))
        {
            throw new ArgumentException(
                "Official add-on inventory generation requires a pinned module trust policy with a public key.",
                nameof(trustPolicy));
        }
        if (moduleDirectories.Count > MaximumEntries)
            throw new InvalidDataException(
                $"Official add-on allowlist contains more than {MaximumEntries} packages.");

        if (hostReleaseInventory is not null
            && !string.Equals(hostReleaseInventory.Rid, rid, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Host release inventory RID '{hostReleaseInventory.Rid}' does not match "
                + $"the official add-on RID '{rid}'.");
        }

        var pending = new List<(string Directory, ModuleManifest Manifest)>();
        foreach (var directory in moduleDirectories)
        {
            if (string.IsNullOrWhiteSpace(directory))
                throw new ArgumentException("The allowlist contains an empty package directory.", nameof(moduleDirectories));
            var full = Path.GetFullPath(directory);
            if (!Directory.Exists(full))
                throw new DirectoryNotFoundException($"Official add-on package directory '{full}' does not exist.");
            if (!ModuleManifestReader.TryRead(full, out var manifest, out var manifestError))
                throw new InvalidDataException(manifestError);
            if (reservedIds is not null && reservedIds.Contains(manifest.Id))
                throw new InvalidDataException(
                    $"Official add-on id '{manifest.Id}' collides with a reserved host release id.");
            if (!IsLowerHexDigest(manifest.Sha256))
                throw new InvalidDataException(
                    $"Official add-on package '{manifest.Id}' must declare a lowercase sha256 entry digest.");
            if (!string.Equals(manifest.SignatureAlgorithm, ModuleTrustVerifier.SignatureAlgorithm, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    $"Official add-on package '{manifest.Id}' uses signature algorithm '{manifest.SignatureAlgorithm}'.");
            pending.Add((full, manifest));
        }
        var duplicatePending = pending
            .GroupBy(item => item.Manifest.Id, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicatePending is not null)
            throw new InvalidDataException(
                $"Official add-on allowlist contains duplicate id '{duplicatePending.Key}'.");
        var availableIds = pending.Select(item => item.Manifest.Id)
            .Concat(hostReleaseInventory?.Entries.Select(entry => entry.Id) ?? [])
            .ToHashSet(StringComparer.Ordinal);
        var inspected = new List<(string Directory, ModuleManifest Manifest, ModulePackageInspection Inspection)>();
        foreach (var (full, manifest) in pending)
        {
            var inspection = ModulePackageInspector.InspectDirectory(
                full,
                trustPolicy,
                availableIds,
                verifyTrust: true);
            if (!inspection.Valid
                || inspection.Descriptor is null
                || inspection.Tree is null
                || string.IsNullOrEmpty(inspection.CanonicalDescriptorDigest))
            {
                throw new InvalidDataException(
                    $"Official add-on package '{full}' cannot be inventoried: {inspection.Error}");
            }
            if (inspection.Verification.Verification != ModuleVerification.Signed)
            {
                throw new InvalidDataException(
                    $"Official add-on package '{full}' must carry a valid signature-version-6 manifest signature.");
            }
            inspected.Add((full, manifest, inspection));
        }

        inspected.Sort((left, right) =>
            StringComparer.Ordinal.Compare(left.Manifest.Id, right.Manifest.Id));
        var duplicate = inspected
            .GroupBy(item => item.Manifest.Id, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
            throw new InvalidDataException($"Official add-on allowlist contains duplicate id '{duplicate.Key}'.");

        var byId = inspected.ToDictionary(item => item.Manifest.Id, StringComparer.Ordinal);
        var hostTargets = hostReleaseInventory?.Entries
            .ToDictionary(entry => entry.Id, StringComparer.Ordinal)
            ?? new Dictionary<string, ModuleReleaseInventoryEntry>(StringComparer.Ordinal);
        var direct = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var item in inspected)
        {
            var id = item.Manifest.Id;
            var edges = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var requirement in item.Manifest.Requirements())
            {
                if (string.Equals(requirement.Id, id, StringComparison.Ordinal))
                    throw new InvalidDataException($"Official add-on '{id}' cannot depend on itself.");
                if (byId.ContainsKey(requirement.Id)
                    || hostTargets.ContainsKey(requirement.Id))
                {
                    edges.Add(requirement.Id);
                    continue;
                }
                if (requirement.Optional)
                    continue;
                throw new InvalidDataException(
                    $"Official add-on '{id}' requires '{requirement.Id}', which is not in the "
                    + "explicit allowlist or the supplied host release inventory.");
            }
            direct[id] = edges;
        }

        var closures = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in inspected)
            ResolveClosure(item.Manifest.Id);

        var entries = new List<OfficialAddonInventoryEntry>(inspected.Count);
        foreach (var item in inspected)
        {
            var descriptor = item.Inspection.Descriptor!;
            var tree = item.Inspection.Tree!;
            var dependencies = closures[item.Manifest.Id]
                .Select(id => byId.TryGetValue(id, out var addon)
                    ? DependencyPin(
                        addon.Inspection.Descriptor!.Id,
                        addon.Inspection.Descriptor!.Version,
                        addon.Inspection.CanonicalDescriptorDigest)
                    : DependencyPin(
                        hostTargets[id].Id,
                        hostTargets[id].Version,
                        hostTargets[id].DescriptorDigest))
                .OrderBy(pin => pin, StringComparer.Ordinal)
                .ToArray();
            entries.Add(new OfficialAddonInventoryEntry(
                descriptor.Id,
                descriptor.Version,
                OfficialAddonInventoryEntry.OfficialAddonRole,
                descriptor.Assembly,
                descriptor.Entry,
                item.Manifest.Sha256!.ToLowerInvariant(),
                item.Inspection.CanonicalDescriptorDigest,
                tree.Digest,
                tree.Files.Count,
                tree.TotalBytes,
                dependencies,
                descriptor.MinHostApi));
        }

        var digest = ComputeDigest(
            CurrentSchemaVersion,
            KindValue,
            channel,
            generation,
            issuedAt,
            expiresAt,
            ModuleContract.Version,
            rid,
            entries);
        var inventory = new OfficialAddonInventory(
            CurrentSchemaVersion,
            KindValue,
            channel,
            generation,
            issuedAt.ToUniversalTime(),
            expiresAt.ToUniversalTime(),
            ModuleContract.Version,
            rid,
            entries,
            digest);
        if (!ValidateInventory(inventory, hostTargets.Keys.ToHashSet(StringComparer.Ordinal), out var error))
            throw new InvalidDataException($"Generated official add-on inventory is invalid: {error}");
        return inventory;

        SortedSet<string> ResolveClosure(string id)
        {
            if (closures.TryGetValue(id, out var cached))
                return cached;
            if (!visiting.Add(id))
                throw new InvalidDataException($"Official add-on dependency cycle involves '{id}'.");
            var result = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var target in direct[id])
            {
                result.Add(target);
                if (byId.ContainsKey(target))
                {
                    result.UnionWith(ResolveClosure(target));
                }
                else if (hostTargets.TryGetValue(target, out var hostEntry))
                {
                    foreach (var pin in hostEntry.Dependencies)
                    {
                        if (TryParseDependency(pin, out var targetId, out _, out _))
                            result.Add(targetId);
                    }
                }
            }
            visiting.Remove(id);
            closures[id] = result;
            return result;
        }
    }

    internal OfficialAddonInventoryEntry? FindEntry(string id) =>
        Entries.FirstOrDefault(entry => string.Equals(entry.Id, id, StringComparison.Ordinal));

    internal byte[] WriteBytes()
    {
        var body = CanonicalBody(
            SchemaVersion,
            Kind,
            Channel,
            Generation,
            IssuedAt,
            ExpiresAt,
            HostContractVersion,
            Rid,
            Entries);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Indented = false,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SchemaVersion);
            writer.WriteString("kind", Kind);
            writer.WriteString("channel", Channel);
            writer.WriteNumber("generation", Generation);
            writer.WriteString("issuedAt", FormatTimestamp(IssuedAt));
            writer.WriteString("expiresAt", FormatTimestamp(ExpiresAt));
            writer.WriteNumber("hostContractVersion", HostContractVersion);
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

    /// <summary>The exact domain-separated bytes an update-key signature covers: the UTF-8 prefix
    /// <c>rook.official-addons.v1\n</c> followed by the canonical unsigned body (the inventory
    /// without its <c>digest</c> field).</summary>
    internal byte[] SignatureInputBytes() =>
        SignatureInputBytes(CanonicalUnsignedBody());

    internal byte[] CanonicalUnsignedBody() =>
        CanonicalBody(
            SchemaVersion,
            Kind,
            Channel,
            Generation,
            IssuedAt,
            ExpiresAt,
            HostContractVersion,
            Rid,
            Entries);

    private static byte[] SignatureInputBytes(byte[] unsignedBody)
    {
        var input = new byte[SignatureDomainBytes.Length + unsignedBody.Length];
        SignatureDomainBytes.CopyTo(input, 0);
        unsignedBody.CopyTo(input, SignatureDomainBytes.Length);
        return input;
    }

    internal static bool TryRead(
        string path,
        out OfficialAddonInventory inventory,
        out string? error) =>
        TryRead(path, null, out inventory, out error);

    internal static bool TryRead(
        string path,
        IReadOnlySet<string>? hostReleaseIds,
        out OfficialAddonInventory inventory,
        out string? error)
    {
        inventory = Empty;
        error = null;
        try
        {
            if (!File.Exists(path))
            {
                error = $"Official add-on inventory '{path}' does not exist.";
                return false;
            }
            var info = new FileInfo(path);
            if (info.Length < 0 || info.Length > MaximumInventoryBytes)
            {
                error = $"Official add-on inventory '{path}' exceeds the {MaximumInventoryBytes}-byte bound.";
                return false;
            }
            var bytes = RegularFile.ReadAllBytes(path, MaximumInventoryBytes);
            if (!TryRead(bytes, hostReleaseIds, out inventory, out error))
            {
                error = $"Official add-on inventory '{path}' is invalid: {error}";
                return false;
            }
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            error = $"Official add-on inventory '{path}' could not be read: {exception.Message}";
            return false;
        }
    }

    internal static bool TryRead(
        byte[] bytes,
        out OfficialAddonInventory inventory,
        out string? error) =>
        TryRead(bytes, null, out inventory, out error);

    internal static bool TryRead(
        byte[] bytes,
        IReadOnlySet<string>? hostReleaseIds,
        out OfficialAddonInventory inventory,
        out string? error)
    {
        inventory = Empty;
        error = null;
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length == 0)
        {
            error = "JSON is empty.";
            return false;
        }
        if (bytes.Length > MaximumInventoryBytes)
        {
            error = $"JSON exceeds the {MaximumInventoryBytes}-byte bound.";
            return false;
        }
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            error = "JSON starts with a byte-order mark.";
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(
                bytes,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = 8,
                });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "root must be an object.";
                return false;
            }
            var earlySchema = ReadEarlySchemaVersion(root);
            var fields = ExactProperties(root, RootFields, "root");
            var kind = ReadString(fields["kind"], "kind");
            var channel = ReadString(fields["channel"], "channel");
            var generation = ReadInt64(fields["generation"], "generation");
            var issuedAt = ReadTimestamp(fields["issuedAt"], "issuedAt");
            var expiresAt = ReadTimestamp(fields["expiresAt"], "expiresAt");
            var contractVersion = ReadInt32(fields["hostContractVersion"], "hostContractVersion");
            var rid = ReadString(fields["rid"], "rid");
            var digest = ReadString(fields["digest"], "digest");
            var entriesElement = fields["entries"];
            if (entriesElement.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("field 'entries' must be an array.");
            if (entriesElement.GetArrayLength() > MaximumEntries)
                throw new InvalidDataException($"entries exceed the {MaximumEntries}-entry bound.");

            var entries = new List<OfficialAddonInventoryEntry>();
            foreach (var element in entriesElement.EnumerateArray())
            {
                var entryFields = ExactProperties(element, EntryFields, "entry");
                var dependenciesElement = entryFields["dependencies"];
                if (dependenciesElement.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException("entry field 'dependencies' must be an array.");
                if (dependenciesElement.GetArrayLength() > MaximumDependencies)
                {
                    throw new InvalidDataException(
                        $"entry dependencies exceed the {MaximumDependencies}-entry bound.");
                }
                var dependencies = new List<string>();
                foreach (var dependency in dependenciesElement.EnumerateArray())
                    dependencies.Add(ReadString(dependency, "dependency"));
                entries.Add(new OfficialAddonInventoryEntry(
                    ReadString(entryFields["id"], "entry id"),
                    ReadString(entryFields["version"], "entry version"),
                    ReadString(entryFields["role"], "entry role"),
                    ReadString(entryFields["assembly"], "entry assembly"),
                    ReadString(entryFields["entry"], "entry entry"),
                    ReadString(entryFields["packageDigest"], "entry packageDigest"),
                    ReadString(entryFields["descriptorDigest"], "entry descriptorDigest"),
                    ReadString(entryFields["treeDigest"], "entry treeDigest"),
                    ReadInt32(entryFields["files"], "entry files"),
                    ReadInt64(entryFields["bytes"], "entry bytes"),
                    dependencies,
                    ReadInt32(entryFields["minHostApi"], "entry minHostApi")));
            }

            var candidate = new OfficialAddonInventory(
                earlySchema,
                kind,
                channel,
                generation,
                issuedAt,
                expiresAt,
                contractVersion,
                rid,
                entries,
                digest);
            if (!ValidateInventory(candidate, hostReleaseIds, out var validationError))
            {
                error = validationError ?? "inventory validation failed.";
                return false;
            }
            var canonical = candidate.WriteBytes();
            if (!bytes.AsSpan().SequenceEqual(canonical))
            {
                error = "JSON bytes are not in canonical form.";
                return false;
            }
            inventory = candidate;
            return true;
        }
        catch (InvalidDataException exception)
        {
            error = exception.Message;
            return false;
        }
        catch (JsonException exception)
        {
            error = exception.Message;
            return false;
        }
        catch (Exception exception) when (exception is FormatException
            or OverflowException
            or ArgumentException
            or InvalidOperationException)
        {
            error = exception.Message;
            return false;
        }
    }

    private static int ReadEarlySchemaVersion(JsonElement root)
    {
        JsonElement? schema = null;
        foreach (var property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, "schemaVersion", StringComparison.Ordinal))
                continue;
            if (schema is not null)
                throw new InvalidDataException("root contains duplicate field 'schemaVersion'.");
            schema = property.Value;
        }
        if (schema is null)
            throw new InvalidDataException("root is missing required field 'schemaVersion'.");
        var version = ReadInt32(schema.Value, "schemaVersion");
        if (version != CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"unsupported schemaVersion {version}; this host requires schemaVersion {CurrentSchemaVersion}.");
        }
        return version;
    }

    internal static bool Validate(OfficialAddonInventory inventory, out string? error) =>
        ValidateInventory(inventory, null, out error);

    internal static bool Validate(
        OfficialAddonInventory inventory,
        IReadOnlySet<string>? hostReleaseIds,
        out string? error) =>
        ValidateInventory(inventory, hostReleaseIds, out error);

    private static bool ValidateInventory(
        OfficialAddonInventory inventory,
        IReadOnlySet<string>? hostReleaseIds,
        out string? error)
    {
        error = null;
        if (inventory.SchemaVersion != CurrentSchemaVersion)
        {
            error = $"unsupported schemaVersion {inventory.SchemaVersion}; expected {CurrentSchemaVersion}.";
            return false;
        }
        if (!string.Equals(inventory.Kind, KindValue, StringComparison.Ordinal))
        {
            error = $"kind '{inventory.Kind}' is not '{KindValue}'.";
            return false;
        }
        if (!IsChannel(inventory.Channel))
        {
            error = $"channel '{inventory.Channel}' is not a canonical channel token.";
            return false;
        }
        if (inventory.Generation < 1)
        {
            error = $"generation {inventory.Generation} must be at least 1.";
            return false;
        }
        if (!IsTimestampValid(inventory.IssuedAt, inventory.ExpiresAt))
        {
            error = "issuedAt and expiresAt must form an ordered UTC timestamp pair.";
            return false;
        }
        if (inventory.HostContractVersion != ModuleContract.Version)
        {
            error = $"hostContractVersion {inventory.HostContractVersion} does not match this host's "
                + $"contract version {ModuleContract.Version}.";
            return false;
        }
        if (!IsRid(inventory.Rid))
        {
            error = $"rid '{inventory.Rid}' is not a canonical path-safe RID token.";
            return false;
        }
        if (inventory.Entries is null)
        {
            error = "entries are missing.";
            return false;
        }
        if (inventory.Entries.Count > MaximumEntries)
        {
            error = $"entries exceed the {MaximumEntries}-entry bound.";
            return false;
        }

        var byId = new Dictionary<string, OfficialAddonInventoryEntry>(StringComparer.Ordinal);
        var parsedDependencies = new Dictionary<string, List<(string Id, string Version, string Digest)>>(
            StringComparer.Ordinal);
        string? previousId = null;
        foreach (var entry in inventory.Entries)
        {
            if (entry is null)
            {
                error = "entries contains a null entry.";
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
            if (previousId is not null
                && StringComparer.Ordinal.Compare(previousId, entry.Id) > 0)
            {
                error = $"entries are not in canonical sorted order ('{entry.Id}' follows '{previousId}').";
                return false;
            }
            previousId = entry.Id;

            if (!IsVersion(entry.Version))
            {
                error = $"module '{entry.Id}' has invalid version '{entry.Version}'.";
                return false;
            }
            if (!string.Equals(entry.Role, OfficialAddonInventoryEntry.OfficialAddonRole, StringComparison.Ordinal))
            {
                error = $"module '{entry.Id}' has role '{entry.Role}'; expected "
                    + $"'{OfficialAddonInventoryEntry.OfficialAddonRole}'.";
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
            if (!IsLowerHexDigest(entry.PackageDigest))
            {
                error = $"module '{entry.Id}' has invalid packageDigest '{entry.PackageDigest}'.";
                return false;
            }
            if (!IsLowerHexDigest(entry.DescriptorDigest))
            {
                error = $"module '{entry.Id}' has invalid descriptorDigest '{entry.DescriptorDigest}'.";
                return false;
            }
            if (!IsLowerHexDigest(entry.TreeDigest))
            {
                error = $"module '{entry.Id}' has invalid treeDigest '{entry.TreeDigest}'.";
                return false;
            }
            if (entry.Files < 1 || entry.Files > ModuleFileTree.MaximumFiles)
            {
                error = $"module '{entry.Id}' file count {entry.Files} is outside 1..{ModuleFileTree.MaximumFiles}.";
                return false;
            }
            if (entry.Bytes < 0 || entry.Bytes > ModuleFileTree.MaximumBytes)
            {
                error = $"module '{entry.Id}' byte count {entry.Bytes} is outside 0..{ModuleFileTree.MaximumBytes}.";
                return false;
            }
            if (entry.MinHostApi < 1 || entry.MinHostApi > ModuleContract.Version)
            {
                error = $"module '{entry.Id}' minHostApi {entry.MinHostApi} is outside 1..{ModuleContract.Version}.";
                return false;
            }
            if (entry.Dependencies is null)
            {
                error = $"module '{entry.Id}' dependencies are missing.";
                return false;
            }
            if (entry.Dependencies.Count > MaximumDependencies)
            {
                error = $"module '{entry.Id}' dependencies exceed the {MaximumDependencies}-entry bound.";
                return false;
            }

            var parsed = new List<(string Id, string Version, string Digest)>();
            var seenDependencies = new HashSet<string>(StringComparer.Ordinal);
            string? previousDependency = null;
            foreach (var dependency in entry.Dependencies)
            {
                if (!TryParseDependency(dependency, out var dependencyId, out var dependencyVersion, out var dependencyDigest))
                {
                    error = $"module '{entry.Id}' has invalid dependency pin '{dependency}'.";
                    return false;
                }
                if (!seenDependencies.Add(dependency))
                {
                    error = $"module '{entry.Id}' contains duplicate dependency '{dependency}'.";
                    return false;
                }
                if (previousDependency is not null
                    && StringComparer.Ordinal.Compare(previousDependency, dependency) > 0)
                {
                    error = $"module '{entry.Id}' dependencies are not in canonical sorted order "
                        + $"('{dependency}' follows '{previousDependency}').";
                    return false;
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
                    // A pin may name an admitted bundled protected release entry when the
                    // caller supplies the known host release ids; the loader still resolves the
                    // exact version/descriptor and refuses any substitution. Without host context
                    // the pin is unknown and the snapshot is refused.
                    if (hostReleaseIds is null || !hostReleaseIds.Contains(dependency.Id))
                    {
                        error = $"dependency closure: module '{entry.Id}' pins '{dependency.Id}@{dependency.Version}#{dependency.Digest}', "
                            + "which does not match a listed entry or a known host release id.";
                        return false;
                    }
                    continue;
                }
                if (!string.Equals(target.Version, dependency.Version, StringComparison.Ordinal)
                    || !string.Equals(target.DescriptorDigest, dependency.Digest, StringComparison.Ordinal))
                {
                    error = $"dependency closure: module '{entry.Id}' pins '{dependency.Id}@{dependency.Version}#{dependency.Digest}', "
                        + "which does not match the listed entry.";
                    return false;
                }
                foreach (var transitive in target.Dependencies)
                {
                    if (!pins.Contains(transitive))
                    {
                        error = $"dependency closure: module '{entry.Id}' is missing transitive dependency '{transitive}'.";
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

        if (!IsLowerHexDigest(inventory.Digest))
        {
            error = $"inventory digest '{inventory.Digest}' is not 64 lowercase hex characters.";
            return false;
        }
        var expected = ComputeDigest(
            inventory.SchemaVersion,
            inventory.Kind,
            inventory.Channel,
            inventory.Generation,
            inventory.IssuedAt,
            inventory.ExpiresAt,
            inventory.HostContractVersion,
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
            if (!byId.ContainsKey(id) || !parsedDependencies.TryGetValue(id, out var dependencies))
            {
                state[id] = 2;
                return true;
            }
            state[id] = 1;
            foreach (var dependency in dependencies)
            {
                if (!Visit(dependency.Id))
                    return false;
            }
            state[id] = 2;
            return true;
        }
    }

    private static string ComputeDigest(
        int schemaVersion,
        string kind,
        string channel,
        long generation,
        DateTimeOffset issuedAt,
        DateTimeOffset expiresAt,
        int hostContractVersion,
        string rid,
        IReadOnlyList<OfficialAddonInventoryEntry> entries) =>
        Convert.ToHexStringLower(SHA256.HashData(CanonicalBody(
            schemaVersion,
            kind,
            channel,
            generation,
            issuedAt,
            expiresAt,
            hostContractVersion,
            rid,
            entries)));

    private static byte[] CanonicalBody(
        int schemaVersion,
        string kind,
        string channel,
        long generation,
        DateTimeOffset issuedAt,
        DateTimeOffset expiresAt,
        int hostContractVersion,
        string rid,
        IReadOnlyList<OfficialAddonInventoryEntry> entries)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Indented = false,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", schemaVersion);
            writer.WriteString("kind", kind);
            writer.WriteString("channel", channel);
            writer.WriteNumber("generation", generation);
            writer.WriteString("issuedAt", FormatTimestamp(issuedAt));
            writer.WriteString("expiresAt", FormatTimestamp(expiresAt));
            writer.WriteNumber("hostContractVersion", hostContractVersion);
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

    private static void WriteEntry(Utf8JsonWriter writer, OfficialAddonInventoryEntry entry)
    {
        writer.WriteStartObject();
        writer.WriteString("id", entry.Id);
        writer.WriteString("version", entry.Version);
        writer.WriteString("role", entry.Role);
        writer.WriteString("assembly", entry.Assembly);
        writer.WriteString("entry", entry.Entry);
        writer.WriteString("packageDigest", entry.PackageDigest);
        writer.WriteString("descriptorDigest", entry.DescriptorDigest);
        writer.WriteString("treeDigest", entry.TreeDigest);
        writer.WriteNumber("files", entry.Files);
        writer.WriteNumber("bytes", entry.Bytes);
        writer.WritePropertyName("dependencies");
        writer.WriteStartArray();
        foreach (var dependency in entry.Dependencies)
            writer.WriteStringValue(dependency);
        writer.WriteEndArray();
        writer.WriteNumber("minHostApi", entry.MinHostApi);
        writer.WriteEndObject();
    }

    internal static string FormatTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString(TimestampFormat, CultureInfo.InvariantCulture);

    internal static bool IsTimestampValid(DateTimeOffset issuedAt, DateTimeOffset expiresAt)
    {
        var issued = issuedAt.ToUniversalTime();
        var expires = expiresAt.ToUniversalTime();
        return expires > issued;
    }

    internal static bool IsIdentifier(string? value, int maximum)
    {
        if (string.IsNullOrEmpty(value) || value.Length > maximum || value[0] is < 'a' or > 'z')
            return false;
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

    /// <summary>A path-safe RID token for the per-RID official-addons feed directory. Unlike a
    /// general identifier it never contains a slash or dot-only segment.</summary>
    internal static bool IsRid(string? value) =>
        IsIdentifier(value, 64) && value!.IndexOf('/') < 0;

    internal static bool IsChannel(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 32)
            return false;
        if (!char.IsAsciiLetterLower(value[0]) && !char.IsAsciiDigit(value[0]))
            return false;
        for (var index = 1; index < value.Length; index++)
        {
            var character = value[index];
            if (!char.IsAsciiLetterLower(character) && !char.IsAsciiDigit(character) && character != '-')
                return false;
        }
        return true;
    }

    internal static bool IsVersion(string? value)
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
                if (!(character is (>= '0' and <= '9') or (>= 'a' and <= 'z')
                        or (>= 'A' and <= 'Z') or '.' or '-'))
                    return false;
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

    internal static bool IsLowerHexDigest(string? value)
    {
        if (value is not { Length: 64 })
            return false;
        foreach (var character in value)
        {
            if (character is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
                return false;
        }
        return true;
    }

    private static bool HasControl(string? value) =>
        value is not null && value.Any(char.IsControl);

    private static string DependencyPin(string id, string version, string descriptorDigest) =>
        $"{id}@{version}#{descriptorDigest}";

    internal static bool TryParseDependency(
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
        return IsIdentifier(id, 128) && IsVersion(version) && IsLowerHexDigest(digest);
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
                throw new InvalidDataException($"{label} contains duplicate field '{property.Name}'.");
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
        return value.GetString() ?? throw new InvalidDataException($"{label} must not be null.");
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

    private static DateTimeOffset ReadTimestamp(JsonElement value, string label)
    {
        if (value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"{label} must be a timestamp string.");
        var text = value.GetString();
        if (!DateTimeOffset.TryParseExact(
                text,
                TimestampFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var timestamp))
        {
            throw new InvalidDataException($"{label} must use the canonical UTC timestamp format.");
        }
        return timestamp;
    }

    internal static OfficialAddonInventory Empty { get; } = new(
        CurrentSchemaVersion,
        KindValue,
        "stable",
        1,
        DateTimeOffset.UnixEpoch,
        DateTimeOffset.UnixEpoch.AddDays(1),
        ModuleContract.Version,
        "linux-x64",
        [],
        new string('0', 64));
}
