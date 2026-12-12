using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Re.GameKit;

/// <summary>How a mod declares another package.</summary>
public enum ModDependencyKind
{
    /// <summary>The package must be present.</summary>
    Required,

    /// <summary>The package is used when present.</summary>
    Optional,

    /// <summary>The package must not be present.</summary>
    Incompatible,

    /// <summary>The other package is shipped inside this one.</summary>
    Embedded,
}

/// <summary>One declared dependency. <see cref="Range"/> is the provider's version expression
/// verbatim; null means the manifest named the package without one.</summary>
public sealed record ModDependency(
    string Id,
    string? Range = null,
    ModDependencyKind Kind = ModDependencyKind.Required);

/// <summary>The fields a mod manifest shares across games. A game may parse JSON or XML into this
/// shape; the platform never assumes a file name or a dependency syntax. <see cref="Extra"/> keeps
/// every unmodelled top-level field as raw JSON, because mod platforms disagree on nearly every
/// other key and a parser that silently drops one changes the install.</summary>
public sealed record ModManifest(
    string? Group,
    string? Name,
    string? Version,
    string? Author,
    string? ReleaseType,
    IReadOnlyList<ModDependency> Dependencies,
    IReadOnlyList<string> LoadBefore,
    IReadOnlyDictionary<string, JsonElement> Extra)
{
    /// <summary>The manifest id, <c>Group:Name</c>, when both parts exist.</summary>
    public string? Id => string.IsNullOrWhiteSpace(Group)
        ? NullIfEmpty(Name)
        : string.IsNullOrWhiteSpace(Name)
            ? NullIfEmpty(Group)
            : $"{Group}:{Name}";

    /// <summary>Required and optional dependency ids, without duplicate ids. Incompatible and
    /// embedded edges stay in <see cref="Dependencies"/> but are not install prerequisites.</summary>
    public IReadOnlyList<string> DependencyIds =>
        Dependencies
            .Where(dependency => dependency.Kind is ModDependencyKind.Required
                or ModDependencyKind.Optional)
            .Select(dependency => dependency.Id)
            .ToArray();

    /// <summary>The required dependency ids only; optional, incompatible and embedded edges are
    /// deliberately excluded from an install gate.</summary>
    public IReadOnlyList<string> RequiredDependencyIds =>
        Dependencies
            .Where(dependency => dependency.Kind == ModDependencyKind.Required)
            .Select(dependency => dependency.Id)
            .ToArray();

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;
}

/// <summary>Reads a JSON <c>manifest.json</c> with the common group/name/version/dependency shape.
/// It is a concrete reader, not a universal manifest format: a game with XML or another JSON shape
/// maps its own fields into <see cref="ModManifest"/>.</summary>
public static class ModManifestReader
{
    /// <summary>The largest manifest accepted from an archive or folder.</summary>
    public const long DefaultMaxBytes = 1024 * 1024;

