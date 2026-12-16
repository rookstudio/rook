using System.Text.Json;
using Re.Host.Sandbox;
using Re.Platform.Local.Sandbox;

namespace Re.Platform.Local.Tests.Sandbox;

public sealed class SandboxWorkerTests
{
    private static readonly SandboxHandshake Handshake = new(
        "linux-x64-managed",
        1,
        new string('a', 64),
        "inv-1",
        "ses-1");

    [Fact]
    public void NoExecSeccompFilterDeniesExecveAndExecveatAndAllowsRuntimeCalls()
    {
        var program = SandboxNoExecSeccomp.BuildProgram();
        Assert.Equal(
            SandboxNoExecSeccomp.RetKillProcess,
            SandboxNoExecSeccomp.Evaluate(program, SandboxNoExecSeccomp.AuditArchX8664 ^ 1, 0));
        Assert.Equal(
            SandboxNoExecSeccomp.RetErrnoEperm,
            SandboxNoExecSeccomp.Evaluate(program, SandboxNoExecSeccomp.AuditArchX8664, 59));
        Assert.Equal(
            SandboxNoExecSeccomp.RetErrnoEperm,
            SandboxNoExecSeccomp.Evaluate(program, SandboxNoExecSeccomp.AuditArchX8664, 322));
        foreach (var nr in new uint[] { 0, 1, 3, 9, 10, 56, 157, 228, 231, 317 })
        {
            Assert.Equal(
                SandboxNoExecSeccomp.RetAllow,
                SandboxNoExecSeccomp.Evaluate(program, SandboxNoExecSeccomp.AuditArchX8664, nr));
        }
    }

    [Fact]
    public void ClosedOperationFixtureHandlesEchoComputeAndMetadataAndRejectsEverythingElse()
    {
        Assert.True(SandboxWorkerOperations.TryParse(
            "worker.echo@1:68656c6c6f",
            out var echo,
            out _,
            out _));
        var echoResult = JsonDocument.Parse(
            SandboxWorkerOperations.Execute(echo!, CancellationToken.None).Value).RootElement;
        Assert.Equal("worker.echo@1", echoResult.GetProperty("operation").GetString());
        Assert.Equal("hello", echoResult.GetProperty("value").GetString());
        Assert.Equal(5, echoResult.GetProperty("metadata").GetProperty("inputBytes").GetInt32());

        Assert.True(SandboxWorkerOperations.TryParse(
            "worker.compute@1:6162",
            out var compute,
            out _,
            out _));
        var computeResult = JsonDocument.Parse(
            SandboxWorkerOperations.Execute(compute!, CancellationToken.None).Value).RootElement;
        Assert.Equal("worker.compute@1", computeResult.GetProperty("operation").GetString());
        Assert.Equal("fnv1a64", computeResult.GetProperty("metadata").GetProperty("algorithm").GetString());
        Assert.Equal("089c4407b545986a", computeResult.GetProperty("value").GetString());

        Assert.True(SandboxWorkerOperations.TryParse(
            "worker.metadata@1",
            out var metadata,
            out _,
            out _));
        var metadataResult = JsonDocument.Parse(
            SandboxWorkerOperations.Execute(metadata!, CancellationToken.None).Value).RootElement;
        Assert.Equal("ready", metadataResult.GetProperty("value").GetString());
        Assert.Equal(
            3,
            metadataResult.GetProperty("metadata").GetProperty("operations").GetArrayLength());

        foreach (var invalid in new[]
                 {
                     "",
                     "worker.unknown@1",
                     "worker.metadata@1:00",
                     "worker.echo@1",
                     "worker.echo@1:0",
                     "worker.echo@1:GG",
                     "worker.compute@1:" + new string('0', (SandboxWorkerOperations.MaximumInputBytes + 1) * 2),
                 })
        {
            Assert.False(SandboxWorkerOperations.TryParse(
                invalid,
                out _,
                out var code,
                out _));
            Assert.Equal("request.invalid", code);
        }
    }

    [Fact]
    public async Task WorkerSessionRoundTripsStrictFramesForEchoOperation()
    {
        var inputFrames = await EncodeAsync(
            SandboxFrames.Hello(Handshake, 1),
            SandboxFrames.Invoke(Handshake.InvocationId, 1, "worker.echo@1:6869", 2));
        using var input = new PrefixThenBlockStream(inputFrames);
        using var output = new MemoryStream();
        try
        {
            var exit = await SandboxWorkerSession.RunAsync(
                input,
                output,
                noExecInstaller: () => SandboxNoExecFilterResult.Success);

            Assert.Equal(0, exit);
            var frames = await DecodeAsync(output.ToArray());
            Assert.Equal(2, frames.Count);
            Assert.Equal(SandboxFrameKind.Ready, frames[0].Kind);
            Assert.Equal(1, frames[0].Sequence);
            Assert.Equal(SandboxFrameKind.Result, frames[1].Kind);
            Assert.Equal(2, frames[1].Sequence);
            var value = Assert.IsType<SandboxResultPayload>(frames[1].Payload).Value;
            using var json = JsonDocument.Parse(value);
            Assert.Equal("hi", json.RootElement.GetProperty("value").GetString());
        }
        finally
        {
            input.Release();
        }
    }

