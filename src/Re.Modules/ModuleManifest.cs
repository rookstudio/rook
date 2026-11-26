using System.Text.Json;
using Re.Module.Sdk;

namespace Re.Modules;

/// <summary>The manifest fields the loader, trust audit and local package management share. The
/// reader is the one place that defines defaults, required identity fields and exception handling,
/// so a manifest cannot pass one surface and fail another for a parser reason.</summary>
internal sealed record ModuleManifest
{
    /// <summary>The manifest file name below one module directory.</summary>
    public const string FileName = "module.json";

    /// <summary>The one manifest schema this host understands.</summary>
    public const int CurrentSchemaVersion = 1;

    public string Id { get; init; } = string.Empty;

    public string Assembly { get; init; } = string.Empty;

    public string Entry { get; init; } = string.Empty;

    public IReadOnlyList<string>? After { get; init; }

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public string Version { get; init; } = "0.0.0";

    public int MinHostApi { get; init; } = 1;

    public IReadOnlyList<string>? Permissions { get; init; }

    /// <summary>Deployment setting names this module may read through <c>ModuleOptions</c>. The
    /// host exposes only keys listed here; absent or empty means none.</summary>
    public IReadOnlyList<string>? Settings { get; init; }

    public string? Sha256 { get; init; }

    public string? Signature { get; init; }

    public string SignatureAlgorithm { get; init; } = ModuleTrustVerifier.SignatureAlgorithm;

    public string Directory { get; init; } = string.Empty;
}

/// <summary>Reads one <c>module.json</c> with the shared completeness and exception rules. Schema
/// and host-API compatibility stay with the caller because the loader and audit report them at
/// different points.</summary>
internal static class ModuleManifestReader
{
    private static readonly JsonSerializerOptions Json =
        new() { PropertyNameCaseInsensitive = true };

    /// <summary>Reads and minimally validates the manifest directly below <paramref name="directory"/>.</summary>
    public static bool TryRead(
        string directory,
        out ModuleManifest manifest,
        out string error)
    {
        var path = Path.Combine(directory, ModuleManifest.FileName);
        try
        {
            var parsed = JsonSerializer.Deserialize<ModuleManifest>(
                File.ReadAllText(path),
                Json);
            if (parsed is null
                || string.IsNullOrWhiteSpace(parsed.Id)
                || string.IsNullOrWhiteSpace(parsed.Assembly)
                || string.IsNullOrWhiteSpace(parsed.Entry))
            {
                manifest = new ModuleManifest();
                error = $"Module manifest '{path}' is incomplete; id, assembly and entry are required.";
                return false;
            }

            manifest = parsed with { Directory = directory };
            error = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or JsonException
            or UnauthorizedAccessException)
        {
            manifest = new ModuleManifest();
            error = $"Module manifest '{path}' could not be read: {exception.Message}";
            return false;
        }
    }
}
