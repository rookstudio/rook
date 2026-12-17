using System.Buffers;
using System.Globalization;
using System.Text.Json;

namespace Re.Host.Sandbox;

/// <summary>Host-owned durable per-domain revocation watermark store and canonical domain
/// lock-order coordinator. State is keyed only by trust domain under the host-owned root, so all
/// profiles and containers sharing that root observe one monotonic sequence per domain. Admission
/// and checks fail closed on malformed, oversized, duplicate, contradictory or busy state. Locks
/// are short-lived: callers must dispose a lock scope before any guest or other async work.</summary>
internal sealed class SandboxRevocationState
{
    private const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";
    private readonly string _root;
    private readonly HashSet<string>? _knownDomains;
    private readonly SandboxDomainLockCoordinator _locks;

    internal SandboxRevocationState(
        string root,
        IReadOnlyCollection<string>? knownDomains = null,
        TimeSpan? lockTimeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        if (knownDomains is not null)
        {
            _knownDomains = new HashSet<string>(StringComparer.Ordinal);
            foreach (var domain in knownDomains)
            {
                if (!SandboxRevocationDomain.IsValid(domain))
                {
                    throw new ArgumentException(
                        $"Invalid revocation domain '{domain}'.",
                        nameof(knownDomains));
                }

                _knownDomains.Add(domain);
            }
        }

        _locks = new SandboxDomainLockCoordinator(_root, lockTimeout);
        Directory.CreateDirectory(Path.Combine(_root, SandboxRevocationPaths.DirectoryName));
    }

    /// <summary>Acquires all distinct supplied domains in ascending ordinal id order. Invalid or
    /// unregistered domains are refused before any lock is taken; partial acquisition is released
    /// in reverse order on timeout.</summary>
    internal SandboxRevocationLockResult AcquireDomains(IEnumerable<string> domains)
    {
        ArgumentNullException.ThrowIfNull(domains);
        var requested = new List<string>();
        foreach (var domain in domains)
        {
            if (!IsKnownDomain(domain))
            {
                return SandboxRevocationLockResult.Denied(new(
                    SandboxRevocationRefusalReason.UnknownDomain,
                    "revocation domain is unknown or invalid"));
            }

            requested.Add(domain!);
        }

        return _locks.Acquire(requested);
    }

    /// <summary>Admits revocation metadata for its trust domain under that domain's exclusive
    /// lock. Identical sequence+digest is idempotent; rollback, contradictory content, clock
    /// regression, future issue time and expiry (without grace) are refused.</summary>
    internal SandboxRevocationAcceptResult Accept(
        SandboxRevocationMetadata? metadata,
        DateTimeOffset now,
        DateTimeOffset? deploymentDeadline = null)
    {
        var validation = ValidateMetadata(metadata, out var normalized);
        if (validation is not null)
            return SandboxRevocationAcceptResult.Denied(validation);
        if (normalized is null)
        {
            return SandboxRevocationAcceptResult.Denied(new(
                SandboxRevocationRefusalReason.Invalid,
                "revocation metadata is missing"));
        }

        if (!IsKnownDomain(normalized.Domain))
        {
            return SandboxRevocationAcceptResult.Denied(new(
                SandboxRevocationRefusalReason.UnknownDomain,
                "revocation domain is unknown or invalid"));
        }

        var acquired = _locks.Acquire([normalized.Domain]);
        if (!acquired.Succeeded)
            return SandboxRevocationAcceptResult.Denied(acquired.Refusal!);
        using var held = acquired.Scope!;
        return AcceptUnderLock(normalized, now, deploymentDeadline);
    }