    [Fact]
    public async Task WorkerSessionFailsClosedWhenSeccompOrOperationIsUnavailable()
    {
        var seccompInput = await EncodeAsync(
            SandboxFrames.Hello(Handshake, 1),
            SandboxFrames.Invoke(Handshake.InvocationId, 1, "worker.metadata@1", 2));
        using (var input = new PrefixThenBlockStream(seccompInput))
        using (var output = new MemoryStream())
        {
            try
            {
                var exit = await SandboxWorkerSession.RunAsync(
                    input,
                    output,
                    noExecInstaller: () => SandboxNoExecFilterResult.Failed("seccomp test refusal"));
                Assert.Equal(0, exit);
                var frames = await DecodeAsync(output.ToArray());
                Assert.Equal(SandboxFrameKind.Failure, frames[1].Kind);
                var failure = Assert.IsType<SandboxFailurePayload>(frames[1].Payload);
                Assert.Equal("sandbox.unavailable", failure.Code);
                Assert.Contains("seccomp test refusal", failure.Message);
            }
            finally
            {
                input.Release();
            }
        }

        var invalidInput = await EncodeAsync(
            SandboxFrames.Hello(Handshake, 1),
            SandboxFrames.Invoke(Handshake.InvocationId, 1, "worker.unknown@1", 2));
        using (var input = new PrefixThenBlockStream(invalidInput))
        using (var output = new MemoryStream())
        {
            try
            {
                var exit = await SandboxWorkerSession.RunAsync(
                    input,
                    output,
                    noExecInstaller: () => SandboxNoExecFilterResult.Success);
                Assert.Equal(0, exit);
                var frames = await DecodeAsync(output.ToArray());
                Assert.Equal(SandboxFrameKind.Failure, frames[1].Kind);
                var failure = Assert.IsType<SandboxFailurePayload>(frames[1].Payload);
                Assert.Equal("request.invalid", failure.Code);
            }
            finally
            {
                input.Release();
            }
        }
    }

    [Fact]
    public async Task WorkerSessionExitsOnEofAndCancellationWithoutHanging()
    {
        using (var empty = new MemoryStream())
        using (var output = new MemoryStream())
        {
            Assert.Equal(2, await SandboxWorkerSession.RunAsync(empty, output));
            Assert.Equal(0L, output.Length);
        }

        using var blocking = new PrefixThenBlockStream([]);
        using var cancelOutput = new MemoryStream();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var exit = await SandboxWorkerSession.RunAsync(
            blocking,
            cancelOutput,
            cts.Token,
            noExecInstaller: () => SandboxNoExecFilterResult.Success);
        Assert.Equal(2, exit);
        Assert.Equal(0L, cancelOutput.Length);
    }

    [Fact]
    public void WorkerProjectHasNoProductStoreOrModuleReferences()
    {
        var root = FindRepoRoot();
        var project = File.ReadAllText(
            Path.Combine(root, "src", "Re.Sandbox.Worker", "Re.Sandbox.Worker.csproj"));
        Assert.DoesNotContain("<ProjectReference", project, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<PackageReference", project, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Re.Product", project, StringComparison.Ordinal);
        Assert.DoesNotContain("Re.Modules", project, StringComparison.Ordinal);
        Assert.DoesNotContain("Re.Module.", project, StringComparison.Ordinal);
        Assert.DoesNotContain("Re.Application", project, StringComparison.Ordinal);
        Assert.DoesNotContain("Re.Host\\Re.Host.csproj", project, StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "rook.slnx")))
                return current.FullName;
            current = current.Parent;
        }

        throw new InvalidOperationException("repository root was not found");
    }

    private static async Task<byte[]> EncodeAsync(params SandboxFrame[] frames)
    {
        using var stream = new MemoryStream();
        foreach (var frame in frames)
        {
            var result = await SandboxChannelCodec.WriteFrameAsync(
                stream,
                frame,
                SandboxChannelLimits.Default,
                CancellationToken.None);
            Assert.True(result.Succeeded, result.Error?.Code);
        }

        return stream.ToArray();
    }

    private static async Task<List<SandboxFrame>> DecodeAsync(byte[] data)
    {
        using var stream = new MemoryStream(data);
        var frames = new List<SandboxFrame>();
        while (true)
        {
            var read = await SandboxChannelCodec.ReadFrameAsync(
                stream,
                SandboxChannelLimits.Default,
                CancellationToken.None);
            if (read.IsEndOfStream)
                return frames;
            Assert.True(read.Succeeded, read.Error?.Code);
            frames.Add(read.Frame!);
        }
    }

    private sealed class PrefixThenBlockStream(byte[] prefix) : Stream
    {
        private readonly byte[] _prefix = prefix;
        private readonly TaskCompletionSource _released =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _offset;

        internal void Release() => _released.TrySetResult();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_offset < _prefix.Length)
            {
                var take = Math.Min(buffer.Length, _prefix.Length - _offset);
                _prefix.AsSpan(_offset, take).CopyTo(buffer.Span);
                _offset += take;
                return take;
            }

            await _released.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
