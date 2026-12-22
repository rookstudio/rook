using System.ComponentModel;
using System.Diagnostics;
using FluentAssertions;
using Re.Platform;
using Re.Platform.Local;

namespace Re.Platform.Local.Tests;

public sealed class ExternalHandoffTests
{
    [Fact]
    public async Task UriHandoffUsesShellExecuteWithValidatedTarget()
    {
        ProcessStartInfo? started = null;
        var handoff = new LocalExternalHandoff(info =>
        {
            started = info;
            return new ExternalHandoffStartResult(true, 55, null);
        });

        var result = await handoff.HandoffAsync(new ExternalHandoffRequest(
            Target: "steam://run/4000",
            Scheme: "steam",
            Name: "steam"));

        result.Started.Should().BeTrue();
        result.ProcessId.Should().Be(55);
        started.Should().NotBeNull();
        started!.FileName.Should().Be("steam://run/4000");
        started.UseShellExecute.Should().BeTrue();
    }

    [Theory]
    [InlineData("steam://localhost/run/4000")]
    [InlineData("steam://127.0.0.1/run/4000")]
    [InlineData("file:///etc/passwd")]
    [InlineData("https://example.com/x")]
    [InlineData("steam://user:pass@run/4000")]
    [InlineData("relative/path")]
    public async Task InvalidUriOrUnsafeTargetIsRefusedWithoutStarting(string target)
    {
        var calls = 0;
        var handoff = new LocalExternalHandoff(_ =>
        {
            calls++;
            return new ExternalHandoffStartResult(true, 1, null);
        });

        var result = await handoff.HandoffAsync(new ExternalHandoffRequest(target));

        result.Started.Should().BeFalse();
        result.ErrorCode.Should().NotBeNullOrWhiteSpace();
        calls.Should().Be(0);
    }

    [Fact]
    public async Task StoreAppHandoffStartsResolvedExecutableWithArgumentList()
    {
        var root = Directory.CreateTempSubdirectory("rook-local-handoff-").FullName;
        try
        {
            var executable = Path.Combine(root, "launcher");
            File.WriteAllBytes(executable, [1]);
            ProcessStartInfo? started = null;
            var handoff = new LocalExternalHandoff(info =>
            {
                started = info;
                return new ExternalHandoffStartResult(true, 61, null);
            });

            var result = await handoff.HandoffAsync(new ExternalHandoffRequest(
                Target: executable,
                Arguments: ["-applaunch", "4000"]));

            result.Started.Should().BeTrue();
            started.Should().NotBeNull();
            started!.FileName.Should().Be(executable);
            started.UseShellExecute.Should().BeFalse();
            started.ArgumentList.Should().Equal("-applaunch", "4000");

            var allowlisted = new LocalExternalHandoff(
                _ => new ExternalHandoffStartResult(true, 62, null),
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["store"] = executable,
                });
            var byName = await allowlisted.HandoffAsync(new ExternalHandoffRequest("store"));
            byName.Started.Should().BeTrue();
            byName.ProcessId.Should().Be(62);

            var notAllowlisted = await handoff.HandoffAsync(new ExternalHandoffRequest("store"));
            notAllowlisted.Started.Should().BeFalse();
            notAllowlisted.ErrorCode.Should().Be("external.target-invalid");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExpectedOsStartFailureReturnsTypedResult()
    {
        var handoff = new LocalExternalHandoff(
            _ => throw new Win32Exception("no handler registered"));

        var result = await handoff.HandoffAsync(new ExternalHandoffRequest("steam://run/4000"));

        result.Started.Should().BeFalse();
        result.ErrorCode.Should().Be("external.start-failed");
        result.Error.Should().Contain("no handler registered");
    }
}