    /// <summary>Admits revocation metadata while the caller already holds the domain lock in
    /// <paramref name="scope"/>. The scope must contain the metadata domain.</summary>
    internal SandboxRevocationAcceptResult AcceptLocked(
        SandboxRevocationLockScope? scope,
        SandboxRevocationMetadata? metadata,
        DateTimeOffset now,
        DateTimeOffset? deploymentDeadline = null)
    {
        var validation = ValidateMetadata(metadata, out var normalized);
        if (validation is not null)
            return SandboxRevocationAcceptResult.Denied(validation);
        if (normalized is null)
        {
            return SandboxRevocationAcceptResult.Denied(new(
                SandboxRevocationRefusalReason.Invalid,
                "revocation metadata is missing"));
        }

        if (!IsKnownDomain(normalized.Domain))
        {
            return SandboxRevocationAcceptResult.Denied(new(
                SandboxRevocationRefusalReason.UnknownDomain,
                "revocation domain is unknown or invalid"));
        }

        if (scope is null || !scope.Contains(normalized.Domain))
        {
            return SandboxRevocationAcceptResult.Denied(new(
                SandboxRevocationRefusalReason.Invalid,
                "revocation domain lock is not held"));
        }

        return AcceptUnderLock(normalized, now, deploymentDeadline);
    }

    /// <summary>Reads the durable watermark for a domain under its exclusive lock.</summary>
    internal SandboxRevocationReadResult Read(string? domain)
    {
        if (!IsKnownDomain(domain))
        {
            return SandboxRevocationReadResult.Denied(new(
                SandboxRevocationRefusalReason.UnknownDomain,
                "revocation domain is unknown or invalid"));
        }

        var acquired = _locks.Acquire([domain!]);
        if (!acquired.Succeeded)
            return SandboxRevocationReadResult.Denied(acquired.Refusal!);
        using var held = acquired.Scope!;
        return ReadUnderLock(domain!);
    }

    /// <summary>Reads the durable watermark while the caller already holds the domain lock.</summary>
    internal SandboxRevocationReadResult ReadLocked(SandboxRevocationLockScope? scope, string? domain)
    {
        if (!IsKnownDomain(domain))
        {
            return SandboxRevocationReadResult.Denied(new(
                SandboxRevocationRefusalReason.UnknownDomain,
                "revocation domain is unknown or invalid"));
        }

        if (scope is null || !scope.Contains(domain))
        {
            return SandboxRevocationReadResult.Denied(new(
                SandboxRevocationRefusalReason.Invalid,
                "revocation domain lock is not held"));
        }

        return ReadUnderLock(domain!);
    }

    /// <summary>Checks freshness and optional module revocation for a domain under its exclusive
    /// lock. Missing, malformed, expired, revoked or future-issued state fails closed.</summary>
    internal SandboxRevocationCheckResult Check(
        string? domain,
        string? moduleId,
        DateTimeOffset now,
        DateTimeOffset? deploymentDeadline = null)
    {
        if (!IsKnownDomain(domain))
        {
            return SandboxRevocationCheckResult.Denied(new(
                SandboxRevocationRefusalReason.UnknownDomain,
                "revocation domain is unknown or invalid"));
        }

        if (moduleId is not null
            && !SandboxFieldValidation.IsField(moduleId, SandboxRevocationPolicy.MaxRevokedIdBytes))
        {
            return SandboxRevocationCheckResult.Denied(new(
                SandboxRevocationRefusalReason.Invalid,
                "revocation module id is invalid"));
        }

        var acquired = _locks.Acquire([domain!]);
        if (!acquired.Succeeded)
            return SandboxRevocationCheckResult.Denied(acquired.Refusal!);
        using var held = acquired.Scope!;
        return CheckUnderLock(domain!, moduleId, now, deploymentDeadline);
    }

