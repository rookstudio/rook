using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Product.Sharing;

namespace Re.Sharing;

/// <summary>The portable codec for a shared profile. The wire form is
/// <c>RLSHARE1:&lt;base64url(gzip(canonical JSON))&gt;</c>: one line a person can send through
/// chat, a ticket or a file. A code is self-contained and immutable; the feed transport only
/// replaces one code line with a newer one. Every decode re-derives the revision hash, verifies
/// each attachment digest and bounds both compressed and expanded sizes before allocating.</summary>
public static class ShareCodec
{
    /// <summary>The only wire prefix this build writes or accepts.</summary>
    public const string Prefix = "RLSHARE1:";

    /// <summary>The document schema this build writes.</summary>
    public const int SchemaVersion = 2;

    /// <summary>The largest content manifest accepted, which bounds a crafted profile's memory.</summary>
    public const int MaximumManifestEntries = 10_000;

    /// <summary>Largest code text accepted, before base64url decoding.</summary>
    public const int MaximumCodeCharacters = 48 * 1024 * 1024;

    /// <summary>Largest expanded JSON accepted, which also bounds a decompression bomb.</summary>
    public const int MaximumDocumentBytes = 32 * 1024 * 1024;

    /// <summary>Largest single attachment accepted.</summary>
    public const long MaximumAttachmentBytes = 16 * 1024 * 1024;

