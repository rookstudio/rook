namespace Re.Cli.App;

/// <summary>The public anchors for launcher updates, the official registry, module manifests and
/// revocations. Each role has its own ECDSA P-256 key; the private halves stay outside the
/// repository. A deployment can replace any anchor with the matching environment variable.</summary>
internal static class OfficialTrust
{
    /// <summary>The stable update channel published with the latest public launcher release.</summary>
    public const string UpdateManifestUrl =
        "https://github.com/rookstudio/rook/releases/latest/download/update.json";

    /// <summary>Lowercase SHA-256 of the update anchor, for release notes and rotation checks.</summary>
    public const string PublicKeySha256 = "15ead9c7e70e0d669199c78d3ef378b49cb7deb44971bfb780d889924e0443a5";

    /// <summary>The anchor for launcher update manifests and release checksums. A deployment can
    /// replace it with <c>RL_UPDATE_TRUST_KEY</c>.</summary>
    public const string UpdatePublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE6lc46VdDWTTxWXrN0+oCDt6xIBnD
        q5OYSzGv/57QvMGfS9xWRewHsKT786/3M+P3f5t548DSnWIAhCG71VoPMQ==
        -----END PUBLIC KEY-----
        """ + "\n";

    /// <summary>The anchor for registry indexes and child registry documents. A deployment can
    /// replace it with <c>RL_REGISTRY_TRUST_KEY</c>.</summary>
    public const string RegistryPublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE+FWmqU7iLGBGBTSiINkzpicTo1qe
        BEWVPjFTu2FmjdeSuiXobvdmKPKTJpltTTTYFnTug4qFiBS/pCjzvQSjjw==
        -----END PUBLIC KEY-----
        """ + "\n";

    /// <summary>The anchor for module manifests. A deployment can replace it with
    /// <c>RL_MODULE_TRUST_KEY</c>/<c>RL_MODULE_TRUST_KEYS</c>.</summary>
    public const string ModulePublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEZQmAq6ucdqzgI6mMivdtzGPY7TTR
        uxBGS8zMgHdibWFWnfEp1sS12CL47N8Jj1dTYiMMhjP0ktNqDqHkjtU07w==
        -----END PUBLIC KEY-----
        """ + "\n";

    /// <summary>The anchor for revocation documents. A deployment can replace it with
    /// <c>RL_REVOCATION_TRUST_KEY</c>.</summary>
    public const string RevocationPublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEv1KpMNK0Fb3aODJpn8QSF7HIkIcR
        +/go868lWnZomxxdzDTm0Quv84p4tE45zqbTilF0bdRknyUNvNlwZ6KdvA==
        -----END PUBLIC KEY-----
        """ + "\n";

    /// <summary>Compatibility alias for the update anchor.</summary>
    public const string PublicKeyPem = UpdatePublicKeyPem;
}
