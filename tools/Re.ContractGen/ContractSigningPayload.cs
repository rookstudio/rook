using System.Text;
using System.Text.Json;
using Re.Modules;

namespace Re.ContractGen;

/// <summary>Builds the exact domain-separated signature-version-6 payload for a module manifest
/// and package file list using the shared canonical descriptor emitter. Publisher scripts call
/// this command so the shell signer and the launcher verifier never maintain two canonical JSON
/// builders.</summary>
internal static class ContractSigningPayload
{
    private static readonly string[] FileFields = ["path", "sha256", "bytes"];
    private static readonly string[] ManifestFields =
    [
        "schemaVersion",
        "id",
        "version",
        "kind",
        "distribution",
        "assembly",
        "entry",
        "execution",
        "contractVersion",
        "minHostApi",
        "packageFormat",
        "permissions",
        "requires",
        "after",
        "afterOptional",
        "settings",
        "capabilities",
        "platforms",
        "contributes",
        "sha256",
        "signature",
        "signatureAlgorithm",
        "signatureVersion",
        "files",
    ];

    internal static int Run(
        IReadOnlyList<string> arguments,
        TextWriter output,
        TextWriter error)
    {
        string? manifestPath = null;
        string? filesPath = null;
        string? outputPath = null;
        string publisher = string.Empty;
        var signatureVersion = ModuleDescriptorCanonical.CurrentSignatureVersion;
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            switch (argument)
            {
                case "--output":
                    if (index + 1 >= arguments.Count)
                    {
                        error.WriteLine("error: --output requires a path");
                        return 2;
                    }
                    outputPath = arguments[++index];
                    break;
                case "--publisher":
                    if (index + 1 >= arguments.Count)
                    {
                        error.WriteLine("error: --publisher requires a value");
                        return 2;
                    }
                    publisher = arguments[++index];
                    break;
                case "--signature-version":
                    if (index + 1 >= arguments.Count
                        || !int.TryParse(arguments[++index], out signatureVersion))
                    {
                        error.WriteLine("error: --signature-version requires an integer");
                        return 2;
                    }
                    break;
                default:
                    if (argument.StartsWith("--", StringComparison.Ordinal))
                    {
                        error.WriteLine($"error: unknown option '{argument}'");
                        return 2;
                    }
                    if (manifestPath is null)
                        manifestPath = argument;
                    else if (filesPath is null)
                        filesPath = argument;
                    else
                    {
                        error.WriteLine("error: too many positional arguments");
                        return 2;
                    }
                    break;
            }
        }

        if (manifestPath is null || filesPath is null)
        {
            error.WriteLine("error: signing-payload requires <manifest.json> <files.json>");
            return 2;
        }
        if (signatureVersion != ModuleDescriptorCanonical.CurrentSignatureVersion)
        {
            error.WriteLine(
                $"error: signing-payload supports signature version "
                + $"{ModuleDescriptorCanonical.CurrentSignatureVersion} only");
            return 1;
        }

