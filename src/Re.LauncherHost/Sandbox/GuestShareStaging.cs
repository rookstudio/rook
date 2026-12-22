using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Module.Sdk;
using Re.Platform.Local.Sandbox;
using Re.Product.Sharing;
using Re.Sandbox.Guest;
using Re.Sharing;

namespace Re.LauncherHost;

/// <summary>Host-owned staging for one share dispatch. Large request documents and attachment
/// bytes move through the bounded host-call channel in fixed chunks identified only by SHA-256
/// and size; no host path or staging token is exposed to the guest. The temporary root is private
/// to the dispatch and removed on disposal.</summary>
internal sealed class GuestShareStaging : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _blobs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _blobSizes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _uploaded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, UploadState> _uploads = new(StringComparer.Ordinal);
    private string? _root;
    private int _disposed;

    internal async Task<(ShareProfileDocument Profile, IReadOnlyList<GuestShareStagedAttachment> Attachments)>
        StageShareProfileAsync(ShareProfileDocument profile, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (Volatile.Read(ref _disposed) != 0)
            throw new GuestModuleFailure("request.invalid", "The share staging context is closed.");
        var attachments = profile.Attachments;
        if (ValidateAttachmentMetadata(attachments, out var normalizedShas) is { } metadataError)
        {
            throw new GuestModuleFailure(
                "request.invalid",
                $"The share profile attachments are invalid: {metadataError}");
        }

        var root = EnsureRoot();
        var attachmentDir = Path.Combine(root, "attachments");
        var store = new ShareBlobStore(attachmentDir);
        IReadOnlyList<ShareAttachment> stripped;
        try
        {
            stripped = await store.SaveAsync(attachments, ct).ConfigureAwait(false);
        }
        catch (ShareException exception)
        {
            throw new GuestModuleFailure(
                "request.invalid",
                $"The share profile attachments are invalid: {exception.Message}");
        }
        catch (IOException)
        {
            throw new GuestModuleFailure(
                "request.invalid",
                "The share profile attachment bytes could not be staged.");
        }

        var descriptors = new List<GuestShareStagedAttachment>(attachments.Count);
        for (var index = 0; index < attachments.Count; index++)
        {
            var original = attachments[index];
            if (original.Data is null)
                continue;
            var sha = normalizedShas[index];
            var path = Path.Combine(attachmentDir, sha + ".blob");
            if (!File.Exists(path))
            {
                throw new GuestModuleFailure(
                    "request.invalid",
                    "A staged share attachment blob is missing after validation.");
            }
            lock (_gate)
            {
                _blobs[sha] = path;
                _blobSizes[sha] = original.Size;
            }
            descriptors.Add(new GuestShareStagedAttachment(index, sha, original.Size));
        }
        return (profile with { Attachments = stripped }, descriptors);
    }

    internal async Task<GuestShareStageBlob> StageHostDocumentAsync(
        byte[] bytes,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (Volatile.Read(ref _disposed) != 0)
            throw new GuestModuleFailure("request.invalid", "The share staging context is closed.");
        if (bytes.LongLength > GuestContributionLimits.MaxShareStagedDocumentBytes)
        {
            throw new GuestModuleFailure(
                "request.invalid",
                "The staged share request document exceeds the bounded size.");
        }
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var path = await WriteBlobAsync("documents", sha, bytes, ct).ConfigureAwait(false);
        lock (_gate)
        {
            _blobs[sha] = path;
            _blobSizes[sha] = bytes.LongLength;
        }
        return new GuestShareStageBlob(sha, bytes.LongLength);
    }

    internal async Task<JsonElement> ResolveResultAsync(
        JsonElement value,
        string subject,
        CancellationToken ct)
    {
        if (value.ValueKind != JsonValueKind.Object
            || !value.TryGetProperty(GuestShareStagingProtocol.StagedResultProperty, out var markerElement))
        {
            return value;
        }

        var propertyCount = 0;
        foreach (var property in value.EnumerateObject())
        {
            propertyCount++;
            if (!string.Equals(
                    property.Name,
                    GuestShareStagingProtocol.StagedResultProperty,
                    StringComparison.Ordinal))
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    $"The guest {subject} staged result carries an unexpected property.");
            }
        }
        if (propertyCount != 1)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest {subject} staged result marker is invalid.");
        }

        GuestShareStagedResult? marker;
        try
        {
            marker = markerElement.Deserialize<GuestShareStagedResult>(GuestJson.StrictOptions);
        }
        catch (JsonException)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest {subject} staged result marker is invalid.");
        }
        if (GuestContributionValidation.ValidateStagedResult(marker, out var sha) is { } markerError)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest {subject} staged result is invalid: {markerError}");
        }

        string path;
        long size;
        lock (_gate)
        {
            if (!_uploaded.Contains(sha)
                || !_blobs.TryGetValue(sha, out var foundPath)
                || !_blobSizes.TryGetValue(sha, out size))
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    $"The guest {subject} staged result blob is missing or incomplete.");
            }
            path = foundPath;
        }
        if (size != marker!.Size)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest {subject} staged result size does not match its blob.");
        }

        var bytes = await ReadExactFileAsync(path, size, ct).ConfigureAwait(false);
        var actualSha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!string.Equals(actualSha, sha, StringComparison.Ordinal))
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest {subject} staged result does not match its checksum.");
        }

        string json;
        try
        {
            json = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest {subject} staged result is not valid UTF-8.");
        }

        JsonDocument document;
        try
        {
            document = GuestJson.ParseStrict(
                json,
                GuestContributionLimits.MaxShareStagedDocumentBytes,
                maxDepth: 64);
        }
        catch (JsonException)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest {subject} staged result is not valid strict JSON.");
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || GuestJson.FindDuplicateProperty(root) is not null)
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    $"The guest {subject} staged result must be a strict JSON object without duplicate fields.");
            }
            return root.Clone();
        }
    }

    internal async Task<SandboxHostCallOutcome> HandleCallAsync(
        string operation,
        string arguments,
        CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return Failure("share.stage-inactive", "The share staging context is closed.");
        try
        {
            switch (operation)
            {
                case GuestShareStagingProtocol.ReadOperation:
                    return await HandleReadAsync(arguments, ct).ConfigureAwait(false);
                case GuestShareStagingProtocol.BeginOperation:
                    return HandleBegin(arguments);
                case GuestShareStagingProtocol.ChunkOperation:
                    return await HandleChunkAsync(arguments, ct).ConfigureAwait(false);
                case GuestShareStagingProtocol.CommitOperation:
                    return await HandleCommitAsync(arguments, ct).ConfigureAwait(false);
                default:
                    return Failure("request.invalid", "The share staging operation is not supported.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (GuestModuleFailure failure)
        {
            return Failure(failure.Code, failure.Message);
        }
        catch (JsonException)
        {
            return Failure("request.invalid", "The share staging request is not valid strict JSON.");
        }
        catch (NotSupportedException)
        {
            return Failure("request.invalid", "The share staging request shape is not supported.");
        }
        catch (ArgumentException)
        {
            return Failure("share.stage-too-large", "The share staging chunk exceeds the bounded envelope.");
        }
        catch (IOException)
        {
            return Failure(
                "share.stage-failed",
                "The host share staging store could not complete the operation.");
        }
        catch (UnauthorizedAccessException)
        {
            return Failure(
                "share.stage-failed",
                "The host share staging store could not complete the operation.");
        }
    }

    internal static string? ValidateCaptureAttachments(IReadOnlyList<ShareAttachment>? attachments)
    {
        if (ValidateAttachmentMetadata(attachments, out var normalizedShas) is { } metadataError)
            return metadataError;
        for (var index = 0; index < attachments!.Count; index++)
        {
            var attachment = attachments[index];
            if (attachment.Data is null)
                continue;
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(attachment.Data);
            }
            catch (FormatException)
            {
                return "A share attachment payload is not valid base64.";
            }
            if (bytes.LongLength != attachment.Size)
                return "A share attachment payload length does not match its declared size.";
            var actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (!string.Equals(actual, normalizedShas[index], StringComparison.Ordinal))
                return "A share attachment payload does not match its declared SHA-256.";
        }
        return null;
    }

    private static string? ValidateAttachmentMetadata(
        IReadOnlyList<ShareAttachment>? attachments,
        out string[] normalizedShas)
    {
        normalizedShas = [];
        if (attachments is null)
            return "The share attachment collection is missing.";
        if (attachments.Count > GuestContributionLimits.MaxShareAttachments)
            return "The share attachment collection is too large.";
        var normalized = new string[attachments.Count];
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        for (var index = 0; index < attachments.Count; index++)
        {
            var attachment = attachments[index];
            if (attachment is null)
                return "The share attachment collection contains a null entry.";
            try
            {
                ShareCodec.ValidatePath(attachment.Path);
            }
            catch (ShareException exception)
            {
                return exception.Message;
            }
            catch (ArgumentException)
            {
                return "A share attachment path is missing or invalid.";
            }
            if (!ShareAttachmentPolicy.IsAllowed(attachment.Path, out var policyReason))
                return policyReason ?? "A share attachment path is not allowed.";
            if (!paths.Add(attachment.Path))
                return "The share attachment collection contains a duplicate path.";
            if (!GuestContributionValidation.TryNormalizeSha256(attachment.Sha256, out var sha))
                return "A share attachment sha256 is not a SHA-256 digest.";
            if (attachment.Size < 0
                || attachment.Size > GuestContributionLimits.MaxShareAttachmentBytes)
            {
                return "A share attachment declares a negative or oversized byte count.";
            }
            try
            {
                total = checked(total + attachment.Size);
            }
            catch (OverflowException)
            {
                return "The share attachment sizes overflow the bounded total.";
            }
            if (total > GuestContributionLimits.MaxShareAttachmentsBytes)
                return "The share attachment collection exceeds the bounded total size.";
            if (attachment.Data is { } data
                && (data.Length > GuestContributionLimits.MaxShareAttachmentBase64Length
                    || GuestJson.HasControl(data)))
            {
                return "A share attachment payload exceeds the bounded size or contains control characters.";
            }
            normalized[index] = sha;
        }
        normalizedShas = normalized;
        return null;
    }

    private async Task<SandboxHostCallOutcome> HandleReadAsync(
        string arguments,
        CancellationToken ct)
    {
        if (!TryReadArguments<GuestShareStageReadRequest>(arguments, out var request, out var parseError)
            || request is null)
        {
            return Failure("request.invalid", parseError ?? "The share staging request is invalid.");
        }
        if (!GuestContributionValidation.TryNormalizeSha256(request.Sha256, out var sha))
            return Failure("request.invalid", "The staged share blob digest is invalid.");
        if (request.Offset < 0)
            return Failure("share.stage-invalid", "The staged share blob offset is invalid.");

        string path;
        long size;
        lock (_gate)
        {
            if (!_blobs.TryGetValue(sha, out var foundPath)
                || !_blobSizes.TryGetValue(sha, out size))
            {
                return Failure("share.stage-missing", "The staged share blob is not available.");
            }
            path = foundPath;
        }
        if (request.Offset > size)
            return Failure("share.stage-invalid", "The staged share blob offset is out of range.");
        if (size == 0)
        {
            if (request.Offset != 0)
                return Failure("share.stage-invalid", "The staged share blob offset is out of range.");
            return Success(new GuestShareStageReadReply(string.Empty, false));
        }
        if (request.Offset == size)
            return Failure("share.stage-invalid", "The staged share blob offset is out of range.");

        var length = (int)Math.Min(
            GuestContributionLimits.MaxShareStageChunkBytes,
            size - request.Offset);
        var buffer = new byte[length];
        await using (var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 16 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            if (stream.Length != size)
                return Failure("share.stage-invalid", "The staged share blob size changed.");
            stream.Seek(request.Offset, SeekOrigin.Begin);
            var readTotal = 0;
            while (readTotal < length)
            {
                var read = await stream
                    .ReadAsync(buffer.AsMemory(readTotal, length - readTotal), ct)
                    .ConfigureAwait(false);
                if (read == 0)
                    return Failure("share.stage-invalid", "The staged share blob is truncated.");
                readTotal += read;
            }
        }
        return Success(new GuestShareStageReadReply(
            Convert.ToBase64String(buffer),
            request.Offset + length < size));
    }

    private SandboxHostCallOutcome HandleBegin(string arguments)
    {
        if (!TryReadArguments<GuestShareStageBeginRequest>(arguments, out var request, out var parseError)
            || request is null)
        {
            return Failure("request.invalid", parseError ?? "The share staging request is invalid.");
        }
        if (!GuestContributionValidation.TryNormalizeSha256(request.Sha256, out var sha))
            return Failure("request.invalid", "The staged share blob digest is invalid.");
        if (request.Size < 0
            || request.Size > GuestContributionLimits.MaxShareStagedDocumentBytes)
        {
            return Failure("share.stage-invalid", "The staged share blob size is outside the bounded size.");
        }

        lock (_gate)
        {
            if (_uploads.ContainsKey(sha) || _uploaded.Contains(sha))
            {
                return Failure(
                    "share.stage-invalid",
                    "The staged share blob is already being uploaded or is complete.");
            }
        }

        var root = EnsureRoot();
        var uploadDir = Path.Combine(root, "uploads");
        Directory.CreateDirectory(uploadDir);
        var path = Path.Combine(uploadDir, sha + ".part");
        FileStream stream;
        try
        {
            stream = new FileStream(
                path,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (IOException)
        {
            return Failure(
                "share.stage-failed",
                "The host share staging store could not open the upload.");
        }
        var state = new UploadState(sha, request.Size, path, stream);
        lock (_gate)
        {
            if (!_uploads.TryAdd(sha, state))
            {
                stream.Dispose();
                TryDeleteFile(path);
                return Failure(
                    "share.stage-invalid",
                    "The staged share blob is already being uploaded.");
            }
        }
        return Success<GuestShareStageBeginRequest>(null);
    }

    private async Task<SandboxHostCallOutcome> HandleChunkAsync(
        string arguments,
        CancellationToken ct)
    {
        if (!TryReadArguments<GuestShareStageChunkRequest>(arguments, out var request, out var parseError)
            || request is null)
        {
            return Failure("request.invalid", parseError ?? "The share staging request is invalid.");
        }
        if (!GuestContributionValidation.TryNormalizeSha256(request.Sha256, out var sha))
            return Failure("request.invalid", "The staged share blob digest is invalid.");
        if (request.Offset < 0)
            return Failure("share.stage-invalid", "The staged share chunk offset is invalid.");
        if (request.Data is null
            || request.Data.Length == 0
            || request.Data.Length > (4 * ((GuestContributionLimits.MaxShareStageChunkBytes + 2) / 3))
            || request.Data.Length % 4 != 0
            || !IsStrictBase64(request.Data))
        {
            return Failure("share.stage-invalid", "The staged share chunk payload is invalid.");
        }
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(request.Data);
        }
        catch (FormatException)
        {
            return Failure("share.stage-invalid", "The staged share chunk payload is not valid base64.");
        }
        if (bytes.Length == 0
            || bytes.Length > GuestContributionLimits.MaxShareStageChunkBytes)
        {
            return Failure("share.stage-invalid", "The staged share chunk length is outside the bounded size.");
        }

        UploadState? state;
        lock (_gate)
            _uploads.TryGetValue(sha, out state);
        if (state is null)
            return Failure("share.stage-missing", "The staged share upload is not active.");
        if (request.Offset != state.Written)
            return Failure("share.stage-invalid", "The staged share chunk offset is out of sequence.");
        if (state.Written + bytes.Length > state.Size)
            return Failure("share.stage-invalid", "The staged share chunk exceeds the declared size.");
        try
        {
            await state.Stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return Failure(
                "share.stage-failed",
                "The host share staging store could not write the upload chunk.");
        }
        state.Written += bytes.Length;
        return Success<GuestShareStageChunkRequest>(null);
    }

    private async Task<SandboxHostCallOutcome> HandleCommitAsync(
        string arguments,
        CancellationToken ct)
    {
        if (!TryReadArguments<GuestShareStageCommitRequest>(arguments, out var request, out var parseError)
            || request is null)
        {
            return Failure("request.invalid", parseError ?? "The share staging request is invalid.");
        }
        if (!GuestContributionValidation.TryNormalizeSha256(request.Sha256, out var sha))
            return Failure("request.invalid", "The staged share blob digest is invalid.");

        UploadState? state;
        lock (_gate)
            _uploads.TryGetValue(sha, out state);
        if (state is null)
            return Failure("share.stage-missing", "The staged share upload is not active.");
        if (state.Written != state.Size)
        {
            DiscardUpload(state);
            return Failure("share.stage-invalid", "The staged share upload is incomplete.");
        }

        try
        {
            await state.Stream.FlushAsync(ct).ConfigureAwait(false);
            await state.Stream.DisposeAsync().ConfigureAwait(false);
            state.StreamClosed = true;
            var actual = await HashFileAsync(state.Path, ct).ConfigureAwait(false);
            if (!string.Equals(actual, sha, StringComparison.Ordinal))
            {
                DiscardUpload(state);
                return Failure(
                    "share.stage-invalid",
                    "The staged share blob does not match its declared checksum.");
            }

            var root = EnsureRoot();
            var documentDir = Path.Combine(root, "documents");
            Directory.CreateDirectory(documentDir);
            var target = Path.Combine(documentDir, sha + ".blob");
            File.Move(state.Path, target, overwrite: true);
            lock (_gate)
            {
                _uploads.Remove(sha);
                _blobs[sha] = target;
                _blobSizes[sha] = state.Size;
                _uploaded.Add(sha);
            }
            state.Completed = true;
            return Success(new GuestShareStageCommitReply(state.Size));
        }
        catch (IOException)
        {
            DiscardUpload(state);
            return Failure(
                "share.stage-failed",
                "The host share staging store could not commit the upload.");
        }
    }

    private async Task<string> WriteBlobAsync(
        string directoryName,
        string sha,
        byte[] bytes,
        CancellationToken ct)
    {
        var root = EnsureRoot();
        var directory = Path.Combine(root, directoryName);
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, sha + ".blob");
        if (File.Exists(target) && new FileInfo(target).Length == bytes.LongLength)
            return target;
        var temporary = Path.Combine(directory, "." + sha + "." + Guid.NewGuid().ToString("N") + ".part");
        try
        {
            await using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }
            File.Move(temporary, target, overwrite: true);
            return target;
        }
        catch
        {
            TryDeleteFile(temporary);
            throw;
        }
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            if (read == 0)
                break;
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static async Task<byte[]> ReadExactFileAsync(
        string path,
        long size,
        CancellationToken ct)
    {
        if (size < 0 || size > GuestContributionLimits.MaxShareStagedDocumentBytes)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The staged share result exceeds the bounded size.");
        }
        var bytes = new byte[(int)size];
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length != size)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The staged share result blob has the wrong size.");
        }
        var readTotal = 0;
        while (readTotal < bytes.Length)
        {
            var read = await stream
                .ReadAsync(bytes.AsMemory(readTotal, bytes.Length - readTotal), ct)
                .ConfigureAwait(false);
            if (read == 0)
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    "The staged share result blob is truncated.");
            }
            readTotal += read;
        }
        return bytes;
    }

    private string EnsureRoot()
    {
        lock (_gate)
        {
            if (_root is not null)
                return _root;
            if (Volatile.Read(ref _disposed) != 0)
                throw new GuestModuleFailure("request.invalid", "The share staging context is closed.");
            var root = Path.Combine(
                Path.GetTempPath(),
                "rook-share-stage-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    root,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            _root = root;
            return root;
        }
    }

    private static bool TryReadArguments<T>(
        string arguments,
        out T? value,
        out string? error)
        where T : class
    {
        value = null;
        error = null;
        if (string.IsNullOrEmpty(arguments))
        {
            error = "The share staging request is missing.";
            return false;
        }
        JsonDocument document;
        try
        {
            document = GuestJson.ParseStrict(
                arguments,
                GuestHostReplyCodec.MaxRequestBytes,
                maxDepth: 16);
        }
        catch (JsonException)
        {
            error = "The share staging request is not valid strict JSON or exceeds the bounded size.";
            return false;
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || GuestJson.FindDuplicateProperty(root) is not null)
            {
                error = "The share staging request must be a strict JSON object without duplicate fields.";
                return false;
            }
            try
            {
                value = root.Deserialize<T>(GuestJson.StrictOptions);
            }
            catch (JsonException)
            {
                error = "The share staging request has an invalid shape or unknown fields.";
                return false;
            }
            if (value is null)
            {
                error = "The share staging request is empty.";
                return false;
            }
            return true;
        }
    }

    private static bool IsStrictBase64(string value)
    {
        foreach (var character in value)
        {
            if (character is >= 'A' and <= 'Z'
                or >= 'a' and <= 'z'
                or >= '0' and <= '9'
                or '+' or '/'
                or '=')
            {
                continue;
            }
            return false;
        }
        return true;
    }

    private static SandboxHostCallOutcome Success<T>(T? value)
    {
        JsonElement? element = value is null
            ? null
            : JsonSerializer.SerializeToElement(value, value.GetType(), GuestJson.Options);
        return SandboxHostCallOutcome.Success(
            GuestHostReplyCodec.Serialize(new GuestHostCallReply(true, element)));
    }

    private static SandboxHostCallOutcome Failure(string code, string message) =>
        SandboxHostCallOutcome.Failure(code, BoundMessage(message));

    private static string BoundMessage(string? message)
    {
        if (string.IsNullOrEmpty(message))
            return "The share staging operation failed.";
        return message.Length <= 512 ? message : message[..512];
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private void DiscardUpload(UploadState state)
    {
        lock (_gate)
            _uploads.Remove(state.Key);
        if (!state.StreamClosed)
        {
            try
            {
                state.Stream.Dispose();
            }
            catch (IOException)
            {
            }
            state.StreamClosed = true;
        }
        TryDeleteFile(state.Path);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        UploadState[] states;
        string? root;
        lock (_gate)
        {
            states = [.. _uploads.Values];
            _uploads.Clear();
            _blobs.Clear();
            _blobSizes.Clear();
            _uploaded.Clear();
            root = _root;
            _root = null;
        }
        foreach (var state in states)
        {
            if (!state.Completed)
            {
                state.Completed = true;
                if (!state.StreamClosed)
                {
                    try
                    {
                        state.Stream.Dispose();
                    }
                    catch (IOException)
                    {
                    }
                    state.StreamClosed = true;
                }
                TryDeleteFile(state.Path);
            }
        }
        if (root is not null)
        {
            try
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed class UploadState(
        string key,
        long size,
        string path,
        FileStream stream)
    {
        internal string Key { get; } = key;
        internal long Size { get; } = size;
        internal string Path { get; } = path;
        internal FileStream Stream { get; } = stream;
        internal long Written { get; set; }
        internal bool StreamClosed { get; set; }
        internal bool Completed { get; set; }
    }
}
