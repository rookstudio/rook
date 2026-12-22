using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Re.GameKit;
using Re.Sandbox.Guest;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestSelectedFileProxyTests
{
    private const string StageOperation = "selected-file.stage-input";
    private const string ExportOperation = "selected-file.export-output";
    private const long MaxBytes = 2L * 1024 * 1024 * 1024;

    [Fact]
    public async Task StageInput_CallsHostWithCamelCasePayloadAndMapsStagedReply()
    {
        using var temp = new TempRoot();
        var source = Path.Combine(temp.Root, "selected.bin");
        var destination = Path.Combine(temp.Root, "writable");
        Directory.CreateDirectory(destination);
        var stagedPath = Path.Combine(destination, ".selected-file-stage-abc");
        const string digest = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        var transport = new FakeHostTransport()
            .Reply(
                StageOperation,
                JsonSerializer.Serialize(new { path = stagedPath, bytes = 42, sha256 = digest }));
        var access = new GuestSelectedFileAccess(new GuestHostCaller(transport));

        var staged = await access.StageInputAsync(
            new SelectedFileStageRequest(source, destination));

        staged.Path.Should().Be(Path.GetFullPath(stagedPath));
        staged.Bytes.Should().Be(42);
        staged.Sha256.Should().Be(digest);

        var call = transport.Calls.Should().ContainSingle().Subject;
        call.Operation.Should().Be(StageOperation);
        call.ResourceId.Should().BeNull();
        using var arguments = JsonDocument.Parse(call.Arguments);
        arguments.RootElement.EnumerateObject().Select(property => property.Name)
            .Should().Equal("sourcePath", "destinationRoot");
        arguments.RootElement.GetProperty("sourcePath").GetString().Should().Be(source);
        arguments.RootElement.GetProperty("destinationRoot").GetString().Should().Be(destination);
    }

    [Fact]
    public async Task StageInput_RejectsInvalidReplies()
    {
        using var temp = new TempRoot();
        var source = Path.Combine(temp.Root, "selected.bin");
        var destination = Path.Combine(temp.Root, "writable", "dest");
        Directory.CreateDirectory(destination);
        var stagedPath = Path.Combine(destination, ".selected-file-stage-abc");
        const string digest = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        var invalidPaths = new[]
        {
            destination,
            Path.Combine(temp.Root, "writable", ".selected-file-stage-other"),
            Path.Combine(temp.Root, ".selected-file-stage-parent"),
            Path.Combine(destination, "..", "sibling"),
            "relative/staged",
        };
        foreach (var returnedPath in invalidPaths)
        {
            await AssertInvalidStageReplyAsync(
                JsonSerializer.Serialize(new { path = returnedPath, bytes = 1, sha256 = digest }),
                temp,
                source,
                destination);
        }

        var invalidReplies = new[]
        {
            JsonSerializer.Serialize(new { path = stagedPath, bytes = -1, sha256 = digest }),
            JsonSerializer.Serialize(new { path = stagedPath, bytes = MaxBytes + 1, sha256 = digest }),
            JsonSerializer.Serialize(new { path = stagedPath, bytes = 1, sha256 = "short" }),
            JsonSerializer.Serialize(new { path = stagedPath, bytes = 1, sha256 = new string('z', 64) }),
            JsonSerializer.Serialize(new { path = stagedPath, bytes = 1, sha256 = digest, extra = true }),
            "null",
        };
        foreach (var reply in invalidReplies)
        {
            await AssertInvalidStageReplyAsync(reply, temp, source, destination);
        }
    }

    [Fact]
    public async Task StageInput_RejectsInvalidArgumentsBeforeHostCall()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        var access = new GuestSelectedFileAccess(new GuestHostCaller(transport));
        var destination = Path.Combine(temp.Root, "writable");
        Directory.CreateDirectory(destination);

        await FluentActions.Awaiting(() => access.StageInputAsync(null!))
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
                () => access.StageInputAsync(
                    new SelectedFileStageRequest(path, destination)))
                .Should().ThrowAsync<ArgumentException>();
            await FluentActions.Awaiting(
                () => access.StageInputAsync(
                    new SelectedFileStageRequest(Path.Combine(temp.Root, "source"), path)))
                .Should().ThrowAsync<ArgumentException>();
        }

        transport.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ExportOutput_CallsHostWithCamelCasePayloadAndMapsReply()
    {
        using var temp = new TempRoot();
        var source = Path.Combine(temp.Root, "state", "result.bin");
        var destination = Path.Combine(temp.Root, "selected", "exported.bin");
        var transport = new FakeHostTransport()
            .Reply(
                ExportOperation,
                JsonSerializer.Serialize(new { path = destination, bytes = 9 }));
        var access = new GuestSelectedFileAccess(new GuestHostCaller(transport));

        var exported = await access.ExportOutputAsync(
            new SelectedFileExportRequest(source, destination, Replace: true));

        exported.Path.Should().Be(Path.GetFullPath(destination));
        exported.Bytes.Should().Be(9);

        var call = transport.Calls.Should().ContainSingle().Subject;
        call.Operation.Should().Be(ExportOperation);
        call.ResourceId.Should().BeNull();
        using var arguments = JsonDocument.Parse(call.Arguments);
        arguments.RootElement.EnumerateObject().Select(property => property.Name)
            .Should().Equal("sourcePath", "destinationPath", "replace");
        arguments.RootElement.GetProperty("sourcePath").GetString().Should().Be(source);
        arguments.RootElement.GetProperty("destinationPath").GetString().Should().Be(destination);
        arguments.RootElement.GetProperty("replace").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task ExportOutput_RejectsInvalidReplies()
    {
        using var temp = new TempRoot();
        var source = Path.Combine(temp.Root, "state", "result.bin");
        var destination = Path.Combine(temp.Root, "selected", "exported.bin");
        var invalidReplies = new[]
        {
            JsonSerializer.Serialize(new { path = Path.GetDirectoryName(destination)!, bytes = 1 }),
            JsonSerializer.Serialize(new { path = destination + ".other", bytes = 1 }),
            JsonSerializer.Serialize(new { path = "relative/exported.bin", bytes = 1 }),
            JsonSerializer.Serialize(new { path = destination, bytes = -1 }),
            JsonSerializer.Serialize(new { path = destination, bytes = MaxBytes + 1 }),
            JsonSerializer.Serialize(new { path = destination, bytes = 1, extra = true }),
            "null",
        };
        foreach (var reply in invalidReplies)
        {
            var transport = new FakeHostTransport().Reply(ExportOperation, reply);
            var access = new GuestSelectedFileAccess(new GuestHostCaller(transport));
            var failure = await FluentActions.Awaiting(
                    () => access.ExportOutputAsync(
                        new SelectedFileExportRequest(source, destination)))
                .Should().ThrowAsync<GuestHostCallException>();
            failure.Which.Operation.Should().Be(ExportOperation);
            failure.Which.ErrorCode.Should().Be("host.invalid-reply");
        }
    }

    [Fact]
    public async Task ExportOutput_RejectsInvalidArgumentsAndMapsHostRefusal()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        var access = new GuestSelectedFileAccess(new GuestHostCaller(transport));
        var destination = Path.Combine(temp.Root, "selected", "exported.bin");

        await FluentActions.Awaiting(() => access.ExportOutputAsync(null!))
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
                () => access.ExportOutputAsync(
                    new SelectedFileExportRequest(path, destination)))
                .Should().ThrowAsync<ArgumentException>();
            await FluentActions.Awaiting(
                () => access.ExportOutputAsync(
                    new SelectedFileExportRequest(Path.Combine(temp.Root, "source"), path)))
                .Should().ThrowAsync<ArgumentException>();
        }
        transport.Calls.Should().BeEmpty();

        var denied = new FakeHostTransport().Fail(
            ExportOperation,
            "host.grant-denied",
            "denied");
        var deniedAccess = new GuestSelectedFileAccess(new GuestHostCaller(denied));
        var failure = await FluentActions.Awaiting(
                () => deniedAccess.ExportOutputAsync(
                    new SelectedFileExportRequest(
                        Path.Combine(temp.Root, "source"),
                        destination)))
            .Should().ThrowAsync<GuestHostCallException>();
        failure.Which.Operation.Should().Be(ExportOperation);
        failure.Which.ErrorCode.Should().Be("host.grant-denied");
    }

    [Fact]
    public async Task StageInput_ComputesDigestLikeHostContractWhenReplyIsValid()
    {
        using var temp = new TempRoot();
        var source = Path.Combine(temp.Root, "selected.bin");
        var destination = Path.Combine(temp.Root, "writable");
        Directory.CreateDirectory(destination);
        var stagedPath = Path.Combine(destination, ".selected-file-stage-abc");
        var digest = Convert.ToHexStringLower(SHA256.HashData("content"u8));
        var transport = new FakeHostTransport()
            .Reply(
                StageOperation,
                JsonSerializer.Serialize(new { path = stagedPath, bytes = 7, sha256 = digest }));
        var access = new GuestSelectedFileAccess(new GuestHostCaller(transport));

        var staged = await access.StageInputAsync(
            new SelectedFileStageRequest(source, destination));

        staged.Sha256.Should().HaveLength(64);
        staged.Sha256.Should().Be(digest);
    }

    private static async Task AssertInvalidStageReplyAsync(
        string reply,
        TempRoot temp,
        string source,
        string destination)
    {
        var transport = new FakeHostTransport().Reply(StageOperation, reply);
        var access = new GuestSelectedFileAccess(new GuestHostCaller(transport));
        var failure = await FluentActions.Awaiting(
                () => access.StageInputAsync(
                    new SelectedFileStageRequest(source, destination)))
            .Should().ThrowAsync<GuestHostCallException>();
        failure.Which.Operation.Should().Be(StageOperation);
        failure.Which.ErrorCode.Should().Be("host.invalid-reply");
        transport.Calls.Should().ContainSingle();
    }
}
