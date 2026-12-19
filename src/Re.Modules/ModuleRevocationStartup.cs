using System.Security.Cryptography;
using Re.GameKit;

namespace Re.Modules;

/// <summary>A fail-closed gate used when revoked/production evidence is configured but cannot be
/// verified. It refuses every module with a stable code rather than falling back to an allow-all
/// gate.</summary>
internal sealed class ModuleRevocationDeniedGate(string detail) : IModuleRevocationAdmissionGate
{
    internal string Detail { get; } = detail;

    public ModuleRevocationAdmissionDecision Check(
        ModuleManifest manifest,
        string? packageDigest,
        DateTimeOffset now) =>
        ModuleRevocationAdmissionDecision.Deny(
            ModuleRevocationV2AdmissionGate.InvalidCode,
            Detail);
}

/// <summary>Loads the production enrollment + per-domain revocation pair into one verified gate.
/// Every input is canonical and cryptographically verified: the enrollment anchor signs the
/// domain statement, the enrolled revocation key signs the revocation document, the enrollment
/// statement owns the document domain/namespaces and the durable watermark orders sequence and
/// issuedAt. A corrupt watermark or a replayed/conflicting document fails closed.</summary>
internal static class ModuleRevocationStartupLoad
{
    internal static bool TryLoad(
        string revocationPath,
        string? enrollmentPath,
        ModuleTrustPolicy policy,
        string watermarkPath,
        DateTimeOffset now,
        out ModuleRevocationList? list,
        out ModuleRevocationV2AdmissionGate? gate,
        out string? error) =>
        TryLoadWithEnrollment(
            revocationPath,
            enrollmentPath,
            policy,
            watermarkPath,
            now,
            out list,
            out gate,
            out _,
            out error);

    internal static bool TryLoadWithEnrollment(
        string revocationPath,
        string? enrollmentPath,
        ModuleTrustPolicy policy,
        string watermarkPath,
        DateTimeOffset now,
        out ModuleRevocationList? list,
        out ModuleRevocationV2AdmissionGate? gate,
        out ModuleDomainEnrollmentDocument? enrollment,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(policy);
        list = null;
        gate = null;
        enrollment = null;
        error = null;

        string revocationJson;
        try
        {
            revocationJson = RegularFile.ReadAllText(revocationPath, ModuleRevocationV2.MaxDocumentBytes);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            error = $"Module revocation list '{revocationPath}' could not be read: {exception.Message}";
            return false;
        }

        if (string.IsNullOrWhiteSpace(enrollmentPath) || !File.Exists(enrollmentPath))
        {
            error = "Module revocation admission requires a signed domain enrollment document; "
                + $"'{enrollmentPath ?? "(unset)"}' is missing.";
            return false;
        }

        string enrollmentJson;
        try
        {
            enrollmentJson = RegularFile.ReadAllText(enrollmentPath, ModuleRevocationV2.MaxDocumentBytes);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            error = $"Module enrollment document '{enrollmentPath}' could not be read: {exception.Message}";
            return false;
        }

        string? revocationKeyLoadError;
        using var revocationKeys = policy.HasSeparateRevocationAnchor
            ? ModuleTrustVerifier.LoadRevocationKeys(policy, out revocationKeyLoadError)
            : ModuleTrustVerifier.LoadPolicyKeys(policy, out revocationKeyLoadError);
        if (revocationKeys.Keys.Count == 0)
        {
            error = revocationKeyLoadError ?? "no module revocation trust key is configured.";
            return false;
        }

        list = ModuleRevocationList.LoadFromJsonWithKeys(
            revocationJson,
            revocationPath,
            revocationKeys.Keys,
            revocationKeys.Error ?? revocationKeyLoadError,
            TimeSpan.FromDays(policy.OfflineGraceDays),
            now,
            out var listError);
        if (list is null)
        {
            error = listError ?? $"Module revocation list '{revocationPath}' could not be verified.";
            return false;
        }

        if (list.Stale)
        {
            error = $"Module revocation list '{revocationPath}' is expired beyond the configured "
                + $"{policy.OfflineGraceDays}-day offline grace.";
            return false;
        }

        var document = ModuleRevocationV2.LoadDocument(revocationJson, out var documentError);
        if (document is null)
        {
            error = documentError ?? "Revocation document is not canonically valid.";
            return false;
        }

        var enrollmentDocument = ModuleRevocationV2.LoadEnrollment(enrollmentJson, out var enrollmentError);
        if (enrollmentDocument is null)
        {
            error = enrollmentError ?? "Enrollment document is not canonically valid.";
            return false;
        }

        using var enrollmentKeys = ModuleTrustVerifier.LoadEnrollmentKeys(policy, out var enrollmentKeyError);
        if (enrollmentKeys.Keys.Count == 0)
        {
            error = enrollmentKeyError ?? "No enrollment trust key is configured.";
            return false;
        }

        ECDsa? revocationKey = null;
        foreach (var material in revocationKeys.Keys)
        {
            if (string.Equals(
                    ModuleTrustVerifier.ComputeSignerHash(material.Key),
                    document.Signer,
                    StringComparison.Ordinal))
            {
                revocationKey = material.Key;
                break;
            }
        }
        if (revocationKey is null)
        {
            error = $"Revocation document signer '{document.Signer}' does not match any configured "
                + "revocation trust key.";
            return false;
        }

        ModuleRevocationV2Verification? verification = null;
        string? lastEnrollmentError = null;
        foreach (var enrollmentKey in enrollmentKeys.Keys)
        {
            var expectedSigner = enrollmentKey.Sha256;
            verification = ModuleRevocationV2.Verify(
                document,
                enrollmentDocument,
                revocationKey,
                enrollmentKey.Key,
                expectedSigner,
                now,
                TimeSpan.FromMinutes(5),
                out lastEnrollmentError,
                expiryGrace: TimeSpan.FromDays(policy.OfflineGraceDays));
            if (verification is not null)
                break;
        }
        if (verification is null)
        {
            error = lastEnrollmentError
                ?? "Enrollment or revocation signature could not be verified.";
            return false;
        }

        if (!ModuleRevocationV2AdmissionGate.TryCreate(
                [new ModuleVerifiedRevocationEvidence(enrollmentDocument, verification)],
                TimeSpan.FromMinutes(5),
                out gate,
                out var gateError,
                expiryGrace: TimeSpan.FromDays(policy.OfflineGraceDays)))
        {
            error = gateError ?? "Revocation evidence could not form an admission gate.";
            gate = null;
            return false;
        }

        if (!ModuleRevocationWatermark.TryRead(
                watermarkPath,
                out var existingWatermark,
                out var watermarkReadError))
        {
            error = watermarkReadError;
            gate = null;
            return false;
        }
        var candidate = ModuleRevocationWatermark.FromDocument(document);
        if (!ModuleRevocationWatermark.TryAdvance(
                candidate,
                existingWatermark,
                out _,
                out var watermarkError))
        {
            error = watermarkError;
            gate = null;
            return false;
        }
        if (!ModuleRevocationWatermark.Matches(existingWatermark, candidate)
            && !ModuleRevocationWatermark.TryWrite(watermarkPath, candidate, out var writeError))
        {
            error = writeError;
            gate = null;
            return false;
        }

        enrollment = enrollmentDocument;
        return true;
    }
}
