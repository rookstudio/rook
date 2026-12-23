using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.GameKit;

namespace Re.Modules;

/// <summary>Data from the verified package snapshot, never a loaded UI type.</summary>
internal sealed record ModuleDesktopCompanion(
    string SurfaceId,
    string Entry,
    string Assembly,
    IReadOnlyDictionary<string, string> Files)
{
    internal string Signer { get; init; } = string.Empty;
}

/// <summary>Only the Desktop client knows the presentation ABI. Admission checks the signed
/// descriptor and managed files, without assuming that a view directly implements an interface
/// rather than inheriting it from a private controls library.</summary>
internal static class ModuleDesktopCompanionReader
{
    internal const string FileName = "desktop.json";
    private const int MaximumSidecarBytes = 64 * 1024;

    internal static bool TryRead(
        string directory, ModuleManifest manifest, out ModuleDesktopCompanion? companion, out string? error)
    {
        companion = null;
        error = null;
        var path = Path.Combine(directory, FileName);
        if (!File.Exists(path)) return true;
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("The desktop descriptor cannot be a link.");
            var sidecar = SignedFile(manifest, FileName);
            var bytes = RegularFile.ReadAllBytes(path, MaximumSidecarBytes);
            if (sidecar.Bytes is { } size && size != bytes.Length
                || !string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), sidecar.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The desktop descriptor does not match its signed digest or size.");
            if (!StrictJson.TryParseObject(Encoding.UTF8.GetString(bytes), FileName, out var document, out error))
                return false;
            using (document)
            {
                var root = document!.RootElement;
                foreach (var property in root.EnumerateObject())
                {
                    if (property.Name is not ("schemaVersion" or "surfaceId" or "entry" or "assembly" or "dependencies"))
                        throw new InvalidDataException($"Desktop descriptor contains unknown property '{property.Name}'.");
                }
                if (!root.TryGetProperty("schemaVersion", out var schema) || !schema.TryGetInt32(out var version) || version != 1)
                    throw new InvalidDataException("Expected desktop schemaVersion 1.");
                var surface = Field(root, "surfaceId");
                if (surface.Length > 200 || !surface.StartsWith(manifest.Id + ".", StringComparison.Ordinal)
                    || surface.Split('.').Any(segment => segment.Length == 0 || !char.IsAsciiLetterOrDigit(segment[0])
                        || segment.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-'))))
                    throw new InvalidDataException("Desktop surfaceId is invalid or outside the module namespace.");
                var entry = Field(root, "entry");
                if (!entry.Contains('.') || entry.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '.' or '+')))
                    throw new InvalidDataException("Expected a qualified desktop entry type.");
                var assembly = Field(root, "assembly");
                if (!root.TryGetProperty("dependencies", out var dependencies)
                    || dependencies.ValueKind != JsonValueKind.Array || dependencies.GetArrayLength() > 64)
                    throw new InvalidDataException("Expected up to 64 desktop dependencies.");

                var files = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                AddAssembly(assembly);
                foreach (var dependency in dependencies.EnumerateArray()) AddAssembly(dependency.GetString() ?? "");
                companion = new ModuleDesktopCompanion(surface, entry, assembly, files);
                return true;

                void AddAssembly(string name)
                {
                    if (name.Length is <= 4 or > 255 || !name.EndsWith(".dll", StringComparison.Ordinal)
                        || name[0] is '.' or '-' || name.Contains("..", StringComparison.Ordinal)
                        || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '.' or '-'))
                        || ModulePackagingPolicy.IsHostProvided(name[..^4])
                        || ModulePackagingPolicy.IsHostNative(name))
                        throw new InvalidDataException($"Unsafe or host-owned desktop assembly '{name}'.");
                    if (!files.TryAdd(name, SignedFile(manifest, name).Sha256.ToLowerInvariant()))
                        throw new InvalidDataException($"Desktop descriptor contains duplicate assembly '{name}'.");
                    using var stream = RegularFile.OpenRead(Path.Combine(directory, name), bufferSize: 4096);
                    using var pe = new PEReader(stream);
                    if (!pe.HasMetadata) throw new InvalidDataException($"'{name}' is not a managed assembly.");
                }
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
            or JsonException or ArgumentException or InvalidOperationException or BadImageFormatException)
        {
            error = $"Invalid {FileName}: {exception.Message}";
            return false;
        }
    }

    private static string Field(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.GetString() is { Length: > 0 and <= 260 } text
            ? text : throw new InvalidDataException($"Missing or invalid desktop property '{name}'.");

    private static ModuleSignedFile SignedFile(ModuleManifest manifest, string name)
    {
        if (manifest.SignatureVersion != ModuleSignaturePayload.JsonDescriptorVersion
            || manifest.Files?.FirstOrDefault(file => file.Path == name) is not { } file
            || !ModuleDescriptorCanonical.IsHexDigest(file.Sha256))
            throw new InvalidDataException($"The module's signed files do not cover '{name}'.");
        return file;
    }
}
