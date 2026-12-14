using System.Security.Cryptography;

namespace Re.GameKit;

/// <summary>One verified content blob transfer request. The checksum is the expected digest in the
/// named algorithm; <see cref="MaxBytes"/> defaults to
/// <see cref="ContentBlobTransfer.DefaultMaxBlobBytes"/>.</summary>
public sealed record ContentBlobSpec(
    string Algorithm,
    string Checksum,
    long? ExpectedBytes = null,
    long? MaxBytes = null);

/// <summary>Progress for one blob write. <see cref="Checksum"/> is the expected normalized
/// checksum that keys the blob.</summary>
public sealed record ContentBlobProgress(long Bytes, long? Total, string Checksum);

/// <summary>The result of committing or skipping a blob. <see cref="Bytes"/> is zero when
/// <see cref="AlreadyPresent"/> is true; otherwise it is the verified byte count.</summary>
public sealed record ContentBlobWrite(
    ContentBlobSpec Spec,
    bool AlreadyPresent,
    long Bytes,
    string ActualChecksum);

/// <summary>Caller-owned storage seam keyed by the blob spec's normalized algorithm and checksum.
/// The sink owns temp files or memory; the platform owns bounded streaming, digest verification and
/// commit/discard ordering.</summary>
public interface IContentBlobSink
{
    /// <summary>Reports whether the sink already stores the requested blob.</summary>
    Task<bool> ContainsAsync(ContentBlobSpec spec, CancellationToken ct = default);

    /// <summary>Opens a writable stream for the requested blob. Returning null is an error.</summary>
    Task<Stream> OpenWriteAsync(ContentBlobSpec spec, CancellationToken ct = default);

    /// <summary>Publishes the bytes previously written to the opened stream.</summary>
    Task CommitAsync(ContentBlobSpec spec, CancellationToken ct = default);

    /// <summary>Discards any staged bytes for the requested blob. Best effort; called on failure.</summary>
    Task DiscardAsync(ContentBlobSpec spec, CancellationToken ct = default);
}

/// <summary>Streams bytes into an <see cref="IContentBlobSink"/> while checking size bounds and a
/// content digest. The writer normalizes and validates the spec before touching the sink. Failures
/// use <see cref="ContentException"/> codes <c>content.invalid-checksum</c>,
/// <c>content.too-large</c>, <c>content.size-mismatch</c>, <c>content.checksum-mismatch</c> and
/// <c>content.sink-unavailable</c>.</summary>
public sealed class ContentBlobWriter : IAsyncDisposable
{
    private readonly IContentBlobSink _sink;
    private readonly long _maxBytes;
    private readonly long? _expectedBytes;
    private readonly bool _alreadyPresent;
    private Stream? _stream;
    private IContentDigest? _digest;
    private long _bytes;
    private bool _completed;
    private bool _committed;
    private bool _disposed;
    private ContentBlobWrite? _result;

    private ContentBlobWriter(
        ContentBlobSpec spec,
        IContentBlobSink sink,
        long maxBytes,
        Stream stream,
        IContentDigest digest)
    {
        Spec = spec;
        _sink = sink;
        _maxBytes = maxBytes;
        _expectedBytes = spec.ExpectedBytes;
        _stream = stream;
        _digest = digest;
    }

    private ContentBlobWriter(
        ContentBlobSpec spec,
        IContentBlobSink sink,
        long maxBytes)
    {
        Spec = spec;
        _sink = sink;
        _maxBytes = maxBytes;
        _expectedBytes = spec.ExpectedBytes;
        _alreadyPresent = true;
    }

    /// <summary>The normalized spec the sink receives and the writer verifies.</summary>
    public ContentBlobSpec Spec { get; }

    internal bool IsAlreadyPresent => _alreadyPresent;

