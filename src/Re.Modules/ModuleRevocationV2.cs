using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Re.Modules;

/// <summary>One trust domain in a signed enrollment statement. Namespaces are canonical
/// identifiers and may not overlap another namespace in the statement. Keys are lowercase
/// SHA-256 fingerprints of SubjectPublicKeyInfo.</summary>
internal sealed record ModuleDomainOwnership(
    string Domain,
    string Authority,
    IReadOnlyList<string> Namespaces,
    string PublisherKeySha256,
    string RevocationKeySha256);

/// <summary>A signed domain enrollment statement. The canonical unsigned body is every field
/// except <see cref="Signature"/>; signing and verification use
/// <see cref="ModuleRevocationV2.SignatureInputBytes"/> over that body.</summary>
internal sealed record ModuleDomainEnrollmentDocument(
    int SchemaVersion,
    string Kind,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<ModuleDomainOwnership> Domains,
    string SignatureAlgorithm,
    string? Signature = null);

/// <summary>One revoked module identity in a schema-2 revocation document. A null version or
/// digest is the wildcard for that dimension; reason is required text.</summary>
internal sealed record ModuleRevocationV2Entry(
    string Id,
    string? Version = null,
    string? Sha256 = null,
    string? Reason = null);

/// <summary>A signed schema-2 per-domain revocation document. Entries are stored in canonical
/// sorted order and the signature covers every field except <see cref="Signature"/>.</summary>
internal sealed record ModuleRevocationV2Document(
    int SchemaVersion,
    string Kind,
    string Domain,
    long Sequence,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    string Signer,
    IReadOnlyList<ModuleRevocationV2Entry> Revoked,
    string SignatureAlgorithm,
    string? Signature = null);

/// <summary>The verified evidence for one revocation document. A non-null instance means the
/// structure, canonical bytes, enrollment domain, namespace ownership, digest and signature all
/// matched. <see cref="Digest"/> is the lowercase SHA-256 of the canonical unsigned body.</summary>
internal sealed record ModuleRevocationV2Verification(
    ModuleRevocationV2Document Document,
    ModuleDomainOwnership Ownership,
    string Digest,
    string CanonicalUnsignedJson,
    bool SignatureVerified,
    bool DigestVerified);

/// <summary>Strict schema-2 domain enrollment and per-domain signed revocation foundation. The
/// canonical unsigned body is deterministic UTF-8 with ordinal-sorted object keys, no
/// whitespace, ASCII-only escapes and integer-only numbers. Inputs must be canonical and pass
/// exact-field, duplicate-key, bound, namespace and timestamp validation. Signatures are ECDSA
/// P-256/SHA-256 over <c>rook.module.revocation.v2\n</c> followed by the canonical unsigned body.
/// Freshness checks are explicit: callers supply the allowed future skew and deployment deadline,
/// and expiry is applied at the exact deadline with no implicit grace.</summary>
internal static class ModuleRevocationV2
{
    internal const int EnrollmentSchemaVersion = 1;
    internal const int RevocationSchemaVersion = 2;
    internal const string EnrollmentKind = "re.module-domain-enrollment";
    internal const string RevocationKind = "re.module-revocations";
    internal const string SignatureAlgorithm = ModuleTrustVerifier.SignatureAlgorithm;
    internal const string SignatureDomain = "rook.module.revocation.v2\n";
    internal const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";
    internal const string LauncherAuthority = "launcher";
    internal const string OfficialAuthority = "official";
    internal const string CommunityAuthority = "community";
    internal const string LauncherNamespace = "rook";

    internal const int MaxDocumentBytes = 512 * 1024;
    internal const int MaxJsonDepth = 8;
    internal const int MaxEnrollmentDomains = 256;
    internal const int MaxNamespacesPerDomain = 64;
    internal const int MaxRevokedEntries = 512;
    internal const int MaxDomainLength = 128;
    internal const int MaxNamespaceLength = 128;
    internal const int MaxModuleIdLength = 128;
    internal const int MaxVersionLength = 64;
    internal const int MaxReasonLength = 512;
    internal const int MaxSignatureLength = 512;
    internal const string P256Oid = "1.2.840.10045.3.1.7";

    private const string EnrollmentLabel = "domain enrollment";
    private const string RevocationLabel = "revocation document";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly byte[] SignatureDomainBytes = Encoding.UTF8.GetBytes(SignatureDomain);
    private static readonly string[] EnrollmentRootFields =
        ["domains", "expiresAt", "issuedAt", "kind", "schemaVersion", "signature", "signatureAlgorithm"];
    private static readonly string[] EnrollmentDomainFields =
        ["authority", "domain", "namespaces", "publisherKeySha256", "revocationKeySha256"];
    private static readonly string[] RevocationRootFields =
    [
        "domain", "expiresAt", "issuedAt", "kind", "revoked", "schemaVersion", "sequence",
        "signature", "signatureAlgorithm", "signer",
    ];
    private static readonly string[] RevocationEntryFields = ["id", "reason", "sha256", "version"];

    /// <summary>Parses and validates an enrollment document from canonical JSON bytes. The
    /// signature is structurally validated but cryptographic verification is performed by
    /// <see cref="VerifyEnrollment"/>. Returns null with a typed diagnostic on any refusal.</summary>
    internal static ModuleDomainEnrollmentDocument? LoadEnrollment(byte[] bytes, out string? error)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        error = null;
        if (ParseJson(bytes, EnrollmentLabel, out var parsed, out error) is false)
            return null;

