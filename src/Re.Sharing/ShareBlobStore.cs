using System.Security.Cryptography;
using Re.GameKit;
using Re.Product.Sharing;

namespace Re.Sharing;

/// <summary>Stores attachment bytes by their SHA-256 under the launcher data root. The durable
/// record keeps only the digest and size, so a profile list read does not deserialize megabytes of
/// base64 and two profiles carrying the same config share one blob.</summary>
public sealed class ShareBlobStore(string root)
{
    private readonly string _root = Path.GetFullPath(root);

    /// <summary>Verifies and persists every attachment that carries bytes, returning the same
    /// attachments with <see cref="ShareAttachment.Data"/> cleared. An attachment that already
    /// exists with the promised digest is not rewritten.</summary>
    public async Task<IReadOnlyList<ShareAttachment>> SaveAsync(
        IReadOnlyList<ShareAttachment> attachments,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(attachments);
        Directory.CreateDirectory(_root);
        var stored = new List<ShareAttachment>(attachments.Count);
        foreach (var attachment in attachments)
        {
            if (!ShareAttachmentPolicy.IsAllowed(attachment.Path, out var policyReason))
            {
                throw new ShareException(ShareCodes.InvalidProfile, policyReason!);
            }
            if (attachment.Data is null)
            {
                stored.Add(attachment);
                continue;
            }

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(attachment.Data);
            }
            catch (FormatException)
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    $"Attachment '{attachment.Path}' is not valid base64.");
            }
            if (bytes.LongLength != attachment.Size)
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    $"Attachment '{attachment.Path}' is {bytes.LongLength} bytes but declares "
                    + $"{attachment.Size}.");
            }
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (!string.Equals(hash, attachment.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    $"Attachment '{attachment.Path}' does not match its SHA-256.");
            }

            var path = PathFor(hash);
            if (!File.Exists(path) || new FileInfo(path).Length != bytes.LongLength)
                await WriteAtomicAsync(hash, bytes, ct).ConfigureAwait(false);
            stored.Add(attachment with { Data = null });
        }
        return stored;
    }

    /// <summary>Reads every attachment's bytes back, verifying each digest again. A missing or
    /// changed blob refuses the whole export rather than writing a profile that lies about its
    /// contents.</summary>
    public async Task<ShareProfileDocument> HydrateAsync(
        ShareProfileDocument document,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        var hydrated = new List<ShareAttachment>(document.Attachments.Count);
        foreach (var attachment in document.Attachments)
        {
            var path = PathFor(attachment.Sha256);
            if (!File.Exists(path))
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    $"The stored bytes for '{attachment.Path}' are missing. Re-import the profile "
                    + "before sharing it again.");
            }
            var bytes = await RegularFile.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            if (bytes.LongLength != attachment.Size)
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    $"The stored bytes for '{attachment.Path}' have the wrong size.");
            }
            var actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (!string.Equals(actual, attachment.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    $"The stored bytes for '{attachment.Path}' no longer match their digest.");
            }
            hydrated.Add(attachment with { Data = Convert.ToBase64String(bytes) });
        }
        return document with { Attachments = hydrated };
    }

    /// <summary>Deletes blob files no durable record still references. A caller holds the sharing
    /// lease, so a concurrent save cannot publish a blob between the reference scan and the sweep.
    /// Invalid file names are left alone; this is garbage collection, not repair.</summary>
    public Task<int> CollectAsync(
        IReadOnlyCollection<string> referenced,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(referenced);
        ct.ThrowIfCancellationRequested();
        if (!Directory.Exists(_root))
            return Task.FromResult(0);
        var keep = referenced
            .Where(value => value.Length == 64)
            .Select(value => value.ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal);
        var removed = 0;
        foreach (var path in Directory.EnumerateFiles(_root, "*.blob", SearchOption.TopDirectoryOnly))
        {
            ct.ThrowIfCancellationRequested();
            var hash = Path.GetFileNameWithoutExtension(path);
            if (hash.Length != 64
                || hash.Any(character => character is not (>= '0' and <= '9'
                    or >= 'a' and <= 'f'))
                || keep.Contains(hash))
            {
                continue;
            }
            File.Delete(path);
            removed++;
        }
        return Task.FromResult(removed);
    }

    private string PathFor(string sha256)
    {
        var normalized = sha256.ToLowerInvariant();
        if (normalized.Length != 64
            || normalized.Any(character => character is not (>= '0' and <= '9'
                or >= 'a' and <= 'f')))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                "An attachment digest is not SHA-256.");
        }
        return Path.Combine(_root, normalized + ".blob");
    }

    private async Task WriteAtomicAsync(string sha256, byte[] bytes, CancellationToken ct)
    {
        Directory.CreateDirectory(_root);
        // Attachment bytes are user files selected for sharing; another local account must not read
        // them from the cache before they are published.
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(
                _root,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var set = new ConfinedFileSet(_root);
        set.Write(sha256 + ".blob", bytes);
        await set.CommitAsync(ct).ConfigureAwait(false);
    }
}