    /// <summary>Starts one blob write. Unless <paramref name="replaceExisting"/> is true, an
    /// already-present blob is returned through the writer without opening the sink write
    /// stream.</summary>
    /// <exception cref="ContentException">The spec is invalid or the sink could not be opened.</exception>
    public static async Task<ContentBlobWriter> BeginAsync(
        ContentBlobSpec spec,
        IContentBlobSink sink,
        bool replaceExisting = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(sink);
        var normalized = NormalizeSpec(spec);
        var maxBytes = normalized.MaxBytes ?? ContentBlobTransfer.DefaultMaxBlobBytes;
        if (!replaceExisting
            && await sink.ContainsAsync(normalized, ct).ConfigureAwait(false))
        {
            return new ContentBlobWriter(normalized, sink, maxBytes);
        }

        Stream? stream = null;
        IContentDigest? digest = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            stream = await sink.OpenWriteAsync(normalized, ct).ConfigureAwait(false);
            if (stream is null)
            {
                throw new ContentException(
                    "content.sink-unavailable",
                    $"The blob sink returned no write stream for '{normalized.Algorithm}:"
                    + $"{normalized.Checksum}'.");
            }
            digest = ContentDigests.Create(normalized.Algorithm);
            return new ContentBlobWriter(normalized, sink, maxBytes, stream, digest);
        }
        catch
        {
            if (stream is not null)
            {
                try
                {
                    await stream.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                    // Cleanup is best effort; the original failure is the useful diagnostic.
                }
            }
            digest?.Dispose();
            await TryDiscardAsync(sink, normalized).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Appends bytes to the digest and the sink stream, enforcing the byte limit and
    /// expected size before doing work.</summary>
    /// <exception cref="ContentException">The bytes exceed the limit or expected size.</exception>
    public async ValueTask WriteAsync(
        ReadOnlyMemory<byte> data,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        if (_completed)
            throw new InvalidOperationException("The content blob writer is already completed.");
        if (_alreadyPresent)
        {
            ct.ThrowIfCancellationRequested();
            return;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            if (data.Length > _maxBytes - _bytes)
            {
                throw new ContentException(
                    "content.too-large",
                    $"Content blob exceeded the {_maxBytes} byte limit.");
            }
            if (_expectedBytes is { } expected && data.Length > expected - _bytes)
            {
                throw new ContentException(
                    "content.size-mismatch",
                    $"Content blob is larger than the expected {expected} bytes.");
            }
            _digest!.Append(data.Span);
            await _stream!.WriteAsync(data, ct).ConfigureAwait(false);
            _bytes += data.Length;
        }
        catch
        {
            await FailAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Flushes and closes the sink stream, verifies the expected size and digest, then
    /// publishes the blob through the sink. A verification failure discards the staged bytes.</summary>
    /// <exception cref="ContentException">The blob failed checksum or size verification.</exception>
    public async Task<ContentBlobWrite> CommitAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        if (_committed && _result is { } cached)
            return cached;
        if (_completed)
            throw new InvalidOperationException("The content blob writer is already completed.");
        if (_alreadyPresent)
        {
            _completed = true;
            _committed = true;
            var existingResult = new ContentBlobWrite(Spec, true, 0, Spec.Checksum);
            _result = existingResult;
            return existingResult;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            if (_stream is { } stream)
            {
                _stream = null;
                try
                {
                    await stream.FlushAsync(ct).ConfigureAwait(false);
                }
                catch
                {
                    try
                    {
                        await stream.DisposeAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                        // Cleanup is best effort; the original failure is the useful diagnostic.
                    }
                    throw;
                }
                await stream.DisposeAsync().ConfigureAwait(false);
            }
            if (_expectedBytes is { } expected && _bytes != expected)
            {
                throw new ContentException(
                    "content.size-mismatch",
                    $"Content blob is {_bytes} bytes, expected {expected}.");
            }
            var actual = _digest!.ComputeHex();
            if (!DigestsEqual(Spec.Checksum, actual))
            {
                throw new ContentException(
                    "content.checksum-mismatch",
                    $"Content {Spec.Algorithm.ToUpperInvariant()} is {actual}, expected "
                    + $"{Spec.Checksum}.");
            }
            await _sink.CommitAsync(Spec, ct).ConfigureAwait(false);
            _digest.Dispose();
            _digest = null;
            _completed = true;
            _committed = true;
            var committedResult = new ContentBlobWrite(Spec, false, _bytes, actual);
            _result = committedResult;
            return committedResult;
        }
        catch
        {
            await FailAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Discards staged bytes without publishing them. Disposing an existing blob that was
    /// skipped because it was already present never discards that stored blob.</summary>
    public async Task DiscardAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        if (_completed)
            return;
        _completed = true;
        if (_alreadyPresent)
            return;
        await CloseStagedAsync().ConfigureAwait(false);
        await TryDiscardAsync(_sink, Spec).ConfigureAwait(false);
    }

    /// <summary>Disposes the writer. A writer that was not committed discards its staged bytes.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_completed)
            return;
        _completed = true;
        if (_alreadyPresent)
            return;
        await CloseStagedAsync().ConfigureAwait(false);
        await TryDiscardAsync(_sink, Spec).ConfigureAwait(false);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(ContentBlobWriter));
    }

    private async Task FailAsync()
    {
        if (_completed)
            return;
        _completed = true;
        if (_alreadyPresent)
            return;
        await CloseStagedAsync().ConfigureAwait(false);
        await TryDiscardAsync(_sink, Spec).ConfigureAwait(false);
    }

    private async Task CloseStagedAsync()
    {
        if (_stream is { } stream)
        {
            _stream = null;
            try
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Cleanup is best effort; the original failure is the useful diagnostic.
            }
        }
        _digest?.Dispose();
        _digest = null;
    }

