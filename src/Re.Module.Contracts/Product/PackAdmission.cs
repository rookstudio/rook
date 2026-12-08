namespace Re.Product;

/// <summary>The host-owned verification a separately shipped pack feed needs. A game-pack module
/// never receives a private key or the host's trust policy: it hands the exact index bytes and the
/// detached signature to this port, and the host answers with its configured publisher keys and
/// revocation list. A module that finds no implementation refuses external packs.</summary>
public interface IPackAdmission
{
    /// <summary>Verifies one detached signature over the exact document bytes. Returns null when a
    /// configured publisher key accepts it, otherwise a reason.</summary>
    string? VerifyDocument(byte[] document, string? signatureBase64);

    /// <summary>Returns a revocation reason for this pack identity, or null when it is not
    /// revoked.</summary>
    string? RevocationReason(string id, string version, string sha256);
}
