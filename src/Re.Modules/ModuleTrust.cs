using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Re.Modules;

/// <summary>The trust evidence the loader established for one installed module. A signed module
/// passed both its digest and its public-key signature check; a digest-only module passed the bytes
/// check but has no publisher identity. The enum is evidence, not a permission grant.</summary>
public enum ModuleVerification
{
    /// <summary>No digest or signature was declared; the module loaded only under permissive trust.</summary>
    Unsigned,

    /// <summary>A declared assembly digest matched, but no signature was declared.</summary>
    DigestOnly,

    /// <summary>A declared digest matched and the manifest signature verified against the pinned key
    /// over a signature-version-2 payload, so every listed file matched too.</summary>
    Signed,

    /// <summary>A declared digest matched and a signature-version-1 signature verified against the
    /// pinned key. Only the entry assembly bytes were covered; sibling files were not.</summary>
    SignedEntryOnly,

    /// <summary>The manifest matched a signed revocation entry; the loader refuses it even when
    /// its digest and signature are otherwise valid.</summary>
    Revoked,
}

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
    /// <summary>An in-memory public key PEM used when <see cref="PublicKeyPath"/> is absent. The
    /// launcher uses it for the official release key; a deployment file path still wins.</summary>
    public string? PublicKeyPem { get; init; }

    /// <summary>The settings an installation without any trust configuration gets: existing
    /// unsigned modules load unchanged.</summary>
    public static ModuleTrustPolicy Permissive { get; } = new();

    /// <summary>A deployment-configuration problem the loader must surface as a diagnostic. An
    /// unknown mode is treated as pinned, which is the safe direction.</summary>
    public string? ConfigurationError { get; init; }

    /// <summary>Optional signed revocation list. When configured, the file must exist, verify
    /// against the pinned key and be fresh enough for <see cref="OfflineGraceDays"/>; otherwise
    /// pinned startup refuses modules rather than silently skipping revocation.</summary>
    public string? RevocationPath { get; init; }

    /// <summary>Optional absolute URL for the signed revocation feed. Absent means the official
    /// primary and mirror are used; a local <see cref="RevocationPath"/> still wins. The feed is
    /// fetched only by audit, verify and registry install, never during module load.</summary>
    public string? RevocationsUrl { get; init; }

    /// <summary>How long an expired revocation list stays usable while the host is offline. A
    /// negative value is a configuration error. Defaults to 30 days.</summary>
    public int OfflineGraceDays { get; init; } = 30;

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
        var revocationPath = read("RL_MODULE_REVOCATIONS");
        revocationPath = string.IsNullOrWhiteSpace(revocationPath)
            ? null
            : revocationPath.Trim();
        var revocationsUrl = read(ModuleRevocationFeed.UrlVariable);
        revocationsUrl = string.IsNullOrWhiteSpace(revocationsUrl)
            ? null
            : revocationsUrl.Trim();
        var graceText = read("RL_MODULE_REVOCATION_GRACE_DAYS");
        var graceDays = 30;
        if (!string.IsNullOrWhiteSpace(graceText)
            && (!int.TryParse(graceText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out graceDays)
                || graceDays < 0))
        {
            error = (error is null ? string.Empty : error + " ")
                + $"RL_MODULE_REVOCATION_GRACE_DAYS '{graceText.Trim()}' is not a non-negative "
                + "integer; the default 30-day grace is used.";
            graceDays = 30;
        }

        return new ModuleTrustPolicy(mode, keyPath)
        {
            ConfigurationError = error,
            RevocationPath = revocationPath,
            RevocationsUrl = revocationsUrl,
            OfflineGraceDays = graceDays,
        };
    }

    private static ModuleTrustMode UnknownMode(string text, ref string? error)
    {
        error = $"RL_MODULE_TRUST_MODE '{text}' is not 'permissive' or 'pinned'; pinned trust is required.";
        return ModuleTrustMode.Pinned;
    }
}

/// <summary>One file named by a signature-version-2 module signature, relative to the module
/// directory. The writer sorts a package's files by ordinal path.</summary>
public sealed record ModuleSignedFile(string Path, string Sha256);

