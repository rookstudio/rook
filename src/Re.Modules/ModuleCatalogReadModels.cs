using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Platform.Local;

namespace Re.Modules;

/// <summary>A bounded request for one page of catalog descriptors. <see cref="Prefix"/> optionally
/// filters module ids by ordinal prefix and <see cref="Cursor"/> is the opaque continuation token
/// returned by the previous page of the same generation and filter. A passive request never reads
/// module code, opens a provider or starts a refresh.</summary>
internal sealed record ModuleCatalogPageRequest(
    int Limit,
    string? Prefix = null,
    string? Cursor = null)
{
    internal const int DefaultLimit = 50;
    internal const int MaximumLimit = 200;
    internal const int MaximumPrefixLength = 96;
}

/// <summary>One stable bounded page of descriptors from a single pinned catalog generation.
/// <see cref="NextCursor"/> carries the generation and filter binding of the page, so a cursor
/// from a replaced generation or another prefix is refused rather than mixed into the result.</summary>
internal sealed record ModuleCatalogDescriptorPage(
    string Generation,
    string Digest,
    string PublishedAt,
    string? Prefix,
    IReadOnlyList<ModuleDescriptor> Descriptors,
    string? NextCursor,
    bool HasMore);

/// <summary>An immutable pinned reader over one catalog generation. The reader sorts descriptors by
/// ordinal module id and version once when pinned and serves bounded pages from that snapshot; a
/// later pointer swap never changes the descriptors, generation or digest it returns.</summary>
internal sealed class ModuleCatalogReadModel
{
    private const int CursorSchemaVersion = 1;
    private const int MaximumCursorLength = 1024;
    private const int MaximumCursorBytes = 2048;

    private readonly ModuleCatalogSnapshot _snapshot;
    private readonly ModuleDescriptor[] _ordered;

    private ModuleCatalogReadModel(ModuleCatalogSnapshot snapshot)
    {
        _snapshot = snapshot;
        _ordered = snapshot.Descriptors
            .OrderBy(descriptor => descriptor.Id, StringComparer.Ordinal)
            .ThenBy(descriptor => descriptor.Version, StringComparer.Ordinal)
            .ToArray();
    }

    internal ModuleCatalogSnapshot Snapshot => _snapshot;
    internal string Generation => _snapshot.Generation;
    internal string Digest => _snapshot.Digest;
    internal string PublishedAt => _snapshot.PublishedAt;

    /// <summary>Pins a snapshot the caller already opened. No store access or module loading occurs.</summary>
    internal static ModuleCatalogReadModel Pin(ModuleCatalogSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new ModuleCatalogReadModel(snapshot);
    }

    /// <summary>Opens and pins the current catalog generation from the data-only store.</summary>
    internal static bool TryOpen(
        ModuleCatalogStore store,
        out ModuleCatalogReadModel? reader,
        out string? error)
    {
        reader = null;
        error = null;
        if (store is null)
        {
            error = "Catalog store is required.";
            return false;
        }
        if (!store.TryOpen(out var snapshot, out error) || snapshot is null)
            return false;
        reader = new ModuleCatalogReadModel(snapshot);
        return true;
    }

    /// <summary>Opens and pins one immutable generation by id.</summary>
    internal static bool TryOpenGeneration(
        ModuleCatalogStore store,
        string generation,
        out ModuleCatalogReadModel? reader,
        out string? error)
    {
        reader = null;
        error = null;
        if (store is null)
        {
            error = "Catalog store is required.";
            return false;
        }
        if (!store.TryOpenGeneration(generation, out var snapshot, out error) || snapshot is null)
            return false;
        reader = new ModuleCatalogReadModel(snapshot);
        return true;
    }

    /// <summary>Reads one page from the current generation, pinning it for the duration of the call.</summary>
    internal static bool TryReadPage(
        ModuleCatalogStore store,
        ModuleCatalogPageRequest request,
        out ModuleCatalogDescriptorPage? page,
        out string? error)
    {
        page = null;
        error = null;
        if (!TryOpen(store, out var reader, out error) || reader is null)
            return false;
        return reader.TryReadPage(request, out page, out error);
    }