    /// <summary>Reads the root <c>manifest.json</c> from a `.jar` or `.zip`.</summary>
    public static ModManifest? TryReadArchive(
        string path,
        long maxBytes = DefaultMaxBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            using var archive = ZipFile.OpenRead(path);
            var entry = archive.Entries.FirstOrDefault(candidate => string.Equals(
                candidate.FullName.Trim('/'),
                "manifest.json",
                StringComparison.OrdinalIgnoreCase));
            if (entry is null || entry.Length > maxBytes)
                return null;
            using var stream = entry.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return TryParse(reader.ReadToEnd());
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException or UnauthorizedAccessException
            or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Reads a folder mod's top-level <c>manifest.json</c>.</summary>
    public static ModManifest? TryReadDirectory(
        string directory,
        long maxBytes = DefaultMaxBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        try
        {
            var file = FindManifest(directory);
            if (file is null || new FileInfo(file).Length > maxBytes)
                return null;
            return TryParse(File.ReadAllText(file));
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>True when a folder has a top-level manifest, even if its content does not parse.</summary>
    public static bool HasManifest(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        try
        {
            return FindManifest(directory) is not null;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Parses one manifest body; null means the body is not a JSON object.</summary>
    public static ModManifest? TryParse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            var group = Text(root, "Group");
            var name = Text(root, "Name");
            var version = Text(root, "Version");
            var author = Text(root, "Author") ?? Authors(root);
            var releaseType = Text(root, "ReleaseType") ?? Text(root, "Release");
            var dependencies = new List<ModDependency>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            AddDependencies(root, "Dependencies", ModDependencyKind.Required, dependencies, seen);
            AddDependencies(
                root,
                "OptionalDependencies",
                ModDependencyKind.Optional,
                dependencies,
                seen);
            AddDependencies(
                root,
                "IncompatibleDependencies",
                ModDependencyKind.Incompatible,
                dependencies,
                seen);
            AddDependencies(
                root,
                "EmbeddedDependencies",
                ModDependencyKind.Embedded,
                dependencies,
                seen);
            var loadBefore = Strings(root, "LoadBefore");
            var extra = Extra(root);

            return new ModManifest(
                Group: group,
                Name: name,
                Version: version,
                Author: author,
                ReleaseType: releaseType,
                Dependencies: dependencies,
                LoadBefore: loadBefore,
                Extra: extra);
        }
    }

    private static readonly HashSet<string> Modelled = new(StringComparer.OrdinalIgnoreCase)
    {
        "Group",
        "Name",
        "Version",
        "Author",
        "ReleaseType",
        "Release",
        "Dependencies",
        "OptionalDependencies",
        "IncompatibleDependencies",
        "EmbeddedDependencies",
        "LoadBefore",
    };

    private static IReadOnlyDictionary<string, JsonElement> Extra(JsonElement root)
    {
        var extra = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (!Modelled.Contains(property.Name))
                extra[property.Name] = property.Value.Clone();
        }

        return extra;
    }

    private static IReadOnlyList<string> Strings(JsonElement root, string name)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)
                || property.Value.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var values = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in property.Value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                    continue;
                var value = item.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(value) && seen.Add(value))
                    values.Add(value);
            }

            return values;
        }

        return [];
    }

    private static void AddDependencies(
        JsonElement root,
        string section,
        ModDependencyKind kind,
        List<ModDependency> into,
        HashSet<string> seen)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, section, StringComparison.OrdinalIgnoreCase)
                || property.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (var item in property.Value.EnumerateObject())
            {
                if (!seen.Add(item.Name))
                    continue;
                var range = item.Value.ValueKind == JsonValueKind.String
                    ? item.Value.GetString()?.Trim()
                    : item.Value.GetRawText();
                into.Add(new ModDependency(
                    item.Name,
                    string.IsNullOrWhiteSpace(range) ? null : range,
                    kind));
            }

            return;
        }
    }

    private static string? Authors(JsonElement root)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, "Authors", StringComparison.OrdinalIgnoreCase))
                continue;
            if (property.Value.ValueKind != JsonValueKind.Array)
                return null;
            var names = new List<string>();
            foreach (var item in property.Value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var value = item.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(value))
                        names.Add(value);
                }
                else if (item.ValueKind == JsonValueKind.Object)
                {
                    var value = Text(item, "Name");
                    if (!string.IsNullOrWhiteSpace(value))
                        names.Add(value);
                }
            }

            return names.Count == 0 ? null : string.Join(", ", names);
        }

        return null;
    }

    private static string? Text(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.String)
            {
                var value = property.Value.GetString()?.Trim();
                return string.IsNullOrEmpty(value) ? null : value;
            }
        }

        return null;
    }

    private static string? FindManifest(string directory)
    {
        return Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
            .FirstOrDefault(candidate => string.Equals(
                Path.GetFileName(candidate),
                "manifest.json",
                StringComparison.OrdinalIgnoreCase));
    }
}