    /// <summary>Checks freshness and optional module revocation while the caller holds all
    /// relevant domain locks. This is the revalidation hook for the final dispatch section.</summary>
    internal SandboxRevocationCheckResult CheckLocked(
        SandboxRevocationLockScope? scope,
        string? domain,
        string? moduleId,
        DateTimeOffset now,
        DateTimeOffset? deploymentDeadline = null)
    {
        if (!IsKnownDomain(domain))
        {
            return SandboxRevocationCheckResult.Denied(new(
                SandboxRevocationRefusalReason.UnknownDomain,
                "revocation domain is unknown or invalid"));
        }

        if (moduleId is not null
            && !SandboxFieldValidation.IsField(moduleId, SandboxRevocationPolicy.MaxRevokedIdBytes))
        {
            return SandboxRevocationCheckResult.Denied(new(
                SandboxRevocationRefusalReason.Invalid,
                "revocation module id is invalid"));
        }

        if (scope is null || !scope.Contains(domain))
        {
            return SandboxRevocationCheckResult.Denied(new(
                SandboxRevocationRefusalReason.Invalid,
                "revocation domain lock is not held"));
        }

        return CheckUnderLock(domain!, moduleId, now, deploymentDeadline);
    }

    private SandboxRevocationAcceptResult AcceptUnderLock(
        SandboxRevocationMetadata metadata,
        DateTimeOffset now,
        DateTimeOffset? deploymentDeadline)
    {
        now = now.ToUniversalTime();
        SandboxRevocationWatermark? previous;
        try
        {
            previous = ReadState(metadata.Domain);
        }
        catch (Exception exception) when (IsMalformedState(exception))
        {
            return SandboxRevocationAcceptResult.Denied(new(
                SandboxRevocationRefusalReason.Invalid,
                "revocation state is malformed"));
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            return SandboxRevocationAcceptResult.Denied(new(
                SandboxRevocationRefusalReason.Unavailable,
                "revocation state is unavailable"));
        }

        if (previous is not null)
        {
            if (metadata.Sequence < previous.Sequence)
            {
                return SandboxRevocationAcceptResult.Denied(new(
                    SandboxRevocationRefusalReason.RolledBack,
                    "revocation sequence rolled back"));
            }

            if (metadata.Sequence == previous.Sequence)
            {
                if (!string.Equals(metadata.Digest, previous.Digest, StringComparison.Ordinal))
                {
                    return SandboxRevocationAcceptResult.Denied(new(
                        SandboxRevocationRefusalReason.Changed,
                        "revocation sequence changed digest"));
                }

                if (!SameContent(previous, metadata))
                {
                    return SandboxRevocationAcceptResult.Denied(new(
                        SandboxRevocationRefusalReason.Changed,
                        "revocation sequence has contradictory content"));
                }

                return SandboxRevocationAcceptResult.Existing(previous);
            }

            if (metadata.IssuedAt < previous.IssuedAt)
            {
                return SandboxRevocationAcceptResult.Denied(new(
                    SandboxRevocationRefusalReason.Clock,
                    "revocation issuedAt regressed"));
            }
        }

        if (metadata.IssuedAt > now
            && metadata.IssuedAt - now > SandboxRevocationPolicy.ClockSkew)
        {
            return SandboxRevocationAcceptResult.Denied(new(
                SandboxRevocationRefusalReason.Clock,
                "revocation issuedAt is in the future"));
        }

        var deadline = deploymentDeadline?.ToUniversalTime();
        var effectiveDeadline = metadata.ExpiresAt;
        if (deadline is { } configured && configured < effectiveDeadline)
            effectiveDeadline = configured;
        if (now >= effectiveDeadline)
        {
            return SandboxRevocationAcceptResult.Denied(new(
                SandboxRevocationRefusalReason.Expired,
                "revocation metadata is expired with no grace"));
        }

        var watermark = new SandboxRevocationWatermark(
            metadata.Domain,
            metadata.Sequence,
            metadata.Digest,
            metadata.IssuedAt,
            metadata.ExpiresAt,
            metadata.Revoked,
            deadline);
        try
        {
            WriteState(watermark);
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            return SandboxRevocationAcceptResult.Denied(new(
                SandboxRevocationRefusalReason.Unavailable,
                "revocation state could not be persisted"));
        }

        return SandboxRevocationAcceptResult.Accepted(watermark);
    }

