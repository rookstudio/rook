using System.Security.Cryptography;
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
                await WriteAtomicAsync(path, bytes, ct).ConfigureAwait(false);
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
            var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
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

    private string PathFor(string sha256) => Path.Combine(_root, sha256.ToLowerInvariant() + ".blob");

    private static async Task WriteAtomicAsync(string path, byte[] bytes, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        // Attachment bytes are user files selected for sharing; another local account must not read
        // them from the cache before they are published.
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(
                directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 64 * 1024,
                Options = FileOptions.Asynchronous,
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var stream = new FileStream(temporary, options))
            {
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (IOException)
            {
            }
        }
    }
}
