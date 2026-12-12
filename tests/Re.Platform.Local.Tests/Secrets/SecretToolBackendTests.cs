using FluentAssertions;
using Re.Platform.Local.Secrets;

namespace Re.Platform.Local.Tests.Secrets;

/// <summary>Drives the real <c>secret-tool</c> client contract: a store redirects standard input,
/// while a lookup must not, and the two paths must reach the process rather than fail in
/// <c>Process.Start</c>. The client is a script in this test's own directory, never the machine's
/// real Secret Service.</summary>
public sealed class SecretToolBackendTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "rook-secret-tool-" + Guid.NewGuid().ToString("N"));

    private readonly string _client;

    public SecretToolBackendTests()
    {
        Directory.CreateDirectory(_root);
        _client = Path.Combine(_root, "secret-tool");
        File.WriteAllText(_client, """
            #!/bin/sh
            set -eu
            values="$(dirname "$0")/values"
            id=""
            for argument in "$@"; do id="$argument"; done
            case "$1" in
              store)
                mkdir -p "$values"
                cat > "$values/$id"
                ;;
              lookup)
                if [ -f "$values/$id" ]; then cat "$values/$id"; else exit 1; fi
                ;;
              clear)
                rm -f "$values/$id"
                ;;
              *)
                exit 2
                ;;
            esac
            """);
        // The Secret Service client contract is exercised on Linux only; other platforms return
        // early from each case instead of failing the suite on a platform that has no client.
        if (!OperatingSystem.IsLinux())
            return;

        File.SetUnixFileMode(
            _client,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [Fact]
    public async Task StoreLookupAndDeleteRoundTripThroughTheClientProcess()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var backend = new SecretToolBackend(_client);

        await backend.StoreAsync("abc123", "a-private-value", CancellationToken.None);

        (await backend.LookupAsync("abc123", CancellationToken.None)).Should().Be("a-private-value");

        (await backend.DeleteAsync("abc123", CancellationToken.None)).Should().BeTrue();
        (await backend.LookupAsync("abc123", CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task AMissingSecretIsNullRatherThanAProcessFailure()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var backend = new SecretToolBackend(_client);

        (await backend.LookupAsync("absent", CancellationToken.None)).Should().BeNull();
    }

    public void Dispose()
    {
        try
        {
            TestDirectory.Delete(_root);
        }
        catch (IOException)
        {
            // A leftover script directory is test-runner noise, not a failure.
        }
    }
}