/// <summary>The exact text a module signature covers. The canonical form is the manifest identity
/// and host metadata plus, for version 2, every covered file digest; never the assembly bytes: the
/// digests bind the bytes to the signed text.</summary>
public sealed record ModuleSignaturePayload(
    string Id,
    string Version,
    string Sha256,
    int MinHostApi,
    IReadOnlyList<string> Permissions)
{
    /// <summary>The signature version that covers only the entry assembly digest.</summary>
    public const int EntryOnlyVersion = 1;

    /// <summary>The signature version that covers every file in <see cref="Files"/>.</summary>
    public const int AllFilesVersion = 2;

    /// <summary>Which canonical text this payload signs. Defaults to the entry-only version so
    /// callers that predate whole-directory signing keep their exact bytes.</summary>
    public int SignatureVersion { get; init; } = EntryOnlyVersion;

    /// <summary>The covered files for <see cref="AllFilesVersion"/>. Empty for version 1.</summary>
    public IReadOnlyList<ModuleSignedFile> Files { get; init; } = [];

    /// <summary>The canonical UTF-8 text. Version 1 is
    /// <c>id\nversion\nsha256\nminHostApi\nsorted permissions\n</c>. Version 2 is that same text
    /// with a <c>2\n</c> line appended, then one <c>path\tsha256\n</c> line per file in ordinal path
    /// order. Permissions are sorted ordinally and joined with commas; an empty set leaves an empty
    /// line.</summary>
    public string Canonical()
    {
        var permissions = string.Join(
            ",",
            (Permissions ?? []).OrderBy(permission => permission, StringComparer.Ordinal));
        var identity = string.Create(
            CultureInfo.InvariantCulture,
            $"{Id}\n{Version}\n{Sha256}\n{MinHostApi}\n{permissions}\n");
        if (SignatureVersion != AllFilesVersion)
            return identity;

        var builder = new StringBuilder(identity);
        builder.Append(CultureInfo.InvariantCulture, $"{SignatureVersion}\n");
        foreach (var file in (Files ?? []).OrderBy(file => file.Path, StringComparer.Ordinal))
        {
            builder.Append(file.Path)
                .Append('\t')
                .Append(file.Sha256)
                .Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>The canonical text encoded as UTF-8, ready for signing or verification.</summary>
    public byte[] CanonicalBytes() => Encoding.UTF8.GetBytes(Canonical());
}

/// <summary>The trust evidence or the refusal reason for one manifest.</summary>
public sealed record ModuleTrustCheck(string? Error, ModuleVerification Verification);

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
        if (!IsHexDigest(expected))
            return $"declared sha256 '{expected}' is not a 64-character hex digest.";

        string actual;
        try
        {
            actual = ComputeSha256(assemblyPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"assembly '{assemblyPath}' could not be read for its digest: {exception.Message}";
        }

        return DigestsEqual(expected, actual)
            ? null
            : $"assembly digest mismatch: manifest declares {expected.ToLowerInvariant()}, "
                + $"file is {actual}.";
    }

    /// <summary>Loads the trust key a policy names, preferring a file path over an embedded PEM.
    /// Returns null with a diagnostic when neither is configured or the material is invalid.</summary>
    public static ECDsa? LoadPolicyKey(ModuleTrustPolicy policy, out string? error)
    {
        if (!string.IsNullOrWhiteSpace(policy.PublicKeyPath))
        {
            return TryLoadPublicKey(policy.PublicKeyPath, out var fileKey, out error)
                ? fileKey
                : null;
        }

        if (!string.IsNullOrWhiteSpace(policy.PublicKeyPem))
        {
            return TryImportPublicKey(policy.PublicKeyPem, out var embeddedKey, out error)
                ? embeddedKey
                : null;
        }

        error = "no module trust public key is configured (RL_MODULE_TRUST_KEY).";
        return null;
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
        ArgumentNullException.ThrowIfNull(payload);
        return VerifySignature(key, payload.CanonicalBytes(), signatureBase64);
    }

    /// <summary>Verifies a detached signature over arbitrary canonical bytes. Used by signed
    /// metadata such as the module revocation list; the same encodings the manifest accepts are
    /// accepted here.</summary>
    public static string? VerifySignature(
        ECDsa key,
        byte[] data,
        string? signatureBase64)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(data);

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

        if (Verify(key, data, signature, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
            || Verify(key, data, signature, DSASignatureFormat.Rfc3279DerSequence))
        {
            return null;
        }

        return "signature does not match the signed manifest payload.";
    }

    /// <summary>Applies the deployment trust policy to one manifest without loading its assembly.
    /// The loader and the installed-module audit share this check so a signature cannot pass one
    /// surface and fail the other. <paramref name="moduleDirectory"/> is the module's own directory:
    /// signature version 2 verifies every listed file and refuses an unlisted DLL there.</summary>
    public static ModuleTrustCheck VerifyManifest(
        string id,
        string version,
        string assembly,
        string? sha256,
        string? signature,
        string? signatureAlgorithm,
        int minHostApi,
        IReadOnlyList<string>? permissions,
        string moduleDirectory,
        ModuleTrustPolicy policy,
        ECDsa? key,
        string? keyError,
        int signatureVersion = ModuleSignaturePayload.EntryOnlyVersion,
        IReadOnlyList<ModuleSignedFile>? files = null,
        ModuleRevocationList? revocations = null)
    {
        if (signatureVersion is not (ModuleSignaturePayload.EntryOnlyVersion
            or ModuleSignaturePayload.AllFilesVersion))
        {
            return new ModuleTrustCheck(
                $"Module '{id}' declares signature version {signatureVersion}; supported versions are "
                + $"{ModuleSignaturePayload.EntryOnlyVersion} and "
                + $"{ModuleSignaturePayload.AllFilesVersion}.",
                ModuleVerification.Unsigned);
        }

        var allFiles = signatureVersion == ModuleSignaturePayload.AllFilesVersion;
        var signedFiles = files ?? [];
        if (!allFiles && files is not null)
        {
            return new ModuleTrustCheck(
                $"Module '{id}' declares a files list but signature version "
                + $"{ModuleSignaturePayload.EntryOnlyVersion} signs only the entry assembly.",
                ModuleVerification.Unsigned);
        }

        if (allFiles && signedFiles.Count == 0)
        {
            return new ModuleTrustCheck(
                $"Module '{id}' declares signature version {ModuleSignaturePayload.AllFilesVersion} "
                + "but no files list.",
                ModuleVerification.Unsigned);
        }

        if (allFiles && signedFiles.Any(file => file is null))
        {
            return new ModuleTrustCheck(
                $"Module '{id}' files list contains a null entry.",
                ModuleVerification.Unsigned);
        }

        var digest = sha256?.Trim();
        var signatureText = signature?.Trim();
        var hasDigest = !string.IsNullOrEmpty(digest);
        var hasSignature = !string.IsNullOrEmpty(signatureText);

        if (policy.Mode == ModuleTrustMode.Pinned && (!hasDigest || !hasSignature))
            return new ModuleTrustCheck(
                $"Module '{id}' is not signed; pinned trust requires sha256 and signature.",
                ModuleVerification.Unsigned);

        if (hasSignature && !hasDigest)
            return new ModuleTrustCheck(
                $"Module '{id}' carries a signature but no sha256 digest.",
                ModuleVerification.Unsigned);

        if (hasSignature)
        {
            if (!string.Equals(
                    signatureAlgorithm,
                    SignatureAlgorithm,
                    StringComparison.OrdinalIgnoreCase))
            {
                return new ModuleTrustCheck(
                    $"Module '{id}' declares signature algorithm '{signatureAlgorithm}'; this host "
                    + $"speaks '{SignatureAlgorithm}'.",
                    ModuleVerification.Unsigned);
            }

            if (key is null)
            {
                return new ModuleTrustCheck(
                    $"Module '{id}' is signed but its signature cannot be verified: "
                    + (keyError ?? "no module trust public key is configured."),
                    ModuleVerification.Unsigned);
            }

            var payload = new ModuleSignaturePayload(
                id, version, digest!, minHostApi, permissions ?? [])
            {
                SignatureVersion = signatureVersion,
                Files = allFiles ? [.. signedFiles] : [],
            };
            var signatureError = VerifySignature(key, payload, signatureText);
            if (signatureError is not null)
                return new ModuleTrustCheck(
                    $"Module '{id}' signature is invalid: {signatureError}",
                    ModuleVerification.Unsigned);
        }

        if (allFiles)
        {
            var filesError = VerifySignedFiles(moduleDirectory, assembly, signedFiles);
            if (filesError is not null)
                return new ModuleTrustCheck($"Module '{id}' {filesError}", ModuleVerification.Unsigned);
        }

        if (hasDigest)
        {
            var digestError = VerifyDigest(
                Path.Combine(moduleDirectory, assembly),
                digest);
            if (digestError is not null)
                return new ModuleTrustCheck(
                    $"Module '{id}' {digestError}",
                    ModuleVerification.Unsigned);
        }

        if (revocations?.Match(id, version, digest) is { } revocation)
        {
            return new ModuleTrustCheck(
                $"Module '{id}' version '{version}' {revocation}.",
                ModuleVerification.Revoked);
        }

        return new ModuleTrustCheck(
            null,
            hasSignature
                ? allFiles
                    ? ModuleVerification.Signed
                    : ModuleVerification.SignedEntryOnly
                : hasDigest
                    ? ModuleVerification.DigestOnly
                    : ModuleVerification.Unsigned);
    }

    /// <summary>Whole-directory guarantees for signature version 2: the entry assembly is listed,
    /// every top-level DLL is listed, and every listed file is a regular file inside the module
    /// directory whose bytes match the declared digest.</summary>
    private static string? VerifySignedFiles(
        string moduleDirectory,
        string assembly,
        IReadOnlyList<ModuleSignedFile> files)
    {
        if (!files.Any(file => file is not null
                && string.Equals(file.Path, assembly, StringComparison.Ordinal)))
        {
            return $"files list does not include its entry assembly '{assembly}'.";
        }

        var listed = new HashSet<string>(
            files.Select(file => file?.Path ?? string.Empty),
            StringComparer.OrdinalIgnoreCase);
        string[] dlls;
        try
        {
            dlls = Directory
                .EnumerateFiles(moduleDirectory, "*", SearchOption.TopDirectoryOnly)
                .Where(file => string.Equals(
                    Path.GetExtension(file),
                    ".dll",
                    StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            return $"module directory could not be listed for its DLLs: {exception.Message}";
        }

        foreach (var dll in dlls)
        {
            var name = Path.GetFileName(dll);
            if (!listed.Contains(name))
                return $"assembly '{name}' in the module directory is not listed in the signed files.";
        }

        foreach (var file in files)
        {
            if (file is null)
                return "files list contains a null entry.";
            var path = file.Path ?? string.Empty;
            if (!IsSafeRelativePath(path))
                return $"file '{path}' is not a relative path without '..', an absolute root, a "
                    + "backslash, a drive/stream separator or NUL.";

            var declared = file.Sha256?.Trim() ?? string.Empty;
            if (!IsHexDigest(declared))
                return $"file '{path}' declares sha256 '{file.Sha256}', not a 64-character hex digest.";

            if (!TryResolveInside(moduleDirectory, path, out var fullPath))
                return $"file '{path}' resolves outside the module directory.";

            FileAttributes attributes;
            try
            {
                if (!File.Exists(fullPath))
                    return $"file '{path}' is missing.";
                attributes = File.GetAttributes(fullPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return $"file '{path}' could not be inspected: {exception.Message}";
            }

            if (attributes.HasFlag(FileAttributes.Directory)
                || attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return $"file '{path}' is not a regular file.";
            }

            string actual;
            try
            {
                actual = ComputeSha256(fullPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return $"file '{path}' could not be read for its digest: {exception.Message}";
            }

            if (!DigestsEqual(declared, actual))
                return $"file '{path}' digest mismatch: manifest declares {declared}, file is {actual}.";
        }

        return null;
    }

    private static bool IsSafeRelativePath(string path)
    {
        if (string.IsNullOrEmpty(path)
            || path.Contains('\0')
            || path.Contains('\\')
            || path.Contains(':'))
        {
            return false;
        }

        if (path[0] == '/' || Path.IsPathRooted(path))
            return false;

        foreach (var segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
                return false;
        }

        return true;
    }

    private static bool TryResolveInside(string moduleDirectory, string relativePath, out string fullPath)
    {
        fullPath = string.Empty;
        string root;
        try
        {
            root = Path.GetFullPath(moduleDirectory);
            var prefix = root.EndsWith(Path.DirectorySeparatorChar)
                ? root
                : root + Path.DirectorySeparatorChar;
            var candidate = Path.GetFullPath(Path.Combine(root, relativePath));
            if (!candidate.StartsWith(prefix, StringComparison.Ordinal))
                return false;
            fullPath = candidate;
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            return false;
        }
    }

    private static bool IsHexDigest(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static bool DigestsEqual(string expected, string actual) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected.ToLowerInvariant()),
            Encoding.ASCII.GetBytes(actual));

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
