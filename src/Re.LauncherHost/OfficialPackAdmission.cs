using Re.Modules;
using Re.Product;

namespace Re.LauncherHost;

/// <summary>The host's answer to a separately shipped pack feed: verify the detached index
/// signature with the configured publisher keys and check the pack identity against the signed
/// revocation list. The module never sees a key, and a missing or unreadable revocation list refuses
/// every external pack rather than admitting one without a withdrawal path.</summary>
internal sealed class OfficialPackAdmission : IPackAdmission, IDisposable
{
    private readonly ModuleTrustKeySet _keys;
    private readonly ModuleRevocationList? _revocations;
    private readonly string? _revocationError;

    private OfficialPackAdmission(
        ModuleTrustKeySet keys,
        ModuleRevocationList? revocations,
        string? revocationError)
    {
        _keys = keys;
        _revocations = revocations;
        _revocationError = revocationError;
    }

    /// <summary>Loads the configured publisher keys and the revocation list once. The caller owns
    /// the returned admission until the composition ends.</summary>
    public static OfficialPackAdmission Create(
        ModuleTrustPolicy policy,
        ModuleRevocationList? revocations,
        string? revocationError)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var keys = ModuleTrustVerifier.LoadPolicyKeys(policy, out var keyError);
        if (keys.Keys.Count == 0)
        {
            return new OfficialPackAdmission(
                keys,
                null,
                keyError ?? "no pack publisher key is configured");
        }
        return new OfficialPackAdmission(
            keys,
            revocations,
            revocations is null
                ? revocationError ?? "no pack revocation list is configured"
                : null);
    }

    /// <inheritdoc />
    public string? VerifyDocument(byte[] document, string? signatureBase64)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (_keys.Keys.Count == 0)
            return "No pack publisher key is configured.";
        string? error = null;
        foreach (var key in _keys.Keys)
        {
            error = ModuleTrustVerifier.VerifySignature(key.Key, document, signatureBase64);
            if (error is null)
                return null;
        }
        return error ?? "the pack index signature does not match a configured publisher key.";
    }

    /// <inheritdoc />
    public string? RevocationReason(string id, string version, string sha256)
    {
        if (_revocationError is not null)
            return _revocationError;
        return _revocations?.Match(id, version, sha256);
    }

    /// <inheritdoc />
    public void Dispose() => _keys.Dispose();
}