    internal bool TryReadPage(
        ModuleCatalogPageRequest request,
        out ModuleCatalogDescriptorPage? page,
        out string? error)
    {
        page = null;
        error = null;
        if (request is null)
        {
            error = "Catalog page request is required.";
            return false;
        }
        if (request.Limit is < 1 or > ModuleCatalogPageRequest.MaximumLimit)
        {
            error = $"Catalog page limit must be between 1 and {ModuleCatalogPageRequest.MaximumLimit}.";
            return false;
        }
        if (request.Prefix is not null && !IsValidPrefix(request.Prefix))
        {
            error = "Catalog page prefix is invalid.";
            return false;
        }

        Cursor? cursor = null;
        if (request.Cursor is not null
            && !TryDecodeCursor(request.Cursor, out cursor, out error))
        {
            return false;
        }

        var start = 0;
        if (cursor is not null)
        {
            if (!string.Equals(cursor.Generation, _snapshot.Generation, StringComparison.Ordinal)
                || !string.Equals(cursor.Digest, _snapshot.Digest, StringComparison.Ordinal))
            {
                error = "Catalog page cursor is bound to a different generation.";
                return false;
            }
            if (!string.Equals(cursor.Prefix, request.Prefix, StringComparison.Ordinal))
            {
                error = "Catalog page cursor is bound to a different prefix filter.";
                return false;
            }
            var position = FindDescriptor(cursor.AfterId, cursor.AfterVersion);
            if (position < 0)
            {
                error = "Catalog page cursor does not reference a descriptor in this generation.";
                return false;
            }
            if (request.Prefix is not null
                && !_ordered[position].Id.StartsWith(request.Prefix, StringComparison.Ordinal))
            {
                error = "Catalog page cursor is outside the requested prefix.";
                return false;
            }
            start = position + 1;
        }

        var descriptors = new List<ModuleDescriptor>(request.Limit);
        var hasMore = false;
        for (var index = start; index < _ordered.Length; index++)
        {
            var descriptor = _ordered[index];
            if (request.Prefix is not null
                && !descriptor.Id.StartsWith(request.Prefix, StringComparison.Ordinal))
            {
                continue;
            }
            if (descriptors.Count == request.Limit)
            {
                hasMore = true;
                break;
            }
            descriptors.Add(descriptor);
        }

        string? nextCursor = null;
        if (hasMore)
        {
            var last = descriptors[^1];
            nextCursor = EncodeCursor(new Cursor(
                _snapshot.Generation,
                _snapshot.Digest,
                request.Prefix,
                last.Id,
                last.Version));
        }

        page = new ModuleCatalogDescriptorPage(
            _snapshot.Generation,
            _snapshot.Digest,
            _snapshot.PublishedAt,
            request.Prefix,
            descriptors.AsReadOnly(),
            nextCursor,
            hasMore);
        return true;
    }

    private int FindDescriptor(string id, string version)
    {
        for (var index = 0; index < _ordered.Length; index++)
        {
            var descriptor = _ordered[index];
            if (string.Equals(descriptor.Id, id, StringComparison.Ordinal)
                && string.Equals(descriptor.Version, version, StringComparison.Ordinal))
            {
                return index;
            }
        }
        return -1;
    }

