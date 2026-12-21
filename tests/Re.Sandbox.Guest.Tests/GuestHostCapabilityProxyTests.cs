using System.Text.Json;
using FluentAssertions;
using Re.GameKit;
using Re.Platform;
using Re.Sandbox.Guest;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestHostCapabilityProxyTests
{
    [Fact]
    public async Task ImportStaging_CallsHostWithCamelCasePayloadAndMapsStagedReply()
    {
        using var temp = new TempRoot();
        var source = Path.Combine(temp.Root, "selected");
        var destination = Path.Combine(temp.Root, "writable");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(destination);
        var stagedPath = Path.Combine(destination, ".import-stage-abc");
        var transport = new FakeHostTransport()
            .Reply(
                "import.stage-directory",
                JsonSerializer.Serialize(new { path = stagedPath, files = 3, bytes = 42 }));
        var staging = new GuestImportStaging(new GuestHostCaller(transport));

        var staged = await staging.StageDirectoryAsync(
            new ImportStagingRequest(source, destination));

        staged.Path.Should().Be(Path.GetFullPath(stagedPath));
        staged.Files.Should().Be(3);
        staged.Bytes.Should().Be(42);

        var call = transport.Calls.Should().ContainSingle().Subject;
        call.Operation.Should().Be("import.stage-directory");
        call.ResourceId.Should().BeNull();
        using var arguments = JsonDocument.Parse(call.Arguments);
        arguments.RootElement.EnumerateObject().Select(property => property.Name)
            .Should().Equal("sourcePath", "destinationRoot");
        arguments.RootElement.GetProperty("sourcePath").GetString().Should().Be(source);
        arguments.RootElement.GetProperty("destinationRoot").GetString().Should().Be(destination);
    }

    [Fact]
    public async Task ImportStaging_RejectsReplyPathOutsideOrEqualToDestination()
    {
        using var temp = new TempRoot();
        var source = Path.Combine(temp.Root, "selected");
        var destination = Path.Combine(temp.Root, "writable", "dest");
        Directory.CreateDirectory(destination);
        var replies = new[]
        {
            destination,
            Path.Combine(temp.Root, "writable", ".import-stage-other"),
            Path.Combine(temp.Root, ".import-stage-parent"),
            Path.Combine(destination, "..", "sibling"),
        };
        foreach (var returnedPath in replies)
        {
            var transport = new FakeHostTransport()
                .Reply(
                    "import.stage-directory",
                    JsonSerializer.Serialize(new { path = returnedPath, files = 1, bytes = 1 }));
            var staging = new GuestImportStaging(new GuestHostCaller(transport));

            var failure = await FluentActions.Awaiting(
                    () => staging.StageDirectoryAsync(
                        new ImportStagingRequest(source, destination)))
                .Should().ThrowAsync<GuestHostCallException>();
            failure.Which.Operation.Should().Be("import.stage-directory");
            failure.Which.ErrorCode.Should().Be("host.invalid-reply");
        }
    }

    [Fact]
    public async Task ImportStaging_RejectsOutOfBoundsCountsAndNullReply()
    {
        using var temp = new TempRoot();
        var source = Path.Combine(temp.Root, "selected");
        var destination = Path.Combine(temp.Root, "writable");
        Directory.CreateDirectory(destination);
        var stagedPath = Path.Combine(destination, ".import-stage-abc");
        const int maxFiles = 1_000_000;
        const long maxBytes = 2L * 1024 * 1024 * 1024;
        var invalidReplies = new[]
        {
            JsonSerializer.Serialize(new { path = stagedPath, files = -1, bytes = 0 }),
            JsonSerializer.Serialize(new { path = stagedPath, files = maxFiles + 1, bytes = 0 }),
            JsonSerializer.Serialize(new { path = stagedPath, files = 1, bytes = -1 }),
            JsonSerializer.Serialize(new { path = stagedPath, files = 1, bytes = maxBytes + 1 }),
        };
        foreach (var reply in invalidReplies)
        {
            var transport = new FakeHostTransport()
                .Reply("import.stage-directory", reply);
            var staging = new GuestImportStaging(new GuestHostCaller(transport));

            var failure = await FluentActions.Awaiting(
                    () => staging.StageDirectoryAsync(
                        new ImportStagingRequest(source, destination)))
                .Should().ThrowAsync<GuestHostCallException>();
            failure.Which.Operation.Should().Be("import.stage-directory");
            failure.Which.ErrorCode.Should().Be("host.invalid-reply");
        }

        var boundaryTransport = new FakeHostTransport()
            .Reply(
                "import.stage-directory",
                JsonSerializer.Serialize(new { path = stagedPath, files = maxFiles, bytes = maxBytes }));
        var boundaryStaging = new GuestImportStaging(new GuestHostCaller(boundaryTransport));
        var boundary = await boundaryStaging.StageDirectoryAsync(
            new ImportStagingRequest(source, destination));
        boundary.Files.Should().Be(maxFiles);
        boundary.Bytes.Should().Be(maxBytes);

        var nullTransport = new FakeHostTransport()
            .Reply("import.stage-directory", "null");
        var nullStaging = new GuestImportStaging(new GuestHostCaller(nullTransport));
        var nullFailure = await FluentActions.Awaiting(
                () => nullStaging.StageDirectoryAsync(
                    new ImportStagingRequest(source, destination)))
            .Should().ThrowAsync<GuestHostCallException>();
        nullFailure.Which.ErrorCode.Should().Be("host.invalid-reply");
    }

    [Fact]
    public async Task ImportStaging_RejectsInvalidArgumentsBeforeHostCall()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        var staging = new GuestImportStaging(new GuestHostCaller(transport));
        var destination = Path.Combine(temp.Root, "writable");
        Directory.CreateDirectory(destination);

        await FluentActions.Awaiting(() => staging.StageDirectoryAsync(null!))
            .Should().ThrowAsync<ArgumentNullException>();

        var invalidPaths = new[]
        {
            string.Empty,
            "relative/source",
            Path.Combine(temp.Root, "bad\u0001source"),
            Path.Combine(temp.Root, new string('a', 4097)),
        };
        foreach (var path in invalidPaths)
        {
            await FluentActions.Awaiting(
                    () => staging.StageDirectoryAsync(new ImportStagingRequest(path, destination)))
                .Should().ThrowAsync<ArgumentException>();
            await FluentActions.Awaiting(
                    () => staging.StageDirectoryAsync(
                        new ImportStagingRequest(Path.Combine(temp.Root, "source"), path)))
                .Should().ThrowAsync<ArgumentException>();
        }

        transport.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task JavaRuntimeProbe_InspectHomeCallsHostWithCamelCasePayloadAndMapsInfo()
    {
        using var temp = new TempRoot();
        var home = Path.Combine(temp.Root, "jdk");
        Directory.CreateDirectory(home);
        var executable = Path.Combine(home, "bin", JavaHomes.ExecutableName);
        var transport = new FakeHostTransport()
            .Reply(
                "java.inspect-home",
                JsonSerializer.Serialize(new
                {
                    executable,
                    exists = true,
                    compatible = true,
                    major = 25,
                    detail = "Java 25",
                }));
        var probe = new GuestJavaRuntimeProbe(new GuestHostCaller(transport));

        var info = await probe.InspectHomeAsync(home, 21);

        info.Should().NotBeNull();
        info!.Executable.Should().Be(executable);
        info.Exists.Should().BeTrue();
        info.Compatible.Should().BeTrue();
        info.Major.Should().Be(25);
        info.Detail.Should().Be("Java 25");

        var call = transport.Calls.Should().ContainSingle().Subject;
        call.Operation.Should().Be("java.inspect-home");
        call.ResourceId.Should().BeNull();
        using var arguments = JsonDocument.Parse(call.Arguments);
        arguments.RootElement.EnumerateObject().Select(property => property.Name)
            .Should().Equal("home", "minimumMajor");
        arguments.RootElement.GetProperty("home").GetString().Should().Be(home);
        arguments.RootElement.GetProperty("minimumMajor").GetInt32().Should().Be(21);
    }

    [Fact]
    public async Task JavaRuntimeProbe_InspectHomeMapsNullReplyAndHostRefusal()
    {
        using var temp = new TempRoot();
        var home = Path.Combine(temp.Root, "jdk");
        Directory.CreateDirectory(home);

        var nullTransport = new FakeHostTransport()
            .Reply("java.inspect-home", "null");
        var nullProbe = new GuestJavaRuntimeProbe(new GuestHostCaller(nullTransport));
        var missing = await nullProbe.InspectHomeAsync(home, 21);
        missing.Should().BeNull();

        var deniedTransport = new FakeHostTransport()
            .Fail("java.inspect-home", "host.grant-denied", "denied");
        var deniedProbe = new GuestJavaRuntimeProbe(new GuestHostCaller(deniedTransport));
        var failure = await FluentActions.Awaiting(() => deniedProbe.InspectHomeAsync(home, 21))
            .Should().ThrowAsync<GuestHostCallException>();
        failure.Which.Operation.Should().Be("java.inspect-home");
        failure.Which.ErrorCode.Should().Be("host.grant-denied");
    }

    [Fact]
    public async Task JavaRuntimeProbe_InspectHomeRejectsInvalidArgumentsBeforeHostCall()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        var probe = new GuestJavaRuntimeProbe(new GuestHostCaller(transport));
        var home = Path.Combine(temp.Root, "jdk");
        Directory.CreateDirectory(home);

        var invalidHomes = new[]
        {
            string.Empty,
            "   ",
            "relative/jdk",
            Path.Combine(temp.Root, "bad\u0001jdk"),
            Path.Combine(temp.Root, new string('a', 4097)),
        };
        foreach (var invalid in invalidHomes)
        {
            await FluentActions.Awaiting(() => probe.InspectHomeAsync(invalid, 21))
                .Should().ThrowAsync<ArgumentException>();
        }

        await FluentActions.Awaiting(() => probe.InspectHomeAsync(home, 0))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();
        await FluentActions.Awaiting(() => probe.InspectHomeAsync(home, -1))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();

        transport.Calls.Should().BeEmpty();
    }
}