    private SandboxRevocationReadResult ReadUnderLock(string domain)
    {
        SandboxRevocationWatermark? watermark;
        try
        {
            watermark = ReadState(domain);
        }
        catch (Exception exception) when (IsMalformedState(exception))
        {
            return SandboxRevocationReadResult.Denied(new(
                SandboxRevocationRefusalReason.Invalid,
                "revocation state is malformed"));
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            return SandboxRevocationReadResult.Denied(new(
                SandboxRevocationRefusalReason.Unavailable,
                "revocation state is unavailable"));
        }

        if (watermark is null)
        {
            return SandboxRevocationReadResult.Denied(new(
                SandboxRevocationRefusalReason.Missing,
                "revocation watermark is missing"));
        }

        return SandboxRevocationReadResult.Success(watermark);
    }

    private SandboxRevocationCheckResult CheckUnderLock(
        string domain,
        string? moduleId,
        DateTimeOffset now,
        DateTimeOffset? deploymentDeadline)
    {
        var read = ReadUnderLock(domain);
        if (!read.Succeeded)
            return SandboxRevocationCheckResult.Denied(read.Refusal!);

        var watermark = read.Watermark!;
        now = now.ToUniversalTime();
        if (watermark.IssuedAt > now
            && watermark.IssuedAt - now > SandboxRevocationPolicy.ClockSkew)
        {
            return SandboxRevocationCheckResult.Denied(new(
                SandboxRevocationRefusalReason.Clock,
                "revocation issuedAt is in the future"));
        }

        var deadline = watermark.ExpiresAt;
        if (watermark.DeploymentDeadline is { } stored && stored < deadline)
            deadline = stored;
        if (deploymentDeadline is { } configured)
        {
            var normalized = configured.ToUniversalTime();
            if (normalized < deadline)
                deadline = normalized;
        }

        if (now >= deadline)
        {
            return SandboxRevocationCheckResult.Denied(new(
                SandboxRevocationRefusalReason.Expired,
                "revocation watermark is expired with no grace"));
        }

        if (moduleId is not null
            && watermark.Revoked.Contains(moduleId, StringComparer.Ordinal))
        {
            return SandboxRevocationCheckResult.Denied(new(
                SandboxRevocationRefusalReason.Revoked,
                "module is revoked in this trust domain"));
        }

        return SandboxRevocationCheckResult.Success(watermark);
    }

    private SandboxRevocationWatermark? ReadState(string domain)
    {
        var path = SandboxRevocationPaths.StatePath(_root, domain);
        if (!File.Exists(path))
            return null;
        var info = new FileInfo(path);
        if (info.Length > SandboxRevocationPolicy.MaxDocumentBytes)
        {
            throw new InvalidDataException(
                $"Revocation state '{path}' is {info.Length} bytes, above the {SandboxRevocationPolicy.MaxDocumentBytes}-byte bound.");
        }

        var bytes = File.ReadAllBytes(path);
        if (bytes.Length > SandboxRevocationPolicy.MaxDocumentBytes)
            throw new InvalidDataException($"Revocation state '{path}' is above its bound.");

        using var document = JsonDocument.Parse(
            bytes,
            new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = SandboxRevocationPolicy.MaxJsonDepth,
            });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Revocation state root is not an object.");

        var properties = ReadProperties(root);
        if (!properties.TryGetValue("schemaVersion", out var schemaElement)
            || schemaElement.ValueKind != JsonValueKind.Number
            || !schemaElement.TryGetInt32(out var schemaVersion)
            || schemaVersion != SandboxRevocationPolicy.SchemaVersion)
        {
            throw new InvalidDataException("Revocation state schema version is unsupported.");
        }

