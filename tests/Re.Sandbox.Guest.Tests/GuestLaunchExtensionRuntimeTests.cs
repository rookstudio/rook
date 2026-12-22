using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Kernel.Contracts;
using Re.Product;
using Re.Sandbox.Guest;
using Re.Vocab.Core;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestLaunchExtensionRuntimeTests
{
    private const string ExtensionId = "fixture.launch-extension";

    private static GuestBootstrapConfig Config(TempRoot temp) =>
        TestSupport.Config(
            temp,
            entry: "Re.Sandbox.Guest.Fixture.LaunchExtensionFixtureModule",
            moduleId: "fixture-launch-extension");

    private static LaunchExtensionContext Context(
        string subjectId = "one",
        LaunchRequest? request = null,
        string? gameId = "eco:fixture") =>
        new(
            new LaunchExtensionTarget("eco:fixture", "eco"),
            new EntityRef("eco:fixture", subjectId),
            request ?? new LaunchRequest(Arguments: ["--requested"]),
            gameId);

    private static LaunchDescription Description(string caveat = "base") =>
        new(
            "/tmp/game",
            ["--start"],
            "/tmp",
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, SecretRef>(StringComparer.Ordinal),
            ProcessOwnership.Platform,
            caveat);

    private static string Request(
        int index,
        string method,
        LaunchExtensionContext context,
        LaunchDescription description) =>
        JsonSerializer.Serialize(
            new { index, method, context, description },
            TestSupport.Json);

    private static string AddTopLevelMember(string requestJson, string member) =>
        requestJson[..^1] + "," + member + "}";

    [Fact]
    public async Task Snapshot_ListsLaunchExtensionAndDoesNotMarkItUnsupported()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(),
            new FakeHostTransport());

        runtime.RecordedContributions.Should().Contain(item =>
            item.Kind == "launchExtension" && item.Id == ExtensionId);
        runtime.UnsupportedContributions.Should().NotContain(item =>
            item.Kind == "launchExtension");

        var snapshot = runtime.GetRegistrationSnapshot();
        var extension = snapshot.LaunchExtensions.Should().ContainSingle().Subject;
        extension.Index.Should().Be(0);
        extension.Id.Should().Be(ExtensionId);

        using var document = JsonDocument.Parse(runtime.GetRegistrationSnapshotJson());
        var root = document.RootElement;
        root.GetProperty("launchExtensions").EnumerateArray().Should().ContainSingle(item =>
            item.GetProperty("index").GetInt32() == 0
            && item.GetProperty("id").GetString() == ExtensionId);
        root.GetProperty("recordedContributions").EnumerateArray().Should().Contain(item =>
            item.GetProperty("kind").GetString() == "launchExtension"
            && item.GetProperty("id").GetString() == ExtensionId);
        root.GetProperty("unsupportedContributions").EnumerateArray().Should().NotContain(item =>
            item.GetProperty("kind").GetString() == "launchExtension");

        var roundtrip = JsonSerializer.Deserialize<GuestRegistrationSnapshot>(
            runtime.GetRegistrationSnapshotJson(),
            TestSupport.Json);
        roundtrip.Should().NotBeNull();
        roundtrip!.LaunchExtensions.Should().BeEquivalentTo(snapshot.LaunchExtensions);
    }

    [Fact]
    public async Task ExtendRoundTripsContextChanges_AndPrepareReturnsTrueAfterInvocation()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(),
            new FakeHostTransport());

        var context = Context();
        var extensionContext = Context(request: new LaunchRequest(
            Identity: LaunchIdentity.Named("profile-1"),
            ExecutableTarget: "/tmp/game",
            Offline: true,
            ServerAddress: "127.0.0.1",
            ServerPort: 25565,
            Arguments: ["--requested"]));
        var extended = TestSupport.SuccessValue(
            await runtime.InvokeLaunchExtensionJsonAsync(
                Request(0, "extend", context, Description())));

        extended.GetProperty("arguments").EnumerateArray()
            .Select(item => item.GetString())
            .Should().Equal(
                "--start",
                "target:eco:fixture",
                "kind:eco",
                "subject:eco:fixture/one",
                "game:eco:fixture",
                "offline:False",
                "--requested");
        extended.GetProperty("caveat").GetString().Should().Be("base | fixture extended");
        extended.GetProperty("executable").GetString().Should().Be("/tmp/game");

        var prepared = TestSupport.SuccessValue(
            await runtime.InvokeLaunchExtensionJsonAsync(
                Request(0, "prepare", extensionContext, Description())));
        prepared.ValueKind.Should().Be(JsonValueKind.True);

        var afterPrepare = TestSupport.SuccessValue(
            await runtime.InvokeLaunchExtensionJsonAsync(
                Request(0, "extend", extensionContext, Description())));
        afterPrepare.GetProperty("arguments").EnumerateArray()
            .Select(item => item.GetString())
            .Should().Equal(
                "--start",
                "target:eco:fixture",
                "kind:eco",
                "subject:eco:fixture/one",
                "game:eco:fixture",
                "offline:True",
                "--requested",
                "prepared");
        afterPrepare.GetProperty("caveat").GetString().Should().Be("base | fixture extended");
    }

    [Fact]
    public async Task InvalidRequestsFailClosedWithTypedCodes()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(),
            new FakeHostTransport());
        var context = Context();
        var description = Description();
        var valid = Request(0, "extend", context, description);

        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync("not json"),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync(
                AddTopLevelMember(valid, "\"extra\":true")),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync(
                valid[..1] + "\"index\":0," + valid[1..]),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync(
                Request(-1, "extend", context, description)),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync(
                Request(1, "extend", context, description)),
            "launch-extension.not-found");
        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync(
                Request(GuestContributionLimits.MaxLaunchExtensions, "extend", context, description)),
            "launch-extension.not-found");
        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync(
                Request(0, "describe", context, description)),
            "request.invalid");

        var badTargetSubject = new LaunchExtensionContext(
            new LaunchExtensionTarget("bad\nsubject", "eco"),
            new EntityRef("eco:fixture", "one"),
            new LaunchRequest(),
            "eco:fixture");
        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync(
                Request(0, "extend", badTargetSubject, description)),
            "request.invalid");

        var badTargetKind = new LaunchExtensionContext(
            new LaunchExtensionTarget("eco:fixture", "bad\nkind"),
            new EntityRef("eco:fixture", "one"),
            new LaunchRequest(),
            "eco:fixture");
        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync(
                Request(0, "extend", badTargetKind, description)),
            "request.invalid");

        var badEntity = new LaunchExtensionContext(
            new LaunchExtensionTarget("eco:fixture", "eco"),
            new EntityRef(string.Empty, "one"),
            new LaunchRequest(),
            "eco:fixture");
        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync(
                Request(0, "extend", badEntity, description)),
            "request.invalid");

        var missingRequest = new LaunchExtensionContext(
            new LaunchExtensionTarget("eco:fixture", "eco"),
            new EntityRef("eco:fixture", "one"),
            null!,
            "eco:fixture");
        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync(
                Request(0, "extend", missingRequest, description)),
            "request.invalid");

        var badGameId = Context(gameId: "bad\ngame");
        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync(
                Request(0, "extend", badGameId, description)),
            "request.invalid");

        var oversizedGameId = Context(gameId: new string('g', 257));
        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync(
                Request(0, "extend", oversizedGameId, description)),
            "request.invalid");

        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync(
                Request(0, "extend", context, description with { Executable = string.Empty })),
            "request.invalid");

        var withoutContext = JsonSerializer.Serialize(
            new { index = 0, method = "extend", description },
            TestSupport.Json);
        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync(withoutContext),
            "request.invalid");
        var withoutDescription = JsonSerializer.Serialize(
            new { index = 0, method = "extend", context },
            TestSupport.Json);
        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync(withoutDescription),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync(
                """
                {"index":0,"method":"extend",
                 "context":{"target":{"subject":"eco:fixture","kind":"eco"},
                   "subject":{"kind":"eco:fixture","id":"one"},"request":{},"gameId":"eco:fixture",
                   "extra":true},
                 "description":{"executable":"/tmp/game","arguments":[],
                   "workingArea":"/tmp","areas":{},"secrets":{},"ownership":"Platform","caveat":null}}
                """),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync(
                """
                {"index":0,"method":"extend",
                 "context":{"target":{"subject":"eco:fixture","kind":"eco"},
                   "subject":{"kind":"eco:fixture","id":"one"},"request":{},"gameId":"eco:fixture"},
                 "description":{"executable":"/tmp/game","arguments":[],
                   "workingArea":"/tmp","areas":{},"secrets":{},"ownership":"Platform",
                   "caveat":null,"id":"other-extension"}}
                """),
            "request.invalid");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await FluentActions.Awaiting(() => runtime.InvokeLaunchExtensionJsonAsync(
                valid,
                cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ExtensionFailuresAndMalformedOrOversizeResultsFailClosed()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(),
            new FakeHostTransport());
        var description = Description();

        var throwing = TestSupport.Reply(
            await runtime.InvokeLaunchExtensionJsonAsync(
                Request(0, "extend", Context("throw-extend"), description)));
        throwing.Ok.Should().BeFalse();
        throwing.ErrorCode.Should().Be("launch-extension.failed");
        throwing.ErrorMessage.Should().Contain("fixture extend boom");

        var nullResult = TestSupport.Reply(
            await runtime.InvokeLaunchExtensionJsonAsync(
                Request(0, "extend", Context("null-result"), description)));
        nullResult.Ok.Should().BeFalse();
        nullResult.ErrorCode.Should().Be("launch-extension.failed");
        nullResult.ErrorMessage.Should().Contain("returned no launch description");

        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync(
                Request(0, "extend", Context("invalid-result"), description)),
            "guest.invalid-result");
        TestSupport.ShouldFail(
            await runtime.InvokeLaunchExtensionJsonAsync(
                Request(0, "extend", Context("oversize-result"), description)),
            "result.too-large");

        var failedPrepare = TestSupport.Reply(
            await runtime.InvokeLaunchExtensionJsonAsync(
                Request(0, "prepare", Context("throw-prepare"), description)));
        failedPrepare.Ok.Should().BeFalse();
        failedPrepare.ErrorCode.Should().Be("launch-extension.failed");
        failedPrepare.ErrorMessage.Should().Contain("fixture prepare boom");
    }
}
