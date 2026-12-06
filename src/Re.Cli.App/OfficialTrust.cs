namespace Re.Cli.App;

/// <summary>The public half of the official release key. It verifies the official registry index,
/// every child registry and the manifests of official packages. The private key stays outside the
/// repository; a deployment overrides this key with <c>RL_REGISTRY_TRUST_KEY</c> or
/// <c>RL_MODULE_TRUST_KEY</c> when it publishes its own release.</summary>
internal static class OfficialTrust
{
    /// <summary>The stable update channel published with the latest public launcher release.</summary>
    public const string UpdateManifestUrl =
        "https://github.com/rookstudio/rook/releases/latest/download/update.json";

    /// <summary>Lowercase SHA-256 of the PEM below, for release notes and key rotation checks.</summary>
    public const string PublicKeySha256 =
        "f2c4b8bea365d725fddfa185b2466dc55281ebb6a34c23ceefbcb6b819f30f4e";

    /// <summary>The anchor for launcher update manifests and release checksums. A deployment can
    /// replace it with <c>RL_UPDATE_TRUST_KEY</c>.</summary>
    public const string UpdatePublicKeyPem = PublicKeyPem;

    /// <summary>The anchor for registry indexes and child registry documents. A deployment can
    /// replace it with <c>RL_REGISTRY_TRUST_KEY</c>.</summary>
    public const string RegistryPublicKeyPem = PublicKeyPem;

    /// <summary>The anchor for module manifests. A deployment can replace it with
    /// <c>RL_MODULE_TRUST_KEY</c>/<c>RL_MODULE_TRUST_KEYS</c>.</summary>
    public const string ModulePublicKeyPem = PublicKeyPem;

    /// <summary>The anchor for revocation documents. A deployment can replace it with
    /// <c>RL_REVOCATION_TRUST_KEY</c>.</summary>
    public const string RevocationPublicKeyPem = PublicKeyPem;

    /// <summary>The official ECDSA P-256 public key. Imported with the same verifier as a key file.
    /// The four anchors above are separate names even while the official release rotates them from
    /// this shared compatibility key.</summary>
    public const string PublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAESZm9nLichkPZ76x5ig4Xv6tJKxiV
        6oCcZaulZn5nNyNQrMSq+cveVORg7/KEoXohGmpgmj7MGysUYPyf7ln79w==
        -----END PUBLIC KEY-----
        """ + "\n";
}