    private static string EncodeCursor(Cursor cursor)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", CursorSchemaVersion);
            writer.WriteString("generation", cursor.Generation);
            writer.WriteString("digest", cursor.Digest);
            if (cursor.Prefix is null)
                writer.WriteNull("prefix");
            else
                writer.WriteString("prefix", cursor.Prefix);
            writer.WriteString("afterId", cursor.AfterId);
            writer.WriteString("afterVersion", cursor.AfterVersion);
            writer.WriteEndObject();
        }
        return Base64UrlEncode(buffer.WrittenSpan);
    }

    private static bool TryDecodeCursor(
        string value,
        out Cursor? cursor,
        out string? error)
    {
        cursor = null;
        error = null;
        if (value.Length is 0 or > MaximumCursorLength || !IsBase64Url(value))
        {
            error = "Catalog page cursor is malformed.";
            return false;
        }

        try
        {
            var bytes = Base64UrlDecode(value);
            if (bytes.Length > MaximumCursorBytes)
            {
                error = "Catalog page cursor is too large.";
                return false;
            }
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schemaVersion", out var schema)
                || schema.GetInt32() != CursorSchemaVersion)
            {
                error = "Catalog page cursor schema is unsupported.";
                return false;
            }

            var generation = root.GetProperty("generation").GetString();
            var digest = root.GetProperty("digest").GetString();
            var prefixElement = root.GetProperty("prefix");
            var prefix = prefixElement.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => prefixElement.GetString(),
                _ => string.Empty,
            };
            var afterId = root.GetProperty("afterId").GetString();
            var afterVersion = root.GetProperty("afterVersion").GetString();
            if (generation is null || !ModuleCatalogStore.IsSafeGeneration(generation)
                || !IsDigest(digest)
                || (prefix is not null && !IsValidPrefix(prefix))
                || (prefixElement.ValueKind != JsonValueKind.Null
                    && prefixElement.ValueKind != JsonValueKind.String)
                || !IsValidPrefix(afterId)
                || string.IsNullOrWhiteSpace(afterVersion)
                || afterVersion.Length > 64
                || afterVersion.Any(char.IsControl))
            {
                error = "Catalog page cursor is malformed.";
                return false;
            }

            cursor = new Cursor(generation, digest!, prefix, afterId!, afterVersion!);
            return true;
        }
        catch (Exception exception) when (exception is FormatException
            or JsonException
            or InvalidOperationException
            or KeyNotFoundException)
        {
            error = $"Catalog page cursor is malformed: {exception.Message}";
            return false;
        }
    }

    internal static bool IsValidPrefix(string? value) =>
        value is { Length: > 0 and <= ModuleCatalogPageRequest.MaximumPrefixLength }
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.' or ':');

    internal static bool IsDigest(string? value) =>
        value is { Length: 64 }
        && value.All(character => char.IsAsciiDigit(character)
            || character is >= 'a' and <= 'f');

    private static bool IsBase64Url(string value) =>
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    private static string Base64UrlEncode(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string value)
    {
        var standard = value.Replace('-', '+').Replace('_', '/');
        var padding = (4 - standard.Length % 4) % 4;
        standard += new string('=', padding);
        return Convert.FromBase64String(standard);
    }

    private sealed record Cursor(
        string Generation,
        string Digest,
        string? Prefix,
        string AfterId,
        string AfterVersion);
}

internal enum ModuleObservationState
{
    Fresh,
    Stale,
    Unknown,
    Corrupt,
}

/// <summary>An observation offered for publication by an explicit refresh operation. The caller
/// binds it to the catalog generation it observed under; the store rechecks that binding against
/// the current generation before writing anything.</summary>
internal sealed record ModuleObservationDraft(
    string Origin,
    string Scope,
    string Generation,
    string GenerationDigest,
    DateTimeOffset ObservedAt,
    DateTimeOffset ExpiresAt,
    string ValidationContext,
    string ValidationDigest,
    string PayloadJson);

/// <summary>A host-owned observation bound to one catalog generation and validation context. Its
/// payload is bounded UTF-8 JSON data; it carries no provider object or callback and is never
/// authority for launch or apply.</summary>
internal sealed record ModuleObservation(
    int SchemaVersion,
    string Origin,
    string Scope,
    string Generation,
    string GenerationDigest,
    DateTimeOffset ObservedAt,
    DateTimeOffset ExpiresAt,
    string ValidationContext,
    string ValidationDigest,
    string PayloadJson)
{
    internal const int CurrentSchemaVersion = 1;
}

/// <summary>The result of a passive observation query. Fresh and stale results include the stored
/// observation and its age; unknown and corrupt results expose no payload and never trigger a
/// refresh or provider call.</summary>
internal sealed record ModuleObservationQueryResult(
    ModuleObservationState State,
    ModuleObservation? Observation,
    TimeSpan? Age,
    string? Diagnostic)
{
    internal bool IsFresh => State == ModuleObservationState.Fresh;
    internal bool IsStale => State == ModuleObservationState.Stale;
    internal bool IsUnknown => State == ModuleObservationState.Unknown;
}

/// <summary>A host-owned observation store under the catalog root at <c>observations/</c>, outside
/// every legacy module and install root. Writes are explicit publications with atomic temporary
/// file replacement and stale temporary file recovery. Queries only read the current generation
/// pointer, one observation file and a caller-supplied clock: they never refresh, invoke a provider
/// or mix a payload from an older generation into the current catalog.</summary>
internal sealed class ModuleObservationStore
{
    internal const int CurrentSchemaVersion = ModuleObservation.CurrentSchemaVersion;
    internal const int MaximumPayloadBytes = 256 * 1024;
    internal const int MaximumFileBytes = MaximumPayloadBytes + 16 * 1024;
    internal const int MaximumOriginLength = 96;
    internal const int MaximumScopeLength = 160;
    internal const int MaximumValidationContextLength = 256;
    internal static readonly TimeSpan DefaultTemporaryLifetime = TimeSpan.FromMinutes(1);

