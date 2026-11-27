using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Re.Modules;

/// <summary>One revoked module identity. An entry may revoke every version of an id, one version,
/// one assembly digest, or an exact version-plus-digest pair. Reason is required so a refusal tells
/// the operator why the package was withdrawn.</summary>
public sealed record ModuleRevocationEntry(
    string Id,
    string? Version = null,
    string? Sha256 = null,
    string? Reason = null);

/// <summary>The on-disk signed revocation list. The signature covers the canonical text of the
/// schema, timestamps and every entry; the JSON framing is not trusted.</summary>
public sealed record ModuleRevocationDocument(
    int SchemaVersion = 1,
    string Kind = ModuleRevocationList.Kind,
    DateTimeOffset IssuedAt = default,
    DateTimeOffset ExpiresAt = default,
    IReadOnlyList<ModuleRevocationEntry>? Revoked = null,
    string SignatureAlgorithm = ModuleTrustVerifier.SignatureAlgorithm,
    string? Signature = null)
{
    /// <summary>The exact text a revocation signature covers.</summary>
    public string Canonical()
    {
        var builder = new StringBuilder();
        builder.Append(Kind).Append('\n')
            .Append(SchemaVersion.ToString(CultureInfo.InvariantCulture)).Append('\n')
            .Append(IssuedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))
            .Append('\n')
            .Append(ExpiresAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))
            .Append('\n');
        foreach (var entry in (Revoked ?? [])
                     .OrderBy(entry => entry.Id, StringComparer.Ordinal)
                     .ThenBy(entry => entry.Version ?? string.Empty, StringComparer.Ordinal)
                     .ThenBy(entry => entry.Sha256 ?? string.Empty, StringComparer.Ordinal)
                     .ThenBy(entry => entry.Reason ?? string.Empty, StringComparer.Ordinal))
        {
            builder.Append(entry.Id).Append('\t')
                .Append(entry.Version ?? string.Empty).Append('\t')
                .Append(entry.Sha256 ?? string.Empty).Append('\t')
                .Append(entry.Reason ?? string.Empty).Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>The canonical UTF-8 bytes.</summary>
    public byte[] CanonicalBytes() => Encoding.UTF8.GetBytes(Canonical());
}

/// <summary>A loaded revocation list and the freshness evidence the audit and loader report.</summary>
public sealed record ModuleRevocationList(
    ModuleRevocationDocument Document,
    string Source,
    bool Stale)
{
    /// <summary>The on-disk kind marker, so a revocation file cannot be confused with another
    /// signed document.</summary>
    public const string Kind = "re.module-revocations";

    /// <summary>The newest schema this host understands.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>Reads and verifies a revocation document. A configured path is required to exist:
    /// a missing or unreadable revocation file is a configuration failure, not "nothing revoked".
    /// Returns null with a diagnostic on failure.</summary>
    public static ModuleRevocationList? Load(
        string path,
        ECDsa? key,
        string? keyError,
        TimeSpan offlineGrace,
        DateTimeOffset now,
        out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "No module revocation path is configured.";
            return null;
        }

        ModuleRevocationDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<ModuleRevocationDocument>(
                File.ReadAllText(path),
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                });
        }
        catch (Exception exception) when (exception is IOException
            or JsonException
            or UnauthorizedAccessException)
        {
            error = $"Module revocation list '{path}' could not be read: {exception.Message}";
            return null;
        }

        if (document is null)
        {
            error = $"Module revocation list '{path}' is empty.";
            return null;
        }

        if (!string.Equals(document.Kind, Kind, StringComparison.Ordinal)
            || document.SchemaVersion != CurrentSchemaVersion)
        {
            error = $"Module revocation list '{path}' declares kind '{document.Kind}' schema "
                + $"{document.SchemaVersion}; this host speaks '{Kind}' schema "
                + $"{CurrentSchemaVersion}.";
            return null;
        }

        if (document.IssuedAt == default || document.ExpiresAt == default)
        {
            error = $"Module revocation list '{path}' must carry issuedAt and expiresAt.";
            return null;
        }

        if (document.ExpiresAt <= document.IssuedAt)
        {
            error = $"Module revocation list '{path}' expires before it was issued.";
            return null;
        }

        if (!string.Equals(
                document.SignatureAlgorithm,
                ModuleTrustVerifier.SignatureAlgorithm,
                StringComparison.OrdinalIgnoreCase))
        {
            error = $"Module revocation list '{path}' uses signature algorithm "
                + $"'{document.SignatureAlgorithm}'; this host speaks "
                + $"'{ModuleTrustVerifier.SignatureAlgorithm}'.";
            return null;
        }

        if (key is null)
        {
            error = $"Module revocation list '{path}' cannot be verified: "
                + (keyError ?? "no module trust public key is configured.");
            return null;
        }

        var signatureError = ModuleTrustVerifier.VerifySignature(
            key,
            document.CanonicalBytes(),
            document.Signature);
        if (signatureError is not null)
        {
            error = $"Module revocation list '{path}' signature is invalid: {signatureError}";
            return null;
        }

        var entries = document.Revoked ?? [];
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            if (string.IsNullOrWhiteSpace(entry.Id))
            {
                error = $"Module revocation list '{path}' entry {index} needs an id.";
                return null;
            }

            if (!string.IsNullOrWhiteSpace(entry.Sha256)
                && (entry.Sha256.Length != 64
                    || !entry.Sha256.All(char.IsAsciiHexDigit)))
            {
                error = $"Module revocation list '{path}' entry {index} has an invalid sha256.";
                return null;
            }
        }

        if (offlineGrace < TimeSpan.Zero)
        {
            error = $"Module revocation list '{path}' has a negative offline grace period.";
            return null;
        }

        var stale = document.ExpiresAt + offlineGrace < now;
        return new ModuleRevocationList(document, path, stale);
    }

    /// <summary>Returns the matching revocation reason, or null when the module is not revoked. An
    /// id-only entry revokes every version; an optional version and digest narrow the selector. A
    /// digest selector matches only a manifest that declared its digest.</summary>
    public string? Match(string id, string version, string? sha256)
    {
        foreach (var entry in Document.Revoked ?? [])
        {
            if (!string.Equals(entry.Id, id, StringComparison.Ordinal))
                continue;
            if (!string.IsNullOrWhiteSpace(entry.Version)
                && !string.Equals(entry.Version, version, StringComparison.Ordinal))
                continue;
            if (!string.IsNullOrWhiteSpace(entry.Sha256)
                && !string.Equals(
                    entry.Sha256,
                    sha256,
                    StringComparison.OrdinalIgnoreCase))
                continue;

            var reason = string.IsNullOrWhiteSpace(entry.Reason)
                ? "the publisher withdrew this package"
                : entry.Reason.Trim();
            return $"is revoked by metadata issued "
                + $"{Document.IssuedAt.ToUniversalTime():yyyy-MM-dd}: {reason}";
        }

        return null;
    }
}