        var storedDomain = RequiredString(properties, "domain");
        if (!SandboxRevocationDomain.IsValid(storedDomain)
            || !string.Equals(storedDomain, domain, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Revocation state domain does not match its file.");
        }

        if (!properties.TryGetValue("sequence", out var sequenceElement)
            || sequenceElement.ValueKind != JsonValueKind.Number
            || !sequenceElement.TryGetInt64(out var sequence)
            || sequence < 1)
        {
            throw new InvalidDataException("Revocation state sequence is invalid.");
        }

        var digest = RequiredString(properties, "digest");
        if (!SandboxFieldValidation.IsDigest(digest))
            throw new InvalidDataException("Revocation state digest is invalid.");

        var issuedAt = RequiredTimestamp(properties, "issuedAt");
        var expiresAt = RequiredTimestamp(properties, "expiresAt");
        if (expiresAt <= issuedAt)
            throw new InvalidDataException("Revocation state expiry is not after issuedAt.");

        DateTimeOffset? deploymentDeadline = null;
        if (properties.TryGetValue("deploymentDeadline", out var deadlineElement))
        {
            if (deadlineElement.ValueKind != JsonValueKind.String
                || !deadlineElement.TryGetDateTimeOffset(out var parsedDeadline))
            {
                throw new InvalidDataException("Revocation state deployment deadline is invalid.");
            }

            deploymentDeadline = parsedDeadline.ToUniversalTime();
        }

        if (!properties.TryGetValue("revoked", out var revokedElement)
            || revokedElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Revocation state revoked list is missing.");
        }

        if (revokedElement.GetArrayLength() > SandboxRevocationPolicy.MaxRevokedEntries)
            throw new InvalidDataException("Revocation state revoked list is above its bound.");

        var revoked = new List<string>(revokedElement.GetArrayLength());
        string? previousId = null;
        foreach (var item in revokedElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Revocation state revoked id is not a string.");
            var id = item.GetString();
            if (!SandboxFieldValidation.IsField(id, SandboxRevocationPolicy.MaxRevokedIdBytes))
                throw new InvalidDataException("Revocation state revoked id is invalid.");
            if (previousId is not null
                && StringComparer.Ordinal.Compare(previousId, id) >= 0)
            {
                throw new InvalidDataException(
                    "Revocation state revoked list contains duplicate or unsorted ids.");
            }

            previousId = id;
            revoked.Add(id!);
        }

        return new SandboxRevocationWatermark(
            storedDomain,
            sequence,
            digest,
            issuedAt,
            expiresAt,
            revoked.ToArray(),
            deploymentDeadline);
    }

