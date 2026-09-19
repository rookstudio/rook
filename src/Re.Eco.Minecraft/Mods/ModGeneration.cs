using System.Security.Cryptography;
using System.Text.Json;

namespace Re.Eco.Minecraft.Mods;

internal static class ModGeneration
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static ModGenerationRecipe Build(IReadOnlyList<ModPin> pins)
    {
        var enabled = pins.Where(pin => pin.Enabled)
            .OrderBy(pin => pin.Artifact.Provider, StringComparer.Ordinal)
            .ThenBy(pin => pin.Artifact.ProjectId, StringComparer.Ordinal)
            .ToList();
        var duplicate = enabled.GroupBy(
                pin => pin.Artifact.FileName,
                StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
            throw new ModResolutionException(
                $"Mod file name collision '{duplicate.Key}' in a complete generation.");

        var canonical = enabled.Select(pin => Canonical(pin.Artifact)).ToList();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(canonical, Json);
        var generation = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var items = enabled.Select(pin => Item(pin.Artifact, generation)).ToList();
        return new ModGenerationRecipe(generation, items);
    }

    /// <summary>Where one generation's mods live, relative to the instance root: the directory a
    /// launch points the loader at, and the parent of every item written into it. A generation is
    /// content-addressed and immutable, so this path never changes while the generation is the one
    /// a launch trusts.</summary>
    public static string Directory(string generation) => $"mod-generations/{generation}/mods";

    private static ModGenerationItem Item(ModArtifact artifact, string generation)
    {
        var (algorithm, digest) = ModDesiredStatePlanner.PreferredHash(artifact);
        return new ModGenerationItem(
            $"{Directory(generation)}/{artifact.FileName}",
            artifact.DownloadUrl,
            artifact.ProvenanceUrl,
            $"{algorithm}:{digest}",
            artifact.ExactSize,
            artifact.Provider,
            artifact.ProjectId,
            artifact.FileId);
    }

    private static CanonicalItem Canonical(ModArtifact artifact)
    {
        var (algorithm, digest) = ModDesiredStatePlanner.PreferredHash(artifact);
        return new CanonicalItem(
            artifact.Provider,
            artifact.ProjectId,
            artifact.FileId,
            artifact.Version,
            artifact.FileName,
            artifact.DownloadUrl.AbsoluteUri,
            artifact.ProvenanceUrl.AbsoluteUri,
            algorithm,
            digest,
            artifact.ExactSize);
    }

    private sealed record CanonicalItem(
        string Provider,
        string ProjectId,
        string FileId,
        string Version,
        string FileName,
        string DownloadUrl,
        string ProvenanceUrl,
        string HashAlgorithm,
        string Hash,
        long ExactSize);
}
