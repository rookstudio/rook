using System.Security.Cryptography;
using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class ContentBlobTransferTests
{
    private static readonly byte[] Payload = "blob-payload"u8.ToArray();
    private static readonly string Checksum =
        Convert.ToHexStringLower(SHA256.HashData(Payload));

    [Fact]
    public async Task CopiesVerifiesAndReportsProgress()
    {
        var sink = new MemorySink();
        var reports = new List<ContentBlobProgress>();
        var progress = new RecordingProgress(reports);
        var spec = new ContentBlobSpec(
            ContentHashAlgorithms.Sha256,
            Checksum.ToUpperInvariant(),
            ExpectedBytes: Payload.Length);

        var result = await ContentBlobTransfer.CopyAsync(
            new MemoryStream(Payload),
            spec,
            sink,
            progress);

        result.AlreadyPresent.Should().BeFalse();
        result.Bytes.Should().Be(Payload.Length);
        result.ActualChecksum.Should().Be(Checksum);
        result.Spec.Algorithm.Should().Be(ContentHashAlgorithms.Sha256);
        result.Spec.Checksum.Should().Be(Checksum);
        sink.BytesOf(result.Spec).Should().Equal(Payload);
        sink.OpenWriteCalls.Should().Be(1);
        sink.CommitCalls.Should().Be(1);
        reports.Should().NotBeEmpty();
        reports[^1].Bytes.Should().Be(Payload.Length);
        reports[^1].Total.Should().Be(Payload.Length);
        reports[^1].Checksum.Should().Be(Checksum);
    }

    [Fact]
    public async Task SkipsAnAlreadyPresentBlobWithoutReadingTheSource()
    {
        var sink = new MemorySink();
        var stored = new ContentBlobSpec(ContentHashAlgorithms.Sha256, Checksum);
        sink.Seed(stored, Payload);
        var spec = stored with { Checksum = Checksum.ToUpperInvariant() };

        var result = await ContentBlobTransfer.CopyAsync(
            new ThrowingReadStream(),
            spec,
            sink);

        result.AlreadyPresent.Should().BeTrue();
        result.Bytes.Should().Be(0);
        result.ActualChecksum.Should().Be(Checksum);
        result.Spec.Checksum.Should().Be(Checksum);
        sink.OpenWriteCalls.Should().Be(0);
        sink.CommitCalls.Should().Be(0);
        sink.DiscardCalls.Should().Be(0);
        sink.BytesOf(stored).Should().Equal(Payload);
    }

    [Fact]
    public async Task ChecksumMismatchDiscardsStagedBytes()
    {
        var sink = new MemorySink();
        var spec = new ContentBlobSpec(
            ContentHashAlgorithms.Sha256,
            new string('0', 64));

        var act = () => ContentBlobTransfer.CopyAsync(
            new MemoryStream(Payload),
            spec,
            sink);

        (await act.Should().ThrowAsync<ContentException>())
            .Which.Code.Should().Be("content.checksum-mismatch");
        sink.Contains(spec).Should().BeFalse();
        sink.DiscardCalls.Should().Be(1);
        sink.StagedCount.Should().Be(0);
    }

    [Fact]
    public async Task EnforcesMaxBytesAndExpectedBytes()
    {
        var sink = new MemorySink();
        var tooLarge = new ContentBlobSpec(
            ContentHashAlgorithms.Sha256,
            Checksum,
            MaxBytes: 3);

        var limit = () => ContentBlobTransfer.CopyAsync(
            new MemoryStream(Payload),
            tooLarge,
            sink);
        (await limit.Should().ThrowAsync<ContentException>())
            .Which.Code.Should().Be("content.too-large");
        sink.DiscardCalls.Should().Be(1);

        var tooSmall = new ContentBlobSpec(
            ContentHashAlgorithms.Sha256,
            Checksum,
            ExpectedBytes: Payload.Length - 1);
        var size = () => ContentBlobTransfer.CopyAsync(
            new MemoryStream(Payload),
            tooSmall,
            sink);
        (await size.Should().ThrowAsync<ContentException>())
            .Which.Code.Should().Be("content.size-mismatch");

        var tooBig = new ContentBlobSpec(
            ContentHashAlgorithms.Sha256,
            Checksum,
            ExpectedBytes: Payload.Length + 1);
        var shortBody = () => ContentBlobTransfer.CopyAsync(
            new MemoryStream(Payload),
            tooBig,
            sink);
        (await shortBody.Should().ThrowAsync<ContentException>())
            .Which.Code.Should().Be("content.size-mismatch");
        sink.StagedCount.Should().Be(0);
    }

    [Fact]
    public async Task EarlyDisposeDiscardsButAlreadyPresentDisposeKeepsTheBlob()
    {
        var sink = new MemorySink();
        var spec = new ContentBlobSpec(
            ContentHashAlgorithms.Sha256,
            Checksum,
            ExpectedBytes: Payload.Length);
        var writer = await ContentBlobWriter.BeginAsync(spec, sink);
        await writer.WriteAsync(Payload.AsMemory(0, 4));

        await writer.DisposeAsync();

        sink.DiscardCalls.Should().Be(1);
        sink.StagedCount.Should().Be(0);
        sink.Contains(spec).Should().BeFalse();

        sink.Seed(spec, Payload);
        var existing = await ContentBlobWriter.BeginAsync(spec, sink);
        await existing.DisposeAsync();
        sink.DiscardCalls.Should().Be(1);
        sink.Contains(spec).Should().BeTrue();
        sink.BytesOf(spec).Should().Equal(Payload);
    }

    [Fact]
    public async Task ValidatesSpecAndSinkFailures()
    {
        var sink = new MemorySink();
        var badAlgorithm = () => ContentBlobTransfer.CopyAsync(
            new MemoryStream(Payload),
            new ContentBlobSpec("unknown", Checksum),
            sink);
        (await badAlgorithm.Should().ThrowAsync<ContentException>())
            .Which.Code.Should().Be("content.invalid-checksum");

        var badChecksum = () => ContentBlobTransfer.CopyAsync(
            new MemoryStream(Payload),
            new ContentBlobSpec(ContentHashAlgorithms.Sha256, "abc"),
            sink);
        (await badChecksum.Should().ThrowAsync<ContentException>())
            .Which.Code.Should().Be("content.invalid-checksum");

        var badLimit = () => ContentBlobTransfer.CopyAsync(
            new MemoryStream(Payload),
            new ContentBlobSpec(ContentHashAlgorithms.Sha256, Checksum, MaxBytes: 0),
            sink);
        (await badLimit.Should().ThrowAsync<ContentException>())
            .Which.Code.Should().Be("content.too-large");

        sink.ReturnNullStream = true;
        var noStream = () => ContentBlobTransfer.CopyAsync(
            new MemoryStream(Payload),
            new ContentBlobSpec(ContentHashAlgorithms.Sha256, Checksum),
            sink);
        (await noStream.Should().ThrowAsync<ContentException>())
            .Which.Code.Should().Be("content.sink-unavailable");
    }

    private sealed class RecordingProgress(List<ContentBlobProgress> reports)
        : IProgress<ContentBlobProgress>
    {
        public void Report(ContentBlobProgress value) => reports.Add(value);
    }

    private sealed class ThrowingReadStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new InvalidOperationException("The source must not be read.");

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The source must not be read.");

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }

    private sealed class MemorySink : IContentBlobSink
    {
        private readonly Dictionary<string, byte[]> _blobs = new(StringComparer.Ordinal);
        private readonly Dictionary<string, MemoryStream> _staged = new(StringComparer.Ordinal);

        public int OpenWriteCalls { get; private set; }

        public int CommitCalls { get; private set; }

        public int DiscardCalls { get; private set; }

        public int StagedCount => _staged.Count;

        public bool ReturnNullStream { get; set; }

        public void Seed(ContentBlobSpec spec, byte[] bytes) =>
            _blobs[Key(spec)] = bytes.ToArray();

        public bool Contains(ContentBlobSpec storedSpec) =>
            _blobs.ContainsKey(Key(storedSpec));

        public byte[] BytesOf(ContentBlobSpec spec) => _blobs[Key(spec)];

        public Task<bool> ContainsAsync(
            ContentBlobSpec spec,
            CancellationToken ct = default) =>
            Task.FromResult(_blobs.ContainsKey(Key(spec)));

        public Task<Stream> OpenWriteAsync(
            ContentBlobSpec spec,
            CancellationToken ct = default)
        {
            OpenWriteCalls++;
            if (ReturnNullStream)
                return Task.FromResult<Stream>(null!);
            var stream = new MemoryStream();
            _staged[Key(spec)] = stream;
            return Task.FromResult<Stream>(stream);
        }

        public Task CommitAsync(ContentBlobSpec spec, CancellationToken ct = default)
        {
            CommitCalls++;
            var key = Key(spec);
            if (_staged.Remove(key, out var stream))
                _blobs[key] = stream.ToArray();
            return Task.CompletedTask;
        }

        public Task DiscardAsync(ContentBlobSpec spec, CancellationToken ct = default)
        {
            DiscardCalls++;
            _staged.Remove(Key(spec));
            return Task.CompletedTask;
        }

        private static string Key(ContentBlobSpec spec) =>
            spec.Algorithm + ":" + spec.Checksum;
    }
}
