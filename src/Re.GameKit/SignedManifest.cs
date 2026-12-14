using System.Text;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace Re.GameKit;

/// <summary>Verifies a detached Ed25519 signature over a manifest against pinned public keys.
/// The signature file holds one standard-base64 Ed25519 signature per line (a multi-line file
/// supports key rotation); each signature covers the exact manifest bytes preceded by
/// <c>&lt;domain&gt; &lt;identity&gt;\n</c>. A missing, malformed, empty or unmatched signature
/// returns false, so callers refuse an unauthenticated download.</summary>
public sealed class SignedManifestVerifier
{
    private readonly Ed25519PublicKeyParameters[] _keys;

    /// <summary>Creates a verifier over one or more pinned base64 Ed25519 public keys. An invalid
    /// pinned key is a configuration error and throws rather than silently trusting nothing.</summary>
    public SignedManifestVerifier(IReadOnlyList<string> base64Ed25519PublicKeys)
    {
        ArgumentNullException.ThrowIfNull(base64Ed25519PublicKeys);
        if (base64Ed25519PublicKeys.Count == 0)
            throw new ArgumentException(
                "At least one pinned Ed25519 public key is required.",
                nameof(base64Ed25519PublicKeys));
        var keys = new Ed25519PublicKeyParameters[base64Ed25519PublicKeys.Count];
        for (var index = 0; index < keys.Length; index++)
        {
            var encoded = base64Ed25519PublicKeys[index];
            if (string.IsNullOrWhiteSpace(encoded))
                throw new ArgumentException(
                    "A pinned Ed25519 public key is empty.",
                    nameof(base64Ed25519PublicKeys));
            byte[] raw;
            try
            {
                raw = Convert.FromBase64String(encoded.Trim());
            }
            catch (FormatException exception)
            {
                throw new ArgumentException(
                    "A pinned Ed25519 public key is not base64.",
                    nameof(base64Ed25519PublicKeys),
                    exception);
            }
            if (raw.Length != 32)
                throw new ArgumentException(
                    "A pinned Ed25519 public key must decode to 32 bytes.",
                    nameof(base64Ed25519PublicKeys));
            keys[index] = new Ed25519PublicKeyParameters(raw);
        }
        _keys = keys;
    }

    /// <summary>Builds the exact bytes a signed manifest signature covers: UTF-8
    /// <c>&lt;domain&gt; &lt;identity&gt;\n</c> followed by the manifest bytes.</summary>
    public static byte[] Message(string domain, string identity, ReadOnlySpan<byte> manifest)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        if (domain.Contains('\n') || domain.Contains('\r')
            || identity.Contains('\n') || identity.Contains('\r'))
        {
            throw new ArgumentException(
                "Signature domain and identity must be single-line values.");
        }
        var prefix = Encoding.UTF8.GetBytes(domain + " " + identity + "\n");
        var message = new byte[prefix.Length + manifest.Length];
        prefix.CopyTo(message, 0);
        manifest.CopyTo(message.AsSpan(prefix.Length));
        return message;
    }

    /// <summary>Verifies <paramref name="signatureLines"/> over <paramref name="manifest"/> for
    /// <paramref name="identity"/> in <paramref name="domain"/>.</summary>
    public bool Verify(
        ReadOnlySpan<byte> manifest,
        string domain,
        string identity,
        string? signatureLines)
    {
        if (string.IsNullOrWhiteSpace(signatureLines)
            || string.IsNullOrWhiteSpace(domain)
            || string.IsNullOrWhiteSpace(identity)
            || domain.Contains('\n') || domain.Contains('\r')
            || identity.Contains('\n') || identity.Contains('\r'))
        {
            return false;
        }
        var message = Message(domain, identity, manifest);
        return VerifyMessage(message, signatureLines);
    }

    /// <summary>Verifies a signature file over already-built <paramref name="message"/> bytes.</summary>
    public bool VerifyMessage(ReadOnlySpan<byte> message, string? signatureLines)
    {
        if (string.IsNullOrWhiteSpace(signatureLines))
            return false;
        var bytes = message.ToArray();
        foreach (var rawLine in signatureLines.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;
            byte[] signature;
            try
            {
                signature = Convert.FromBase64String(line);
            }
            catch (FormatException)
            {
                continue;
            }
            if (signature.Length != 64)
                continue;
            foreach (var key in _keys)
            {
                var signer = new Ed25519Signer();
                signer.Init(false, key);
                signer.BlockUpdate(bytes, 0, bytes.Length);
                if (signer.VerifySignature(signature))
                    return true;
            }
        }
        return false;
    }
}
