using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Platform.Local;

namespace Re.Modules;

/// <summary>An immutable catalog generation for passive readers. It contains only normalized
/// static descriptors; no connection to the product store, plugin host, vault or module loading
/// context exists. A reader keeps the instance it opened while a publisher swaps the pointer.</summary>
internal sealed record ModuleCatalogSnapshot(
    int SchemaVersion,
    string Generation,
    string PublishedAt,
    IReadOnlyList<ModuleDescriptor> Descriptors,
    string Digest)
{
    internal const int CurrentSchemaVersion = 1;

    internal byte[] WriteBytes()
    {
        var body = CanonicalBody(SchemaVersion, Generation, PublishedAt, Descriptors);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SchemaVersion);
            writer.WriteString("generation", Generation);
            writer.WriteString("publishedAt", PublishedAt);
            writer.WritePropertyName("descriptors");
            writer.WriteStartArray();
            foreach (var descriptor in Descriptors)
                ModuleDescriptor.WriteCanonical(writer, descriptor);
            writer.WriteEndArray();
            writer.WriteString("digest", Convert.ToHexStringLower(SHA256.HashData(body)));
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    internal static bool TryRead(byte[] bytes, out ModuleCatalogSnapshot? snapshot, out string? error)
    {
        snapshot = null;
        error = null;
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || root.GetProperty("schemaVersion").GetInt32() != CurrentSchemaVersion)
            {
                error = "Catalog snapshot schema is unsupported.";
                return false;
            }

            var generation = root.GetProperty("generation").GetString() ?? string.Empty;
            var publishedAt = root.GetProperty("publishedAt").GetString() ?? string.Empty;
            if (!ModuleCatalogStore.IsSafeGeneration(generation))
            {
                error = "Catalog snapshot has an invalid generation id.";
                return false;
            }

            var descriptors = new List<ModuleDescriptor>();
            foreach (var item in root.GetProperty("descriptors").EnumerateArray())
            {
                if (!ModuleDescriptor.TryRead(item, out var descriptor, out var descriptorError)
                    || descriptor is null)
                {
                    error = $"Catalog snapshot descriptor is invalid: {descriptorError}";
                    return false;
                }
                descriptors.Add(descriptor);
            }

            descriptors.Sort((left, right) => StringComparer.Ordinal.Compare(left.Id, right.Id));
            if (descriptors.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != descriptors.Count)
            {
                error = "Catalog snapshot contains duplicate module ids.";
                return false;
            }

            var body = CanonicalBody(CurrentSchemaVersion, generation, publishedAt, descriptors);
            var expected = Convert.ToHexStringLower(SHA256.HashData(body));
            var actual = root.GetProperty("digest").GetString() ?? string.Empty;
            if (!string.Equals(expected, actual, StringComparison.Ordinal))
            {
                error = "Catalog snapshot digest does not match its contents.";
                return false;
            }

            snapshot = new ModuleCatalogSnapshot(
                CurrentSchemaVersion,
                generation,
                publishedAt,
                descriptors.AsReadOnly(),
                actual);
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or InvalidOperationException
            or FormatException
            or KeyNotFoundException)
        {
            error = $"Catalog snapshot could not be read: {exception.Message}";
            return false;
        }
    }

    internal static byte[] CanonicalBody(
        int schemaVersion,
        string generation,
        string publishedAt,
        IReadOnlyList<ModuleDescriptor> descriptors)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", schemaVersion);
            writer.WriteString("generation", generation);
            writer.WriteString("publishedAt", publishedAt);
            writer.WritePropertyName("descriptors");
            writer.WriteStartArray();
            foreach (var descriptor in descriptors)
                ModuleDescriptor.WriteCanonical(writer, descriptor);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }
}

/// <summary>The generation store for passive module reads. It lives under the profile's data
/// root at <c>catalog/</c>, outside legacy <c>user-modules</c> and install roots. Generations are
/// immutable files; <c>current.json</c> is replaced atomically and carries the generation digest.
/// No product database, trust grant or module state is migrated into this store.</summary>
internal sealed class ModuleCatalogStore
{
    private const string SchemaDirectory = "v1";
    private const string CurrentFileName = "current.json";
    private const string GenerationsDirectoryName = "generations";
    private const int RetainedGenerations = 5;
    private const int MaximumPointerBytes = 16 * 1024;
    private const int MaximumSnapshotBytes = 64 * 1024 * 1024;

    private readonly string _root;

