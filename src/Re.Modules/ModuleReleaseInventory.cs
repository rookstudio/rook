using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using Re.GameKit;
using Re.Module.Sdk;

namespace Re.Modules;

/// <summary>One protected-inventory entry. A release-member claim is an exact match against this
/// entry, never a manifest flag, directory name or publisher signature. The file-tree digest
/// covers every regular package file; the descriptor digest covers the normalized declarations.
/// </summary>
internal sealed record ModuleReleaseInventoryEntry(
    string Id,
    string Version,
    string Role,
    string Assembly,
    string Entry,
    string DescriptorDigest,
    string TreeDigest,
    int Files,
    long Bytes)
{
    internal const string ReleaseMemberRole = "release-member";
    internal const string AssetRole = "asset";
}

/// <summary>The generated release inventory for one artifact. Stage 1 embeds it in the packaged
/// release tree and compares exact descriptors and file trees; the signing/update-role binding is
/// carried by the release checksum pipeline. It is never derived from a runtime scan of what
/// happens to be installed.</summary>
internal sealed record ModuleReleaseInventory(
    int SchemaVersion,
    string ReleaseId,
    string Rid,
    IReadOnlyList<ModuleReleaseInventoryEntry> Entries,
    string Digest)
{
    internal const int CurrentSchemaVersion = 1;
    internal const string FileName = "release-inventory.json";

    internal static ModuleReleaseInventory Generate(
        string modulesRoot,
        string releaseId,
        string rid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modulesRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(releaseId);
        ArgumentException.ThrowIfNullOrWhiteSpace(rid);
        var root = Path.GetFullPath(modulesRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Module root '{root}' does not exist.");

        var entries = new List<ModuleReleaseInventoryEntry>();
        foreach (var directory in Directory
                     .EnumerateDirectories(root)
                     .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal))
        {
            if (!File.Exists(Path.Combine(directory, ModuleManifest.FileName)))
                continue;
            var inspection = ModulePackageInspector.InspectDirectory(directory, verifyTrust: false);
            if (!inspection.Valid || inspection.Descriptor is null || inspection.Tree is null)
            {
                throw new InvalidDataException(
                    $"Module '{Path.GetFileName(directory)}' cannot enter the release inventory: "
                    + inspection.Error);
            }

            entries.Add(new ModuleReleaseInventoryEntry(
                inspection.Descriptor.Id,
                inspection.Descriptor.Version,
                ModuleReleaseInventoryEntry.ReleaseMemberRole,
                inspection.Descriptor.Assembly,
                inspection.Descriptor.Entry,
                inspection.DescriptorDigest,
                inspection.Tree.Digest,
                inspection.Tree.Files.Count,
                inspection.Tree.TotalBytes));
        }

        if (entries.Count == 0)
            throw new InvalidDataException($"Module root '{root}' contains no release modules.");
        var duplicate = entries
            .GroupBy(entry => entry.Id, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
            throw new InvalidDataException(
                $"Module root '{root}' contains duplicate release id '{duplicate.Key}'.");

        entries.Sort((left, right) => StringComparer.Ordinal.Compare(left.Id, right.Id));
        var body = CanonicalBody(CurrentSchemaVersion, releaseId, rid, entries);
        return new ModuleReleaseInventory(
            CurrentSchemaVersion,
            releaseId,
            rid,
            entries,
            Convert.ToHexStringLower(SHA256.HashData(body)));
    }

    internal byte[] WriteBytes()
    {
        var body = CanonicalBody(SchemaVersion, ReleaseId, Rid, Entries);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SchemaVersion);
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
        inventory = new ModuleReleaseInventory(CurrentSchemaVersion, string.Empty, string.Empty, [], string.Empty);
        error = null;
        try
        {
            if (!File.Exists(path))
            {
                error = $"Release inventory '{path}' does not exist.";
                return false;
            }

            using var document = JsonDocument.Parse(RegularFile.ReadAllText(path));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schemaVersion", out var schema)
                || schema.GetInt32() != CurrentSchemaVersion
                || !root.TryGetProperty("releaseId", out var releaseIdElement)
                || !root.TryGetProperty("rid", out var ridElement)
                || !root.TryGetProperty("entries", out var entriesElement)
                || entriesElement.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("digest", out var digestElement))
            {
                error = $"Release inventory '{path}' has an unsupported shape or schema.";
                return false;
            }

            var releaseId = releaseIdElement.GetString() ?? string.Empty;
            var rid = ridElement.GetString() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(releaseId) || string.IsNullOrWhiteSpace(rid))
            {
                error = $"Release inventory '{path}' has an empty release id or RID.";
                return false;
            }

            var entries = new List<ModuleReleaseInventoryEntry>();
            foreach (var element in entriesElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object
                    || !element.TryGetProperty("id", out var id)
                    || !element.TryGetProperty("version", out var version)
                    || !element.TryGetProperty("role", out var role)
                    || !element.TryGetProperty("assembly", out var assembly)
                    || !element.TryGetProperty("entry", out var entry)
                    || !element.TryGetProperty("descriptorDigest", out var descriptorDigest)
                    || !element.TryGetProperty("treeDigest", out var treeDigest)
                    || !element.TryGetProperty("files", out var files)
                    || !element.TryGetProperty("bytes", out var bytes))
                {
                    error = $"Release inventory '{path}' contains a malformed entry.";
                    return false;
                }

                entries.Add(new ModuleReleaseInventoryEntry(
                    RequiredString(id),
                    RequiredString(version),
                    RequiredString(role),
                    RequiredString(assembly),
                    RequiredString(entry),
                    RequiredString(descriptorDigest),
                    RequiredString(treeDigest),
                    files.GetInt32(),
                    bytes.GetInt64()));
            }

            entries.Sort((left, right) => StringComparer.Ordinal.Compare(left.Id, right.Id));
            if (entries.Select(entry => entry.Id).Distinct(StringComparer.Ordinal).Count() != entries.Count)
            {
                error = $"Release inventory '{path}' contains duplicate module ids.";
                return false;
            }

            var body = CanonicalBody(CurrentSchemaVersion, releaseId, rid, entries);
            var expected = Convert.ToHexStringLower(SHA256.HashData(body));
            var actual = digestElement.GetString() ?? string.Empty;
            if (!string.Equals(expected, actual, StringComparison.Ordinal))
            {
                error = $"Release inventory '{path}' digest does not match its contents.";
                return false;
            }

            inventory = new ModuleReleaseInventory(CurrentSchemaVersion, releaseId, rid, entries, actual);
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or InvalidOperationException
            or FormatException)
        {
            error = $"Release inventory '{path}' could not be read: {exception.Message}";
            return false;
        }
    }

    private static string RequiredString(JsonElement value) =>
        value.GetString()
        ?? throw new InvalidDataException($"Release inventory value '{value}' is null.");

    /// <summary>Returns whether <paramref name="directory"/> is exactly the protected
    /// release-member entry for this artifact. A mismatch is reported, never repaired by checking
    /// the manifest's distribution field.</summary>
    internal ModuleReleaseInventoryMatch CheckDirectory(string directory)
    {
        if (!ModuleManifestReader.TryRead(directory, out var manifest, out var manifestError))
            return new ModuleReleaseInventoryMatch(ReleaseInventoryStatus.Mismatch, null, manifestError);
        var entry = Entries.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, manifest.Id, StringComparison.Ordinal));
        if (entry is null)
            return new ModuleReleaseInventoryMatch(ReleaseInventoryStatus.NotListed, null, null);
        if (!string.Equals(entry.Role, ModuleReleaseInventoryEntry.ReleaseMemberRole, StringComparison.Ordinal))
            return new ModuleReleaseInventoryMatch(ReleaseInventoryStatus.NotListed, entry, null);

        var inspection = ModulePackageInspector.InspectDirectory(directory, verifyTrust: false);
        if (!inspection.Valid || inspection.Descriptor is null || inspection.Tree is null)
        {
            return new ModuleReleaseInventoryMatch(
                ReleaseInventoryStatus.Mismatch,
                entry,
                inspection.Error ?? "package inspection failed");
        }

        if (!string.Equals(inspection.Descriptor.Id, entry.Id, StringComparison.Ordinal)
            || !string.Equals(inspection.Descriptor.Version, entry.Version, StringComparison.Ordinal)
            || !string.Equals(inspection.Descriptor.Assembly, entry.Assembly, StringComparison.Ordinal)
            || !string.Equals(inspection.Descriptor.Entry, entry.Entry, StringComparison.Ordinal)
            || !string.Equals(inspection.DescriptorDigest, entry.DescriptorDigest, StringComparison.Ordinal)
            || !string.Equals(inspection.Tree.Digest, entry.TreeDigest, StringComparison.Ordinal)
            || inspection.Tree.Files.Count != entry.Files
            || inspection.Tree.TotalBytes != entry.Bytes)
        {
            return new ModuleReleaseInventoryMatch(
                ReleaseInventoryStatus.Mismatch,
                entry,
                $"Module '{entry.Id}' does not exactly match release {ReleaseId} ({Rid}).");
        }

        return new ModuleReleaseInventoryMatch(ReleaseInventoryStatus.ReleaseMember, entry, null);
    }

    private static byte[] CanonicalBody(
        int schemaVersion,
        string releaseId,
        string rid,
        IEnumerable<ModuleReleaseInventoryEntry> entries)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", schemaVersion);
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
        writer.WriteString("assembly", entry.Assembly);
        writer.WriteString("entry", entry.Entry);
        writer.WriteString("descriptorDigest", entry.DescriptorDigest);
        writer.WriteString("treeDigest", entry.TreeDigest);
        writer.WriteNumber("files", entry.Files);
        writer.WriteNumber("bytes", entry.Bytes);
        writer.WriteEndObject();
    }
}

internal enum ReleaseInventoryStatus
{
    ReleaseMember,
    NotListed,
    Mismatch,
}

internal sealed record ModuleReleaseInventoryMatch(
    ReleaseInventoryStatus Status,
    ModuleReleaseInventoryEntry? Entry,
    string? Error)
{
    internal bool IsReleaseMember => Status == ReleaseInventoryStatus.ReleaseMember;
}
