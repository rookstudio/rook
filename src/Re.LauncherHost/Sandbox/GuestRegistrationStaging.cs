using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Platform.Local.Sandbox;
using Re.Sandbox.Guest;

namespace Re.LauncherHost;

/// <summary>One dispatch-scoped JSON transfer for registration or a reconciliation plan.
/// The host selects the bound; the terminal reply must identify the committed bytes.</summary>
internal sealed class GuestRegistrationStaging(
    int maxBytes = GuestRegistrationTransport.MaxRegistrationBytes) : IDisposable
{
    internal int MaxBytes => maxBytes;

    private readonly object _gate = new();
    private MemoryStream? _upload;
    private string? _uploadSha;
    private long _declaredSize;
    private long _written;
    private byte[]? _completedBytes;
    private string? _completedSha;
    private long _completedSize;
    private bool _disposed;

    internal bool HasActivity
    {
        get
        {
            lock (_gate)
                return _upload is not null || _completedBytes is not null;
        }
    }

    internal Task<SandboxHostCallOutcome> HandleCallAsync(
        string operation,
        string arguments,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_disposed)
            {
                return Task.FromResult(Failure(
                    "registration.inactive",
                    "The guest registration transfer is closed."));
            }
        }

        var outcome = operation switch
        {
            GuestRegistrationTransport.BeginOperation => HandleBegin(arguments),
            GuestRegistrationTransport.ChunkOperation => HandleChunk(arguments),
            GuestRegistrationTransport.CommitOperation => HandleCommit(arguments),
            _ => Failure("request.invalid", "The registration transfer operation is not supported."),
        };
        return Task.FromResult(outcome);
    }

    internal bool TryTakeValue(JsonElement? terminal, out JsonElement? value, out string? error)
    {
        value = null;
        error = null;
        byte[]? bytes;
        string? expectedSha;
        long expectedSize;
        lock (_gate)
        {
            if (_upload is not null)
            {
                error = "The guest registration transfer is incomplete.";
                return false;
            }
            if (_completedBytes is null)
                return true;
            bytes = _completedBytes;
            expectedSha = _completedSha;
            expectedSize = _completedSize;
            _completedBytes = null;
        }

        // Commit already verified the buffered bytes. Bind the terminal reply to that upload.
        GuestRegistrationStagedResult? marker;
        try
        {
            marker = terminal?.Deserialize<GuestRegistrationStagedResult>(GuestJson.StrictOptions);
        }
        catch (JsonException)
        {
            marker = null;
        }
        if (marker is null || marker.SchemaVersion != GuestRegistrationTransport.SchemaVersion
            || marker.Size != expectedSize || !string.Equals(marker.Sha256, expectedSha, StringComparison.Ordinal))
        {
            error = "The registration reply does not match the committed transfer.";
            return false;
        }

        string json;
        try
        {
            json = new UTF8Encoding(
                encoderShouldEmitUTF8Identifier: false,
                throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            error = "The guest registration transfer is not valid UTF-8.";
            return false;
        }

        JsonDocument document;
        try
        {
            document = GuestJson.ParseStrict(
                json,
                maxBytes,
                maxDepth: 64);
        }
        catch (JsonException)
        {
            error = "The guest registration transfer is not valid strict JSON.";
            return false;
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || GuestJson.FindDuplicateProperty(root) is not null)
            {
                error = "The guest registration transfer must be a strict JSON object without duplicate fields.";
                return false;
            }
            value = root.Clone();
        }
        return true;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _upload?.Dispose();
            _upload = null;
            _uploadSha = null;
            _declaredSize = 0;
            _written = 0;
            _completedBytes = null;
            _completedSha = null;
            _completedSize = 0;
        }
    }

    private SandboxHostCallOutcome HandleBegin(string arguments)
    {
        if (!TryReadArguments<GuestRegistrationBeginRequest>(arguments, out var request, out var parseError)
            || request is null)
        {
            return Failure("request.invalid", parseError ?? "The registration begin request is invalid.");
        }
        if (request.SchemaVersion != GuestRegistrationTransport.SchemaVersion)
            return Failure("registration.invalid", "The registration transfer schema version is unsupported.");
        if (!GuestContributionValidation.TryNormalizeSha256(request.Sha256, out var sha))
            return Failure("registration.invalid", "The registration transfer digest is invalid.");
        if (request.Size < 0 || request.Size > maxBytes)
        {
            return Failure(
                "result.too-large",
                "The registration transfer size is outside the bounded registration size.");
        }

        lock (_gate)
        {
            if (_upload is not null || _completedBytes is not null)
            {
                return Failure(
                    "registration.invalid",
                    "The registration transfer is already active or complete.");
            }
            _upload = new MemoryStream(
                (int)Math.Min(request.Size, 64 * 1024));
            _uploadSha = sha;
            _declaredSize = request.Size;
            _written = 0;
        }
        return SuccessEmpty();
    }

    private SandboxHostCallOutcome HandleChunk(string arguments)
    {
        if (!TryReadArguments<GuestRegistrationChunkRequest>(arguments, out var request, out var parseError)
            || request is null)
        {
            return Failure("request.invalid", parseError ?? "The registration chunk request is invalid.");
        }
        if (request.SchemaVersion != GuestRegistrationTransport.SchemaVersion)
            return Failure("registration.invalid", "The registration transfer schema version is unsupported.");
        if (!GuestContributionValidation.TryNormalizeSha256(request.Sha256, out var sha))
            return Failure("registration.invalid", "The registration transfer digest is invalid.");
        if (request.Offset < 0)
            return Failure("registration.invalid", "The registration chunk offset is invalid.");
        var maxBase64Length = 4 * ((GuestRegistrationTransport.MaxChunkBytes + 2) / 3);
        if (request.Data is null
            || request.Data.Length == 0
            || request.Data.Length > maxBase64Length
            || request.Data.Length % 4 != 0
            || !IsStrictBase64(request.Data))
        {
            return Failure("registration.invalid", "The registration chunk payload is invalid.");
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(request.Data);
        }
        catch (FormatException)
        {
            return Failure("registration.invalid", "The registration chunk payload is not valid base64.");
        }
        if (bytes.Length == 0 || bytes.Length > GuestRegistrationTransport.MaxChunkBytes)
        {
            return Failure(
                "registration.invalid",
                "The registration chunk length is outside the bounded size.");
        }

        lock (_gate)
        {
            if (_upload is null || !string.Equals(_uploadSha, sha, StringComparison.Ordinal))
                return Failure("registration.missing", "The registration transfer is not active.");
            if (request.Offset != _written)
            {
                return Failure("registration.invalid", "The registration chunk offset is out of sequence.");
            }
            if (_written + bytes.Length > _declaredSize)
            {
                return Failure(
                    "registration.invalid",
                    "The registration chunk exceeds the declared registration size.");
            }
            _upload.Write(bytes, 0, bytes.Length);
            _written += bytes.Length;
        }
        return SuccessEmpty();
    }

    private SandboxHostCallOutcome HandleCommit(string arguments)
    {
        if (!TryReadArguments<GuestRegistrationCommitRequest>(arguments, out var request, out var parseError)
            || request is null)
        {
            return Failure("request.invalid", parseError ?? "The registration commit request is invalid.");
        }
        if (request.SchemaVersion != GuestRegistrationTransport.SchemaVersion)
            return Failure("registration.invalid", "The registration transfer schema version is unsupported.");
        if (!GuestContributionValidation.TryNormalizeSha256(request.Sha256, out var sha))
            return Failure("registration.invalid", "The registration transfer digest is invalid.");

        byte[] bytes;
        long size;
        lock (_gate)
        {
            if (_upload is null || !string.Equals(_uploadSha, sha, StringComparison.Ordinal))
            {
                return Failure("registration.missing", "The registration transfer is not active.");
            }
            if (_written != _declaredSize)
            {
                DiscardUploadLocked();
                return Failure("registration.invalid", "The registration transfer is incomplete.");
            }
            size = _declaredSize;
            bytes = _upload.ToArray();
        }

        var actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!string.Equals(actual, sha, StringComparison.Ordinal))
        {
            lock (_gate)
                DiscardUploadLocked();
            return Failure(
                "registration.invalid",
                "The registration transfer does not match its declared checksum.");
        }

        lock (_gate)
        {
            if (_upload is not null)
                _upload.Dispose();
            _upload = null;
            _uploadSha = null;
            _declaredSize = 0;
            _written = 0;
            _completedBytes = bytes;
            _completedSha = sha;
            _completedSize = size;
        }
        return Success(new GuestRegistrationCommitReply(
            GuestRegistrationTransport.SchemaVersion,
            size));
    }

    private void DiscardUploadLocked()
    {
        _upload?.Dispose();
        _upload = null;
        _uploadSha = null;
        _declaredSize = 0;
        _written = 0;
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
            error = "The registration transfer request is missing.";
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
            error = "The registration transfer request is not valid strict JSON or exceeds the bounded size.";
            return false;
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || GuestJson.FindDuplicateProperty(root) is not null)
            {
                error = "The registration transfer request must be a strict JSON object without duplicate fields.";
                return false;
            }
            try
            {
                value = root.Deserialize<T>(GuestJson.StrictOptions);
            }
            catch (JsonException)
            {
                error = "The registration transfer request has an invalid shape or unknown fields.";
                return false;
            }
            if (value is null)
            {
                error = "The registration transfer request is empty.";
                return false;
            }
            return true;
        }
    }

    private static bool IsStrictBase64(string value)
    {
        foreach (var character in value)
        {
            if (character is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z')
                or (>= '0' and <= '9') or '+' or '/' or '='))
            {
                return false;
            }
        }
        return true;
    }

    private static SandboxHostCallOutcome SuccessEmpty() =>
        SandboxHostCallOutcome.Success(
            GuestHostReplyCodec.Serialize(new GuestHostCallReply(true)));

    private static SandboxHostCallOutcome Success<T>(T value)
    {
        var element = JsonSerializer.SerializeToElement(value, GuestJson.Options);
        return SandboxHostCallOutcome.Success(
            GuestHostReplyCodec.Serialize(new GuestHostCallReply(true, element)));
    }

    private static SandboxHostCallOutcome Failure(string code, string message) =>
        SandboxHostCallOutcome.Failure(code, BoundMessage(message));

    private static string BoundMessage(string? message)
    {
        if (string.IsNullOrEmpty(message))
            return "The registration transfer failed.";
        return message.Length <= 512 ? message : message[..512];
    }
}
