using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Re.Modules;

/// <summary>How the loader treats the optional digest and signature a module manifest carries.
/// Modules are trusted startup code, not sandboxed plugins; this policy only decides which bytes
/// the host agrees to execute.</summary>
public enum ModuleTrustMode
{
    /// <summary>Unsigned modules load. A digest or signature that is present is still verified, so a
    /// tampered or unverifiable claim fails closed.</summary>
    Permissive,

    /// <summary>Every module must carry a matching assembly digest and a signature from the
    /// configured public key. An unsigned module is refused.</summary>
    Pinned,
}

/// <summary>The trust settings a module scan runs under. Defaults to permissive so an existing
/// unsigned installation keeps loading; a distribution can pin the trust key.</summary>
public sealed record ModuleTrustPolicy(
    ModuleTrustMode Mode = ModuleTrustMode.Permissive,
    string? PublicKeyPath = null)
{
    /// <summary>The settings an installation without any trust configuration gets: existing
    /// unsigned modules load unchanged.</summary>
    public static ModuleTrustPolicy Permissive { get; } = new();

    /// <summary>A deployment-configuration problem the loader must surface as a diagnostic. An
    /// unknown mode is treated as pinned, which is the safe direction.</summary>
    public string? ConfigurationError { get; init; }

    /// <summary>Reads <c>RL_MODULE_TRUST_MODE</c> and <c>RL_MODULE_TRUST_KEY</c>. A missing mode is
    /// permissive; an unknown mode falls back to pinned with a diagnostic. <paramref name="read"/>
    /// exists so tests do not have to mutate the process environment.</summary>
    public static ModuleTrustPolicy FromEnvironment(Func<string, string?>? read = null)
    {
        read ??= Environment.GetEnvironmentVariable;

        var modeText = read("RL_MODULE_TRUST_MODE");
        string? error = null;
        var mode = ModuleTrustMode.Permissive;
        if (!string.IsNullOrWhiteSpace(modeText))
        {
            mode = modeText.Trim().ToLowerInvariant() switch
            {
                "permissive" => ModuleTrustMode.Permissive,
                "pinned" => ModuleTrustMode.Pinned,
                _ => UnknownMode(modeText.Trim(), ref error),
            };
        }

        var keyPath = read("RL_MODULE_TRUST_KEY");
        keyPath = string.IsNullOrWhiteSpace(keyPath) ? null : keyPath.Trim();
        return new ModuleTrustPolicy(mode, keyPath) { ConfigurationError = error };
    }

    private static ModuleTrustMode UnknownMode(string text, ref string? error)
    {
        error = $"RL_MODULE_TRUST_MODE '{text}' is not 'permissive' or 'pinned'; pinned trust is required.";
        return ModuleTrustMode.Pinned;
    }
}

/// <summary>The exact text a module signature covers. The canonical form is the manifest identity
/// and host metadata, never the assembly bytes: the digest binds the bytes to the signed text.</summary>
public sealed record ModuleSignaturePayload(
    string Id,
    string Version,
    string Sha256,
    int MinHostApi,
    IReadOnlyList<string> Permissions)
{
    /// <summary>The canonical UTF-8 text: <c>id\nversion\nsha256\nminHostApi\nsorted permissions\n</c>.
    /// Permissions are sorted ordinally and joined with commas; an empty set leaves an empty line.</summary>
    public string Canonical()
    {
        var permissions = string.Join(
            ",",
            (Permissions ?? []).OrderBy(permission => permission, StringComparer.Ordinal));
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{Id}\n{Version}\n{Sha256}\n{MinHostApi}\n{permissions}\n");
    }

    /// <summary>The canonical text encoded as UTF-8, ready for signing or verification.</summary>
    public byte[] CanonicalBytes() => Encoding.UTF8.GetBytes(Canonical());
}