        try
        {
            var document = Build(manifestPath, filesPath, publisher);
            var bytes = ModuleDescriptorCanonical.EmitSignedBytes(document);
            if (outputPath is not null)
            {
                try
                {
                    File.WriteAllBytes(outputPath, bytes);
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException
                    or ArgumentException)
                {
                    error.WriteLine($"error: cannot write '{outputPath}': {exception.Message}");
                    return 1;
                }
            }
            else
            {
                output.Write(Encoding.UTF8.GetString(bytes));
            }
            return 0;
        }
        catch (ContractSchemaException exception)
        {
            error.WriteLine($"error: {exception.Message}");
            return 1;
        }
    }

    internal static ModuleDescriptorDocument Build(
        string manifestPath,
        string? filesPath,
        string publisher)
    {
        using var manifestDocument = Load(manifestPath, "manifest");
        using var filesDocument = filesPath is null ? null : Load(filesPath, "files");
        var manifest = manifestDocument.RootElement;
        if (manifest.ValueKind != JsonValueKind.Object)
            throw new ContractSchemaException("manifest: expected an object");
        _ = ReadObject(manifest, "manifest", ManifestFields);

        JsonElement filesElement;
        if (filesDocument is not null)
        {
            filesElement = filesDocument.RootElement;
            if (filesElement.ValueKind == JsonValueKind.Object
                && filesElement.TryGetProperty("files", out var nested))
            {
                filesElement = nested;
            }
        }
        else
        {
            if (!manifest.TryGetProperty("files", out var manifestFiles)
                || manifestFiles.ValueKind == JsonValueKind.Null)
            {
                throw new ContractSchemaException(
                    "files: pass a files document or declare manifest.files");
            }
            filesElement = manifestFiles;
        }
        if (filesElement.ValueKind != JsonValueKind.Array)
            throw new ContractSchemaException("files: expected an array");

        var files = new List<ModuleDescriptorFile>();
        var fileIndex = 0;
        foreach (var item in filesElement.EnumerateArray())
        {
            var path = "files[" + fileIndex + "]";
            var properties = ReadObject(item, path, FileFields);
            var relative = StringValue(Required(properties, path, "path"), path + ".path", 512);
            var sha = StringValue(Required(properties, path, "sha256"), path + ".sha256", 64);
            var bytes = LongValue(Required(properties, path, "bytes"), path + ".bytes", 0, long.MaxValue);
            files.Add(new ModuleDescriptorFile(relative, bytes, sha));
            fileIndex++;
        }

        var schemaVersion = OptionalInt(manifest, "schemaVersion", 0, 5, 5);
        var id = StringValue(RequireProperty(manifest, "id"), "manifest.id", 64);
        var version = OptionalString(manifest, "version", 64) ?? "1.0.0";
        var assembly = StringValue(RequireProperty(manifest, "assembly"), "manifest.assembly", 260);
        var entry = StringValue(RequireProperty(manifest, "entry"), "manifest.entry", 260);
        var minHostApi = OptionalInt(manifest, "minHostApi", 1, 1, 10_000);
        var packageFormat = OptionalInt(
            manifest,
            "packageFormat",
            ModuleDescriptorCanonical.CurrentPackageFormat,
            1,
            ModuleDescriptorCanonical.MaxFiles);
        var permissions = OptionalStringArray(manifest, "permissions", 256, 128);
        var kind = OptionalString(manifest, "kind", 32);
        var distribution = OptionalString(manifest, "distribution", 32);
        var execution = OptionalString(manifest, "execution", 32);
        var contractVersion = OptionalNullableInt(manifest, "contractVersion", 0, 10_000);
        var after = OptionalStringArray(manifest, "after", 64, 96);
        var declaredAfterOptional = OptionalStringArray(manifest, "afterOptional", 64, 96);
        var afterOptional = schemaVersion >= 2 ? declaredAfterOptional : [];
        var settings = OptionalStringArray(manifest, "settings", 256, 128);
        var capabilities = OptionalStringArray(manifest, "capabilities", 32, 96);
        var platforms = OptionalStringArray(manifest, "platforms", 6, 16);
        var requires = ParseRequires(manifest);
        var combined = ModuleDescriptorCanonical.NormalizeRequirements(
            requires,
            after,
            afterOptional,
            schemaVersion);
        var (games, commandRoots) = ParseContributes(manifest);
        var entrySha = OptionalString(manifest, "sha256", 64);
        if (string.IsNullOrWhiteSpace(entrySha))
        {
            var entryFile = files.FirstOrDefault(file =>
                string.Equals(file.Path, assembly, StringComparison.Ordinal));
            if (entryFile is null)
            {
                throw new ContractSchemaException(
                    $"files: entry assembly '{assembly}' is not in the file list");
            }
            entrySha = entryFile.Sha256;
        }
        var declarations = new ModuleDescriptorDeclarations(
            schemaVersion,
            kind,
            distribution,
            assembly,
            entry,
            execution,
            contractVersion,
            after,
            afterOptional,
            settings,
            capabilities,
            platforms,
            combined,
            games,
            commandRoots);
        var document = new ModuleDescriptorDocument(
            publisher,
            id,
            version,
            entrySha,
            minHostApi,
            ModuleDescriptorCanonical.CurrentSignatureVersion,
            packageFormat,
            permissions,
            declarations,
            [new ModuleDescriptorTarget("managed", assembly)],
            [],
            [],
            [],
            ModuleDescriptorCanonical.DefaultLimits,
            files);
        var error = ModuleDescriptorCanonical.Validate(document);
        if (error is not null)
            throw new ContractSchemaException("descriptor: " + error);
        return document;
    }

    private static IReadOnlyList<ModuleDescriptorRequirement> ParseRequires(JsonElement manifest)
    {
        if (!manifest.TryGetProperty("requires", out var element) || element.ValueKind == JsonValueKind.Null)
            return [];
        if (element.ValueKind != JsonValueKind.Array)
            throw new ContractSchemaException("manifest.requires: expected an array");
        var list = new List<ModuleDescriptorRequirement>();
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            var path = $"manifest.requires[{index}]";
            var properties = ReadObject(item, path, ["id", "range", "optional"]);
            var id = StringValue(Required(properties, path, "id"), path + ".id", 96);
            var range = OptionalStringIn(properties, path, "range", 128);
            var optional = OptionalBool(properties, path, "optional", defaultValue: false);
            list.Add(new ModuleDescriptorRequirement(id, range, optional));
            index++;
        }
        return list;
    }

    private static (IReadOnlyList<ModuleDescriptorGame> Games, IReadOnlyList<string> CommandRoots)
        ParseContributes(JsonElement manifest)
    {
        if (!manifest.TryGetProperty("contributes", out var contributes)
            || contributes.ValueKind == JsonValueKind.Null)
        {
            return ([], []);
        }
        var root = ReadObject(contributes, "manifest.contributes", ["games", "commandRoots"]);
        var roots = OptionalStringArrayIn(root, "manifest.contributes", "commandRoots", 32, 64);
        if (!root.TryGetValue("games", out var gamesElement)
            || gamesElement.ValueKind == JsonValueKind.Null)
        {
            return ([], roots);
        }
        if (gamesElement.ValueKind != JsonValueKind.Array)
            throw new ContractSchemaException("manifest.contributes.games: expected an array");
        var games = new List<ModuleDescriptorGame>();
        var index = 0;
        foreach (var item in gamesElement.EnumerateArray())
        {
            var path = $"manifest.contributes.games[{index}]";
            var properties = ReadObject(
                item,
                path,
                ["id", "name", "storeIds", "executable", "roots", "tools"]);
            var id = StringValue(Required(properties, path, "id"), path + ".id", 96);
            var name = StringValue(Required(properties, path, "name"), path + ".name", 120);
            Dictionary<string, string>? storeIds = null;
            if (properties.TryGetValue("storeIds", out var stores)
                && stores.ValueKind != JsonValueKind.Null)
            {
                if (stores.ValueKind != JsonValueKind.Object)
                    throw new ContractSchemaException(path + ".storeIds: expected an object");
                storeIds = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var store in stores.EnumerateObject())
                {
                    if (storeIds.Count >= 16)
                        throw new ContractSchemaException(path + ".storeIds: more than 16 entries");
                    var value = StringValue(
                        store.Value,
                        path + ".storeIds." + store.Name,
                        128);
                    if (!storeIds.TryAdd(store.Name, value))
                    {
                        throw new ContractSchemaException(
                            path + ".storeIds: duplicate key '" + store.Name + "'");
                    }
                }
            }
            var executable = OptionalStringIn(properties, path, "executable", 512);
            var gameRoots = OptionalNullableStringArrayIn(properties, path, "roots", 32, 512);
            var tools = OptionalNullableStringArrayIn(properties, path, "tools", 32, 512);
            games.Add(new ModuleDescriptorGame(id, name, storeIds, executable, gameRoots, tools));
            index++;
        }
        return (games, roots);
    }

    private static JsonDocument Load(string path, string label)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ContractSchemaException($"{label}: path must not be empty");
        try
        {
            return JsonDocument.Parse(
                File.ReadAllBytes(path),
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = 64,
                });
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException)
        {
            throw new ContractSchemaException($"{label}: cannot read '{path}': {exception.Message}");
        }
    }

    private static Dictionary<string, JsonElement> ReadObject(
        JsonElement element,
        string path,
        params string[] allowedFields)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new ContractSchemaException($"{path}: expected an object");
        var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (Array.IndexOf(allowedFields, property.Name) < 0)
                throw new ContractSchemaException($"{path}: unknown field '{property.Name}'");
            if (!properties.TryAdd(property.Name, property.Value))
                throw new ContractSchemaException($"{path}: duplicate key '{property.Name}'");
        }
        return properties;
    }

    private static JsonElement RequireProperty(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(name, out var value))
            throw new ContractSchemaException($"manifest: missing required field '{name}'");
        return value;
    }

    private static JsonElement Required(
        Dictionary<string, JsonElement> properties,
        string path,
        string name)
    {
        if (!properties.TryGetValue(name, out var value))
            throw new ContractSchemaException($"{path}: missing required field '{name}'");
        return value;
    }

    private static string StringValue(JsonElement element, string path, int maxLength)
    {
        if (element.ValueKind != JsonValueKind.String)
            throw new ContractSchemaException($"{path}: expected a string");
        var value = element.GetString();
        if (value is null)
            throw new ContractSchemaException($"{path}: expected a string");
        if (value.Length > maxLength)
            throw new ContractSchemaException($"{path}: string exceeds {maxLength} characters");
        return value;
    }

    private static string? OptionalString(JsonElement element, string name, int maxLength)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        return StringValue(value, "manifest." + name, maxLength);
    }

    private static string? OptionalStringIn(
        Dictionary<string, JsonElement> properties,
        string path,
        string name,
        int maxLength)
    {
        if (!properties.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        return StringValue(value, path + "." + name, maxLength);
    }

    private static IReadOnlyList<string> OptionalStringArray(
        JsonElement element,
        string name,
        int maximumCount,
        int maximumLength)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return [];
        return StringArray(value, "manifest." + name, maximumCount, maximumLength);
    }

    private static IReadOnlyList<string> OptionalStringArrayIn(
        Dictionary<string, JsonElement> properties,
        string path,
        string name,
        int maximumCount,
        int maximumLength)
    {
        if (!properties.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return [];
        return StringArray(value, path + "." + name, maximumCount, maximumLength);
    }

    private static IReadOnlyList<string>? OptionalNullableStringArrayIn(
        Dictionary<string, JsonElement> properties,
        string path,
        string name,
        int maximumCount,
        int maximumLength)
    {
        if (!properties.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        return StringArray(value, path + "." + name, maximumCount, maximumLength);
    }

    private static IReadOnlyList<string> StringArray(
        JsonElement element,
        string path,
        int maximumCount,
        int maximumLength)
    {
        if (element.ValueKind != JsonValueKind.Array)
            throw new ContractSchemaException($"{path}: expected an array");
        if (element.GetArrayLength() > maximumCount)
            throw new ContractSchemaException($"{path}: more than {maximumCount} entries");
        var list = new List<string>();
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            list.Add(StringValue(item, $"{path}[{index}]", maximumLength));
            index++;
        }
        return list;
    }

    private static int OptionalInt(
        JsonElement element,
        string name,
        int defaultValue,
        int min,
        int max)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return defaultValue;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var result))
            throw new ContractSchemaException($"manifest.{name}: expected an integer");
        if (result < min || result > max)
            throw new ContractSchemaException(
                $"manifest.{name}: {result} is outside the allowed bounds {min}..{max}");
        return result;
    }

    private static int? OptionalNullableInt(JsonElement element, string name, int min, int max)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var result))
            throw new ContractSchemaException($"manifest.{name}: expected an integer");
        if (result < min || result > max)
            throw new ContractSchemaException(
                $"manifest.{name}: {result} is outside the allowed bounds {min}..{max}");
        return result;
    }

    private static bool OptionalBool(
        Dictionary<string, JsonElement> properties,
        string path,
        string name,
        bool defaultValue)
    {
        if (!properties.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return defaultValue;
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new ContractSchemaException($"{path}.{name}: expected a boolean");
        return value.GetBoolean();
    }

    private static long LongValue(JsonElement element, string path, long min, long max)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt64(out var value))
            throw new ContractSchemaException($"{path}: expected an integer");
        if (value < min || value > max)
            throw new ContractSchemaException($"{path}: {value} is outside the allowed bounds {min}..{max}");
        return value;
    }
}
