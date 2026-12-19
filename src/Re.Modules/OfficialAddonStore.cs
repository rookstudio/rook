using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Re.GameKit;

namespace Re.Modules;

/// <summary>The host-owned active pointer for one installed official add-on. It records the
/// content-addressed tree digest and audit metadata; the loader treats it only as discovery and
/// re-verifies the exact inventory entry, package signature, enrollment publisher and store path
/// before loading anything.</summary>
internal sealed record OfficialAddonInstallRecord(
    string Id,
    string Version,
    string TreeDigest,
    string DescriptorDigest,
    string PackageDigest,
    int Files,
    long Bytes,
    long InventoryGeneration,
    string Signer,
    DateTimeOffset InstalledAt)
{
    internal const int CurrentSchemaVersion = 1;
    internal const string KindValue = "rook.official-addon-install";
}

/// <summary>The host-owned content-addressed official add-on store below the writable user module
/// root: <c>.official/store/&lt;treeDigest&gt;/&lt;id&gt;</c> holds immutable verified bytes;
/// <c>.official/active/&lt;id&gt;.json</c> names the active tree; <c>.official/backups/&lt;id&gt;</c>
/// keeps prior active records for approved rollback. A plain <c>&lt;root&gt;/&lt;id&gt;</c> copy is
/// never accepted for an official add-on id.</summary>
internal static class OfficialAddonStore
{
    internal const string DirectoryName = ".official";
    internal const string StoreDirectoryName = "store";
    internal const string ActiveDirectoryName = "active";
    internal const string BackupsDirectoryName = "backups";
    internal const long MaximumRecordBytes = 64 * 1024;

    private static readonly string[] RecordFields =
    [
        "schemaVersion",
        "kind",
        "id",
        "version",
        "treeDigest",
        "descriptorDigest",
        "packageDigest",
        "files",
        "bytes",
        "inventoryGeneration",
        "signer",
        "installedAt",
    ];

    internal static string Root(string userRoot) =>
        Path.Combine(Path.GetFullPath(userRoot), DirectoryName);

    internal static string StoreRoot(string userRoot) =>
        Path.Combine(Root(userRoot), StoreDirectoryName);

    internal static string ActiveRoot(string userRoot) =>
        Path.Combine(Root(userRoot), ActiveDirectoryName);

    internal static string BackupsRoot(string userRoot) =>
        Path.Combine(Root(userRoot), BackupsDirectoryName);

    internal static string ActivePath(string userRoot, string id) =>
        Path.Combine(ActiveRoot(userRoot), id + ".json");

    internal static string TreePath(string userRoot, string treeDigest, string id) =>
        Path.Combine(StoreRoot(userRoot), treeDigest, id);

    internal static string BackupDirectory(string userRoot, string id) =>
        Path.Combine(BackupsRoot(userRoot), id);

