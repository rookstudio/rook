using System.Text.Json;
using Re.GameKit;

namespace Re.Modules;

/// <summary>One implementation component carried by a module package. Components travel inside
/// the parent package and its signature; they are not independent registry entries and do not
/// own commands or games.</summary>
internal sealed record ModulePackageComponent(
    string Id,
    string Assembly,
    string Entry,
    string Placement);

/// <summary>Reads and validates the optional <c>components.json</c> package manifest. The file is
/// covered by signature version 6 as an ordinary package file, so a signed package cannot change
/// its component list without re-signing. Schema 1 supports host-trusted components, which the
/// loader registers in the host process on the parent module's builder; other placements are
/// added only when a concrete guest-component contract exists.</summary>
internal static class ModulePackageComponents
{
    internal const string FileName = "components.json";
    internal const int CurrentSchemaVersion = 1;
    internal const int MaximumComponents = 8;
    internal const int MaximumFieldLength = 260;
    internal const string HostTrustedPlacement = "host-trusted";

    private static readonly string[] RootFields = ["schemaVersion", "components"];
    private static readonly string[] ComponentFields = ["id", "assembly", "entry", "placement"];

    /// <summary>Reads and validates the component declaration in a package directory. An absent
    /// file means the package has no components. A present malformed file, unsafe path, unknown
    /// placement or duplicate id/assembly is refused.</summary>
    internal static bool TryRead(
        string directory,
        out IReadOnlyList<ModulePackageComponent> components,
        out string? error)
    {
        components = [];
        error = null;
        var path = Path.Combine(directory, FileName);
        try
        {
            if (Directory.Exists(path))
            {
                error = $"Package component file '{path}' is a directory.";
                return false;
            }
            if (!File.Exists(path))
                return true;
            if (new FileInfo(path).LinkTarget is not null)
            {
                error = $"Package component file '{path}' is a symbolic link.";
                return false;
            }

            var text = RegularFile.ReadAllText(path);
            if (!StrictJson.TryParseObject(
                    text,
                    $"Package component file '{path}'",
                    out var document,
                    out var jsonError))
            {
                error = jsonError;
                return false;
            }
            using (document)
            {
                var root = document!.RootElement;
                if (!CheckFields(
                        root,
                        RootFields,
                        $"Package component file '{path}'",
                        out var fieldError))
                {
                    error = fieldError;
                    return false;
                }
                if (!TryGetInt(root, "schemaVersion", out var schemaVersion)
                    || schemaVersion != CurrentSchemaVersion)
                {
                    error = $"Package component file '{path}' has unsupported schemaVersion; "
                        + $"expected {CurrentSchemaVersion}.";
                    return false;
                }
                if (!root.TryGetProperty("components", out var componentsElement)
                    || componentsElement.ValueKind != JsonValueKind.Array
                    || componentsElement.GetArrayLength() is 0 or > MaximumComponents)
                {
                    error = $"Package component file '{path}' must declare between 1 and "
                        + $"{MaximumComponents} components.";
                    return false;
                }

                var list = new List<ModulePackageComponent>(componentsElement.GetArrayLength());
                var seenIds = new HashSet<string>(StringComparer.Ordinal);
                var seenAssemblies = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in componentsElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        error = $"Package component file '{path}' contains a non-object component.";
                        return false;
                    }
                    if (!CheckFields(
                            item,
                            ComponentFields,
                            $"Package component file '{path}' component",
                            out var itemFieldError))
                    {
                        error = itemFieldError;
                        return false;
                    }
                    if (!TryGetString(item, "id", out var id)
                        || !ModuleDescriptorCanonical.IsModuleToken(id, 64))
                    {
                        error = $"Package component file '{path}' declares an invalid component id.";
                        return false;
                    }
                    if (!TryGetString(item, "assembly", out var assembly)
                        || !ModuleDescriptorCanonical.IsSafeRelativePath(assembly)
                        || assembly.Length > MaximumFieldLength
                        || string.Equals(assembly, ModuleManifest.FileName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(assembly, FileName, StringComparison.OrdinalIgnoreCase))
                    {
                        error = $"Package component '{id}' declares an unsafe or reserved "
                            + "assembly path.";
                        return false;
                    }
                    if (!TryGetString(item, "entry", out var entry)
                        || string.IsNullOrWhiteSpace(entry)
                        || entry.Length > MaximumFieldLength
                        || entry.Any(char.IsControl)
                        || !entry.Contains('.', StringComparison.Ordinal))
                    {
                        error = $"Package component '{id}' declares an invalid entry type name.";
                        return false;
                    }
                    if (!TryGetString(item, "placement", out var placement)
                        || !string.Equals(placement, HostTrustedPlacement, StringComparison.Ordinal))
                    {
                        error = $"Package component '{id}' declares unsupported placement "
                            + $"'{placement?.ToString() ?? "null"}'; schema 1 supports only "
                            + $"'{HostTrustedPlacement}'.";
                        return false;
                    }
                    if (!seenIds.Add(id)
                        || !seenAssemblies.Add(assembly))
                    {
                        error = $"Package component '{id}' duplicates a component id or assembly.";
                        return false;
                    }
                    list.Add(new ModulePackageComponent(id, assembly, entry, placement));
                }

                components = list;
                return true;
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or ArgumentException
            or InvalidOperationException)
        {
            error = $"Package component file '{path}' could not be read: {exception.Message}";
            return false;
        }
    }