/// <summary>Digest and public-key signature verification for module assemblies. Verification only:
/// private keys never enter the launcher.</summary>
public static class ModuleTrustVerifier
{
    /// <summary>The one signature algorithm a manifest may name.</summary>
    public const string SignatureAlgorithm = "ecdsa-p256-sha256";

    /// <summary>The lowercase hexadecimal SHA-256 of an assembly file.</summary>
    public static string ComputeSha256(string assemblyPath)
    {
        using var stream = File.OpenRead(assemblyPath);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>Checks an assembly file against a manifest's declared digest. Returns null on a
    /// match, otherwise a human-readable diagnostic.</summary>
    public static string? VerifyDigest(string assemblyPath, string? expectedSha256)
    {
        var expected = expectedSha256?.Trim() ?? string.Empty;
        if (expected.Length != 64 || !expected.All(char.IsAsciiHexDigit))
            return $"declared sha256 '{expected}' is not a 64-character hex digest.";
        expected = expected.ToLowerInvariant();

        string actual;
        try
        {
            actual = ComputeSha256(assemblyPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"assembly '{assemblyPath}' could not be read for its digest: {exception.Message}";
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected),
            Encoding.ASCII.GetBytes(actual))
            ? null
            : $"assembly digest mismatch: manifest declares {expected}, file is {actual}.";
    }

    /// <summary>Loads a public-key PEM from disk. A private-key PEM is refused: the launcher never
    /// needs signing material.</summary>
    public static bool TryLoadPublicKey(
        string? path,
        out ECDsa? key,
        out string? error)
    {
        key = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "No module trust public key path is configured.";
            return false;
        }

        string pem;
        try
        {
            pem = File.ReadAllText(path);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException
            or System.Security.SecurityException)
        {
            error = $"Module trust public key '{path}' could not be read: {exception.Message}";
            return false;
        }

        return TryImportPublicKey(pem, out key, out error);
    }

    /// <summary>Imports an ECDSA P-256 public key from a PEM string.</summary>
    public static bool TryImportPublicKey(string? pem, out ECDsa? key, out string? error)
    {
        key = null;
        if (string.IsNullOrWhiteSpace(pem))
        {
            error = "Module trust public key PEM is empty.";
            return false;
        }

        if (pem.Contains("PRIVATE KEY", StringComparison.Ordinal))
        {
            error = "Module trust key must be a public-key PEM; private keys are refused.";
            return false;
        }

        var candidate = ECDsa.Create();
        try
        {
            candidate.ImportFromPem(pem);
            var keySize = candidate.KeySize;
            if (keySize != 256)
            {
                candidate.Dispose();
                error = $"Module trust key is ECDSA P-{keySize}; signatures require P-256.";
                return false;
            }

            key = candidate;
            error = null;
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or CryptographicException)
        {
            candidate.Dispose();
            error = $"Module trust public key PEM could not be loaded: {exception.Message}";
            return false;
        }
    }

    /// <summary>Verifies a base64 ECDSA P-256/SHA-256 signature over the canonical payload. The
    /// primary encoding is IEEE P1363 (r||s); a DER sequence is accepted for open-ssl tooling.
    /// Returns null when the signature matches.</summary>
    public static string? VerifySignature(
        ECDsa key,
        ModuleSignaturePayload payload,
        string? signatureBase64)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(payload);

        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(signatureBase64?.Trim() ?? string.Empty);
        }
        catch (FormatException)
        {
            return "signature is not valid base64.";
        }

        if (signature.Length == 0)
            return "signature is empty.";

        var data = payload.CanonicalBytes();
        if (Verify(key, data, signature, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
            || Verify(key, data, signature, DSASignatureFormat.Rfc3279DerSequence))
        {
            return null;
        }

        return "signature does not match the signed manifest payload.";
    }

    private static bool Verify(
        ECDsa key,
        byte[] data,
        byte[] signature,
        DSASignatureFormat format)
    {
        try
        {
            return key.VerifyData(data, signature, HashAlgorithmName.SHA256, format);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