        using (parsed)
        {
            ModuleDomainEnrollmentDocument document;
            try
            {
                document = ParseEnrollment(parsed!.RootElement);
            }
            catch (InvalidDataException exception)
            {
                error = $"{EnrollmentLabel}: {exception.Message}";
                return null;
            }

            var validation = ValidateEnrollment(document, requireSignature: true);
            if (validation is not null)
            {
                error = validation;
                return null;
            }

            var canonical = EmitEnrollmentBytes(document, includeSignature: true);
            if (!bytes.AsSpan().SequenceEqual(canonical))
            {
                error = $"{EnrollmentLabel}: JSON bytes are not in canonical form.";
                return null;
            }

            return document;
        }
    }

    /// <summary>Parses and validates an enrollment document from canonical JSON text.</summary>
    internal static ModuleDomainEnrollmentDocument? LoadEnrollment(string json, out string? error)
    {
        ArgumentNullException.ThrowIfNull(json);
        error = null;
        if (json.Length > MaxDocumentBytes)
        {
            error = $"{EnrollmentLabel}: JSON exceeds the {MaxDocumentBytes}-byte bound.";
            return null;
        }

        byte[] bytes;
        try
        {
            bytes = Utf8NoBom.GetBytes(json);
        }
        catch (EncoderFallbackException)
        {
            error = $"{EnrollmentLabel}: JSON text is not valid Unicode.";
            return null;
        }

        return LoadEnrollment(bytes, out error);
    }

    /// <summary>Parses and validates a schema-2 revocation document from canonical JSON bytes.
    /// The signature is structurally validated; enrollment, namespace, digest and signature
    /// verification are performed by <see cref="Verify"/>.</summary>
    internal static ModuleRevocationV2Document? LoadDocument(byte[] bytes, out string? error)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        error = null;
        if (ParseJson(bytes, RevocationLabel, out var parsed, out error) is false)
            return null;

        using (parsed)
        {
            ModuleRevocationV2Document document;
            try
            {
                document = ParseDocument(parsed!.RootElement);
            }
            catch (InvalidDataException exception)
            {
                error = $"{RevocationLabel}: {exception.Message}";
                return null;
            }

            var validation = ValidateDocument(document, requireSignature: true);
            if (validation is not null)
            {
                error = validation;
                return null;
            }

            var canonical = EmitDocumentBytes(document, includeSignature: true);
            if (!bytes.AsSpan().SequenceEqual(canonical))
            {
                error = $"{RevocationLabel}: JSON bytes are not in canonical form.";
                return null;
            }

            return document;
        }
    }

    /// <summary>Parses and validates a schema-2 revocation document from canonical JSON text.</summary>
    internal static ModuleRevocationV2Document? LoadDocument(string json, out string? error)
    {
        ArgumentNullException.ThrowIfNull(json);
        error = null;
        if (json.Length > MaxDocumentBytes)
        {
            error = $"{RevocationLabel}: JSON exceeds the {MaxDocumentBytes}-byte bound.";
            return null;
        }

        byte[] bytes;
        try
        {
            bytes = Utf8NoBom.GetBytes(json);
        }
        catch (EncoderFallbackException)
        {
            error = $"{RevocationLabel}: JSON text is not valid Unicode.";
            return null;
        }

        return LoadDocument(bytes, out error);
    }

    /// <summary>The canonical unsigned enrollment body: every field except signature, keys sorted
    /// ordinally, no whitespace, ASCII escapes and no signature property.</summary>
    internal static byte[] CanonicalUnsignedBytes(ModuleDomainEnrollmentDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        ThrowIfInvalid(ValidateEnrollment(document, requireSignature: false));
        return EmitEnrollmentBytes(document, includeSignature: false);
    }

    /// <summary>The canonical unsigned revocation body: every field except signature, keys sorted
    /// ordinally, no whitespace, ASCII escapes and no signature property.</summary>
    internal static byte[] CanonicalUnsignedBytes(ModuleRevocationV2Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        ThrowIfInvalid(ValidateDocument(document, requireSignature: false));
        return EmitDocumentBytes(document, includeSignature: false);
    }

    /// <summary>The canonical complete signed enrollment JSON, including the signature field.</summary>
    internal static byte[] CanonicalDocumentBytes(ModuleDomainEnrollmentDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        ThrowIfInvalid(ValidateEnrollment(document, requireSignature: true));
        return EmitEnrollmentBytes(document, includeSignature: true);
    }

    /// <summary>The canonical complete signed revocation JSON, including the signature field.</summary>
    internal static byte[] CanonicalDocumentBytes(ModuleRevocationV2Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        ThrowIfInvalid(ValidateDocument(document, requireSignature: true));
        return EmitDocumentBytes(document, includeSignature: true);
    }

    /// <summary>The domain-separated bytes a signature covers: the UTF-8 prefix
    /// <c>rook.module.revocation.v2\n</c> followed by the canonical unsigned body.</summary>
    internal static byte[] SignatureInputBytes(byte[] canonicalUnsignedBytes)
    {
        ArgumentNullException.ThrowIfNull(canonicalUnsignedBytes);
        if (canonicalUnsignedBytes.Length > MaxDocumentBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(canonicalUnsignedBytes),
                $"Canonical unsigned bytes exceed the {MaxDocumentBytes}-byte bound.");
        }

        var input = new byte[SignatureDomainBytes.Length + canonicalUnsignedBytes.Length];
        SignatureDomainBytes.CopyTo(input, 0);
        canonicalUnsignedBytes.CopyTo(input, SignatureDomainBytes.Length);
        return input;
    }

    /// <summary>The lowercase SHA-256 of an enrollment document's canonical unsigned body.</summary>
    internal static string ComputeDigest(ModuleDomainEnrollmentDocument document) =>
        Convert.ToHexStringLower(SHA256.HashData(CanonicalUnsignedBytes(document)));

    /// <summary>The lowercase SHA-256 of a revocation document's canonical unsigned body.</summary>
    internal static string ComputeDigest(ModuleRevocationV2Document document) =>
        Convert.ToHexStringLower(SHA256.HashData(CanonicalUnsignedBytes(document)));

    /// <summary>The stable lowercase SHA-256 of a public key's SubjectPublicKeyInfo.</summary>
    internal static string ComputeFingerprint(ECDsa publicKey)
    {
        ArgumentNullException.ThrowIfNull(publicKey);
        return ModuleTrustVerifier.ComputeSignerHash(publicKey);
    }

    /// <summary>Formats a timestamp in the one canonical UTC ISO-8601 form accepted by this
    /// schema: <c>yyyy-MM-ddTHH:mm:ss.fffffffZ</c>.</summary>
    internal static string FormatTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString(TimestampFormat, CultureInfo.InvariantCulture);

    /// <summary>Verifies a signed enrollment statement against a trusted public key fingerprint.
    /// The key must be ECDSA P-256 and match <paramref name="expectedSignerSha256"/>. Freshness is
    /// checked with explicit skew and optional shorter deployment deadline; expiry has no grace.</summary>
    internal static ModuleDomainEnrollmentDocument? VerifyEnrollment(
        ModuleDomainEnrollmentDocument enrollment,
        ECDsa publicKey,
        string expectedSignerSha256,
        DateTimeOffset now,
        TimeSpan maxFutureSkew,
        out string? error,
        DateTimeOffset? deploymentDeadline = null)
    {
        ArgumentNullException.ThrowIfNull(enrollment);
        ArgumentNullException.ThrowIfNull(publicKey);
        error = null;

        var validation = ValidateEnrollment(enrollment, requireSignature: true);
        if (validation is not null)
        {
            error = validation;
            return null;
        }

        if (!IsLowerHexDigest(expectedSignerSha256))
        {
            error = $"{EnrollmentLabel}: expected signer fingerprint is not lowercase SHA-256 hex.";
            return null;
        }

        var keyError = ValidateP256Key(publicKey, EnrollmentLabel);
        if (keyError is not null)
        {
            error = keyError;
            return null;
        }

        string fingerprint;
        try
        {
            fingerprint = ModuleTrustVerifier.ComputeSignerHash(publicKey);
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException)
        {
            error = $"{EnrollmentLabel}: public key fingerprint could not be computed: {exception.Message}";
            return null;
        }

        if (!FixedTimeEqualsAscii(fingerprint, expectedSignerSha256))
        {
            error = $"{EnrollmentLabel}: public key fingerprint '{fingerprint}' does not match "
                + $"the trusted signer '{expectedSignerSha256}'.";
            return null;
        }

        var unsigned = CanonicalUnsignedBytes(enrollment);
        var signatureInput = SignatureInputBytes(unsigned);
        var signatureError = ModuleTrustVerifier.VerifySignature(
            publicKey,
            signatureInput,
            enrollment.Signature);
        if (signatureError is not null)
        {
            error = $"{EnrollmentLabel} signature is invalid: {signatureError}";
            return null;
        }

        var timeliness = CheckTimeliness(
            enrollment.IssuedAt,
            enrollment.ExpiresAt,
            now,
            maxFutureSkew,
            deploymentDeadline);
        if (timeliness is not null)
        {
            error = $"{EnrollmentLabel}: {timeliness}";
            return null;
        }

        return enrollment;
    }

    /// <summary>Verifies a revocation document against an enrolled domain and public key. The
    /// domain must exist in the enrollment, the document signer must equal that domain's enrolled
    /// revocation key fingerprint, every revoked id must belong to an enrolled namespace, the
    /// supplied key must match the signer fingerprint, the ECDSA P-256/SHA-256 signature over the
    /// domain-separated canonical unsigned body must verify, and both the enrollment and document
    /// must pass explicit freshness and expiry rules. When <paramref name="expectedDigest"/> is
    /// supplied it must equal the computed SHA-256 of the unsigned body.</summary>
    internal static ModuleRevocationV2Verification? Verify(
        ModuleRevocationV2Document document,
        ModuleDomainEnrollmentDocument enrollment,
        ECDsa revocationPublicKey,
        ECDsa enrollmentPublicKey,
        string expectedEnrollmentSignerSha256,
        DateTimeOffset now,
        TimeSpan maxFutureSkew,
        out string? error,
        DateTimeOffset? deploymentDeadline = null,
        string? expectedDigest = null,
        TimeSpan? expiryGrace = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(enrollment);
        ArgumentNullException.ThrowIfNull(revocationPublicKey);
        ArgumentNullException.ThrowIfNull(enrollmentPublicKey);
        error = null;

        var verifiedEnrollment = VerifyEnrollment(
            enrollment,
            enrollmentPublicKey,
            expectedEnrollmentSignerSha256,
            now,
            maxFutureSkew,
            out var enrollmentFailure,
            deploymentDeadline);
        if (verifiedEnrollment is null)
        {
            error = enrollmentFailure ?? "enrollment signature verification failed.";
            return null;
        }

        var documentError = ValidateDocument(document, requireSignature: true);
        if (documentError is not null)
        {
            error = documentError;
            return null;
        }

        if (expectedDigest is not null && !IsLowerHexDigest(expectedDigest))
        {
            error = $"{RevocationLabel}: expected digest is not lowercase SHA-256 hex.";
            return null;
        }

        ModuleDomainOwnership? ownership = null;
        foreach (var candidate in enrollment.Domains)
        {
            if (string.Equals(candidate.Domain, document.Domain, StringComparison.Ordinal))
            {
                ownership = candidate;
                break;
            }
        }

        if (ownership is null)
        {
            error = $"{RevocationLabel}: unknown domain '{document.Domain}'.";
            return null;
        }

        if (!string.Equals(document.Signer, ownership.RevocationKeySha256, StringComparison.Ordinal))
        {
            error = $"{RevocationLabel}: signer '{document.Signer}' does not match the enrolled "
                + $"revocation key for domain '{document.Domain}'.";
            return null;
        }

        foreach (var entry in document.Revoked)
        {
            var owned = false;
            foreach (var @namespace in ownership.Namespaces)
            {
                if (IsWithinNamespace(entry.Id, @namespace))
                {
                    owned = true;
                    break;
                }
            }

            if (!owned)
            {
                error = $"{RevocationLabel}: revoked id '{entry.Id}' is outside the enrolled "
                    + $"namespaces for domain '{document.Domain}'.";
                return null;
            }
        }

        var keyError = ValidateP256Key(revocationPublicKey, RevocationLabel);
        if (keyError is not null)
        {
            error = keyError;
            return null;
        }

        string fingerprint;
        try
        {
            fingerprint = ModuleTrustVerifier.ComputeSignerHash(revocationPublicKey);
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException)
        {
            error = $"{RevocationLabel}: public key fingerprint could not be computed: {exception.Message}";
            return null;
        }

        if (!FixedTimeEqualsAscii(fingerprint, document.Signer))
        {
            error = $"{RevocationLabel}: public key fingerprint '{fingerprint}' does not match "
                + $"signer '{document.Signer}'.";
            return null;
        }

        var unsigned = CanonicalUnsignedBytes(document);
        var digest = Convert.ToHexStringLower(SHA256.HashData(unsigned));
        if (expectedDigest is not null && !FixedTimeEqualsAscii(digest, expectedDigest))
        {
            error = $"{RevocationLabel}: digest does not match the expected unsigned body digest "
                + $"for domain '{document.Domain}'.";
            return null;
        }

        var signatureInput = SignatureInputBytes(unsigned);
        var signatureError = ModuleTrustVerifier.VerifySignature(
            revocationPublicKey,
            signatureInput,
            document.Signature);
        if (signatureError is not null)
        {
            error = $"{RevocationLabel} signature is invalid: {signatureError}";
            return null;
        }

        var enrollmentTimeliness = CheckTimeliness(
            enrollment.IssuedAt,
            enrollment.ExpiresAt,
            now,
            maxFutureSkew,
            deploymentDeadline);
        if (enrollmentTimeliness is not null)
        {
            error = $"{EnrollmentLabel}: {enrollmentTimeliness}";
            return null;
        }

        var documentTimeliness = CheckTimeliness(
            document.IssuedAt,
            document.ExpiresAt,
            now,
            maxFutureSkew,
            deploymentDeadline,
            expiryGrace);
        if (documentTimeliness is not null)
        {
            error = $"{RevocationLabel} '{document.Domain}': {documentTimeliness}";
            return null;
        }

        return new ModuleRevocationV2Verification(
            document,
            ownership,
            digest,
            Utf8NoBom.GetString(unsigned),
            SignatureVerified: true,
            DigestVerified: true);
    }

    /// <summary>Explicit freshness helper shared by enrollment and revocation verification.
    /// <paramref name="maxFutureSkew"/> is required (zero means no future issue tolerance);
    /// <paramref name="deploymentDeadline"/> can only tighten expiry, never extend it; and
    /// <c>now &gt;= deadline</c> is expired with no implicit grace.</summary>
    internal static string? CheckTimeliness(
        DateTimeOffset issuedAt,
        DateTimeOffset expiresAt,
        DateTimeOffset now,
        TimeSpan maxFutureSkew,
        DateTimeOffset? deploymentDeadline = null,
        TimeSpan? expiryGrace = null)
    {
        if (maxFutureSkew < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxFutureSkew),
                "The future clock skew must not be negative.");
        }

        var issued = issuedAt.ToUniversalTime();
        var expires = expiresAt.ToUniversalTime();
        var current = now.ToUniversalTime();
        if (expires <= issued)
            return "expiresAt must be after issuedAt.";
        if (issued.UtcTicks - current.UtcTicks > maxFutureSkew.Ticks)
        {
            return $"issuedAt {FormatTimestamp(issued)} is in the future beyond the allowed "
                + $"skew of {maxFutureSkew}.";
        }

        var grace = expiryGrace ?? TimeSpan.Zero;
        if (grace < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(expiryGrace),
                "The expiry grace must not be negative.");
        }
        var deadline = expires + grace;
        if (deploymentDeadline is { } limit)
        {
            var bound = limit.ToUniversalTime();
            if (bound < deadline)
                deadline = bound;
        }

        if (current >= deadline)
        {
            var label = deploymentDeadline is not null && deadline < expires
                ? "deployment deadline "
                : string.Empty;
            return grace == TimeSpan.Zero
                ? $"expired at {label}{FormatTimestamp(deadline)} (no grace)."
                : $"expired at {label}{FormatTimestamp(deadline)} after the configured offline grace.";
        }

        return null;
    }

    /// <summary>Validates the closed enrollment shape, domain and namespace rules, key
    /// fingerprints, bounds and signature syntax. Returns a typed diagnostic or null.</summary>
    internal static string? ValidateEnrollment(
        ModuleDomainEnrollmentDocument? document,
        bool requireSignature = true)
    {
        if (document is null)
            return $"{EnrollmentLabel}: document is missing.";
        if (document.SchemaVersion != EnrollmentSchemaVersion)
        {
            return $"{EnrollmentLabel}: unsupported schemaVersion {document.SchemaVersion}; "
                + $"expected {EnrollmentSchemaVersion}.";
        }

        if (!string.Equals(document.Kind, EnrollmentKind, StringComparison.Ordinal))
        {
            return $"{EnrollmentLabel}: kind '{document.Kind}' is not '{EnrollmentKind}'.";
        }

        if (document.ExpiresAt.ToUniversalTime() <= document.IssuedAt.ToUniversalTime())
            return $"{EnrollmentLabel}: expiresAt must be after issuedAt.";
        if (document.Domains is null || document.Domains.Count == 0)
            return $"{EnrollmentLabel}: domains must not be empty.";
        if (document.Domains.Count > MaxEnrollmentDomains)
            return $"{EnrollmentLabel}: domains exceed the {MaxEnrollmentDomains}-entry bound.";

        var seenDomains = new HashSet<string>(StringComparer.Ordinal);
        var seenNamespaces = new HashSet<string>(StringComparer.Ordinal);
        var publisherDomains = new Dictionary<string, string>(StringComparer.Ordinal);
        string? previousDomain = null;
        foreach (var ownership in document.Domains)
        {
            if (ownership is null)
                return $"{EnrollmentLabel}: domains contains a null entry.";
            if (!IsIdentifier(ownership.Domain, MaxDomainLength))
            {
                return $"{EnrollmentLabel}: domain '{ownership.Domain}' does not match the "
                    + "canonical domain identifier rule.";
            }

            if (!seenDomains.Add(ownership.Domain))
                return $"{EnrollmentLabel}: duplicate domain '{ownership.Domain}'.";
            if (previousDomain is not null
                && StringComparer.Ordinal.Compare(previousDomain, ownership.Domain) > 0)
            {
                return $"{EnrollmentLabel}: domains are not in canonical sorted order "
                    + $"('{ownership.Domain}' follows '{previousDomain}').";
            }

            previousDomain = ownership.Domain;
            if (ownership.Authority is not (LauncherAuthority or OfficialAuthority or CommunityAuthority))
            {
                return $"{EnrollmentLabel}: domain '{ownership.Domain}' has invalid authority "
                    + $"'{ownership.Authority}'; expected launcher, official or community.";
            }

            if (ownership.Namespaces is null || ownership.Namespaces.Count == 0)
            {
                return $"{EnrollmentLabel}: domain '{ownership.Domain}' must declare at least "
                    + "one namespace.";
            }

            if (ownership.Namespaces.Count > MaxNamespacesPerDomain)
            {
                return $"{EnrollmentLabel}: domain '{ownership.Domain}' namespaces exceed the "
                    + $"{MaxNamespacesPerDomain}-entry bound.";
            }

            string? previousNamespace = null;
            foreach (var @namespace in ownership.Namespaces)
            {
                if (!IsNamespace(@namespace, MaxNamespaceLength))
                {
                    return $"{EnrollmentLabel}: domain '{ownership.Domain}' namespace "
                        + $"'{@namespace}' does not match the canonical namespace rule.";
                }

                foreach (var claimed in seenNamespaces)
                {
                    if (NamespacesOverlap(@namespace, claimed))
                    {
                        return $"{EnrollmentLabel}: overlapping namespace '{@namespace}' in "
                            + $"domain '{ownership.Domain}' overlaps '{claimed}'.";
                    }
                }

                if (NamespacesOverlap(@namespace, LauncherNamespace)
                    && !string.Equals(ownership.Authority, LauncherAuthority, StringComparison.Ordinal))
                {
                    return $"{EnrollmentLabel}: reserved launcher namespace '{@namespace}' cannot "
                        + $"be claimed by {ownership.Authority} domain '{ownership.Domain}'.";
                }

                if (previousNamespace is not null
                    && StringComparer.Ordinal.Compare(previousNamespace, @namespace) > 0)
                {
                    return $"{EnrollmentLabel}: domain '{ownership.Domain}' namespaces are not in "
                        + $"canonical sorted order ('{@namespace}' follows '{previousNamespace}').";
                }

                previousNamespace = @namespace;
                seenNamespaces.Add(@namespace);
            }

            if (!IsLowerHexDigest(ownership.PublisherKeySha256))
            {
                return $"{EnrollmentLabel}: domain '{ownership.Domain}' publisherKeySha256 must "
                    + "be a lowercase SHA-256 fingerprint.";
            }

            if (!IsLowerHexDigest(ownership.RevocationKeySha256))
            {
                return $"{EnrollmentLabel}: domain '{ownership.Domain}' revocationKeySha256 must "
                    + "be a lowercase SHA-256 fingerprint.";
            }

            if (publisherDomains.TryGetValue(ownership.PublisherKeySha256, out var otherDomain))
            {
                return $"{EnrollmentLabel}: publisher key is pinned to overlapping domains "
                    + $"'{otherDomain}' and '{ownership.Domain}'.";
            }

            publisherDomains[ownership.PublisherKeySha256] = ownership.Domain;
        }

        if (!string.Equals(document.SignatureAlgorithm, SignatureAlgorithm, StringComparison.Ordinal))
        {
            return $"{EnrollmentLabel}: signatureAlgorithm '{document.SignatureAlgorithm}' is not "
                + $"'{SignatureAlgorithm}'.";
        }

        if (requireSignature)
            return ValidateSignature(document.Signature, EnrollmentLabel);
        return document.Signature is null
            ? null
            : ValidateSignature(document.Signature, EnrollmentLabel);
    }

    /// <summary>Validates the closed schema-2 revocation shape, bounds, canonical entry ordering,
    /// entry fields, signer fingerprint and signature syntax. Returns a typed diagnostic or null.</summary>
    internal static string? ValidateDocument(
        ModuleRevocationV2Document? document,
        bool requireSignature = true)
    {
        if (document is null)
            return $"{RevocationLabel}: document is missing.";
        if (document.SchemaVersion != RevocationSchemaVersion)
        {
            return $"{RevocationLabel}: unsupported schemaVersion {document.SchemaVersion}; "
                + $"expected {RevocationSchemaVersion}.";
        }

        if (!string.Equals(document.Kind, RevocationKind, StringComparison.Ordinal))
            return $"{RevocationLabel}: kind '{document.Kind}' is not '{RevocationKind}'.";
        if (!IsIdentifier(document.Domain, MaxDomainLength))
        {
            return $"{RevocationLabel}: domain '{document.Domain}' does not match the "
                + "canonical domain identifier rule.";
        }

        if (document.Sequence < 1)
            return $"{RevocationLabel}: sequence must be at least 1.";
        if (document.ExpiresAt.ToUniversalTime() <= document.IssuedAt.ToUniversalTime())
            return $"{RevocationLabel}: expiresAt must be after issuedAt.";
        if (!IsLowerHexDigest(document.Signer))
            return $"{RevocationLabel}: signer must be a lowercase SHA-256 fingerprint.";
        if (document.Revoked is null)
            return $"{RevocationLabel}: revoked must be an array.";
        if (document.Revoked.Count > MaxRevokedEntries)
            return $"{RevocationLabel}: revoked entries exceed the {MaxRevokedEntries}-entry bound.";

        ModuleRevocationV2Entry? previous = null;
        foreach (var entry in document.Revoked)
        {
            if (entry is null)
                return $"{RevocationLabel}: revoked contains a null entry.";
            if (!IsIdentifier(entry.Id, MaxModuleIdLength))
            {
                return $"{RevocationLabel}: revoked entry id '{entry.Id}' does not match the "
                    + "canonical module identifier rule.";
            }

            if (entry.Version is not null && !IsVersion(entry.Version))
            {
                return $"{RevocationLabel}: revoked entry '{entry.Id}' version '{entry.Version}' "
                    + "is invalid.";
            }

            if (entry.Sha256 is not null && !IsLowerHexDigest(entry.Sha256))
            {
                return $"{RevocationLabel}: revoked entry '{entry.Id}' sha256 must be null or a "
                    + "lowercase SHA-256 digest.";
            }

            if (entry.Reason is null || !IsRequiredText(entry.Reason, MaxReasonLength))
            {
                return $"{RevocationLabel}: revoked entry '{entry.Id}' reason must be non-empty "
                    + $"text of at most {MaxReasonLength} characters.";
            }

            if (previous is not null)
            {
                var comparison = CompareEntries(previous, entry);
                if (comparison == 0)
                {
                    return $"{RevocationLabel}: revoked contains a duplicate entry for "
                        + $"'{entry.Id}'.";
                }

                if (comparison > 0)
                {
                    return $"{RevocationLabel}: revoked entries are not in canonical sorted order "
                        + $"('{entry.Id}' follows '{previous.Id}').";
                }
            }

            previous = entry;
        }

        if (!string.Equals(document.SignatureAlgorithm, SignatureAlgorithm, StringComparison.Ordinal))
        {
            return $"{RevocationLabel}: signatureAlgorithm '{document.SignatureAlgorithm}' is not "
                + $"'{SignatureAlgorithm}'.";
        }

        if (requireSignature)
            return ValidateSignature(document.Signature, RevocationLabel);
        return document.Signature is null
            ? null
            : ValidateSignature(document.Signature, RevocationLabel);
    }

    private static bool ParseJson(
        byte[] bytes,
        string label,
        out JsonDocument? parsed,
        out string? error)
    {
        parsed = null;
        error = null;
        if (bytes.Length == 0)
        {
            error = $"{label}: JSON is empty.";
            return false;
        }

        if (bytes.Length > MaxDocumentBytes)
        {
            error = $"{label}: JSON exceeds the {MaxDocumentBytes}-byte bound.";
            return false;
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            error = $"{label}: JSON starts with a byte-order mark.";
            return false;
        }

        try
        {
            parsed = JsonDocument.Parse(
                bytes.AsMemory(),
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = MaxJsonDepth,
                });
            return true;
        }
        catch (JsonException exception)
        {
            error = $"{label}: invalid JSON: {exception.Message}";
            return false;
        }
    }

    private static ModuleDomainEnrollmentDocument ParseEnrollment(JsonElement root)
    {
        var schemaVersion = ReadEarlySchemaVersion(root, EnrollmentSchemaVersion);
        var fields = ExactProperties(root, EnrollmentRootFields, "root");
        var domainsElement = ReadArray(fields["domains"], "domains", MaxEnrollmentDomains);
        var domains = new List<ModuleDomainOwnership>(domainsElement.Count);
        foreach (var element in domainsElement)
        {
            var domainFields = ExactProperties(element, EnrollmentDomainFields, "domain");
            var namespacesElement = ReadArray(
                domainFields["namespaces"],
                "namespaces",
                MaxNamespacesPerDomain);
            var namespaces = new List<string>(namespacesElement.Count);
            foreach (var item in namespacesElement)
                namespaces.Add(ReadString(item, "namespace"));
            domains.Add(new ModuleDomainOwnership(
                ReadString(domainFields["domain"], "domain"),
                ReadString(domainFields["authority"], "authority"),
                namespaces,
                ReadString(domainFields["publisherKeySha256"], "publisherKeySha256"),
                ReadString(domainFields["revocationKeySha256"], "revocationKeySha256")));
        }

        return new ModuleDomainEnrollmentDocument(
            schemaVersion,
            ReadString(fields["kind"], "kind"),
            ReadTimestamp(fields["issuedAt"], "issuedAt"),
            ReadTimestamp(fields["expiresAt"], "expiresAt"),
            domains,
            ReadString(fields["signatureAlgorithm"], "signatureAlgorithm"),
            ReadString(fields["signature"], "signature"));
    }

    private static ModuleRevocationV2Document ParseDocument(JsonElement root)
    {
        var schemaVersion = ReadEarlySchemaVersion(root, RevocationSchemaVersion);
        var fields = ExactProperties(root, RevocationRootFields, "root");
        var revokedElement = ReadArray(fields["revoked"], "revoked", MaxRevokedEntries);
        var revoked = new List<ModuleRevocationV2Entry>(revokedElement.Count);
        foreach (var element in revokedElement)
        {
            var entryFields = ExactProperties(element, RevocationEntryFields, "revoked entry");
            revoked.Add(new ModuleRevocationV2Entry(
                ReadString(entryFields["id"], "revoked entry id"),
                ReadNullableString(entryFields["version"], "revoked entry version"),
                ReadNullableString(entryFields["sha256"], "revoked entry sha256"),
                ReadString(entryFields["reason"], "revoked entry reason")));
        }

        return new ModuleRevocationV2Document(
            schemaVersion,
            ReadString(fields["kind"], "kind"),
            ReadString(fields["domain"], "domain"),
            ReadInteger64(fields["sequence"], "sequence"),
            ReadTimestamp(fields["issuedAt"], "issuedAt"),
            ReadTimestamp(fields["expiresAt"], "expiresAt"),
            ReadString(fields["signer"], "signer"),
            revoked,
            ReadString(fields["signatureAlgorithm"], "signatureAlgorithm"),
            ReadString(fields["signature"], "signature"));
    }

    private static int ReadEarlySchemaVersion(JsonElement root, int expected)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("document root must be an object.");
        JsonElement? schema = null;
        foreach (var property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, "schemaVersion", StringComparison.Ordinal))
                continue;
            if (schema is not null)
                throw new InvalidDataException("root contains duplicate field 'schemaVersion'.");
            schema = property.Value;
        }

        if (schema is null)
            throw new InvalidDataException("root is missing required field 'schemaVersion'.");
        if (schema.Value.ValueKind != JsonValueKind.Number || !schema.Value.TryGetInt32(out var version))
            throw new InvalidDataException("root field 'schemaVersion' must be a 32-bit integer.");
        if (version != expected)
        {
            throw new InvalidDataException(
                $"unsupported schemaVersion {version}; expected {expected}.");
        }

        return version;
    }

    private static Dictionary<string, JsonElement> ExactProperties(
        JsonElement element,
        IReadOnlyList<string> expected,
        string label)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{label} must be an object.");
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        string? previous = null;
        foreach (var property in element.EnumerateObject())
        {
            var name = property.Name;
            if (!values.TryAdd(name, property.Value))
                throw new InvalidDataException($"{label} contains duplicate field '{name}'.");
            if (!expected.Contains(name, StringComparer.Ordinal))
                throw new InvalidDataException($"{label} contains unknown field '{name}'.");
            if (previous is not null && StringComparer.Ordinal.Compare(previous, name) > 0)
            {
                throw new InvalidDataException(
                    $"{label} fields are not in canonical sorted order ('{name}' follows '{previous}').");
            }

            previous = name;
        }

        foreach (var name in expected)
        {
            if (!values.ContainsKey(name))
                throw new InvalidDataException($"{label} is missing required field '{name}'.");
        }

        return values;
    }

    private static List<JsonElement> ReadArray(JsonElement element, string label, int maximum)
    {
        if (element.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"field '{label}' must be an array.");
        if (element.GetArrayLength() > maximum)
            throw new InvalidDataException($"field '{label}' exceeds the {maximum}-entry bound.");
        var items = new List<JsonElement>(element.GetArrayLength());
        foreach (var item in element.EnumerateArray())
            items.Add(item);
        return items;
    }

    private static string ReadString(JsonElement element, string label)
    {
        if (element.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"field '{label}' must be a string.");
        return element.GetString()
            ?? throw new InvalidDataException($"field '{label}' must not be null.");
    }

    private static string? ReadNullableString(JsonElement element, string label)
    {
        if (element.ValueKind == JsonValueKind.Null)
            return null;
        return ReadString(element, label);
    }

    private static long ReadInteger64(JsonElement element, string label)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt64(out var value))
            throw new InvalidDataException($"field '{label}' must be a 64-bit integer.");
        return value;
    }

    private static DateTimeOffset ReadTimestamp(JsonElement element, string label)
    {
        var text = ReadString(element, label);
        if (!TryParseTimestamp(text, out var value))
        {
            throw new InvalidDataException(
                $"field '{label}' is not a canonical UTC timestamp ({TimestampFormat}).");
        }

        return value;
    }

    private static bool TryParseTimestamp(string? text, out DateTimeOffset value)
    {
        value = default;
        if (text is null)
            return false;
        if (!DateTimeOffset.TryParseExact(
                text,
                TimestampFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            return false;
        }

        if (!string.Equals(FormatTimestamp(parsed), text, StringComparison.Ordinal))
            return false;
        value = parsed;
        return true;
    }

    private static byte[] EmitEnrollmentBytes(
        ModuleDomainEnrollmentDocument document,
        bool includeSignature)
    {
        var builder = new StringBuilder(512);
        builder.Append('{');
        builder.Append("\"domains\":[");
        for (var index = 0; index < document.Domains.Count; index++)
        {
            if (index > 0)
                builder.Append(',');
            var ownership = document.Domains[index];
            builder.Append("{\"authority\":");
            AppendJsonString(builder, ownership.Authority);
            builder.Append(",\"domain\":");
            AppendJsonString(builder, ownership.Domain);
            builder.Append(",\"namespaces\":[");
            for (var namespaceIndex = 0; namespaceIndex < ownership.Namespaces.Count; namespaceIndex++)
            {
                if (namespaceIndex > 0)
                    builder.Append(',');
                AppendJsonString(builder, ownership.Namespaces[namespaceIndex]);
            }

            builder.Append("],\"publisherKeySha256\":");
            AppendJsonString(builder, ownership.PublisherKeySha256);
            builder.Append(",\"revocationKeySha256\":");
            AppendJsonString(builder, ownership.RevocationKeySha256);
            builder.Append('}');
        }

        builder.Append("],\"expiresAt\":");
        AppendJsonString(builder, FormatTimestamp(document.ExpiresAt));
        builder.Append(",\"issuedAt\":");
        AppendJsonString(builder, FormatTimestamp(document.IssuedAt));
        builder.Append(",\"kind\":");
        AppendJsonString(builder, document.Kind);
        builder.Append(",\"schemaVersion\":");
        builder.Append(document.SchemaVersion.ToString(CultureInfo.InvariantCulture));
        if (includeSignature)
        {
            builder.Append(",\"signature\":");
            AppendJsonString(builder, document.Signature!);
        }

        builder.Append(",\"signatureAlgorithm\":");
        AppendJsonString(builder, document.SignatureAlgorithm);
        builder.Append('}');
        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    private static byte[] EmitDocumentBytes(
        ModuleRevocationV2Document document,
        bool includeSignature)
    {
        var builder = new StringBuilder(768);
        builder.Append('{');
        builder.Append("\"domain\":");
        AppendJsonString(builder, document.Domain);
        builder.Append(",\"expiresAt\":");
        AppendJsonString(builder, FormatTimestamp(document.ExpiresAt));
        builder.Append(",\"issuedAt\":");
        AppendJsonString(builder, FormatTimestamp(document.IssuedAt));
        builder.Append(",\"kind\":");
        AppendJsonString(builder, document.Kind);
        builder.Append(",\"revoked\":[");
        for (var index = 0; index < document.Revoked.Count; index++)
        {
            if (index > 0)
                builder.Append(',');
            var entry = document.Revoked[index];
            builder.Append("{\"id\":");
            AppendJsonString(builder, entry.Id);
            builder.Append(",\"reason\":");
            AppendJsonString(builder, entry.Reason!);
            builder.Append(",\"sha256\":");
            AppendNullableJsonString(builder, entry.Sha256);
            builder.Append(",\"version\":");
            AppendNullableJsonString(builder, entry.Version);
            builder.Append('}');
        }

        builder.Append("],\"schemaVersion\":");
        builder.Append(document.SchemaVersion.ToString(CultureInfo.InvariantCulture));
        builder.Append(",\"sequence\":");
        builder.Append(document.Sequence.ToString(CultureInfo.InvariantCulture));
        if (includeSignature)
        {
            builder.Append(",\"signature\":");
            AppendJsonString(builder, document.Signature!);
        }

        builder.Append(",\"signatureAlgorithm\":");
        AppendJsonString(builder, document.SignatureAlgorithm);
        builder.Append(",\"signer\":");
        AppendJsonString(builder, document.Signer);
        builder.Append('}');
        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    private static void AppendNullableJsonString(StringBuilder builder, string? value)
    {
        if (value is null)
            builder.Append("null");
        else
            AppendJsonString(builder, value);
    }

    private static void AppendJsonString(StringBuilder builder, string value)
    {
        builder.Append('"');
        foreach (var character in value)
        {
            switch (character)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    if (character < 0x20 || character >= 0x7f)
                    {
                        builder.Append("\\u");
                        builder.Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        builder.Append('"');
    }

    private static string? ValidateSignature(string? signature, string label)
    {
        if (string.IsNullOrEmpty(signature))
            return $"{label}: signature is missing.";
        if (signature.Length > MaxSignatureLength)
            return $"{label}: signature exceeds the {MaxSignatureLength}-character bound.";
        if (signature.Length % 4 != 0)
            return $"{label}: signature is not canonical base64.";
        Span<byte> buffer = stackalloc byte[MaxSignatureLength / 4 * 3];
        if (!Convert.TryFromBase64String(signature, buffer, out var written) || written == 0)
            return $"{label}: signature is not canonical base64.";
        if (!string.Equals(
                Convert.ToBase64String(buffer[..written]),
                signature,
                StringComparison.Ordinal))
        {
            return $"{label}: signature is not canonical base64.";
        }

        return null;
    }

    private static string? ValidateP256Key(ECDsa publicKey, string label)
    {
        try
        {
            if (publicKey.KeySize != 256)
                return $"{label}: public key must be ECDSA P-256.";
            var curve = publicKey.ExportParameters(includePrivateParameters: false).Curve;
            if (!curve.IsNamed || !string.Equals(curve.Oid?.Value, P256Oid, StringComparison.Ordinal))
                return $"{label}: public key curve must be ECDSA P-256.";
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException)
        {
            return $"{label}: public key could not be read: {exception.Message}";
        }

        return null;
    }

    internal static bool IsCanonicalDomain(string? value) =>
        IsIdentifier(value, MaxDomainLength);

    private static bool IsIdentifier(string? value, int maximum)
    {
        if (string.IsNullOrEmpty(value) || value.Length > maximum || value[0] is < 'a' or > 'z')
            return false;
        var afterSeparator = false;
        for (var index = 1; index < value.Length; index++)
        {
            var character = value[index];
            if (character is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                afterSeparator = false;
                continue;
            }

            if (character is '.' or '/' or '-')
            {
                if (afterSeparator)
                    return false;
                afterSeparator = true;
                continue;
            }

            return false;
        }

        return !afterSeparator;
    }

    private static bool IsNamespace(string? value, int maximum)
    {
        if (string.IsNullOrEmpty(value) || value.Length > maximum || value[0] is < 'a' or > 'z')
            return false;
        var afterSeparator = false;
        for (var index = 1; index < value.Length; index++)
        {
            var character = value[index];
            if (character is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                afterSeparator = false;
                continue;
            }

            if (character is '.' or '-')
            {
                if (afterSeparator)
                    return false;
                afterSeparator = true;
                continue;
            }

            return false;
        }

        return !afterSeparator;
    }

    private static bool IsVersion(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxVersionLength)
            return false;
        var dash = value.IndexOf('-');
        var core = dash >= 0 ? value[..dash] : value;
        if (dash >= 0)
        {
            var suffix = value[(dash + 1)..];
            if (suffix.Length == 0)
                return false;
            foreach (var character in suffix)
            {
                if (character is not ((>= '0' and <= '9')
                    or (>= 'a' and <= 'z')
                    or (>= 'A' and <= 'Z')
                    or '.'
                    or '-'))
                {
                    return false;
                }
            }
        }

        var parts = core.Split('.');
        if (parts.Length != 3)
            return false;
        foreach (var part in parts)
        {
            if (part.Length == 0)
                return false;
            foreach (var character in part)
            {
                if (character is not (>= '0' and <= '9'))
                    return false;
            }
        }

        return true;
    }

    internal static bool IsLowerHexDigest(string? value) =>
        value is { Length: 64 }
        && value.All(character => character is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    private static bool IsRequiredText(string value, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximum)
            return false;
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (char.IsControl(character))
                return false;
            if (char.IsHighSurrogate(character))
            {
                if (index + 1 >= value.Length || !char.IsLowSurrogate(value[index + 1]))
                    return false;
                index++;
            }
            else if (char.IsLowSurrogate(character))
            {
                return false;
            }
        }

        return true;
    }

    private static bool NamespacesOverlap(string left, string right) =>
        string.Equals(left, right, StringComparison.Ordinal)
        || left.StartsWith(right + ".", StringComparison.Ordinal)
        || right.StartsWith(left + ".", StringComparison.Ordinal);

    private static bool IsWithinNamespace(string moduleId, string @namespace) =>
        string.Equals(moduleId, @namespace, StringComparison.Ordinal)
        || (moduleId.Length > @namespace.Length
            && moduleId.StartsWith(@namespace, StringComparison.Ordinal)
            && moduleId[@namespace.Length] is '.' or '/');

    private static int CompareEntries(
        ModuleRevocationV2Entry left,
        ModuleRevocationV2Entry right)
    {
        var comparison = StringComparer.Ordinal.Compare(left.Id, right.Id);
        if (comparison != 0)
            return comparison;
        comparison = StringComparer.Ordinal.Compare(left.Version ?? string.Empty, right.Version ?? string.Empty);
        if (comparison != 0)
            return comparison;
        comparison = StringComparer.Ordinal.Compare(left.Sha256 ?? string.Empty, right.Sha256 ?? string.Empty);
        if (comparison != 0)
            return comparison;
        return StringComparer.Ordinal.Compare(left.Reason ?? string.Empty, right.Reason ?? string.Empty);
    }

    private static bool FixedTimeEqualsAscii(string left, string right)
    {
        if (left.Length != right.Length)
            return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(left),
            Encoding.ASCII.GetBytes(right));
    }

    private static void ThrowIfInvalid(string? error)
    {
        if (error is not null)
            throw new InvalidOperationException($"Module revocation metadata is invalid: {error}");
    }
}
