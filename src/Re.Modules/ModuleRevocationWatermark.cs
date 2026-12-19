using Re.GameKit;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Re.Modules;

/// <summary>The durable per-domain revocation ordering record. It binds the highest accepted
/// sequence to its canonical unsigned-body digest and issued-at timestamp so a replayed older
/// document, or a different document at the same sequence, cannot roll revocation forward.</summary>
internal sealed record ModuleRevocationWatermark(
    string Domain,
    long Sequence,
    DateTimeOffset IssuedAt,
    string Digest)
{
    internal const int SchemaVersion = 1;
    internal const string Kind = "rook-revocation-watermark";
    private static readonly string[] ExactFields =
        ["digest", "domain", "issuedAt", "schemaVersion", "sequence"];

    internal static ModuleRevocationWatermark FromDocument(ModuleRevocationDocument document) =>
        new(
            document.Domain,
            document.Sequence,
            document.IssuedAt,
            ModuleRevocationV2.ComputeDigest(document.ToV2Document()));

    internal static ModuleRevocationWatermark FromDocument(ModuleRevocationV2Document document) =>
        new(
            document.Domain,
            document.Sequence,
            document.IssuedAt,
            ModuleRevocationV2.ComputeDigest(document));

    /// <summary>Reads the watermark. A missing file is an empty starting point; an existing
    /// unreadable, non-object, duplicate-property, unknown-field or malformed document fails
    /// closed with a diagnostic.</summary>
    internal static bool TryRead(
        string path,
        out ModuleRevocationWatermark? watermark,
        out string? error)
    {
        watermark = null;
        error = null;
        if (!File.Exists(path))
            return true;
        try
        {
            var text = RegularFile.ReadAllText(path, 4096);
            if (!StrictJson.TryParseObject(
                    text,
                    $"revocation watermark '{path}'",
                    out var document,
                    out var shapeError))
            {
                error = shapeError;
                return false;
            }
            using (document)
            {
                var root = document!.RootElement;
                var names = root.EnumerateObject().Select(property => property.Name).ToArray();
                if (!names.SequenceEqual(ExactFields, StringComparer.Ordinal))
                {
                    error = $"revocation watermark '{path}' must contain exactly "
                        + $"{string.Join(", ", ExactFields)}.";
                    return false;
                }
                if (!root.TryGetProperty("schemaVersion", out var schemaElement)
                    || schemaElement.ValueKind != JsonValueKind.Number
                    || !schemaElement.TryGetInt32(out var schema)
                    || schema != SchemaVersion)
                {
                    error = $"revocation watermark '{path}' has an unsupported schemaVersion.";
                    return false;
                }
                if (!root.TryGetProperty("domain", out var domainElement)
                    || domainElement.ValueKind != JsonValueKind.String)
                {
                    error = $"revocation watermark '{path}' has no domain.";
                    return false;
                }
                var domain = domainElement.GetString() ?? string.Empty;
                if (!ModuleRevocationV2.IsCanonicalDomain(domain))
                {
                    error = $"revocation watermark '{path}' has an invalid domain.";
                    return false;
                }
                if (!root.TryGetProperty("sequence", out var sequenceElement)
                    || sequenceElement.ValueKind != JsonValueKind.Number
                    || !sequenceElement.TryGetInt64(out var sequence)
                    || sequence < 1)
                {
                    error = $"revocation watermark '{path}' has an invalid sequence.";
                    return false;
                }
                if (!root.TryGetProperty("issuedAt", out var issuedElement)
                    || issuedElement.ValueKind != JsonValueKind.String
                    || !DateTimeOffset.TryParseExact(
                        issuedElement.GetString(),
                        ModuleRevocationV2.TimestampFormat,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out var issuedAt))
                {
                    error = $"revocation watermark '{path}' has an invalid issuedAt.";
                    return false;
                }
                if (!root.TryGetProperty("digest", out var digestElement)
                    || digestElement.ValueKind != JsonValueKind.String
                    || digestElement.GetString() is not { } digest
                    || !ModuleRevocationV2.IsLowerHexDigest(digest))
                {
                    error = $"revocation watermark '{path}' has an invalid digest.";
                    return false;
                }

                watermark = new ModuleRevocationWatermark(domain, sequence, issuedAt, digest);
                return true;
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            error = $"revocation watermark '{path}' could not be read: {exception.Message}";
            return false;
        }
    }

    /// <summary>True when the durable watermark already records this exact domain, sequence and
    /// canonical unsigned-body digest, so no rewrite is needed.</summary>
    internal static bool Matches(
        ModuleRevocationWatermark? existing,
        ModuleRevocationWatermark current) =>
        existing is not null
        && existing.Sequence == current.Sequence
        && string.Equals(existing.Domain, current.Domain, StringComparison.Ordinal)
        && string.Equals(existing.Digest, current.Digest, StringComparison.Ordinal);

    /// <summary>Checks whether <paramref name="current"/> may be accepted after
    /// <paramref name="existing"/>. <paramref name="conflict"/> distinguishes a different
    /// document at an existing or lower ordering point from a plain replay of an older issued-at
    /// document, so callers can refuse conflicts even when a cache exists.</summary>
    internal static bool TryAdvance(
        ModuleRevocationWatermark current,
        ModuleRevocationWatermark? existing,
        out bool conflict,
        out string? error)
    {
        conflict = false;
        error = null;
        if (existing is null)
            return true;

        if (!string.Equals(current.Domain, existing.Domain, StringComparison.Ordinal))
        {
            conflict = true;
            error = $"revocation watermark domain '{existing.Domain}' does not match document domain "
                + $"'{current.Domain}'.";
            return false;
        }

        if (current.Sequence < existing.Sequence)
        {
            error = $"revocation sequence {current.Sequence} is older than the recorded "
                + $"watermark sequence {existing.Sequence} for domain '{existing.Domain}'.";
            return false;
        }

        if (current.Sequence == existing.Sequence)
        {
            if (string.Equals(current.Digest, existing.Digest, StringComparison.Ordinal))
                return true;
            if (current.IssuedAt < existing.IssuedAt)
            {
                error = $"revocation document issued at {current.IssuedAt:O} is older than the recorded "
                    + $"watermark {existing.IssuedAt:O} at sequence {existing.Sequence}.";
                return false;
            }
            conflict = true;
            error = $"revocation document conflicts with the recorded watermark at sequence "
                + $"{existing.Sequence} for domain '{existing.Domain}'.";
            return false;
        }

        if (current.IssuedAt < existing.IssuedAt)
        {
            conflict = true;
            error = $"revocation document sequence {current.Sequence} is older than the recorded "
                + $"watermark {existing.IssuedAt:O} at sequence {existing.Sequence}.";
            return false;
        }

        return true;
    }

    internal static bool TryWrite(
        string path,
        ModuleRevocationWatermark watermark,
        out string? error)
    {
        error = null;
        if (!ModuleRevocationV2.IsCanonicalDomain(watermark.Domain)
            || watermark.Sequence < 1
            || !ModuleRevocationV2.IsLowerHexDigest(watermark.Digest))
        {
            error = "revocation watermark is malformed and cannot be persisted.";
            return false;
        }

        try
        {
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            var json = "{"
                + $"\"digest\":\"{watermark.Digest}\","
                + $"\"domain\":\"{watermark.Domain}\","
                + $"\"issuedAt\":\"{ModuleRevocationV2.FormatTimestamp(watermark.IssuedAt)}\","
                + $"\"schemaVersion\":{SchemaVersion},"
                + $"\"sequence\":{watermark.Sequence.ToString(CultureInfo.InvariantCulture)}"
                + "}\n";
            AtomicFile.Write(path, Encoding.UTF8.GetBytes(json));
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or PathSafetyException)
        {
            error = $"revocation watermark '{path}' could not be persisted: {exception.Message}";
            return false;
        }
    }
}