    private void WriteState(SandboxRevocationWatermark watermark)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SandboxRevocationPolicy.SchemaVersion);
            writer.WriteString("domain", watermark.Domain);
            writer.WriteNumber("sequence", watermark.Sequence);
            writer.WriteString("digest", watermark.Digest);
            WriteTimestamp(writer, "issuedAt", watermark.IssuedAt);
            WriteTimestamp(writer, "expiresAt", watermark.ExpiresAt);
            if (watermark.DeploymentDeadline is { } deadline)
                WriteTimestamp(writer, "deploymentDeadline", deadline);
            writer.WritePropertyName("revoked");
            writer.WriteStartArray();
            foreach (var id in watermark.Revoked)
                writer.WriteStringValue(id);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        if (buffer.WrittenCount > SandboxRevocationPolicy.MaxDocumentBytes)
        {
            throw new IOException(
                $"Revocation state would be {buffer.WrittenCount} bytes, above the {SandboxRevocationPolicy.MaxDocumentBytes}-byte bound.");
        }

        SandboxFileOperationLedger.WriteAtomic(
            SandboxRevocationPaths.StatePath(_root, watermark.Domain),
            buffer.WrittenSpan);
    }

    private static Dictionary<string, JsonElement> ReadProperties(JsonElement root)
    {
        var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (!properties.TryAdd(property.Name, property.Value))
                throw new InvalidDataException("Revocation state contains a duplicate property.");
            if (property.Name is not ("schemaVersion"
                or "domain"
                or "sequence"
                or "digest"
                or "issuedAt"
                or "expiresAt"
                or "deploymentDeadline"
                or "revoked"))
            {
                throw new InvalidDataException("Revocation state contains an unknown property.");
            }
        }

        return properties;
    }

    private static string RequiredString(Dictionary<string, JsonElement> properties, string name)
    {
        if (!properties.TryGetValue(name, out var element)
            || element.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException($"Revocation state field '{name}' is missing or invalid.");
        }

        return element.GetString()!;
    }

    private static DateTimeOffset RequiredTimestamp(
        Dictionary<string, JsonElement> properties,
        string name)
    {
        if (!properties.TryGetValue(name, out var element)
            || element.ValueKind != JsonValueKind.String
            || !element.TryGetDateTimeOffset(out var value))
        {
            throw new InvalidDataException($"Revocation state timestamp '{name}' is missing or invalid.");
        }

        return value.ToUniversalTime();
    }

    private static void WriteTimestamp(Utf8JsonWriter writer, string name, DateTimeOffset value) =>
        writer.WriteString(
            name,
            value.ToUniversalTime().ToString(TimestampFormat, CultureInfo.InvariantCulture));

    private static SandboxRevocationRefusal? ValidateMetadata(
        SandboxRevocationMetadata? metadata,
        out SandboxRevocationMetadata? normalized)
    {
        normalized = null;
        if (metadata is null)
        {
            return new(
                SandboxRevocationRefusalReason.Invalid,
                "revocation metadata is missing");
        }

        if (!SandboxRevocationDomain.IsValid(metadata.Domain))
        {
            return new(
                SandboxRevocationRefusalReason.UnknownDomain,
                "revocation domain is unknown or invalid");
        }

        if (metadata.Sequence < 1)
        {
            return new(
                SandboxRevocationRefusalReason.Invalid,
                "revocation sequence must be at least one");
        }

        if (!SandboxFieldValidation.IsDigest(metadata.Digest))
        {
            return new(
                SandboxRevocationRefusalReason.Digest,
                "revocation digest is not canonical lowercase hex");
        }

        var issuedAt = metadata.IssuedAt.ToUniversalTime();
        var expiresAt = metadata.ExpiresAt.ToUniversalTime();
        if (expiresAt <= issuedAt)
        {
            return new(
                SandboxRevocationRefusalReason.Invalid,
                "revocation expiry must be after issuedAt");
        }

        if (metadata.Revoked is null)
        {
            return new(
                SandboxRevocationRefusalReason.Invalid,
                "revocation id list is missing");
        }

        if (metadata.Revoked.Count > SandboxRevocationPolicy.MaxRevokedEntries)
        {
            return new(
                SandboxRevocationRefusalReason.Invalid,
                "revocation id list is above its bound");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var revoked = new List<string>(metadata.Revoked.Count);
        foreach (var id in metadata.Revoked)
        {
            if (!SandboxFieldValidation.IsField(id, SandboxRevocationPolicy.MaxRevokedIdBytes))
            {
                return new(
                    SandboxRevocationRefusalReason.Invalid,
                    "revocation id is invalid or above its bound");
            }

            if (!seen.Add(id))
            {
                return new(
                    SandboxRevocationRefusalReason.Invalid,
                    "revocation id list contains duplicates");
            }

            revoked.Add(id);
        }

        revoked.Sort(StringComparer.Ordinal);
        normalized = metadata with
        {
            IssuedAt = issuedAt,
            ExpiresAt = expiresAt,
            Revoked = revoked.ToArray(),
        };
        return null;
    }

    private static bool SameContent(
        SandboxRevocationWatermark previous,
        SandboxRevocationMetadata metadata)
    {
        if (previous.IssuedAt != metadata.IssuedAt
            || previous.ExpiresAt != metadata.ExpiresAt
            || previous.Revoked.Count != metadata.Revoked.Count)
        {
            return false;
        }

        for (var index = 0; index < previous.Revoked.Count; index++)
        {
            if (!string.Equals(previous.Revoked[index], metadata.Revoked[index], StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private bool IsKnownDomain(string? domain) =>
        SandboxRevocationDomain.IsValid(domain)
        && (_knownDomains is null || _knownDomains.Contains(domain!));

    private static bool IsMalformedState(Exception exception) =>
        exception is InvalidDataException or JsonException;

    private static bool IsUnavailable(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or NotSupportedException;
}
