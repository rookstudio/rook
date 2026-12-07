using System.Security.Cryptography;

namespace Re.Application.Trust;

/// <summary>A validated rotation-window bundle for one trust role. The two keys are public and
/// normalized; the caller writes them to files and points the current/previous deployment
/// variables at those paths. The embedded anchor is not changed by this plan: a transition release
/// must sign the primary artifacts with the old key and <c>.sig.next</c> with the new key, then ship
/// the new embedded anchor so both old and replacement-anchor clients can verify it.</summary>
/// <param name="Role">The normalized role, <c>update</c>, <c>revocation</c> or <c>module</c>.</param>
/// <param name="CurrentKeyPem">The current anchor as a normalized public-key PEM.</param>
/// <param name="NextKeyPem">The replacement anchor as a normalized public-key PEM.</param>
/// <param name="CurrentFingerprint">Lowercase SHA-256 of the current SubjectPublicKeyInfo.</param>
/// <param name="NextFingerprint">Lowercase SHA-256 of the next SubjectPublicKeyInfo.</param>
/// <param name="CurrentVariable">The variable naming the new anchor.</param>
/// <param name="PreviousVariable">The variable naming the old anchor during the window, or null
/// for the module key set, which names both keys in one ordered variable.</param>
public sealed record TrustRotationPlan(
    string Role,
    string CurrentKeyPem,
    string NextKeyPem,
    string CurrentFingerprint,
    string NextFingerprint,
    string CurrentVariable,
    string? PreviousVariable);

/// <summary>Builds the deployment half of a trust-key rotation without touching private keys or
/// compiled anchors. Update and revocation open a current-plus-previous window; module anchors
/// use the ordered key-set variable. The registry anchor has no key set, so it is refused rather
/// than faked.</summary>
public static class TrustRotationPlanner
{
    private const string P256Oid = "1.2.840.10045.3.1.7";

    /// <summary>Validates two public anchors for one supported role and names the environment
    /// variables a deployment must set to open the window.</summary>
    /// <param name="role"><c>update</c>, <c>revocation</c> or <c>module</c>.</param>
    /// <param name="currentPem">The anchor clients already trust.</param>
    /// <param name="nextPem">The replacement anchor.</param>
    /// <exception cref="ArgumentException">The role is unsupported, a key is not a P-256 public
    /// key, or both keys are the same anchor.</exception>
    public static TrustRotationPlan Plan(string role, string currentPem, string nextPem)
    {
        var (normalized, currentVariable, previousVariable) = role?.Trim().ToLowerInvariant()
            switch
            {
                "update" => ("update", "RL_UPDATE_TRUST_KEY", "RL_UPDATE_PREVIOUS_TRUST_KEY"),
                "revocation" => (
                    "revocation", "RL_REVOCATION_TRUST_KEY", "RL_REVOCATION_PREVIOUS_TRUST_KEY"),
                "module" => ("module", "RL_MODULE_TRUST_KEYS", (string?)null),
                _ => throw new ArgumentException(
                    $"'{role}' has no staged rotation path; the registry anchor remains a "
                    + "release-only anchor.",
                    nameof(role)),
            };

        using var current = Import(currentPem, nameof(currentPem));
        using var next = Import(nextPem, nameof(nextPem));
        var currentFingerprint = Fingerprint(current);
        var nextFingerprint = Fingerprint(next);
        if (string.Equals(currentFingerprint, nextFingerprint, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "the current and next anchors are the same key; there is no window to open",
                nameof(nextPem));
        }

        return new TrustRotationPlan(
            normalized,
            current.ExportSubjectPublicKeyInfoPem(),
            next.ExportSubjectPublicKeyInfoPem(),
            currentFingerprint,
            nextFingerprint,
            currentVariable,
            previousVariable);
    }

    private static ECDsa Import(string pem, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(pem))
            throw new ArgumentException("a rotation anchor cannot be empty", parameterName);
        if (pem.Contains("PRIVATE KEY", StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "rotation accepts public anchors only; never pass a private key", parameterName);
        }

        var key = ECDsa.Create();
        try
        {
            key.ImportFromPem(pem);
            var curve = key.ExportParameters(false).Curve.Oid.Value;
            if (key.KeySize != 256 || !string.Equals(curve, P256Oid, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"the anchor is {key.KeySize}-bit '{curve}', not ECDSA P-256",
                    parameterName);
            }
            return key;
        }
        catch (Exception exception) when (exception is ArgumentException or CryptographicException)
        {
            key.Dispose();
            throw new ArgumentException(
                $"the anchor is not a valid public key: {exception.Message}", parameterName);
        }
    }

    private static string Fingerprint(ECDsa key) =>
        Convert.ToHexStringLower(SHA256.HashData(key.ExportSubjectPublicKeyInfo()));
}
