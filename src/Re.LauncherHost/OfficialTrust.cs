namespace Re.LauncherHost;

/// <summary>The public anchors for launcher updates, the official registry, module manifests and
/// revocations. Each role has its own ECDSA P-256 key; the private halves stay outside the
/// repository. A deployment can replace any anchor with the matching environment variable.</summary>
internal static class OfficialTrust
{
    /// <summary>The stable update channel published with the latest public launcher release.</summary>
    public const string UpdateManifestUrl =
        "https://github.com/rookstudio/rook/releases/latest/download/update.json";

    /// <summary>Lowercase SHA-256 of the update anchor, for release notes and rotation checks.</summary>
    public const string PublicKeySha256 = "64f1259f2da2c12e68ea52d6bf5d1b06d99bae6d8e3420ead546b15d2bac8a59";

    /// <summary>The anchor for launcher update manifests and release checksums. A deployment can
    /// replace it with <c>RL_UPDATE_TRUST_KEY</c>.</summary>
    public const string UpdatePublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEfVhUor8BxXCkw1yY42NvjIrh82Th
        TekC59YCtvcLtd9HngMKPoeHu33zhtoeUiZdWHXog+hug/jNMaaTvuKcBg==
        -----END PUBLIC KEY-----
        """ + "\n";

    /// <summary>The anchor for registry indexes and child registry documents. A deployment can
    /// replace it with <c>RL_REGISTRY_TRUST_KEY</c>.</summary>
    public const string RegistryPublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEOREB4qhCUpIN77g7TKSgVrFtO9Va
        wD+UyBij9KOHYslH81Y4lnCaf/L2iFlae0aI+xr/ipOiyFoqILIQB4NNZw==
        -----END PUBLIC KEY-----
        """ + "\n";

    /// <summary>The anchor for module manifests. A deployment can replace it with
    /// <c>RL_MODULE_TRUST_KEY</c>/<c>RL_MODULE_TRUST_KEYS</c>.</summary>
    public const string ModulePublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEt+L6Jo24Wi91fyZTbhgT9o+VQmhP
        Too7jZpUDJ5RmflUALiw8hNtZfiJWcZWUv7HO912irAStZJuq8zALYG8oA==
        -----END PUBLIC KEY-----
        """ + "\n";

    /// <summary>The anchor that signs the official domain enrollment statement. A deployment
    /// can replace it with <c>RL_ENROLLMENT_TRUST_KEY</c>.</summary>
    public const string EnrollmentPublicKeySha256 ="306dce1a994c800c35ead72ef1649244b9cc38a794c988bfb90a4545d810282b";

    public const string EnrollmentPublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEh7OM+FQtP5vQDDCel9VWePs3vTq8
        LldqWoFZPh6GBJsRLf850TFMHUi7YEcQi9x7n/aoLcymp4881+j6OhthRw==
        -----END PUBLIC KEY-----
        """ + "\n";

    /// <summary>The packaged signed domain enrollment statement resolved beside the launcher.</summary>
    public const string EnrollmentFileName = "enrollment.json";

    /// <summary>The anchor for revocation documents. A deployment can replace it with
    /// <c>RL_REVOCATION_TRUST_KEY</c>.</summary>
    public const string RevocationPublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEoFNwIuSuFSUMHLOtfPrCVtk8A6aZ
        Tut7m6SNOzRnwkZfqg0rIjh5bTF3af3ckDqyItx32WqMaXYl+dwYQXzN2g==
        -----END PUBLIC KEY-----
        """ + "\n";
}
