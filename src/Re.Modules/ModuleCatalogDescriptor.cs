using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.GameKit;
using Re.Module.Sdk;

namespace Re.Modules;

/// <summary>The normalized, static declarations of one module. This is the first internal
/// descriptor shape: it describes what a manifest declares without loading an assembly or running
/// module code. It is deliberately not the public SDK contract yet; Stage 1 only proves that the
/// data can be emitted, digested and compared deterministically.</summary>
internal sealed record ModuleDescriptor(
    int SchemaVersion,
    string Id,
    string Version,
    string Kind,
    string Distribution,
    string Execution,
    string Assembly,
    string Entry,
    int MinHostApi,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<string> Settings,
    IReadOnlyList<string> Platforms,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<ModuleRequirement> Requirements,
    IReadOnlyList<ModuleGameContribution> Games,
    IReadOnlyList<string> CommandRoots)
{
    internal const int CurrentSchemaVersion = 1;

    internal static ModuleDescriptor FromManifest(ModuleManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return new ModuleDescriptor(
            CurrentSchemaVersion,
            manifest.Id,
            manifest.Version,
            manifest.IsGame ? ModuleKinds.Game : ModuleKinds.Extension,
            manifest.IsRegistryOnly ? ModuleDistributions.Registry : ModuleDistributions.Bundled,
            ModuleExecution.Normalize(manifest.Execution),
            manifest.Assembly,
            manifest.Entry,
            manifest.MinHostApi,
            Sorted(manifest.Permissions),
            Sorted(manifest.Settings),
            Sorted(manifest.Platforms),
            Sorted(manifest.Capabilities),
            manifest.Requirements()
                .OrderBy(requirement => requirement.Id, StringComparer.Ordinal)
                .ThenBy(requirement => requirement.Range, StringComparer.Ordinal)
                .ThenBy(requirement => requirement.Optional)
                .ToArray(),
            (manifest.Contributes?.Games ?? [])
                .OrderBy(game => game.Id, StringComparer.Ordinal)
                .ThenBy(game => game.Name, StringComparer.Ordinal)
                .ToArray(),
            Sorted(manifest.Contributes?.CommandRoots));
    }

    internal byte[] CanonicalBytes()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            WriteCanonical(writer, this);
        }
        return buffer.WrittenSpan.ToArray();
    }

    internal string Digest => Convert.ToHexStringLower(SHA256.HashData(CanonicalBytes()));

    internal static void WriteCanonical(Utf8JsonWriter writer, ModuleDescriptor descriptor)
    {
        writer.WriteStartObject();
        writer.WriteNumber("schemaVersion", descriptor.SchemaVersion);
        writer.WriteString("id", descriptor.Id);
        writer.WriteString("version", descriptor.Version);
        writer.WriteString("kind", descriptor.Kind);
        writer.WriteString("distribution", descriptor.Distribution);
        writer.WriteString("execution", descriptor.Execution);
        writer.WriteString("assembly", descriptor.Assembly);
        writer.WriteString("entry", descriptor.Entry);
        writer.WriteNumber("minHostApi", descriptor.MinHostApi);
        WriteStrings(writer, "permissions", descriptor.Permissions);
        WriteStrings(writer, "settings", descriptor.Settings);
        WriteStrings(writer, "platforms", descriptor.Platforms);
        WriteStrings(writer, "capabilities", descriptor.Capabilities);
        writer.WritePropertyName("requires");
        writer.WriteStartArray();
        foreach (var requirement in descriptor.Requirements)
        {
            writer.WriteStartObject();
            writer.WriteString("id", requirement.Id);
            writer.WriteString("range", requirement.Range ?? "*");
            writer.WriteBoolean("optional", requirement.Optional);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WritePropertyName("contributes");
        writer.WriteStartObject();
        WriteStrings(writer, "commandRoots", descriptor.CommandRoots);
        writer.WritePropertyName("games");
        writer.WriteStartArray();
        foreach (var game in descriptor.Games)
        {
            writer.WriteStartObject();
            writer.WriteString("id", game.Id);
            writer.WriteString("name", game.Name);
            if (game.StoreIds is null)
            {
                writer.WriteNull("storeIds");
            }
            else
            {
                writer.WritePropertyName("storeIds");
                writer.WriteStartObject();
                foreach (var pair in game.StoreIds.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    writer.WriteString(pair.Key, pair.Value);
                }
                writer.WriteEndObject();
            }
            if (game.Executable is null)
                writer.WriteNull("executable");
            else
                writer.WriteString("executable", game.Executable);
            WriteOptionalStrings(writer, "roots", game.Roots);
            WriteOptionalStrings(writer, "tools", game.Tools);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    internal static bool TryRead(JsonElement root, out ModuleDescriptor? descriptor, out string? error)
    {
        descriptor = null;
        error = null;
        try
        {
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schemaVersion", out var schema)
                || schema.GetInt32() != CurrentSchemaVersion)
            {
                error = "Descriptor schema is unsupported.";
                return false;
            }

            var requires = new List<ModuleRequirement>();
            foreach (var item in root.GetProperty("requires").EnumerateArray())
            {
                requires.Add(new ModuleRequirement(
                    item.GetProperty("id").GetString() ?? string.Empty,
                    item.GetProperty("range").GetString(),
                    item.GetProperty("optional").GetBoolean()));
            }

            var contributes = root.GetProperty("contributes");
            var games = new List<ModuleGameContribution>();
            foreach (var game in contributes.GetProperty("games").EnumerateArray())
            {
                Dictionary<string, string>? storeIds = null;
                var stores = game.GetProperty("storeIds");
                if (stores.ValueKind == JsonValueKind.Object)
                {
                    storeIds = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var property in stores.EnumerateObject())
                        storeIds[property.Name] = property.Value.GetString() ?? string.Empty;
                }
                games.Add(new ModuleGameContribution(
                    game.GetProperty("id").GetString() ?? string.Empty,
                    game.GetProperty("name").GetString() ?? string.Empty,
                    storeIds,
                    OptionalString(game.GetProperty("executable")),
                    OptionalStrings(game.GetProperty("roots")),
                    OptionalStrings(game.GetProperty("tools"))));
            }

            descriptor = new ModuleDescriptor(
                CurrentSchemaVersion,
                root.GetProperty("id").GetString() ?? string.Empty,
                root.GetProperty("version").GetString() ?? string.Empty,
                root.GetProperty("kind").GetString() ?? string.Empty,
                root.GetProperty("distribution").GetString() ?? string.Empty,
                root.GetProperty("execution").GetString() ?? string.Empty,
                root.GetProperty("assembly").GetString() ?? string.Empty,
                root.GetProperty("entry").GetString() ?? string.Empty,
                root.GetProperty("minHostApi").GetInt32(),
                Strings(root.GetProperty("permissions")),
                Strings(root.GetProperty("settings")),
                Strings(root.GetProperty("platforms")),
                Strings(root.GetProperty("capabilities")),
                requires,
                games,
                Strings(contributes.GetProperty("commandRoots")));
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or KeyNotFoundException
            or FormatException)
        {
            error = $"Descriptor could not be read: {exception.Message}";
            return false;
        }

        static string[] Strings(JsonElement value) =>
            value.ValueKind == JsonValueKind.Array
                ? value.EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray()
                : [];

        static string? OptionalString(JsonElement value) =>
            value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        static string[]? OptionalStrings(JsonElement value) =>
            value.ValueKind == JsonValueKind.Array
                ? value.EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray()
                : null;
    }

    private static string[] Sorted(IReadOnlyList<string>? values) =>
        (values ?? []).OrderBy(value => value, StringComparer.Ordinal).ToArray();

    private static void WriteStrings(
        Utf8JsonWriter writer,
        string name,
        IReadOnlyList<string> values)
    {
        writer.WritePropertyName(name);
        writer.WriteStartArray();
        foreach (var value in values)
            writer.WriteStringValue(value);
        writer.WriteEndArray();
    }

    private static void WriteOptionalStrings(
        Utf8JsonWriter writer,
        string name,
        IReadOnlyList<string>? values)
    {
        if (values is null)
        {
            writer.WriteNull(name);
            return;
        }

        WriteStrings(writer, name, values.OrderBy(value => value, StringComparer.Ordinal).ToArray());
    }
}

