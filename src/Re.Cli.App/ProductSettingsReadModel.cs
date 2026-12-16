using System.Buffers;
using System.Text.Json;
using Re.GameKit;
using Re.Platform.Local;

namespace Re.Cli.App;

/// <summary>A small read model for settings that affect passive module reads. It lives in the
/// catalog store, never in product.db, so `module list`/`show` can honour a stored trust mode
/// without opening the product store. The full launcher writes it after reading settings; a
/// profile with an existing database and no model falls back to the active path once.</summary>
internal static class ProductSettingsReadModel
{
    private const int SchemaVersion = 1;

    internal static string PathFor(ProductPaths paths) =>
        Path.Combine(paths.Data, "catalog", "v1", "settings.json");

    internal static bool HasReadableModel(ProductPaths paths) =>
        TryReadTrustMode(paths, out _);

    internal static bool TryReadTrustMode(ProductPaths paths, out string? storedTrustMode)
    {
        storedTrustMode = null;
        var path = PathFor(paths);
        if (!File.Exists(path))
            return false;
        try
        {
            using var document = JsonDocument.Parse(RegularFile.ReadAllText(path));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schemaVersion", out var schema)
                || schema.GetInt32() != SchemaVersion
                || !root.TryGetProperty("storedTrustMode", out var mode))
            {
                return false;
            }
            storedTrustMode = mode.ValueKind == JsonValueKind.String ? mode.GetString() : null;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or InvalidOperationException)
        {
            return false;
        }
    }

    internal static void WriteTrustMode(ProductPaths paths, string? storedTrustMode)
    {
        try
        {
            var path = PathFor(paths);
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("schemaVersion", SchemaVersion);
                if (storedTrustMode is null)
                    writer.WriteNull("storedTrustMode");
                else
                    writer.WriteString("storedTrustMode", storedTrustMode);
                writer.WriteEndObject();
            }
            AtomicFile.Write(path, buffer.WrittenSpan.ToArray());
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            // The read model is an optimization. A profile whose filesystem refuses it simply
            // keeps the active fallback until the next successful write.
        }
    }
}