    private readonly ModuleCatalogStore _catalog;

    internal ModuleObservationStore(ModuleCatalogStore catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
    }

    internal static ModuleObservationStore ForPaths(ProductPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new ModuleObservationStore(ModuleCatalogStore.ForPaths(paths));
    }

    internal string Root => Path.Combine(_catalog.Root, "observations");

    internal string ObservationPath(string origin, string scope)
    {
        if (!IsValidOrigin(origin))
            throw new ArgumentException("Observation origin is invalid.", nameof(origin));
        if (!IsValidScope(scope))
            throw new ArgumentException("Observation scope is invalid.", nameof(scope));
        return PathFor(origin, scope);
    }

    /// <summary>Explicitly publishes one observation. The draft and the caller's expected snapshot
    /// must both match the store's current catalog generation; an observation that is already
    /// expired or bound to a superseded generation is refused without touching existing data.</summary>
    internal ModuleObservation Publish(
        ModuleObservationDraft draft,
        ModuleCatalogSnapshot expectedGeneration,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(expectedGeneration);
        ValidateDraft(draft);
        if (draft.ExpiresAt <= draft.ObservedAt)
            throw new ArgumentException("Observation expiry must be after its observation time.", nameof(draft));

        var effectiveNow = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        if (draft.ExpiresAt.ToUniversalTime() <= effectiveNow)
            throw new InvalidOperationException("An observation that is already stale cannot be published.");

        if (!_catalog.TryOpen(out var current, out var openError) || current is null)
            throw new InvalidOperationException($"The current catalog generation is unavailable: {openError}");
        if (!string.Equals(expectedGeneration.Generation, current.Generation, StringComparison.Ordinal)
            || !string.Equals(expectedGeneration.Digest, current.Digest, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Catalog generation '{expectedGeneration.Generation}' is not the current generation.");
        }
        if (!string.Equals(draft.Generation, current.Generation, StringComparison.Ordinal)
            || !string.Equals(draft.GenerationDigest, current.Digest, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Observation is bound to a stale or mismatched catalog generation.");
        }

        var observation = new ModuleObservation(
            CurrentSchemaVersion,
            draft.Origin,
            draft.Scope,
            current.Generation,
            current.Digest,
            draft.ObservedAt.ToUniversalTime(),
            draft.ExpiresAt.ToUniversalTime(),
            draft.ValidationContext,
            draft.ValidationDigest,
            CanonicalizePayload(draft.PayloadJson));

        var bytes = WriteEnvelope(observation);
        if (bytes.Length > MaximumFileBytes)
            throw new InvalidOperationException("Observation envelope exceeds its byte bound.");

        Directory.CreateDirectory(Root);
        try
        {
            _ = RecoverStaleTemporaryFiles(effectiveNow, DefaultTemporaryLifetime);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A stale temporary file left by an interrupted writer is harmless to the next write.
        }
        AtomicFile.Write(PathFor(observation.Origin, observation.Scope), bytes);
        return observation;
    }

    /// <summary>Queries one observation for the current catalog generation without side effects.
    /// A missing file or a payload bound to another generation is unknown; an unreadable or
    /// invalid file is corrupt; an expired observation is stale with its age and payload.</summary>
    internal ModuleObservationQueryResult Query(
        string origin,
        string scope,
        DateTimeOffset? now = null)
    {
        if (!IsValidOrigin(origin))
            return new ModuleObservationQueryResult(
                ModuleObservationState.Unknown, null, null, "Observation origin is invalid.");
        if (!IsValidScope(scope))
            return new ModuleObservationQueryResult(
                ModuleObservationState.Unknown, null, null, "Observation scope is invalid.");
        if (!_catalog.TryOpen(out var current, out var catalogError) || current is null)
        {
            return new ModuleObservationQueryResult(
                ModuleObservationState.Unknown,
                null,
                null,
                $"The current catalog generation is unavailable: {catalogError}");
        }

        var effectiveNow = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var path = PathFor(origin, scope);
        if (!File.Exists(path))
        {
            return new ModuleObservationQueryResult(
                ModuleObservationState.Unknown,
                null,
                null,
                "No observation is recorded for this origin and scope.");
        }

        if (!TryReadObservation(path, out var observation, out var readError) || observation is null)
        {
            return new ModuleObservationQueryResult(
                ModuleObservationState.Corrupt, null, null, readError);
        }
        if (!string.Equals(observation.Origin, origin, StringComparison.Ordinal)
            || !string.Equals(observation.Scope, scope, StringComparison.Ordinal))
        {
            return new ModuleObservationQueryResult(
                ModuleObservationState.Corrupt,
                null,
                null,
                "Observation identity does not match its requested origin and scope.");
        }
        if (!string.Equals(observation.Generation, current.Generation, StringComparison.Ordinal)
            || !string.Equals(observation.GenerationDigest, current.Digest, StringComparison.Ordinal))
        {
            return new ModuleObservationQueryResult(
                ModuleObservationState.Unknown,
                null,
                null,
                "Observation is bound to a different catalog generation.");
        }

        var age = effectiveNow - observation.ObservedAt;
        if (age < TimeSpan.Zero)
            age = TimeSpan.Zero;
        var state = effectiveNow < observation.ExpiresAt
            ? ModuleObservationState.Fresh
            : ModuleObservationState.Stale;
        return new ModuleObservationQueryResult(state, observation, age, null);
    }

    /// <summary>Removes temporary files left behind by an interrupted atomic write. Only the
    /// store's own sibling temporary names older than <paramref name="minimumAge"/> are removed;
    /// observation files are never repaired or deleted by recovery.</summary>
    internal int RecoverStaleTemporaryFiles(
        DateTimeOffset? now = null,
        TimeSpan? minimumAge = null)
    {
        var threshold = minimumAge ?? DefaultTemporaryLifetime;
        if (threshold < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(minimumAge));
        if (!Directory.Exists(Root))
            return 0;

        var effectiveNow = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var removed = 0;
        try
        {
            foreach (var path in Directory.EnumerateFiles(Root, ".re-*.tmp", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var writtenAt = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
                    if (effectiveNow - writtenAt < threshold)
                        continue;
                    File.Delete(path);
                    removed++;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return removed;
        }
        return removed;
    }

    private static void ValidateDraft(ModuleObservationDraft draft)
    {
        if (!IsValidOrigin(draft.Origin))
            throw new ArgumentException("Observation origin is invalid.", nameof(draft));
        if (!IsValidScope(draft.Scope))
            throw new ArgumentException("Observation scope is invalid.", nameof(draft));
        if (draft.Generation is null || !ModuleCatalogStore.IsSafeGeneration(draft.Generation))
            throw new ArgumentException("Observation catalog generation id is invalid.", nameof(draft));
        if (!ModuleCatalogReadModel.IsDigest(draft.GenerationDigest))
            throw new ArgumentException("Observation catalog generation digest is invalid.", nameof(draft));
        if (string.IsNullOrWhiteSpace(draft.ValidationContext)
            || draft.ValidationContext.Length > MaximumValidationContextLength
            || draft.ValidationContext.Any(char.IsControl))
        {
            throw new ArgumentException("Observation validation context is invalid.", nameof(draft));
        }
        if (!ModuleCatalogReadModel.IsDigest(draft.ValidationDigest))
            throw new ArgumentException("Observation validation digest is invalid.", nameof(draft));
    }

    private static string CanonicalizePayload(string? payloadJson)
    {
        if (payloadJson is null)
            throw new ArgumentException("Observation payload is required.", nameof(payloadJson));
        if (Encoding.UTF8.GetByteCount(payloadJson) > MaximumPayloadBytes)
            throw new ArgumentException(
                $"Observation payload exceeds the {MaximumPayloadBytes}-byte limit.", nameof(payloadJson));

        try
        {
            using var document = JsonDocument.Parse(payloadJson, new JsonDocumentOptions { MaxDepth = 32 });
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
            {
                document.RootElement.WriteTo(writer);
            }
            var bytes = buffer.WrittenSpan.ToArray();
            if (bytes.Length > MaximumPayloadBytes)
                throw new ArgumentException(
                    $"Observation payload exceeds the {MaximumPayloadBytes}-byte limit.", nameof(payloadJson));
            return Encoding.UTF8.GetString(bytes);
        }
        catch (JsonException exception)
        {
            throw new ArgumentException("Observation payload is not valid JSON.", nameof(payloadJson), exception);
        }
    }

    private static byte[] WriteEnvelope(ModuleObservation observation)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", observation.SchemaVersion);
            writer.WriteString("origin", observation.Origin);
            writer.WriteString("scope", observation.Scope);
            writer.WriteString("generation", observation.Generation);
            writer.WriteString("generationDigest", observation.GenerationDigest);
            writer.WriteString("observedAt", FormatTimestamp(observation.ObservedAt));
            writer.WriteString("expiresAt", FormatTimestamp(observation.ExpiresAt));
            writer.WriteString("validationContext", observation.ValidationContext);
            writer.WriteString("validationDigest", observation.ValidationDigest);
            writer.WritePropertyName("payload");
            writer.WriteRawValue(observation.PayloadJson, skipInputValidation: false);
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    private static bool TryReadObservation(
        string path,
        out ModuleObservation? observation,
        out string? error)
    {
        observation = null;
        error = null;
        try
        {
            var bytes = RegularFile.ReadAllBytes(path, MaximumFileBytes);
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schemaVersion", out var schema)
                || schema.GetInt32() != CurrentSchemaVersion)
            {
                error = "Observation schema is unsupported.";
                return false;
            }

            var origin = root.GetProperty("origin").GetString();
            var scope = root.GetProperty("scope").GetString();
            var generation = root.GetProperty("generation").GetString();
            var generationDigest = root.GetProperty("generationDigest").GetString();
            var observedAtText = root.GetProperty("observedAt").GetString();
            var expiresAtText = root.GetProperty("expiresAt").GetString();
            var validationContext = root.GetProperty("validationContext").GetString();
            var validationDigest = root.GetProperty("validationDigest").GetString();
            if (!IsValidOrigin(origin)
                || !IsValidScope(scope)
                || generation is null
                || !ModuleCatalogStore.IsSafeGeneration(generation)
                || !ModuleCatalogReadModel.IsDigest(generationDigest)
                || !TryParseTimestamp(observedAtText, out var observedAt)
                || !TryParseTimestamp(expiresAtText, out var expiresAt)
                || expiresAt <= observedAt
                || string.IsNullOrWhiteSpace(validationContext)
                || validationContext.Length > MaximumValidationContextLength
                || validationContext.Any(char.IsControl)
                || !ModuleCatalogReadModel.IsDigest(validationDigest))
            {
                error = "Observation fields are invalid or out of bounds.";
                return false;
            }

            var payloadElement = root.GetProperty("payload");
            if (payloadElement.ValueKind == JsonValueKind.Undefined)
            {
                error = "Observation payload is missing.";
                return false;
            }
            var payloadJson = payloadElement.GetRawText();
            if (Encoding.UTF8.GetByteCount(payloadJson) > MaximumPayloadBytes)
            {
                error = "Observation payload exceeds its byte bound.";
                return false;
            }

            observation = new ModuleObservation(
                CurrentSchemaVersion,
                origin!,
                scope!,
                generation,
                generationDigest!,
                observedAt,
                expiresAt,
                validationContext!,
                validationDigest!,
                payloadJson);
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or InvalidOperationException
            or KeyNotFoundException
            or FormatException)
        {
            error = $"Observation could not be read: {exception.Message}";
            return false;
        }
    }

    private string PathFor(string origin, string scope)
    {
        var identity = Encoding.UTF8.GetBytes($"v{CurrentSchemaVersion}\n{origin}\n{scope}");
        var hash = Convert.ToHexStringLower(SHA256.HashData(identity));
        return Path.Combine(Root, hash + ".json");
    }

    internal static bool IsValidOrigin(string? value) =>
        IsIdentifier(value, MaximumOriginLength);

    internal static bool IsValidScope(string? value) =>
        IsIdentifier(value, MaximumScopeLength);

    private static bool IsIdentifier(string? value, int maximum) =>
        value is { Length: > 0 }
        && value.Length <= maximum
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.' or ':');

    private static string FormatTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static bool TryParseTimestamp(string? value, out DateTimeOffset timestamp)
    {
        timestamp = default;
        if (string.IsNullOrEmpty(value) || value.Length > 64)
            return false;
        if (!DateTimeOffset.TryParseExact(
                value,
                "O",
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsed)
            || parsed.Offset != TimeSpan.Zero)
        {
            return false;
        }
        timestamp = parsed.ToUniversalTime();
        return true;
    }
}