/// <summary>One regular file in a sealed module tree. Paths are package-relative with forward
/// slashes; symlinks, reparse points and special files never enter the list.</summary>
internal sealed record ModuleFileEntry(string Path, long Bytes, string Sha256);

/// <summary>The file-tree digest for one module directory. It binds every package-relative path,
/// byte count and SHA-256 without executing anything from the tree.</summary>
internal sealed record ModuleFileTree(
    IReadOnlyList<ModuleFileEntry> Files,
    long TotalBytes,
    string Digest)
{
    internal const int MaximumFiles = 4096;
    internal const long MaximumBytes = 256L * 1024 * 1024;

    internal static ModuleFileTree Inspect(string directory, out string? error)
    {
        error = null;
        var root = Path.GetFullPath(directory);
        var files = new List<ModuleFileEntry>();
        long total = 0;
        try
        {
            Walk(root, string.Empty, files, ref total);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or InvalidDataException)
        {
            error = exception.Message;
            return new ModuleFileTree([], total, string.Empty);
        }

        files.Sort((left, right) => StringComparer.Ordinal.Compare(left.Path, right.Path));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var newline = new byte[] { (byte)'\n' };
        foreach (var file in files)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(
                $"{file.Path}\t{file.Bytes.ToString(CultureInfo.InvariantCulture)}\t{file.Sha256}"));
            hash.AppendData(newline);
        }
        return new ModuleFileTree(files, total, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private static void Walk(
        string root,
        string relative,
        List<ModuleFileEntry> files,
        ref long total)
    {
        var directory = relative.Length == 0 ? root : Path.Combine(root, relative);
        var entries = Directory.EnumerateFileSystemEntries(directory)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        foreach (var entry in entries)
        {
            var name = Path.GetFileName(entry);
            if (string.IsNullOrEmpty(name)
                || name.IndexOfAny(['\0', '\r', '\n', '\t']) >= 0
                || name is "." or "..")
            {
                throw new InvalidDataException(
                    $"Module tree contains an invalid path component '{name}'.");
            }

            var child = relative.Length == 0 ? name : relative + "/" + name;
            if (child.Length > 260 || child.Contains(':'))
                throw new InvalidDataException($"Module tree contains an unsafe path '{child}'.");

            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    $"Module tree entry '{child}' is a symbolic link, junction or reparse point.");
            }

            if ((attributes & FileAttributes.Directory) != 0)
            {
                Walk(root, child, files, ref total);
                continue;
            }

            if (files.Count >= MaximumFiles)
                throw new InvalidDataException(
                    $"Module tree has more than {MaximumFiles} regular files.");

            var info = new FileInfo(entry);
            if (info.Length < 0 || total > MaximumBytes - info.Length)
                throw new InvalidDataException(
                    $"Module tree exceeds the {MaximumBytes}-byte total file budget.");
            total += info.Length;
            var sha = AtomicFile.Sha256File(entry);
            files.Add(new ModuleFileEntry(child, info.Length, sha));
        }
    }
}