    private static async Task TryDiscardAsync(IContentBlobSink sink, ContentBlobSpec spec)
    {
        try
        {
            await sink.DiscardAsync(spec, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Discard is best effort; the original failure is the useful diagnostic.
        }
    }

    private static bool DigestsEqual(string expected, string actual)
    {
        var left = System.Text.Encoding.ASCII.GetBytes(expected);
        var right = System.Text.Encoding.ASCII.GetBytes(actual);
        return left.Length == right.Length
            && CryptographicOperations.FixedTimeEquals(left, right);
    }

    private static ContentBlobSpec NormalizeSpec(ContentBlobSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        string algorithm;
        try
        {
            algorithm = ContentDigests.Normalize(spec.Algorithm);
        }
        catch (ArgumentException)
        {
            throw new ContentException(
                "content.invalid-checksum",
                $"Unknown content blob hash algorithm '{spec.Algorithm}'.");
        }
        var length = ContentDigests.HexLength(algorithm);
        var checksum = spec.Checksum?.Trim().ToLowerInvariant();
        if (checksum is null
            || checksum.Length != length
            || !checksum.All(char.IsAsciiHexDigit))
        {
            throw new ContentException(
                "content.invalid-checksum",
                $"The {algorithm} blob checksum must be {length} hexadecimal characters.");
        }
        if (spec.MaxBytes is { } max && max <= 0)
        {
            throw new ContentException(
                "content.too-large",
                "A content blob byte limit must be positive.");
        }
        if (spec.ExpectedBytes is < 0)
        {
            throw new ContentException(
                "content.size-mismatch",
                "An expected content blob size must not be negative.");
        }
        return spec with { Algorithm = algorithm, Checksum = checksum };
    }
}

/// <summary>Bounded verified blob transfer helpers.</summary>
public static class ContentBlobTransfer
{
    /// <summary>The default maximum blob size: 512 MiB.</summary>
    public const long DefaultMaxBlobBytes = 512L * 1024 * 1024;

    private const int BufferSize = 128 * 1024;

    /// <summary>Streams <paramref name="source"/> into <paramref name="sink"/> in bounded 128 KiB
    /// chunks and commits only after the digest and size match. An already-present blob is skipped
    /// without reading the source. Failures use the same <see cref="ContentException"/> codes as
    /// <see cref="ContentBlobWriter"/>: <c>content.invalid-checksum</c>,
    /// <c>content.too-large</c>, <c>content.size-mismatch</c>,
    /// <c>content.checksum-mismatch</c> and <c>content.sink-unavailable</c>.</summary>
    public static async Task<ContentBlobWrite> CopyAsync(
        Stream source,
        ContentBlobSpec spec,
        IContentBlobSink sink,
        IProgress<ContentBlobProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(sink);
        await using var writer = await ContentBlobWriter
            .BeginAsync(spec, sink, replaceExisting: false, ct)
            .ConfigureAwait(false);
        var checksum = writer.Spec.Checksum;
        var total = writer.Spec.ExpectedBytes;
        if (writer.IsAlreadyPresent)
            return await writer.CommitAsync(ct).ConfigureAwait(false);

        var buffer = new byte[BufferSize];
        long bytes = 0;
        progress?.Report(new ContentBlobProgress(0, total, checksum));
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var read = await source.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
                break;
            await writer.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            bytes += read;
            progress?.Report(new ContentBlobProgress(bytes, total, checksum));
        }
        return await writer.CommitAsync(ct).ConfigureAwait(false);
    }
}