    /// <summary>Largest total attachment payload accepted.</summary>
    public const long MaximumAttachmentsBytes = 24 * 1024 * 1024;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Serializes a fully hydrated document into one share code.</summary>
    public static string Encode(ShareProfileDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        Validate(document, requireAttachmentData: true);
        var expectedRevision = ComputeRevisionId(document);
        if (!string.Equals(
                expectedRevision, document.RevisionId, StringComparison.OrdinalIgnoreCase))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                "The profile's stored revision does not match its content. Refresh and publish it "
                + "again before sharing.");
        }
        var canonical = Sort(document);
        var json = JsonSerializer.SerializeToUtf8Bytes(canonical, Json);
        if (json.Length > MaximumDocumentBytes)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"The profile expands to {json.Length} bytes, over the {MaximumDocumentBytes} byte "
                + "code limit. Remove large user files or send the profile as a smaller build.");
        }

        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
            gzip.Write(json);
        var code = Prefix + Base64UrlEncode(buffer.ToArray());
        if (code.Length > MaximumCodeCharacters)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"The encoded profile is {code.Length} characters, over the "
                + $"{MaximumCodeCharacters} character code limit.");
        }
        return code;
    }

    /// <summary>Decodes and verifies one share code.</summary>
    public static ShareProfileDocument Decode(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        var trimmed = code.Trim();
        if (!trimmed.StartsWith(Prefix, StringComparison.Ordinal))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                "This is not a Rook share code. A code starts with 'RLSHARE1:'.");
        }
        var encoded = trimmed[Prefix.Length..].Trim();
        if (encoded.Length == 0)
        {
            throw new ShareException(ShareCodes.InvalidProfile, "The share code is empty.");
        }
        if (encoded.Length > MaximumCodeCharacters)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"The share code is over the {MaximumCodeCharacters} character limit.");
        }

        byte[] compressed;
        try
        {
            compressed = Base64UrlDecode(encoded);
        }
        catch (FormatException exception)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                "The share code is not valid base64url; it was probably truncated when copied. "
                + exception.Message);
        }

        var json = Decompress(compressed);
        ShareProfileDocument document;
        try
        {
            document = JsonSerializer.Deserialize<ShareProfileDocument>(json, Json)
                ?? throw new ShareException(ShareCodes.InvalidProfile, "The share code is empty.");
        }
        catch (JsonException exception)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                "The share code does not contain a readable profile: " + exception.Message);
        }

        Validate(document, requireAttachmentData: true);
        var expected = ComputeRevisionId(document);
        if (!string.Equals(expected, document.RevisionId, StringComparison.OrdinalIgnoreCase))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                "The share code was edited or corrupted: its content does not match the revision "
                + "hash it declares. Ask for the code again.");
        }
        return Sort(document);
    }

    /// <summary>Computes the canonical content hash a document declares. Attachment bytes are
    /// covered by their SHA-256, so a persisted record with no bytes in memory hashes identically
    /// to the code that produced it.</summary>
    public static string ComputeRevisionId(ShareProfileDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var canonical = Sort(document with
        {
            RevisionId = string.Empty,
            Attachments = document.Attachments
                .Select(attachment => attachment with { Data = null })
                .ToArray(),
        });
        var bytes = JsonSerializer.SerializeToUtf8Bytes(canonical, Json);
        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    /// <summary>Computes the opaque identity of one previewed import. The adapter's preview and
    /// the exact per-file selection are part of the hash, so a changed local target, a changed
    /// document, a different selection or a different adapter plan invalidates the token before
    /// any write. Import recomputes the same identity and refuses a mismatch instead of applying
    /// something the caller never reviewed.</summary>
    public static string ComputePlanId(
        ShareProfileDocument document,
        SharePreview preview,
        string? localTargetId,
        bool replace,
        IReadOnlyList<string>? include = null,
        IReadOnlyList<string>? exclude = null,
        bool preserveLocalAdditions = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(preview);
        var identity = new SharePlanIdentity(
            document.RevisionId,
            localTargetId,
            replace,
            Selection(include),
            Selection(exclude),
            preview,
            preserveLocalAdditions);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(identity, Json);
        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static string[] Selection(IReadOnlyList<string>? ids) =>
        ids is null
            ? []
            : ids.Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToArray();

    private sealed record SharePlanIdentity(
        string RevisionId,
        string? LocalTargetId,
        bool Replace,
        IReadOnlyList<string> Include,
        IReadOnlyList<string> Exclude,
        SharePreview Preview,
        bool PreserveLocalAdditions = false);

    /// <summary>Validates a document without serializing it. <paramref name="requireAttachmentData"/>
    /// is false for a persisted record, whose bytes live in the blob store.</summary>
    public static void Validate(ShareProfileDocument document, bool requireAttachmentData)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.SchemaVersion != SchemaVersion)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"Share profile schema {document.SchemaVersion} is not supported; this build "
                + $"writes and reads schema {SchemaVersion}.");
        }
        RequirePrintable(document.ProfileId, "profile id", 128);
        RequirePrintable(document.Name, "name", 160);
        RequirePrintable(document.GameId, "game id", 96);
        RequirePrintable(document.GameName, "game name", 96);
        RequirePrintable(document.Payload.Kind, "payload kind", 96);
        Require(document.Payload.Json, "payload");
        RequireOptional(document.Description, "description", 4096);
        RequireOptional(document.Author, "author", 160);
        if (document.Revision < 1)
        {
            throw new ShareException(ShareCodes.InvalidProfile, "A share revision must be positive.");
        }
        if (document.Attachments.Count > MaximumManifestEntries)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"The profile carries {document.Attachments.Count} attachments, over the "
                + $"{MaximumManifestEntries} attachment limit.");
        }

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var attachment in document.Attachments)
        {
            ValidatePath(attachment.Path);
            if (!ShareAttachmentPolicy.IsAllowed(attachment.Path, out var policyReason))
            {
                throw new ShareException(ShareCodes.InvalidProfile, policyReason!);
            }
            if (!paths.Add(attachment.Path))
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    $"The profile contains '{attachment.Path}' twice.");
            }
            if (attachment.Size < 0 || attachment.Size > MaximumAttachmentBytes)
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    $"Attachment '{attachment.Path}' has an invalid size.");
            }
            total = checked(total + attachment.Size);
            var hash = Hex(attachment.Sha256);
            if (attachment.Data is null)
            {
                if (requireAttachmentData)
                {
                    throw new ShareException(
                        ShareCodes.InvalidProfile,
                        $"Attachment '{attachment.Path}' has no bytes in this code.");
                }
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
            var actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (!string.Equals(actual, hash, StringComparison.Ordinal))
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    $"Attachment '{attachment.Path}' does not match its SHA-256; the profile is "
                    + "corrupt.");
            }
        }
        if (total > MaximumAttachmentsBytes)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"The profile carries {total} attachment bytes, over the "
                + $"{MaximumAttachmentsBytes} byte limit.");
        }
        if (document.ApproximateBytes < 0)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                "The profile declares a negative download size.");
        }
        if (document.Sources.Count > MaximumManifestEntries)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"The profile carries {document.Sources.Count} sources, over the "
                + $"{MaximumManifestEntries} source limit.");
        }
        foreach (var source in document.Sources)
        {
            if (source is null)
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    "The profile source list contains a null entry.");
            }
            RequirePrintable(source.Kind, "source kind", 32);
            RequirePrintable(source.Prefix, "source prefix", 512);
            RequirePrintable(source.Purpose, "source purpose", 512);
        }
        ValidateReferences(document.Payload.References);
        ValidateManifest(document.Manifest);
    }

    private static void ValidateReferences(IReadOnlyList<ShareContentEntry>? references)
    {
        if (references is null)
            return;
        if (references.Count > MaximumManifestEntries)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"The payload carries {references.Count} references, over the "
                + $"{MaximumManifestEntries} entry limit.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reference in references)
        {
            if (reference is null)
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    "The payload reference list contains a null entry.");
            }
            RequirePrintable(reference.Id, "reference id", 200);
            RequirePrintable(reference.Name, "reference name", 200);
            RequirePrintable(reference.Kind, "reference kind", 64);
            RequirePrintable(reference.Provider, "reference provider", 64);
            if (!ids.Add(reference.Id))
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    $"The payload contains reference '{reference.Id}' twice.");
            }
            if (reference.Size < 0)
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    $"Reference '{reference.Id}' declares a negative size.");
            }
            if (reference.Sha256 is not null)
                Hex(reference.Sha256);
            RequireOptionalPrintable(reference.Version, "reference version", 128);
            RequireOptionalPrintable(reference.ProjectId, "reference project id", 128);
            RequireOptionalPrintable(reference.FileId, "reference file id", 128);
            RequireOptionalPrintable(reference.Side, "reference side", 32);
            RequireOptionalPrintable(reference.Source, "reference source", 512);
            ValidateInstallHint(reference.InstallHint, $"Reference '{reference.Id}'");
        }
    }

    private static void RequirePrintable(string? value, string label, int maximumLength)
    {
        Require(value, label, maximumLength);
        if (value!.Any(char.IsControl))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"The profile's {label} contains control characters.");
        }
    }

    private static void ValidateManifest(ShareContentManifest? manifest)
    {
        if (manifest is null)
            return;
        if (manifest.Entries.Count > MaximumManifestEntries)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"The content manifest carries {manifest.Entries.Count} entries, over the "
                + $"{MaximumManifestEntries} entry limit.");
        }

        RequirePrintable(manifest.Policy, "manifest policy", 64);
        RequireOptionalPrintable(manifest.GameVersion, "manifest game version", 128);
        RequireOptionalPrintable(manifest.Loader, "manifest loader", 128);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in manifest.Entries)
        {
            if (entry is null)
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    "The content manifest contains a null entry.");
            }
            RequirePrintable(entry.Id, "content id", 200);
            RequirePrintable(entry.Name, "content name", 200);
            RequirePrintable(entry.Kind, "content kind", 64);
            if (!ids.Add(entry.Id))
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    $"The content manifest contains '{entry.Id}' twice.");
            }
            if (entry.Size < 0)
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    $"Content entry '{entry.Id}' declares a negative size.");
            }
            if (entry.Sha256 is not null)
                Hex(entry.Sha256);
            RequireOptionalPrintable(entry.Version, "content version", 128);
            RequireOptionalPrintable(entry.Provider, "content provider", 64);
            RequireOptionalPrintable(entry.ProjectId, "content project id", 128);
            RequireOptionalPrintable(entry.FileId, "content file id", 128);
            RequireOptionalPrintable(entry.Side, "content side", 32);
            RequireOptionalPrintable(entry.Source, "content source", 512);
            ValidateInstallHint(entry.InstallHint, $"Content entry '{entry.Id}'");
        }
    }

    private static void ValidateInstallHint(string? installHint, string subject)
    {
        if (installHint is null)
            return;
        if (string.IsNullOrWhiteSpace(installHint) || installHint.Length > 512)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"{subject} has an invalid install hint.");
        }
        if (installHint.Any(char.IsControl))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"{subject} install hint must be a single line without control characters.");
        }
    }

    private static void RequireOptionalPrintable(string? value, string label, int maximumLength)
    {
        RequireOptional(value, label, maximumLength);
        if (value is not null && value.Any(char.IsControl))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"The profile's {label} contains control characters.");
        }
    }

    /// <summary>Sorts the collections that enter the canonical hash, so adapter declaration order
    /// never changes a revision id. Returns a new document.</summary>
    public static ShareProfileDocument Sort(ShareProfileDocument document) =>
        document with
        {
            Attachments = document.Attachments
                .OrderBy(attachment => attachment.Path, StringComparer.Ordinal)
                .ToArray(),
            Sources = document.Sources
                .OrderBy(source => source.Kind, StringComparer.Ordinal)
                .ThenBy(source => source.Prefix, StringComparer.Ordinal)
                .ThenBy(source => source.Purpose, StringComparer.Ordinal)
                .ToArray(),
            Payload = document.Payload.References is null
                ? document.Payload
                : document.Payload with
                {
                    References = document.Payload.References
                        .Where(reference => reference is not null)
                        .OrderBy(reference => reference.Id, StringComparer.Ordinal)
                        .ToArray(),
                },
            Manifest = document.Manifest is null
                ? null
                : document.Manifest with
                {
                    Entries = document.Manifest.Entries
                        .OrderBy(entry => entry.Id, StringComparer.Ordinal)
                        .ToArray(),
                },
        };

    /// <summary>Validates one attachment path in the canonical `/` form used on the wire and
    /// refuses a backslash, absolute, traversing or otherwise unportable name.</summary>
    public static string ValidatePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path.Contains('\\'))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"Attachment path '{path}' must use '/' separators; backslashes are not portable.");
        }
        if (path.Length > 512)
        {
            throw new ShareException(ShareCodes.InvalidProfile, "An attachment path is too long.");
        }
        if (path.Any(char.IsControl))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"Attachment path '{path}' contains control characters.");
        }
        if (path.StartsWith('/') || path.Contains(':', StringComparison.Ordinal))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"Attachment path '{path}' must be relative and portable.");
        }
        var segments = path.Split('/', StringSplitOptions.None);
        if (segments.Any(segment => segment.Length == 0 || segment is "." or ".."))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"Attachment path '{path}' contains an empty, dot or reserved segment.");
        }
        return path;
    }

    private static byte[] Decompress(byte[] compressed)
    {
        try
        {
            using var input = new MemoryStream(compressed, writable: false);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[64 * 1024];
            while (true)
            {
                var read = gzip.Read(buffer, 0, buffer.Length);
                if (read == 0)
                    break;
                if (output.Length + read > MaximumDocumentBytes)
                {
                    throw new ShareException(
                        ShareCodes.InvalidProfile,
                        $"The share code expands over the {MaximumDocumentBytes} byte limit.");
                }
                output.Write(buffer, 0, read);
            }
            return output.ToArray();
        }
        catch (InvalidDataException exception)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                "The share code is corrupt or truncated: " + exception.Message);
        }
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static byte[] Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded += (padded.Length % 4) switch
        {
            2 => "==",
            3 => "=",
            0 => string.Empty,
            _ => throw new FormatException("Invalid base64url length."),
        };
        return Convert.FromBase64String(padded);
    }

    private static string Hex(string value)
    {
        var normalized = value.Trim().ToLowerInvariant();
        if (normalized.Length != 64 || !normalized.All(character =>
                character is >= '0' and <= '9' or >= 'a' and <= 'f'))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"'{value}' is not a SHA-256 digest.");
        }
        return normalized;
    }

    private static void Require(string? value, string label, int maximumLength = int.MaxValue)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"A share profile requires a non-empty {label}.");
        }
        if (value.Length > maximumLength)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"The profile's {label} is longer than {maximumLength} characters.");
        }
    }

    private static void RequireOptional(string? value, string label, int maximumLength)
    {
        if (value is not null && value.Length > maximumLength)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"The profile's {label} is longer than {maximumLength} characters.");
        }
    }
}
