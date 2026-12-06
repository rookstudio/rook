using FluentAssertions;
using Re.Application.Operations;

namespace Re.Application.Tests;

/// <summary>The Windows endpoint record is the credential and port publication for a loopback
/// daemon. These exercise the record independently of a Windows host; the live round trip runs on
/// a Windows runner and is a no-op elsewhere.</summary>
public sealed class DaemonEndpointTests
{
    [Fact]
    public void EndpointRecordRoundTripsAndIsPrivate()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.Path, "daemon.endpoint");
        var record = new DaemonEndpointRecord(43123, new string('a', 64));

        DaemonEndpoint.Write(path, record);

        DaemonEndpoint.Read(path).Should().Be(record);
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(path).Should().Be(
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Fact]
    public void MalformedOrNonHexEndpointIsIgnored()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.Path, "daemon.endpoint");

        File.WriteAllText(path, "{\"port\":0,\"token\":\"short\"}");
        DaemonEndpoint.Read(path).Should().BeNull();

        File.WriteAllText(path, "{\"port\":43123,\"token\":\""
            + new string('z', 64) + "\"}");
        DaemonEndpoint.Read(path).Should().BeNull();
    }

    [Fact]
    public void DeleteIfOwnedKeepsANewerEndpoint()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.Path, "daemon.endpoint");
        var older = new DaemonEndpointRecord(43123, new string('a', 64));
        var newer = new DaemonEndpointRecord(43124, new string('b', 64));

        DaemonEndpoint.Write(path, older);
        DaemonEndpoint.Write(path, newer);
        DaemonEndpoint.DeleteIfOwned(path, older);

        DaemonEndpoint.Read(path).Should().Be(newer);
        DaemonEndpoint.DeleteIfOwned(path, newer);
        File.Exists(path).Should().BeFalse();
    }

    [Fact]
    public async Task WindowsLoopbackEndpointRoundTripsOnWindows()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var directory = new TempDirectory();
        var path = Path.Combine(directory.Path, "daemon.endpoint");
        using var cts = new CancellationTokenSource();
        var server = new DaemonServer(
            new OperationSessionHost(),
            (_, _) => Task.FromResult(SubmitResolution.Refuse("unused")));
        var serving = Task.Run(() => server.RunAsync(path, cts.Token));
        try
        {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
            while (!await DaemonClient.IsListeningAsync(path, CancellationToken.None))
            {
                if (DateTimeOffset.UtcNow >= deadline)
                    throw new TimeoutException("Windows daemon endpoint never came up");
                await Task.Delay(20);
            }

            var frames = new List<DaemonFrame>();
            await foreach (var frame in DaemonClient.SendAsync(
                path, new DaemonRequest(DaemonProtocol.Status), CancellationToken.None))
            {
                frames.Add(frame);
            }
            frames.Should().ContainSingle().Which.Type.Should().Be(DaemonFrame.Ack);
        }
        finally
        {
            cts.Cancel();
            try
            {
                await serving;
            }
            catch (OperationCanceledException)
            {
                // The serve loop observes cancellation while accepting.
            }
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "re-endpoint-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }
}