    internal ModuleCatalogStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
    }

    internal static ModuleCatalogStore ForPaths(ProductPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new ModuleCatalogStore(Path.Combine(paths.Data, "catalog"));
    }

    internal string Root => _root;
    internal string GenerationDirectory => Path.Combine(_root, SchemaDirectory, GenerationsDirectoryName);
    internal string CurrentPath => Path.Combine(_root, SchemaDirectory, CurrentFileName);

    internal ModuleCatalogSnapshot Publish(
        IReadOnlyList<ModuleDescriptor> descriptors,
        DateTimeOffset? now = null,
        string? generation = null) =>
        PublishNormalized(NormalizeDescriptors(descriptors), now, generation);

    /// <summary>Publishes a new generation only when the normalized descriptor set differs from
    /// the readable current generation. An unchanged set returns the pinned current snapshot and
    /// writes nothing; duplicate ids are refused before any file is touched.</summary>
    internal ModuleCatalogSnapshot PublishIfChanged(
        IReadOnlyList<ModuleDescriptor> descriptors,
        DateTimeOffset? now = null,
        string? generation = null)
    {
        var ordered = NormalizeDescriptors(descriptors);
        if (TryOpen(out var current, out _) && current is not null
            && string.Equals(
                DescriptorSetDigest(current.Descriptors),
                DescriptorSetDigest(ordered),
                StringComparison.Ordinal))
        {
            return current;
        }

        return PublishNormalized(ordered, now, generation);
    }

    private static ModuleDescriptor[] NormalizeDescriptors(
        IReadOnlyList<ModuleDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        if (descriptors.Any(descriptor => descriptor is null))
            throw new ArgumentException("Catalog publication contains a null descriptor.", nameof(descriptors));
        var ordered = descriptors
            .OrderBy(descriptor => descriptor.Id, StringComparer.Ordinal)
            .ToArray();
        if (ordered.Select(descriptor => descriptor.Id).Distinct(StringComparer.Ordinal).Count()
            != ordered.Length)
        {
            throw new InvalidOperationException("Catalog publication contains duplicate module ids.");
        }
        return ordered;
    }

    private static string DescriptorSetDigest(IReadOnlyList<ModuleDescriptor> descriptors)
    {
        var newline = new byte[] { (byte)'\n' };
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var descriptor in descriptors)
        {
            hash.AppendData(descriptor.CanonicalBytes());
            hash.AppendData(newline);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private ModuleCatalogSnapshot PublishNormalized(
        ModuleDescriptor[] ordered,
        DateTimeOffset? now,
        string? generation)
    {
        var effectiveNow = now ?? DateTimeOffset.UtcNow;
        var publishedAt = effectiveNow
            .ToUniversalTime()
            .ToString("O", CultureInfo.InvariantCulture);
        var id = generation ?? effectiveNow.ToUniversalTime().ToString(
                "yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)
            + "-" + Guid.NewGuid().ToString("N")[..8];
        if (!IsSafeGeneration(id))
            throw new ArgumentException("Catalog generation id contains unsafe characters.", nameof(generation));

        var body = ModuleCatalogSnapshot.CanonicalBody(
            ModuleCatalogSnapshot.CurrentSchemaVersion,
            id,
            publishedAt,
            ordered);
        var digest = Convert.ToHexStringLower(SHA256.HashData(body));
        var snapshot = new ModuleCatalogSnapshot(
            ModuleCatalogSnapshot.CurrentSchemaVersion,
            id,
            publishedAt,
            Array.AsReadOnly(ordered),
            digest);

        Directory.CreateDirectory(GenerationDirectory);
        var path = GenerationPath(id);
        var bytes = snapshot.WriteBytes();
        if (File.Exists(path))
        {
            var existing = RegularFile.ReadAllBytes(path, MaximumSnapshotBytes);
            if (!existing.AsSpan().SequenceEqual(bytes))
                throw new InvalidOperationException($"Catalog generation '{id}' already exists with different contents.");
        }
        else
        {
            AtomicFile.Write(path, bytes);
        }

        AtomicFile.Write(CurrentPath, PointerBytes(id, digest));
        PruneGenerations(id);
        return snapshot;
    }

    /// <summary>Reads only the current generation id from the pointer. Compatibility checks do
    /// not need the descriptor file, so a passive reader can compare generations without reading
    /// the generation body.</summary>
    internal bool TryReadCurrentGeneration(out string? generation) =>
        TryReadCurrentGeneration(out generation, out _);

    internal bool TryReadCurrentGeneration(out string? generation, out string? error)
    {
        generation = null;
        if (!TryReadPointer(out var current, out _, out error))
            return false;
        generation = current;
        return true;
    }

    /// <summary>Opens the current generation and pins it for the caller. Later publications or a
    /// recovery pointer swap do not alter the returned snapshot.</summary>
    internal bool TryOpen(out ModuleCatalogSnapshot? snapshot, out string? error)
    {
        snapshot = null;
        if (!TryReadPointer(out var generation, out var digest, out error))
            return false;
        if (!TryReadGeneration(generation!, out snapshot, out error))
            return false;
        if (snapshot!.Digest != digest)
        {
            snapshot = null;
            error = "Catalog pointer digest does not match the current generation.";
            return false;
        }
        return true;
    }

    internal bool TryOpenGeneration(
        string generation,
        out ModuleCatalogSnapshot? snapshot,
        out string? error)
    {
        snapshot = null;
        if (!IsSafeGeneration(generation))
        {
            error = "Catalog generation id contains unsafe characters.";
            return false;
        }
        return TryReadGeneration(generation, out snapshot, out error);
    }

    /// <summary>Restores the newest valid generation when the current pointer or file is damaged.
    /// The caller records the recovery; no legacy module state is consulted.</summary>
    internal bool Recover(out ModuleCatalogSnapshot? snapshot, out string? error)
    {
        if (TryOpen(out snapshot, out _))
        {
            error = null;
            return true;
        }

        snapshot = null;
        if (!Directory.Exists(GenerationDirectory))
        {
            error = "No catalog generation directory exists.";
            return false;
        }

        var candidates = Directory.EnumerateFiles(GenerationDirectory, "*.json")
            .OrderByDescending(path => File.GetLastWriteTimeUtc(path))
            .ThenByDescending(path => path, StringComparer.Ordinal)
            .ToArray();
        foreach (var candidate in candidates)
        {
            var generation = Path.GetFileNameWithoutExtension(candidate);
            if (!IsSafeGeneration(generation))
                continue;
            if (!TryReadGeneration(generation, out var recovered, out _) || recovered is null)
                continue;

            Directory.CreateDirectory(Path.GetDirectoryName(CurrentPath)!);
            AtomicFile.Write(CurrentPath, PointerBytes(recovered.Generation, recovered.Digest));
            snapshot = recovered;
            error = null;
            return true;
        }

        error = "No valid catalog generation could be recovered.";
        return false;
    }

    private bool TryReadPointer(out string? generation, out string? digest, out string? error)
    {
        generation = null;
        digest = null;
        error = null;
        if (!File.Exists(CurrentPath))
        {
            error = "No catalog generation has been published.";
            return false;
        }

        try
        {
            var bytes = RegularFile.ReadAllBytes(CurrentPath, MaximumPointerBytes);
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || root.GetProperty("schemaVersion").GetInt32() != ModuleCatalogSnapshot.CurrentSchemaVersion)
            {
                error = "Catalog pointer schema is unsupported.";
                return false;
            }

            generation = root.GetProperty("generation").GetString();
            digest = root.GetProperty("digest").GetString();
            if (generation is null || !IsSafeGeneration(generation)
                || string.IsNullOrWhiteSpace(digest))
            {
                error = "Catalog pointer is malformed.";
                return false;
            }
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or InvalidOperationException
            or KeyNotFoundException)
        {
            error = $"Catalog pointer could not be read: {exception.Message}";
            return false;
        }
    }

    private bool TryReadGeneration(
        string generation,
        out ModuleCatalogSnapshot? snapshot,
        out string? error)
    {
        snapshot = null;
        error = null;
        var path = GenerationPath(generation);
        if (!File.Exists(path))
        {
            error = $"Catalog generation '{generation}' does not exist.";
            return false;
        }
        try
        {
            var bytes = RegularFile.ReadAllBytes(path, MaximumSnapshotBytes);
            return ModuleCatalogSnapshot.TryRead(bytes, out snapshot, out error);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            error = $"Catalog generation '{generation}' could not be read: {exception.Message}";
            return false;
        }
    }

    private byte[] PointerBytes(string generation, string digest)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", ModuleCatalogSnapshot.CurrentSchemaVersion);
            writer.WriteString("generation", generation);
            writer.WriteString("digest", digest);
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    private void PruneGenerations(string current)
    {
        try
        {
            var files = Directory.EnumerateFiles(GenerationDirectory, "*.json")
                .Select(path => new FileInfo(path))
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .ThenByDescending(file => file.Name, StringComparer.Ordinal)
                .ToArray();
            var kept = 0;
            foreach (var file in files)
            {
                var isCurrent = string.Equals(
                    Path.GetFileNameWithoutExtension(file.Name),
                    current,
                    StringComparison.Ordinal);
                if (isCurrent)
                {
                    kept++;
                    continue;
                }
                if (kept < RetainedGenerations)
                {
                    kept++;
                    continue;
                }
                file.Delete();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Retaining extra generations is harmless; the current pointer is already durable.
        }
    }

    private string GenerationPath(string generation)
    {
        if (!IsSafeGeneration(generation))
            throw new ArgumentException("Catalog generation id contains unsafe characters.", nameof(generation));
        return Path.Combine(GenerationDirectory, generation + ".json");
    }

    internal static bool IsSafeGeneration(string value) =>
        value.Length is > 0 and <= 80
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
}