    internal static byte[] WriteRecordBytes(OfficialAddonInstallRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Indented = false,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", OfficialAddonInstallRecord.CurrentSchemaVersion);
            writer.WriteString("kind", OfficialAddonInstallRecord.KindValue);
            writer.WriteString("id", record.Id);
            writer.WriteString("version", record.Version);
            writer.WriteString("treeDigest", record.TreeDigest);
            writer.WriteString("descriptorDigest", record.DescriptorDigest);
            writer.WriteString("packageDigest", record.PackageDigest);
            writer.WriteNumber("files", record.Files);
            writer.WriteNumber("bytes", record.Bytes);
            writer.WriteNumber("inventoryGeneration", record.InventoryGeneration);
            writer.WriteString("signer", record.Signer);
            writer.WriteString("installedAt", OfficialAddonInventory.FormatTimestamp(record.InstalledAt));
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    internal static bool TryReadRecord(
        string path,
        out OfficialAddonInstallRecord? record,
        out string? error)
    {
        record = null;
        error = null;
        try
        {
            if (!File.Exists(path))
            {
                error = $"Official add-on active record '{path}' does not exist.";
                return false;
            }
            var info = new FileInfo(path);
            if (info.Length < 0 || info.Length > MaximumRecordBytes)
            {
                error = $"Official add-on active record '{path}' exceeds the {MaximumRecordBytes}-byte bound.";
                return false;
            }
            var text = RegularFile.ReadAllText(path, (int)MaximumRecordBytes);
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 4,
            });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = $"Official add-on active record '{path}' root must be an object.";
                return false;
            }
            var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
            {
                if (!fields.TryAdd(property.Name, property.Value))
                {
                    error = $"Official add-on active record '{path}' contains duplicate field '{property.Name}'.";
                    return false;
                }
            }
            foreach (var name in RecordFields)
            {
                if (!fields.ContainsKey(name))
                {
                    error = $"Official add-on active record '{path}' is missing field '{name}'.";
                    return false;
                }
            }
            foreach (var name in fields.Keys)
            {
                if (!RecordFields.Contains(name, StringComparer.Ordinal))
                {
                    error = $"Official add-on active record '{path}' contains unknown field '{name}'.";
                    return false;
                }
            }
            var schema = ReadInt32(fields["schemaVersion"], path, "schemaVersion");
            var kind = ReadString(fields["kind"], path, "kind");
            if (schema != OfficialAddonInstallRecord.CurrentSchemaVersion
                || !string.Equals(kind, OfficialAddonInstallRecord.KindValue, StringComparison.Ordinal))
            {
                error = $"Official add-on active record '{path}' has an unsupported schema or kind.";
                return false;
            }
            var id = ReadString(fields["id"], path, "id");
            var version = ReadString(fields["version"], path, "version");
            var treeDigest = ReadString(fields["treeDigest"], path, "treeDigest");
            var descriptorDigest = ReadString(fields["descriptorDigest"], path, "descriptorDigest");
            var packageDigest = ReadString(fields["packageDigest"], path, "packageDigest");
            var files = ReadInt32(fields["files"], path, "files");
            var bytes = ReadInt64(fields["bytes"], path, "bytes");
            var generation = ReadInt64(fields["inventoryGeneration"], path, "inventoryGeneration");
            var signer = ReadString(fields["signer"], path, "signer");
            var installedText = ReadString(fields["installedAt"], path, "installedAt");
            if (!OfficialAddonInventory.IsIdentifier(id, 128)
                || !OfficialAddonInventory.IsVersion(version)
                || !OfficialAddonInventory.IsLowerHexDigest(treeDigest)
                || !OfficialAddonInventory.IsLowerHexDigest(descriptorDigest)
                || !OfficialAddonInventory.IsLowerHexDigest(packageDigest)
                || !OfficialAddonInventory.IsLowerHexDigest(signer)
                || generation < 1
                || files < 1 || files > ModuleFileTree.MaximumFiles
                || bytes < 0 || bytes > ModuleFileTree.MaximumBytes
                || !DateTimeOffset.TryParseExact(
                    installedText,
                    OfficialAddonInventory.TimestampFormat,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var installedAt))
            {
                error = $"Official add-on active record '{path}' has invalid field values.";
                return false;
            }
            record = new OfficialAddonInstallRecord(
                id,
                version,
                treeDigest,
                descriptorDigest,
                packageDigest,
                files,
                bytes,
                generation,
                signer,
                installedAt);
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or InvalidDataException
            or ArgumentException
            or NotSupportedException)
        {
            error = $"Official add-on active record '{path}' could not be read: {exception.Message}";
            return false;
        }
    }

    internal static bool TryReadActive(
        string userRoot,
        string id,
        out OfficialAddonInstallRecord? record,
        out string? error)
    {
        record = null;
        error = null;
        if (!OfficialAddonInventory.IsIdentifier(id, 128))
        {
            error = $"'{id}' is not a safe official add-on id.";
            return false;
        }
        var path = ActivePath(userRoot, id);
        if (!File.Exists(path))
            return true;
        if (!TryReadRecord(path, out var parsed, out var readError) || parsed is null)
        {
            error = readError;
            return false;
        }
        if (!string.Equals(parsed.Id, id, StringComparison.Ordinal))
        {
            error = $"Official add-on active record '{path}' declares id '{parsed.Id}', not '{id}'.";
            return false;
        }
        record = parsed;
        return true;
    }

    internal static IReadOnlyList<(OfficialAddonInstallRecord Record, string Directory)> ActiveDirectories(
        string userRoot,
        out IReadOnlyList<string> errors)
    {
        var records = new List<(OfficialAddonInstallRecord, string)>();
        var failures = new List<string>();
        var activeRoot = ActiveRoot(userRoot);
        if (!Directory.Exists(activeRoot))
        {
            errors = failures;
            return records;
        }
        try
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var path in Directory.EnumerateFiles(activeRoot, "*.json").Order(StringComparer.Ordinal))
            {
                var stem = Path.GetFileNameWithoutExtension(path);
                if (!TryReadRecord(path, out var record, out var error) || record is null)
                {
                    failures.Add(error ?? $"Official add-on active record '{path}' is invalid.");
                    continue;
                }
                if (!string.Equals(stem, record.Id, StringComparison.Ordinal))
                {
                    failures.Add(
                        $"Official add-on active record '{path}' does not match its file name '{stem}'.");
                    continue;
                }
                if (!seen.Add(record.Id))
                {
                    failures.Add($"Official add-on '{record.Id}' has more than one active record.");
                    continue;
                }
                records.Add((
                    record,
                    TreePath(userRoot, record.TreeDigest, record.Id)));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            failures.Add($"Official add-on active store could not be enumerated: {exception.Message}");
        }
        records.Sort((left, right) => StringComparer.Ordinal.Compare(left.Item1.Id, right.Item1.Id));
        errors = failures;
        return records;
    }

    private static string ReadString(JsonElement value, string path, string field)
    {
        if (value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException(
                $"Official add-on active record '{path}' field '{field}' must be a string.");
        return value.GetString()
            ?? throw new InvalidDataException(
                $"Official add-on active record '{path}' field '{field}' must not be null.");
    }

    private static int ReadInt32(JsonElement value, string path, string field)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var result))
            throw new InvalidDataException(
                $"Official add-on active record '{path}' field '{field}' must be an integer.");
        return result;
    }

    private static long ReadInt64(JsonElement value, string path, string field)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var result))
            throw new InvalidDataException(
                $"Official add-on active record '{path}' field '{field}' must be an integer.");
        return result;
    }
}