    /// <summary>Reads the declaration and checks that every component assembly is a regular
    /// file inside the package, passes the module contract ABI check and exposes a constructible
    /// <see cref="Re.Module.Sdk.ILauncherModule"/> entry. No assembly is loaded.</summary>
    internal static bool ValidateDirectory(
        string directory,
        ModuleManifest manifest,
        out IReadOnlyList<ModulePackageComponent> components,
        out string? error)
    {
        if (!TryRead(directory, out components, out error))
            return false;
        foreach (var component in components)
        {
            var path = ModulePackageInspector.ResolveAssemblyPath(directory, component.Assembly);
            if (path is null || !File.Exists(path))
            {
                error = $"Module '{manifest.Id}' component '{component.Id}' assembly "
                    + $"'{component.Assembly}' is missing or escapes its package.";
                components = [];
                return false;
            }
            if (string.Equals(component.Assembly, manifest.Assembly, StringComparison.OrdinalIgnoreCase))
            {
                error = $"Module '{manifest.Id}' component '{component.Id}' reuses the parent "
                    + "manifest assembly.";
                components = [];
                return false;
            }
            try
            {
                if (new FileInfo(path).LinkTarget is not null
                    || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                {
                    error = $"Module '{manifest.Id}' component '{component.Id}' assembly "
                        + $"'{component.Assembly}' is a symbolic link or reparse point.";
                    components = [];
                    return false;
                }
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
                error = $"Module '{manifest.Id}' component '{component.Id}' assembly "
                    + $"'{component.Assembly}' could not be inspected: {exception.Message}";
                components = [];
                return false;
            }

            var abi = ModuleAbi.Inspect(path);
            if (!abi.Admitted)
            {
                error = abi.Describe(manifest.Id + ":" + component.Id)
                    ?? $"Module '{manifest.Id}' component '{component.Id}' has an invalid ABI.";
                components = [];
                return false;
            }
            var componentManifest = manifest with
            {
                Id = manifest.Id + ":" + component.Id,
                Assembly = component.Assembly,
                Entry = component.Entry,
            };
            if (!MetadataAdmission.Check(path, componentManifest, out var metadataError))
            {
                error = metadataError
                    ?? $"Module '{manifest.Id}' component '{component.Id}' failed metadata "
                    + "admission.";
                components = [];
                return false;
            }
        }
        return true;
    }

    private static bool CheckFields(
        JsonElement element,
        IReadOnlyList<string> expected,
        string label,
        out string? error)
    {
        error = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!expected.Contains(property.Name, StringComparer.Ordinal))
            {
                error = $"{label} contains unknown property '{property.Name}'.";
                return false;
            }
            if (!seen.Add(property.Name))
            {
                error = $"{label} contains duplicate property '{property.Name}'.";
                return false;
            }
        }
        foreach (var name in expected)
        {
            if (!seen.Contains(name))
            {
                error = $"{label} is missing property '{name}'.";
                return false;
            }
        }
        return true;
    }

    private static bool TryGetString(JsonElement element, string name, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(name, out var property)
            || property.ValueKind != JsonValueKind.String)
        {
            return false;
        }
        value = property.GetString() ?? string.Empty;
        return true;
    }

    private static bool TryGetInt(JsonElement element, string name, out int value)
    {
        value = 0;
        return element.TryGetProperty(name, out var property)
            && property.ValueKind == JsonValueKind.Number
            && property.TryGetInt32(out value);
    }
}
