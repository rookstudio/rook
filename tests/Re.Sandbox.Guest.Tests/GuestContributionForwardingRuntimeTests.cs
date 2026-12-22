using System.Text.Json;
using FluentAssertions;
using Re.Product;
using Re.Product.Sharing;
using Re.Sandbox.Guest;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestContributionForwardingRuntimeTests
{
    private static GuestBootstrapConfig HostConfig(TempRoot temp) =>
        TestSupport.Config(
            temp,
            entry: "Re.Sandbox.Guest.Fixture.ContributionHostFixtureModule",
            moduleId: "fixture-host-contributions");

    private static JsonElement ProfileElement() =>
        JsonSerializer.SerializeToElement(FixtureProfile(), TestSupport.Json);

    private static ShareProfileDocument FixtureProfile() =>
        new(
            2,
            "profile-1",
            "Fixture Profile",
            "Fixture description",
            "Fixture Author",
            "eco:fixture-host",
            "Fixture Host Game",
            1,
            "revision-1",
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            new ShareGamePayload("fixture.share", "{}"),
            [],
            [],
            0)
        {
            Manifest = new ShareContentManifest(
                [new ShareContentEntry("entry-1", "Fixture Entry", ShareContentKinds.Mod)],
                GameVersion: "1.0",
                Loader: "fixture-loader"),
        };

    private static string Request(object request) =>
        JsonSerializer.Serialize(request, TestSupport.Json);

    [Fact]
    public async Task Snapshot_DescribesShareBrowserNetplayAndAttachments()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            HostConfig(temp).ToJson(),
            new FakeHostTransport());

        var snapshot = runtime.GetRegistrationSnapshot();
        var share = snapshot.ShareGames.Should().ContainSingle().Subject;
        share.Index.Should().Be(0);
        share.GameId.Should().Be("eco:fixture-host");
        share.DisplayName.Should().Be("Fixture Host Game");
        share.PayloadContract.Should().Be(
            new GuestSharePayloadContractSummary(false, "Fixture payload is game-owned"));

        var browser = snapshot.ServerBrowsers.Should().ContainSingle().Subject;
        browser.Index.Should().Be(0);
        browser.GameId.Should().Be("eco:fixture-host");
        browser.SupportsJoin.Should().BeTrue();

        var netplay = snapshot.NetplayGames.Should().ContainSingle().Subject;
        netplay.Index.Should().Be(0);
        netplay.GameId.Should().Be("eco:fixture-host");

        snapshot.Attachments.Should().HaveCount(2);
        snapshot.Attachments.Should().ContainEquivalentOf(
            new GuestAttachmentSummary(
                0,
                "fixture.host.plugin",
                GuestAttachmentKinds.ServerBrowser,
                "eco:fixture-host"));
        snapshot.Attachments.Should().ContainEquivalentOf(
            new GuestAttachmentSummary(
                1,
                "fixture.host.plugin",
                GuestAttachmentKinds.NetplayGame,
                "eco:fixture-host"));

        runtime.RecordedContributions.Should().Contain(item =>
            item.Kind == "shareGame" && item.Id == "eco:fixture-host");
        runtime.RecordedContributions.Should().Contain(item =>
            item.Kind == "attachment" && item.Id == "fixture.host.plugin");
        runtime.UnsupportedContributions.Should().NotContain(item =>
            item.Kind == "shareGame" || item.Kind == "attachment");

        using var document = JsonDocument.Parse(runtime.GetRegistrationSnapshotJson());
        var root = document.RootElement;
        root.GetProperty("shareGames").GetArrayLength().Should().Be(1);
        root.GetProperty("shareGames")[0].GetProperty("gameId").GetString()
            .Should().Be("eco:fixture-host");
        root.GetProperty("shareGames")[0].GetProperty("payloadContract")
            .GetProperty("normalizedReferences").GetBoolean().Should().BeFalse();
        root.GetProperty("shareGames")[0].GetProperty("payloadContract")
            .GetProperty("acceptedGap").GetString().Should().Be("Fixture payload is game-owned");
        root.GetProperty("serverBrowsers")[0].GetProperty("supportsJoin").GetBoolean()
            .Should().BeTrue();
        root.GetProperty("netplayGames")[0].GetProperty("gameId").GetString()
            .Should().Be("eco:fixture-host");
        root.GetProperty("attachments")[0].GetProperty("kind").GetString()
            .Should().Be(GuestAttachmentKinds.ServerBrowser);
        root.GetProperty("attachments")[0].GetProperty("targetId").GetString()
            .Should().Be("eco:fixture-host");
    }

    [Fact]
    public async Task Snapshot_ShareAdapterWithoutContractKeepsNullDescriptor()
    {
        using var temp = new TempRoot();
        var config = TestSupport.Config(
            temp,
            entry: "Re.Sandbox.Guest.Fixture.PlainShareFixtureModule",
            moduleId: "fixture-plain-share");
        await using var runtime = await GuestModuleRuntime.StartAsync(
            config.ToJson(),
            new FakeHostTransport());

        var share = runtime.GetRegistrationSnapshot().ShareGames
            .Should().ContainSingle().Subject;
        share.GameId.Should().Be("eco:fixture-plain-share");
        share.PayloadContract.Should().BeNull();
        using var document = JsonDocument.Parse(runtime.GetRegistrationSnapshotJson());
        document.RootElement.GetProperty("shareGames")[0]
            .GetProperty("payloadContract").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task ShareOperations_RoundTripTargetsCapturePreviewApplyAndFingerprint()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            HostConfig(temp).ToJson(),
            new FakeHostTransport());

        var targets = TestSupport.SuccessValue(
            await runtime.InvokeShareListTargetsJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host"}"""));
        targets.GetArrayLength().Should().Be(1);
        targets[0].GetProperty("id").GetString().Should().Be("fixture-target");
        targets[0].GetProperty("contentCount").GetInt32().Should().Be(2);

        var captureRequest = new ShareCaptureRequest(
            new ShareLocalTarget(
                "eco:fixture-host",
                "Fixture Host Game",
                "fixture-target",
                "Fixture Target",
                "1.0",
                "fixture detail",
                2),
            "Fixture Profile",
            "description",
            "author",
            IncludeUserFiles: true);
        var capture = TestSupport.SuccessValue(
            await runtime.InvokeShareCaptureJsonAsync(Request(new
            {
                index = 0,
                gameId = "eco:fixture-host",
                request = captureRequest,
            })));
        capture.GetProperty("payload").GetProperty("kind").GetString()
            .Should().Be("fixture.share");
        capture.GetProperty("attachments")[0].GetProperty("path").GetString()
            .Should().Be("fixture/config.json");
        capture.GetProperty("manifest").GetProperty("entries")[0]
            .GetProperty("id").GetString().Should().Be("entry-1");
        capture.GetProperty("warning").GetString()
            .Should().Be("fixture user files included");

        var preview = TestSupport.SuccessValue(
            await runtime.InvokeSharePreviewJsonAsync(Request(new
            {
                index = 0,
                gameId = "eco:fixture-host",
                request = new SharePreviewRequest(
                    FixtureProfile(),
                    "fixture-target",
                    Replace: false)
                {
                    Include = ["entry-1"],
                },
            })));
        preview.GetProperty("summary").GetString().Should().Be("Fixture preview");
        preview.GetProperty("steps")[1].GetString().Should().Be("replace=False");
        preview.GetProperty("files")[0].GetProperty("change").GetString()
            .Should().Be(ShareFileChanges.Add);
        preview.GetProperty("stage").GetProperty("kind").GetString().Should().Be("Global");
        preview.GetProperty("stage").GetProperty("options").GetProperty("mode").GetString()
            .Should().Be("fixture");

        var applyRequest = new ShareApplyRequest(
            FixtureProfile(),
            "fixture-target",
            AllowNetwork: true,
            AllowWrite: true,
            AllowUserData: false,
            Replace: true,
            Force: false,
            LocalTargetName: "Fixture Target",
            Include: ["entry-1"],
            Exclude: [])
        {
            Sources = new ShareSourceConsent(false, ["https://example.invalid/"]),
        };
        var applied = TestSupport.SuccessValue(
            await runtime.InvokeShareApplyJsonAsync(Request(new
            {
                index = 0,
                gameId = "eco:fixture-host",
                request = applyRequest,
            })));
        applied.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        applied.GetProperty("localTargetId").GetString().Should().Be("fixture-target");
        applied.GetProperty("detail").GetString().Should().Be(
            "Fixture Profile|True|True|False|True|False|fixture-target|"
            + "Fixture Target|False|https://example.invalid/|1|0");

        var fingerprint = TestSupport.SuccessValue(
            await runtime.InvokeShareFingerprintJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host","localTargetId":"fixture-target"}"""));
        fingerprint.GetString().Should().Be("fixture-fp:fixture-target");
        var missingFingerprint = TestSupport.Reply(
            await runtime.InvokeShareFingerprintJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host","localTargetId":"missing"}"""));
        missingFingerprint.Ok.Should().BeTrue();
        missingFingerprint.Value.Should().BeNull();

        TestSupport.ShouldFail(
            await runtime.InvokeShareCaptureJsonAsync(Request(new
            {
                index = 0,
                gameId = "eco:fixture-host",
                request = captureRequest with { Name = "throw" },
            })),
            ShareCodes.SourcesNotAllowed);
        TestSupport.ShouldFail(
            await runtime.InvokeSharePreviewJsonAsync(Request(new
            {
                index = 0,
                gameId = "eco:fixture-host",
                request = new SharePreviewRequest(
                    FixtureProfile() with { Name = "throw" },
                    null,
                    false),
            })),
            ShareCodes.InvalidProfile);
        TestSupport.ShouldFail(
            await runtime.InvokeShareApplyJsonAsync(Request(new
            {
                index = 0,
                gameId = "eco:fixture-host",
                request = new ShareApplyRequest(
                    FixtureProfile(),
                    "throw",
                    false,
                    false,
                    false,
                    false,
                    false,
                    null),
            })),
            ShareCodes.ApplyFailed);
        TestSupport.ShouldFail(
            await runtime.InvokeShareFingerprintJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host","localTargetId":"throw"}"""),
            "share.failed");
    }

    [Fact]
    public async Task ShareRequests_RejectUnknownDuplicateAndOutOfRangeFields()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            HostConfig(temp).ToJson(),
            new FakeHostTransport());

        TestSupport.ShouldFail(
            await runtime.InvokeShareListTargetsJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host","extra":true}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeShareListTargetsJsonAsync(
                """{"index":0,"index":0,"gameId":"eco:fixture-host"}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeShareListTargetsJsonAsync(
                """{"index":1,"gameId":"eco:fixture-host"}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeShareListTargetsJsonAsync(
                """{"index":0,"gameId":"eco:other"}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeShareFingerprintJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host","localTargetId":""}"""),
            "request.invalid");

        var tooMany = Enumerable.Range(0, GuestContributionLimits.MaxShareSelection + 1)
            .Select(index => $"id-{index}")
            .ToArray();
        TestSupport.ShouldFail(
            await runtime.InvokeSharePreviewJsonAsync(Request(new
            {
                index = 0,
                gameId = "eco:fixture-host",
                request = new SharePreviewRequest(FixtureProfile(), null, false)
                {
                    Include = tooMany,
                },
            })),
            "request.invalid");
    }

    [Fact]
    public async Task ServerBrowser_ListAndJoinRoundTripAndRefusals()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            HostConfig(temp).ToJson(),
            new FakeHostTransport());

        var list = TestSupport.SuccessValue(
            await runtime.InvokeServerBrowserListJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host","query":{"search":"needle","favoritesOnly":true,"limit":25}}"""));
        list.GetProperty("next").GetString().Should().Be("25");
        var server = list.GetProperty("servers")[0];
        server.GetProperty("id").GetString().Should().Be("server-1");
        server.GetProperty("region").GetString().Should().Be("needle");
        server.GetProperty("favorite").GetBoolean().Should().BeTrue();
        server.GetProperty("facts").GetProperty("search").GetString().Should().Be("needle");
        server.GetProperty("facts").GetProperty("favorites").GetString().Should().Be("True");

        var join = TestSupport.SuccessValue(
            await runtime.InvokeServerBrowserResolveJoinJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host","request":{"gameId":"eco:fixture-host","serverId":"server-1","address":"127.0.0.1:25565","confirmed":true,"allowDownload":true,"acceptPolicy":true}}"""));
        join.GetProperty("command").GetProperty("route").GetString().Should().Be("fixture play");
        join.GetProperty("command").GetProperty("arguments")[0].GetString()
            .Should().Be("127.0.0.1:25565");
        join.GetProperty("summary").GetString()
            .Should().Be("confirmed=True;download=True;policy=True");

        TestSupport.ShouldFail(
            await runtime.InvokeServerBrowserListJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host","query":{"limit":0}}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeServerBrowserListJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host","query":{"limit":1001}}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeServerBrowserListJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host","query":{"search":"needle","extra":1}}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeServerBrowserListJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host","query":{"search":"throw"}}"""),
            "servers.failed");
        TestSupport.ShouldFail(
            await runtime.InvokeServerBrowserResolveJoinJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host","request":{"gameId":"eco:fixture-host","serverId":"unknown"}}"""),
            "servers.join-unknown");
        TestSupport.ShouldFail(
            await runtime.InvokeServerBrowserResolveJoinJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host","request":{"gameId":"eco:fixture-host","serverId":"server-1","address":"bad"}}"""),
            "servers.join-refused");
        TestSupport.ShouldFail(
            await runtime.InvokeServerBrowserResolveJoinJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host","request":{"gameId":"eco:fixture-host","serverId":"throw"}}"""),
            "servers.join-refused");
        TestSupport.ShouldFail(
            await runtime.InvokeServerBrowserResolveJoinJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host","request":{"gameId":"eco:fixture-host","serverId":"server-1","extra":true}}"""),
            "request.invalid");
    }

    [Fact]
    public async Task Netplay_DiscoverAndLaunchJoinUseGuestContextAndBoundInputs()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            HostConfig(temp).ToJson(),
            new FakeHostTransport());

        var host = TestSupport.SuccessValue(
            await runtime.InvokeNetplayDiscoverHostJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host"}"""));
        host.GetProperty("port").GetInt32().Should().Be(25565);
        host.GetProperty("version").GetString().Should().Be("fixture-1");

        var joined = TestSupport.SuccessValue(
            await runtime.InvokeNetplayLaunchJoinJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host","instance":"demo","host":"127.0.0.1","port":25565}"""));
        joined.GetProperty("started").GetBoolean().Should().BeTrue();
        joined.GetProperty("next").GetString().Should().Be(
            "demo|127.0.0.1|25565|fixture-host-contributions|True|False");

        var refused = TestSupport.SuccessValue(
            await runtime.InvokeNetplayLaunchJoinJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host","instance":"refuse","host":"127.0.0.1","port":25565}"""));
        refused.GetProperty("started").GetBoolean().Should().BeFalse();
        refused.GetProperty("error").GetString().Should().Be("fixture netplay refused");
        refused.GetProperty("next").GetString().Should().Be("rl fixture play");

        TestSupport.ShouldFail(
            await runtime.InvokeNetplayLaunchJoinJsonAsync(
                """{"index":0,"gameId":"eco:fixture-host","instance":"throw","host":"127.0.0.1","port":25565}"""),
            "netplay.failed");
        foreach (var bad in new[]
                 {
                     """{"index":0,"gameId":"eco:fixture-host","instance":"demo","host":"","port":25565}""",
                     """{"index":0,"gameId":"eco:fixture-host","instance":"demo","host":"127.0.0.1","port":0}""",
                     """{"index":0,"gameId":"eco:fixture-host","instance":"demo","host":"127.0.0.1","port":65536}""",
                     """{"index":0,"gameId":"eco:fixture-host","instance":"demo","host":"127.0.0.1","port":25565,"extra":true}""",
                     """{"index":0,"gameId":"eco:fixture-host","instance":"demo","instance":"demo","host":"127.0.0.1","port":25565}""",
                 })
        {
            TestSupport.ShouldFail(
                await runtime.InvokeNetplayLaunchJoinJsonAsync(bad),
                "request.invalid");
        }
    }

    [Fact]
    public async Task CustomAttachment_SuspendAndResumeDispatchByOrdinal()
    {
        using var temp = new TempRoot();
        var config = TestSupport.Config(
            temp,
            entry: "Re.Sandbox.Guest.Fixture.CustomAttachmentFixtureModule",
            moduleId: "fixture-custom-attachment");
        await using var runtime = await GuestModuleRuntime.StartAsync(
            config.ToJson(),
            new FakeHostTransport());

        var attachment = runtime.GetRegistrationSnapshot().Attachments
            .Should().ContainSingle().Subject;
        attachment.PluginId.Should().Be("fixture.custom.plugin");
        attachment.Kind.Should().Be(GuestAttachmentKinds.Custom);
        attachment.TargetId.Should().BeNull();

        TestSupport.SuccessValue(
                await runtime.InvokeAttachmentSuspendJsonAsync(
                    """{"index":0,"pluginId":"fixture.custom.plugin"}"""))
            .GetBoolean().Should().BeTrue();
        TestSupport.SuccessValue(
                await runtime.InvokeAttachmentResumeJsonAsync(
                    """{"index":0,"pluginId":"fixture.custom.plugin"}"""))
            .GetBoolean().Should().BeFalse();
        TestSupport.ShouldFail(
            await runtime.InvokeAttachmentSuspendJsonAsync(
                """{"index":1,"pluginId":"fixture.custom.plugin"}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeAttachmentSuspendJsonAsync(
                """{"index":0,"pluginId":"fixture.other"}"""),
            "request.invalid");
    }
}
