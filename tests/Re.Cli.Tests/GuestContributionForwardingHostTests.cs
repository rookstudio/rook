using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Doctor;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Contracts.Commands;
using Re.Host;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform;
using Re.Platform.Local.Sandbox;
using Re.Product;
using Re.Product.Sharing;
using Re.Sandbox.Guest;
using Re.Testing;

namespace Re.Cli.Tests;

public sealed class GuestContributionForwardingHostTests
{
    private const string FixtureAssembly = "Re.Sandbox.Guest.Fixture.dll";
    private const string HostModuleId = "fixture-host-contributions";
    private const string HostModuleEntry =
        "Re.Sandbox.Guest.Fixture.ContributionHostFixtureModule";
    private const string PlainShareModuleId = "fixture-plain-share";
    private const string PlainShareEntry =
        "Re.Sandbox.Guest.Fixture.PlainShareFixtureModule";
    private const string CustomAttachmentModuleId = "fixture-custom-attachment";
    private const string CustomAttachmentEntry =
        "Re.Sandbox.Guest.Fixture.CustomAttachmentFixtureModule";
    private const string ShareStagingModuleId = "fixture-share-staging";
    private const string ShareStagingEntry =
        "Re.Sandbox.Guest.Fixture.ShareStagingFixtureModule";

    [Fact]
    public async Task Shim_RegistersShareBrowserNetplayAndProviderAttachments()
    {
        using var temp = new TempDirectory();
        var manifest = Manifest(HostModuleId, HostModuleEntry);
        var handoff = new RecordingHandoff();
        var services = CreateServices(handoff);
        var dispatcher = new InProcessContributionDispatcher();
        var session = CreateSession(
            manifest,
            temp.Root,
            dispatcher,
            services,
            grants: FixtureGrants());
        var registration = await session.RegisterAsync(CancellationToken.None);
        var builder = new CapturingModuleConfiguration(services);
        var shim = new GuestModuleShim(manifest, session, registration);

        shim.Configure(builder);

        var share = builder.ShareGames.Should().ContainSingle().Subject;
        share.Should().BeAssignableTo<GuestShareGameProxy>();
        share.GameId.Should().Be("eco:fixture-host");
        share.DisplayName.Should().Be("Fixture Host Game");
        var contract = share.Should().BeAssignableTo<IShareGamePayloadContract>().Subject;
        contract.PayloadContract.Should().Be(
            new SharePayloadContract(false, "Fixture payload is game-owned"));

        var browserRegistry = services.Require<ServerBrowserRegistry>();
        var browser = browserRegistry.List().Should().ContainSingle().Subject;
        browser.Should().BeOfType<GuestServerBrowserJoinProxy>();
        browser.GameId.Should().Be("eco:fixture-host");
        browser.Should().BeAssignableTo<IServerBrowserJoin>();

        var netplayRegistry = services.Require<NetplayGameRegistry>();
        var netplay = netplayRegistry.Games.Should().ContainSingle().Subject;
        netplay.Should().BeOfType<GuestNetplayGameProxy>();
        netplay.GameId.Should().Be("eco:fixture-host");

        builder.Attachments.Should().HaveCount(2);
        builder.Attachments.Should().OnlyContain(item =>
            item.Plugin == new PluginId("fixture.host.plugin"));
        var browserAttachment = builder.Attachments[0].Attachment
            .Should().BeOfType<ProviderRegistration<string, IServerBrowser>>().Subject;
        ReferenceEquals(browserAttachment.Provider, browser).Should().BeTrue();
        var netplayAttachment = builder.Attachments[1].Attachment
            .Should().BeOfType<ProviderRegistration<string, INetplayGame>>().Subject;
        ReferenceEquals(netplayAttachment.Provider, netplay).Should().BeTrue();
    }

    [Fact]
    public async Task Shim_PlainShareProxyDoesNotInventPayloadContract()
    {
        using var temp = new TempDirectory();
        var manifest = Manifest(PlainShareModuleId, PlainShareEntry);
        var services = CreateServices();
        var dispatcher = new InProcessContributionDispatcher();
        var session = CreateSession(
            manifest,
            temp.Root,
            dispatcher,
            services,
            grants: FixtureGrants());
        var registration = await session.RegisterAsync(CancellationToken.None);
        var builder = new CapturingModuleConfiguration(services);
        var shim = new GuestModuleShim(manifest, session, registration);

        shim.Configure(builder);

        var share = builder.ShareGames.Should().ContainSingle().Subject;
        share.GameId.Should().Be("eco:fixture-plain-share");
        share.Should().NotBeAssignableTo<IShareGamePayloadContract>(
            "the guest adapter did not declare a payload contract");
        (await share.ListTargetsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task HostProxies_ForwardShareBrowserAndNetplayOperationsAndTypedErrors()
    {
        using var temp = new TempDirectory();
        var manifest = Manifest(HostModuleId, HostModuleEntry);
        var services = CreateServices();
        var dispatcher = new InProcessContributionDispatcher();
        var session = CreateSession(
            manifest,
            temp.Root,
            dispatcher,
            services,
            grants: FixtureGrants());
        var registration = await session.RegisterAsync(CancellationToken.None);
        var builder = new CapturingModuleConfiguration(services);
        var shim = new GuestModuleShim(manifest, session, registration);
        shim.Configure(builder);

        var share = builder.ShareGames.Should().ContainSingle().Subject;
        var targets = await share.ListTargetsAsync();
        var target = targets.Should().ContainSingle().Subject;
        target.Id.Should().Be("fixture-target");
        target.ContentCount.Should().Be(2);

        var capture = await share.CaptureAsync(new ShareCaptureRequest(
            target,
            "Fixture Profile",
            "description",
            "author",
            IncludeUserFiles: false));
        capture.Payload.Kind.Should().Be("fixture.share");
        capture.Attachments.Should().ContainSingle()
            .Which.Path.Should().Be("fixture/config.json");
        capture.Manifest!.Entries.Should().ContainSingle()
            .Which.Id.Should().Be("entry-1");
        capture.Warning.Should().BeNull();

        var profile = Profile();
        var preview = await share.PreviewAsync(new SharePreviewRequest(
            profile,
            "fixture-target",
            Replace: true)
        {
            Include = ["entry-1"],
        });
        preview.CanApply.Should().BeTrue();
        preview.Summary.Should().Be("Fixture preview");
        preview.Files.Should().ContainSingle().Which.Change.Should().Be(ShareFileChanges.Add);
        preview.Stage.Should().NotBeNull();
        preview.Stage!.Name.Should().Be("Fixture Stage");
        preview.Stage!.Options!["mode"].Should().Be("fixture");

        var applyRequest = new ShareApplyRequest(
            profile,
            "fixture-target",
            AllowNetwork: true,
            AllowWrite: true,
            AllowUserData: true,
            Replace: false,
            Force: true,
            LocalTargetName: "Fixture Target",
            Include: ["entry-1"],
            Exclude: ["entry-2"])
        {
            Sources = new ShareSourceConsent(false, ["https://example.invalid/"]),
        };
        var applied = await share.ApplyAsync(applyRequest);
        applied.Succeeded.Should().BeTrue();
        applied.LocalTargetId.Should().Be("fixture-target");
        applied.Detail.Should().Be(
            "Fixture Profile|True|True|True|False|True|fixture-target|"
            + "Fixture Target|False|https://example.invalid/|1|1");
        applied.Applied.Should().Equal("entry-1");

        (await share.FingerprintAsync("fixture-target"))
            .Should().Be("fixture-fp:fixture-target");
        (await share.FingerprintAsync("missing")).Should().BeNull();

        var captureFailure = await FluentActions.Awaiting(() => share.CaptureAsync(
                new ShareCaptureRequest(target, "throw", null, null, false)))
            .Should().ThrowAsync<ShareException>();
        captureFailure.Which.Code.Should().Be(ShareCodes.SourcesNotAllowed);
        captureFailure.Which.Message.Should().Be("fixture capture refused");
        var previewFailure = await FluentActions.Awaiting(() => share.PreviewAsync(
                new SharePreviewRequest(
                    profile with { Name = "throw" },
                    null,
                    false)))
            .Should().ThrowAsync<ShareException>();
        previewFailure.Which.Code.Should().Be(ShareCodes.InvalidProfile);
        var applyFailure = await FluentActions.Awaiting(() => share.ApplyAsync(
                new ShareApplyRequest(
                    profile,
                    "throw",
                    false,
                    false,
                    false,
                    false,
                    false,
                    null)))
            .Should().ThrowAsync<ShareException>();
        applyFailure.Which.Code.Should().Be(ShareCodes.ApplyFailed);
        var fingerprintFailure = await FluentActions.Awaiting(
                () => share.FingerprintAsync("throw"))
            .Should().ThrowAsync<ShareException>();
        fingerprintFailure.Which.Code.Should().Be("share.failed");
        await FluentActions.Awaiting(() => share.CaptureAsync(null!))
            .Should().ThrowAsync<ArgumentNullException>();

        var browserRegistry = services.Require<ServerBrowserRegistry>();
        var browser = browserRegistry.List().Should().ContainSingle().Subject;
        var list = await browser.ListAsync(new ServerBrowserQuery("needle", true, 25));
        list.Next.Should().Be("25");
        var row = list.Servers.Should().ContainSingle().Subject;
        row.Region.Should().Be("needle");
        row.Favorite.Should().BeTrue();
        row.Facts["favorites"].Should().Be("True");

        var join = browser.Should().BeAssignableTo<IServerBrowserJoin>().Subject;
        var resolved = await join.ResolveJoinAsync(new ServerBrowserJoinRequest(
            "eco:fixture-host",
            ServerId: string.Empty,
            Address: "127.0.0.1:25565",
            Confirmed: true,
            AllowDownload: true,
            AcceptPolicy: true));
        resolved.Command.Route.Should().Be("fixture play");
        resolved.Command.Arguments.Should().Equal("127.0.0.1:25565", "--allow-launch");
        resolved.Summary.Should().Be("confirmed=True;download=True;policy=True");

        var unknownFailure = await FluentActions.Awaiting(
                () => join.ResolveJoinAsync(new ServerBrowserJoinRequest(
                    "eco:fixture-host", "unknown")))
            .Should().ThrowAsync<ServerBrowserException>();
        unknownFailure.Which.Code.Should().Be(ServerBrowserErrorCodes.JoinUnknown);
        var refusedFailure = await FluentActions.Awaiting(
                () => join.ResolveJoinAsync(new ServerBrowserJoinRequest(
                    "eco:fixture-host", "server-1", Address: "bad")))
            .Should().ThrowAsync<ServerBrowserException>();
        refusedFailure.Which.Code.Should().Be(ServerBrowserErrorCodes.JoinRefused);
        var browserFailure = await FluentActions.Awaiting(
                () => browser.ListAsync(new ServerBrowserQuery("throw")))
            .Should().ThrowAsync<GuestModuleFailure>();
        browserFailure.Which.Code.Should().Be("servers.failed");
        await FluentActions.Awaiting(() => browser.ListAsync(null!))
            .Should().ThrowAsync<ArgumentNullException>();

        var netplay = services.Require<NetplayGameRegistry>()
            .Find("eco:fixture-host")!;
        var host = await netplay.DiscoverHostAsync(CancellationToken.None);
        host.Should().Be(new NetplayHostEndpoint(25565, "fixture-1"));
        var joined = await netplay.LaunchJoinAsync(
            "demo",
            "127.0.0.1",
            25565,
            new HostTestContext(),
            CancellationToken.None);
        joined.Started.Should().BeTrue();
        joined.Next.Should().Be(
            "demo|127.0.0.1|25565|fixture-host-contributions|True|False");
        var refused = await netplay.LaunchJoinAsync(
            "refuse",
            "127.0.0.1",
            25565,
            new HostTestContext(),
            CancellationToken.None);
        refused.Started.Should().BeFalse();
        refused.Error.Should().Be("fixture netplay refused");
        refused.Next.Should().Be("rl fixture play");
        var netplayFailure = await FluentActions.Awaiting(
                () => netplay.LaunchJoinAsync(
                    "throw",
                    "127.0.0.1",
                    25565,
                    new HostTestContext(),
                    CancellationToken.None))
            .Should().ThrowAsync<GuestModuleFailure>();
        netplayFailure.Which.Code.Should().Be("netplay.failed");
        var badPortFailure = await FluentActions.Awaiting(
                () => netplay.LaunchJoinAsync(
                    "demo",
                    "127.0.0.1",
                    0,
                    new HostTestContext(),
                    CancellationToken.None))
            .Should().ThrowAsync<GuestModuleFailure>();
        badPortFailure.Which.Code.Should().Be("request.invalid");
    }

    [Fact]
    public async Task ProviderAttachments_FollowPluginActivationAndGenerationWithdrawal()
    {
        using var temp = new TempDirectory();
        var manifest = Manifest(HostModuleId, HostModuleEntry);
        var services = CreateServices();
        var dispatcher = new InProcessContributionDispatcher();
        var session = CreateSession(
            manifest,
            temp.Root,
            dispatcher,
            services,
            grants: FixtureGrants());
        var registration = await session.RegisterAsync(CancellationToken.None);
        var builder = new CapturingModuleConfiguration(services);
        var browserRegistry = services.Require<ServerBrowserRegistry>();
        var netplayRegistry = services.Require<NetplayGameRegistry>();
        var browsersBefore = browserRegistry.List().ToArray();
        var netplayBefore = netplayRegistry.Games.ToArray();
        var shim = new GuestModuleShim(manifest, session, registration);

        shim.Configure(builder);

        var browserProxy = browserRegistry.List().Should().ContainSingle().Subject;
        var netplayProxy = netplayRegistry.Games.Should().ContainSingle().Subject;

        var host = new PluginHost(
            new InMemoryStore(),
            new InMemoryEvents(),
            new InMemoryJobs(),
            new InMemorySecretVault());
        var pluginId = new PluginId("fixture.host.plugin");
        host.AddPlugin(pluginId, new NoOpPlugin(), TrustLevel.Trusted);
        foreach (var (plugin, attachment) in builder.Attachments)
            host.Attach(plugin, attachment);
        await host.BuildAsync();

        browserRegistry.Find("eco:fixture-host").Should().BeSameAs(browserProxy);
        netplayRegistry.Find("eco:fixture-host").Should().BeSameAs(netplayProxy);

        await host.DeactivateAsync();
        browserRegistry.Find("eco:fixture-host").Should().BeNull();
        netplayRegistry.Find("eco:fixture-host").Should().BeNull();

        await host.ApplyAsync([pluginId]);
        browserRegistry.Find("eco:fixture-host").Should().BeSameAs(browserProxy);
        netplayRegistry.Find("eco:fixture-host").Should().BeSameAs(netplayProxy);

        var moduleSet = new LauncherModuleSet { GenerationId = "test-generation" };
        LauncherModuleLoader.TrackServerBrowserAdditions(
            moduleSet,
            browserRegistry,
            browsersBefore);
        LauncherModuleLoader.TrackProviderAdditions(moduleSet, netplayRegistry, netplayBefore);
        moduleSet.Dispose();
        browserRegistry.List().Should().BeEmpty();
        netplayRegistry.Games.Should().BeEmpty();

        var shareRegistry = new ShareGameRegistry();
        var tracked = new List<IDisposable>();
        var errors = ModuleContributionApplication.ApplyShareGames(
            shareRegistry,
            builder.ShareGames,
            tracked.Add);
        errors.Should().BeEmpty();
        shareRegistry.Find("eco:fixture-host").Should().BeSameAs(builder.ShareGames[0]);
        tracked.Should().ContainSingle().Subject.Dispose();
        shareRegistry.Find("eco:fixture-host").Should().BeNull();
    }

    [Fact]
    public async Task CustomAttachmentProxy_DispatchesSuspendAndResumeByOrdinal()
    {
        using var temp = new TempDirectory();
        var manifest = Manifest(CustomAttachmentModuleId, CustomAttachmentEntry);
        var services = CreateServices();
        var dispatcher = new InProcessContributionDispatcher();
        var session = CreateSession(
            manifest,
            temp.Root,
            dispatcher,
            services,
            grants: FixtureGrants());
        var registration = await session.RegisterAsync(CancellationToken.None);
        var builder = new CapturingModuleConfiguration(services);
        var shim = new GuestModuleShim(manifest, session, registration);

        shim.Configure(builder);

        var attachment = builder.Attachments.Should().ContainSingle().Subject;
        attachment.Plugin.Should().Be(new PluginId("fixture.custom.plugin"));
        attachment.Attachment.Should().BeOfType<GuestAttachmentProxy>();
        attachment.Attachment.IsSuspended.Should().BeFalse();
        var before = dispatcher.DispatchCount;
        attachment.Attachment.Suspend();
        attachment.Attachment.IsSuspended.Should().BeTrue();
        dispatcher.DispatchCount.Should().Be(before + 1);
        attachment.Attachment.Resume();
        attachment.Attachment.IsSuspended.Should().BeFalse();
        dispatcher.DispatchCount.Should().Be(before + 2);

        attachment.Attachment.Dispose();
        attachment.Attachment.Suspend();
        attachment.Attachment.IsSuspended.Should().BeFalse();
        dispatcher.DispatchCount.Should().Be(before + 2);
    }

    [Fact]
    public async Task NetplayLaunchConsent_IsOneShotFromHostLaunchPathOnly()
    {
        using var temp = new TempDirectory();
        var manifest = Manifest(HostModuleId, HostModuleEntry);
        var handoff = new RecordingHandoff();
        var services = CreateServices(handoff);
        var dispatcher = new InProcessContributionDispatcher();
        var session = CreateSession(
            manifest,
            temp.Root,
            dispatcher,
            services,
            grants: FixtureGrants());
        var registration = await session.RegisterAsync(CancellationToken.None);
        var builder = new CapturingModuleConfiguration(services);
        var shim = new GuestModuleShim(manifest, session, registration);
        shim.Configure(builder);

        var netplay = services.Require<NetplayGameRegistry>()
            .Find("eco:fixture-host")!;
        var allowed = await netplay.LaunchJoinAsync(
            "handoff",
            "127.0.0.1",
            25565,
            new HostTestContext(),
            CancellationToken.None);
        allowed.Started.Should().BeTrue();
        handoff.Requests.Should().ContainSingle().Which.Target
            .Should().Be("steam://run/4000");

        var twice = await netplay.LaunchJoinAsync(
            "handoff-twice",
            "127.0.0.1",
            25565,
            new HostTestContext(),
            CancellationToken.None);
        twice.Started.Should().BeFalse();
        twice.Next.Should().Be("second-refused");
        twice.Error.Should().Contain("without host process consent");
        handoff.Requests.Should().HaveCount(2);

        var bridge = new GuestHostServiceBridge(
            services,
            FixtureGrants(),
            new Dictionary<string, string>(StringComparer.Ordinal) { ["var"] = "/tmp" },
            new HashSet<string>(StringComparer.Ordinal),
            prompt: null,
            promptBridge: false);
        var denied = await bridge.HandleAsync(
            new SandboxHostCallRequest(
                "external.handoff",
                null,
                """{"target":"steam://run/4000","scheme":"steam","name":"fixture"}"""),
            CancellationToken.None,
            consent: null);
        denied.Succeeded.Should().BeFalse();
        denied.Code.Should().Be("host.grant-denied");
        handoff.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task Session_RejectsMalformedGuestContributionResultsAndPreservesCodes()
    {
        using var temp = new TempDirectory();
        var manifest = Manifest(HostModuleId, HostModuleEntry);
        var services = CreateServices();
        var shareDescriptor = new GuestShareGameSummary(
            0,
            "eco:fixture-host",
            "Fixture Host Game",
            new GuestSharePayloadContractSummary(false, "gap"));
        var browserDescriptor = new GuestServerBrowserSummary(0, "eco:fixture-host", true);
        var netplayDescriptor = new GuestNetplayGameSummary(0, "eco:fixture-host");

        var dispatcher = new ScriptedContributionDispatcher((kind, _) => kind switch
        {
            "share-list-targets" => Success("""[{"gameId":"x"}]"""),
            "share-preview" => Success("""
                {
                  "canApply": true,
                  "summary": "ok",
                  "steps": [],
                  "sources": [],
                  "downloadBytes": 0,
                  "conflicts": [],
                  "warnings": [],
                  "files": [],
                  "bogus": 1
                }
                """),
            "share-apply" => Failure("share.apply-failed", "guest apply refused"),
            "share-fingerprint" => Success("42"),
            "server-browser-list" => Success("""
                {"servers":[],"warnings":[]}
                """),
            "server-browser-resolve-join" =>
                Failure("servers.join-unknown", "guest join unknown"),
            "netplay-discover-host" => Success("""{"port":0}"""),
            "netplay-launch-join" => Success("""
                {"started":true,"extra":1}
                """),
            _ => Failure("request.invalid", "unexpected kind"),
        });
        var session = CreateSession(
            manifest,
            temp.Root,
            dispatcher,
            services,
            grants: FixtureGrants());

        var listFailure = await FluentActions.Awaiting(
                () => session.ListShareTargetsAsync(shareDescriptor, CancellationToken.None))
            .Should().ThrowAsync<GuestModuleFailure>();
        listFailure.Which.Code.Should().Be("guest.invalid-result");

        var previewFailure = await FluentActions.Awaiting(() => session.PreviewShareAsync(
                shareDescriptor,
                new SharePreviewRequest(Profile(), null, false),
                CancellationToken.None))
            .Should().ThrowAsync<GuestModuleFailure>();
        previewFailure.Which.Code.Should().Be("guest.invalid-result");

        var applyFailure = await FluentActions.Awaiting(() => session.ApplyShareAsync(
                shareDescriptor,
                new ShareApplyRequest(
                    Profile(),
                    null,
                    false,
                    false,
                    false,
                    false,
                    false,
                    null),
                CancellationToken.None))
            .Should().ThrowAsync<ShareException>();
        applyFailure.Which.Code.Should().Be(ShareCodes.ApplyFailed);

        var fingerprintFailure = await FluentActions.Awaiting(
                () => session.FingerprintShareAsync(
                    shareDescriptor,
                    "target",
                    CancellationToken.None))
            .Should().ThrowAsync<GuestModuleFailure>();
        fingerprintFailure.Which.Code.Should().Be("guest.invalid-result");

        var listedDespiteOtherFailures = await session.ListServerBrowserAsync(
            browserDescriptor,
            new ServerBrowserQuery(),
            CancellationToken.None);
        listedDespiteOtherFailures.Servers.Should().BeEmpty();
        var joinFailure = await FluentActions.Awaiting(
                () => session.ResolveServerBrowserJoinAsync(
                    browserDescriptor,
                    new ServerBrowserJoinRequest("eco:fixture-host", "server-1"),
                    CancellationToken.None))
            .Should().ThrowAsync<ServerBrowserException>();
        joinFailure.Which.Code.Should().Be(ServerBrowserErrorCodes.JoinUnknown);

        var endpointFailure = await FluentActions.Awaiting(
                () => session.DiscoverNetplayHostAsync(netplayDescriptor, CancellationToken.None))
            .Should().ThrowAsync<GuestModuleFailure>();
        endpointFailure.Which.Code.Should().Be("guest.invalid-result");

        var launchFailure = await FluentActions.Awaiting(
                () => session.LaunchNetplayJoinAsync(
                    netplayDescriptor,
                    "demo",
                    "127.0.0.1",
                    25565,
                    CancellationToken.None))
            .Should().ThrowAsync<GuestModuleFailure>();
        launchFailure.Which.Code.Should().Be("guest.invalid-result");

        var browserErrorDispatcher = new ScriptedContributionDispatcher(
            (_, _) => Failure("servers.failed", "browser unavailable"));
        var browserErrorSession = CreateSession(
            manifest,
            temp.Root,
            browserErrorDispatcher,
            services,
            grants: FixtureGrants());
        var browserError = await FluentActions.Awaiting(
                () => browserErrorSession.ListServerBrowserAsync(
                    browserDescriptor,
                    new ServerBrowserQuery(),
                    CancellationToken.None))
            .Should().ThrowAsync<GuestModuleFailure>();
        browserError.Which.Code.Should().Be("servers.failed");

        // A valid empty list still parses through the same strict path.
        var validDispatcher = new ScriptedContributionDispatcher((kind, _) => kind switch
        {
            "server-browser-list" => Success("""{"servers":[],"warnings":[]}"""),
            _ => Failure("request.invalid", "unexpected"),
        });
        var validSession = CreateSession(
            manifest,
            temp.Root,
            validDispatcher,
            services,
            grants: FixtureGrants());
        var listed = await validSession.ListServerBrowserAsync(
            browserDescriptor,
            new ServerBrowserQuery(),
            CancellationToken.None);
        listed.Servers.Should().BeEmpty();
    }

    [Fact]
    public async Task InvalidContributionDescriptors_AreRejectedBySessionAndShim()
    {
        var plugin = new GuestPluginSnapshot(
            "fixture.plugin",
            PluginState.Active,
            TrustLevel.Signed,
            []);
        var invalid = new List<GuestRegistrationSnapshot>
        {
            new("invalid-test", [], [], [], [], [])
            {
                ShareGames =
                [
                    new GuestShareGameSummary(0, "eco:a", "A"),
                    new GuestShareGameSummary(1, "eco:a", "B"),
                ],
            },
            new("invalid-test", [], [], [], [], [])
            {
                ShareGames =
                [
                    .. Enumerable.Range(0, GuestContributionLimits.MaxShareGames + 1)
                        .Select(index => new GuestShareGameSummary(
                            index,
                            $"eco:share-{index}",
                            $"Share {index}")),
                ],
            },
            new("invalid-test", [], [], [], [], [])
            {
                ShareGames = [new GuestShareGameSummary(0, " ", "Missing id")],
            },
            new("invalid-test", [], [], [], [], [])
            {
                ServerBrowsers =
                [
                    new GuestServerBrowserSummary(0, "eco:a", true),
                    new GuestServerBrowserSummary(1, "eco:a", false),
                ],
            },
            new("invalid-test", [], [], [], [], [])
            {
                ServerBrowsers =
                [
                    .. Enumerable.Range(0, GuestContributionLimits.MaxServerBrowsers + 1)
                        .Select(index => new GuestServerBrowserSummary(
                            index,
                            $"eco:browser-{index}",
                            true)),
                ],
            },
            new("invalid-test", [], [], [], [], [])
            {
                NetplayGames =
                [
                    new GuestNetplayGameSummary(0, "eco:same"),
                    new GuestNetplayGameSummary(1, "ECO:SAME"),
                ],
            },
            new("invalid-test", [], [], [plugin], [], [])
            {
                Attachments =
                [
                    new GuestAttachmentSummary(0, "fixture.missing", GuestAttachmentKinds.Custom),
                ],
            },
            new("invalid-test", [], [], [plugin], [], [])
            {
                Attachments =
                [
                    new GuestAttachmentSummary(
                        0,
                        "fixture.plugin",
                        GuestAttachmentKinds.ServerBrowser,
                        "eco:missing"),
                ],
            },
            new("invalid-test", [], [], [plugin], [], [])
            {
                Attachments =
                [
                    new GuestAttachmentSummary(
                        0,
                        "fixture.plugin",
                        GuestAttachmentKinds.Custom,
                        "eco:unexpected"),
                ],
            },
            new("invalid-test", [], [], [plugin], [], [])
            {
                Attachments =
                [
                    .. Enumerable.Range(0, GuestContributionLimits.MaxAttachments + 1)
                        .Select(index => new GuestAttachmentSummary(
                            index,
                            "fixture.plugin",
                            GuestAttachmentKinds.Custom)),
                ],
            },
        };

        foreach (var snapshot in invalid)
        {
            var manifest = Manifest("invalid-test", HostModuleEntry);
            using var temp = new TempDirectory();
            var services = CreateServices();
            var session = CreateSession(
                manifest,
                temp.Root,
                new RegistrationDispatcher(snapshot),
                services,
                grants: FixtureGrants());
            var registrationFailure = await FluentActions.Awaiting(
                    () => session.RegisterAsync(CancellationToken.None))
                .Should().ThrowAsync<GuestModuleFailure>();
            registrationFailure.Which.Code.Should().Be("registration.invalid");

            var shim = new GuestModuleShim(
                manifest,
                session,
                new GuestRegistrationResult(snapshot, new Dictionary<string, GameStatus>()));
            var builder = new CapturingModuleConfiguration(services);
            FluentActions.Invoking(() => shim.Configure(builder))
                .Should().Throw<InvalidOperationException>();
        }
    }

    [Fact]
    public async Task ShareStaging_CarriesLargeAttachmentsAndDocumentsOverTheEnvelope()
    {
        using var temp = new TempDirectory();
        var manifest = Manifest(ShareStagingModuleId, ShareStagingEntry);
        var services = CreateServices();
        var dispatcher = new InProcessContributionDispatcher();
        var session = CreateSession(
            manifest,
            temp.Root,
            dispatcher,
            services,
            grants: ShareStagingGrants());
        var registration = await session.RegisterAsync(CancellationToken.None);
        var builder = new CapturingModuleConfiguration(services);
        var shim = new GuestModuleShim(manifest, session, registration);
        shim.Configure(builder);
        var share = builder.ShareGames.Should().ContainSingle().Subject;

        var target = (await share.ListTargetsAsync()).Should().ContainSingle().Subject;
        var ordinary = await share.CaptureAsync(new ShareCaptureRequest(
            target,
            "ordinary",
            null,
            null,
            IncludeUserFiles: false));
        var ordinaryAttachment = ordinary.Attachments.Should().ContainSingle().Subject;
        Encoding.UTF8.GetString(Convert.FromBase64String(ordinaryAttachment.Data!))
            .Should().Be("fixture-small-attachment");

        var large = await share.CaptureAsync(new ShareCaptureRequest(
            target,
            "large",
            null,
            null,
            IncludeUserFiles: false));
        var largeAttachment = large.Attachments.Should().ContainSingle().Subject;
        largeAttachment.Path.Should().Be("fixture/large.dat");
        largeAttachment.Size.Should().Be(160 * 1024);
        var largeBytes = Convert.FromBase64String(largeAttachment.Data!);
        largeBytes.LongLength.Should().Be(160 * 1024);
        Convert.ToHexStringLower(SHA256.HashData(largeBytes))
            .Should().Be(largeAttachment.Sha256);

        var attachmentBytes = new byte[100_000];
        for (var index = 0; index < attachmentBytes.Length; index++)
            attachmentBytes[index] = (byte)((index * 7) % 253);
        var attachmentSha = Convert.ToHexStringLower(SHA256.HashData(attachmentBytes));
        var largeDocumentProfile = StagingProfile(
            "large-document",
            "steam://",
            [
                new ShareAttachment(
                    "profile/config.json",
                    attachmentSha,
                    attachmentBytes.LongLength,
                    Convert.ToBase64String(attachmentBytes)),
            ],
            payloadJson: new string('x', 30_000),
            manifestEntries: 90);
        var preview = await share.PreviewAsync(new SharePreviewRequest(
            largeDocumentProfile,
            null,
            Replace: false));
        preview.Summary.Should().Contain(
            $"attachments=profile/config.json:{attachmentBytes.LongLength}:{attachmentSha[..12]}");
        preview.Summary.Should().Contain("payload=30000");

        var applyProfile = largeDocumentProfile with { Name = "large-apply" };
        var applied = await share.ApplyAsync(new ShareApplyRequest(
            applyProfile,
            "fixture-target",
            AllowNetwork: true,
            AllowWrite: true,
            AllowUserData: false,
            Replace: false,
            Force: false,
            LocalTargetName: null)
        {
            Sources = new ShareSourceConsent(false, ["steam://"]),
        });
        applied.Succeeded.Should().BeTrue(applied.Detail);
        applied.Detail.Should().Contain(
            $"attachments=profile/config.json:{attachmentBytes.LongLength}:{attachmentSha[..12]}");
        applied.Detail.Should().Contain("payload=30000");

        var tamperedSha = new string('0', 64);
        var tamperedProfile = StagingProfile(
            "tampered",
            "steam://",
            [
                new ShareAttachment(
                    "profile/config.json",
                    tamperedSha,
                    attachmentBytes.LongLength,
                    Convert.ToBase64String(attachmentBytes)),
            ]);
        var tampered = await FluentActions.Awaiting(() => share.PreviewAsync(
                new SharePreviewRequest(tamperedProfile, null, Replace: false)))
            .Should().ThrowAsync<GuestModuleFailure>();
        tampered.Which.Code.Should().Be("request.invalid");
    }

    [Fact]
    public async Task ShareApplyConsent_AllowsDeclaredStoreAppHandoffOnlyOnApprovedApply()
    {
        using var temp = new TempDirectory();
        var manifest = Manifest(ShareStagingModuleId, ShareStagingEntry);
        var handoff = new RecordingHandoff();
        var services = CreateServices(handoff);
        var dispatcher = new InProcessContributionDispatcher();
        var session = CreateSession(
            manifest,
            temp.Root,
            dispatcher,
            services,
            grants: ShareStagingGrants());
        var registration = await session.RegisterAsync(CancellationToken.None);
        var builder = new CapturingModuleConfiguration(services);
        var shim = new GuestModuleShim(manifest, session, registration);
        shim.Configure(builder);
        var share = builder.ShareGames.Should().ContainSingle().Subject;

        var profile = StagingProfile(
            "handoff",
            "steam://",
            [],
            includeSources: true);
        var apply = new ShareApplyRequest(
            profile,
            "fixture-target",
            AllowNetwork: true,
            AllowWrite: true,
            AllowUserData: false,
            Replace: false,
            Force: false,
            LocalTargetName: null)
        {
            Sources = new ShareSourceConsent(false, ["steam://"]),
        };
        var applied = await share.ApplyAsync(apply);
        applied.Succeeded.Should().BeTrue(applied.Detail);
        applied.Detail.Should().Be("handoff-ok");
        var handoffRequest = handoff.Requests.Should().ContainSingle().Subject;
        handoffRequest.Target.Should().Be("fixture-store");
        handoffRequest.Name.Should().Be("fixture-store");
        handoffRequest.Arguments.Should().Equal("--workshop", "42");

        var unconsented = await share.ApplyAsync(new ShareApplyRequest(
            profile,
            "fixture-target",
            AllowNetwork: true,
            AllowWrite: true,
            AllowUserData: false,
            Replace: false,
            Force: false,
            LocalTargetName: null)
        {
            Sources = ShareSourceConsent.None,
        });
        unconsented.Succeeded.Should().BeFalse();
        unconsented.Detail.Should().Contain("host.grant-denied");
        handoff.Requests.Should().HaveCount(1);

        var preview = await share.PreviewAsync(new SharePreviewRequest(
            StagingProfile("handoff-preview", "steam://", [], includeSources: true),
            null,
            Replace: false));
        preview.Summary.Should().Contain("attachments=none");
        preview.Summary.Should().Contain("handoff-denied");
        handoff.Requests.Should().HaveCount(1);

        var undeclaredServices = CreateServices(handoff);
        var undeclaredTemp = new TempDirectory();
        try
        {
            var undeclaredSession = CreateSession(
                manifest,
                undeclaredTemp.Root,
                new InProcessContributionDispatcher(),
                undeclaredServices,
                grants: FixtureGrants());
            var undeclaredRegistration = await undeclaredSession.RegisterAsync(CancellationToken.None);
            var undeclaredBuilder = new CapturingModuleConfiguration(undeclaredServices);
            new GuestModuleShim(manifest, undeclaredSession, undeclaredRegistration)
                .Configure(undeclaredBuilder);
            var undeclaredShare = undeclaredBuilder.ShareGames.Should().ContainSingle().Subject;
            var refused = await undeclaredShare.ApplyAsync(apply);
            refused.Succeeded.Should().BeFalse();
            refused.Detail.Should().Contain("host.grant-denied");
            handoff.Requests.Should().HaveCount(1);
        }
        finally
        {
            undeclaredTemp.Dispose();
        }

        var derived = GuestDispatchConsent.ForShareApply(apply, ShareStagingGrants());
        derived.Should().NotBeNull();
        derived!.IsShareApplyScoped.Should().BeTrue();
        derived.TryConsumeLaunch().Should().BeFalse();
        derived.TryConsumeProcessSession().Should().BeFalse();
        derived.ValidateScopedExternalHandoff(
                """{"target":"steam://run/4000","scheme":"steam","name":"fixture-uri"}""")
            .Should().BeNull();
        derived.ValidateScopedExternalHandoff(
                """{"target":"other://run/4000","scheme":"other","name":"fixture-uri"}""")
            .Should().NotBeNull();
        derived.ValidateScopedExternalHandoff(
                """{"target":"fixture-store","arguments":["--workshop","42"],"name":"fixture-store"}""")
            .Should().BeNull();
        derived.ValidateScopedExternalHandoff(
                """{"target":"undeclared-store","name":"undeclared-store"}""")
            .Should().NotBeNull();
        derived.TryConsumeExternalHandoff().Should().BeTrue();
        derived.TryConsumeExternalHandoff().Should().BeFalse();
    }

    private static ModuleSandboxGrants ShareStagingGrants() =>
        new(
            [],
            [],
            [],
            [],
            [],
            [
                new SandboxLaunchableGrant("fixture-uri", ExternalHandoffTargets.ExternalUri, ["steam"]),
                new SandboxLaunchableGrant("fixture-store", ExternalHandoffTargets.StoreApp),
            ],
            [],
            []);

    private static ShareProfileDocument StagingProfile(
        string name,
        string sourcePrefix,
        IReadOnlyList<ShareAttachment> attachments,
        bool includeSources = true,
        string payloadJson = "{}",
        int manifestEntries = 1)
    {
        var entries = Enumerable.Range(0, manifestEntries)
            .Select(index => new ShareContentEntry(
                $"entry-{index}",
                new string('n', 200) + index,
                ShareContentKinds.Mod))
            .ToArray();
        return new ShareProfileDocument(
            2,
            "staging-profile",
            name,
            "staging description",
            "staging author",
            "eco:fixture-share-staging",
            "Fixture Share Staging",
            1,
            "staging-revision",
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            new ShareGamePayload("fixture.share-staging", payloadJson),
            attachments,
            includeSources
                ? [new ShareSource("steam", sourcePrefix, "Fixture store source")]
                : [],
            attachments.Sum(attachment => attachment.Size))
        {
            Manifest = new ShareContentManifest(entries),
        };
    }

    private static ModuleManifest Manifest(string id, string entry) => new()
    {
        Id = id,
        Assembly = FixtureAssembly,
        Entry = entry,
        Version = "1.0.0",
        SchemaVersion = ModuleManifest.CurrentSchemaVersion,
    };

    private static ModuleServices CreateServices(IExternalHandoff? handoff = null)
    {
        var services = new ModuleServices();
        services.Provide(new DynamicCommandSourceRegistry());
        services.Provide(new ServerBrowserRegistry());
        if (handoff is not null)
            services.Provide<IExternalHandoff>(handoff);
        return services;
    }

    private static ModuleSandboxGrants FixtureGrants() =>
        new(
            [],
            [],
            [new SandboxRootGrant("var", "runtime", "read")],
            [],
            [],
            [new SandboxLaunchableGrant("fixture", ExternalHandoffTargets.ExternalUri, ["steam"])],
            [],
            []);

    private static GuestBootstrapConfig Bootstrap(string root, string moduleId, string entry)
    {
        var state = Path.Combine(root, "state");
        var cache = Path.Combine(root, "cache");
        Directory.CreateDirectory(state);
        Directory.CreateDirectory(cache);
        return new GuestBootstrapConfig
        {
            ModuleId = moduleId,
            ModulePath = AppContext.BaseDirectory,
            Assembly = FixtureAssembly,
            Entry = entry,
            StateRoot = state,
            CacheRoot = cache,
            ModuleOptions = new GuestModuleOptionsSnapshot
            {
                MachineReadable = true,
                PromptBridge = false,
                IsDaemon = false,
                Configuration = new Dictionary<string, string>(StringComparer.Ordinal),
                DeclaredSettings = [],
            },
            Platform = new GuestPlatformSnapshot
            {
                IsWindows = false,
                IsLinux = true,
                SpecialFolders = new Dictionary<string, string>(StringComparer.Ordinal),
                EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal),
                UserName = "fixture",
            },
            Paths = new GuestPathsSnapshot
            {
                Home = "/tmp",
                DataHome = "/tmp/data",
                ConfigHome = "/tmp/config",
                CacheHome = "/tmp/cache",
            },
            HostInfo = new GuestHostInfoSnapshot
            {
                Executable = "rl",
                BaseDirectory = AppContext.BaseDirectory,
                ProductData = "/tmp/data",
                ActiveRoot = null,
                DaemonSocket = "/tmp/rook.sock",
                IsDaemon = false,
            },
        };
    }

    private static GuestModuleSession CreateSession(
        ModuleManifest manifest,
        string root,
        ISandboxModuleDispatcher dispatcher,
        ModuleServices services,
        ModuleSandboxGrants grants)
    {
        var bootstrap = Bootstrap(root, manifest.Id, manifest.Entry);
        var resolvedRoots = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["var"] = "/tmp",
        };
        var launch = new SandboxGuestModule(
            manifest.Id,
            AppContext.BaseDirectory,
            manifest.Assembly,
            manifest.Entry,
            grants,
            resolvedRoots,
            new Dictionary<string, string>(StringComparer.Ordinal),
            ImmutableArray<string>.Empty);
        var bridge = new GuestHostServiceBridge(
            services,
            grants,
            resolvedRoots,
            new HashSet<string>(StringComparer.Ordinal),
            prompt: null,
            promptBridge: false);
        return new GuestModuleSession(manifest, bootstrap, launch, dispatcher, "Signed", bridge);
    }

    private static ShareProfileDocument Profile() =>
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
            0);

    private static string Success(string valueJson) =>
        GuestHostReplyCodec.Serialize(new GuestHostCallReply(
            true,
            JsonDocument.Parse(valueJson).RootElement.Clone()));

    private static string Failure(string code, string message) =>
        GuestHostReplyCodec.Serialize(new GuestHostCallReply(false, null, code, message));

    private sealed class RecordingHandoff : IExternalHandoff
    {
        public List<ExternalHandoffRequest> Requests { get; } = [];

        public Task<ExternalHandoffResult> HandoffAsync(
            ExternalHandoffRequest request,
            CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(new ExternalHandoffResult(true, null, null, 91));
        }
    }

    private sealed class HostTestContext : IExecutionContext
    {
        public PluginId Caller { get; } = new("host.plugin");

        public Microsoft.Extensions.Logging.ILogger Log { get; } =
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public IJobs Jobs => throw new InvalidOperationException("Host jobs must not cross the seam.");

        public IPrompt Prompt => throw new InvalidOperationException("Host prompt must not cross the seam.");

        public IServiceProvider Services => throw new InvalidOperationException("Host services must not cross the seam.");
    }

    private sealed class NoOpPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) => ArgumentNullException.ThrowIfNull(builder);

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory() =>
            Root = Directory.CreateTempSubdirectory("rook-contribution-host-").FullName;

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed class CapturingModuleConfiguration(ModuleServices services)
        : IModuleConfiguration
    {
        public ModuleServices Services { get; } = services;

        public List<IShareGame> ShareGames { get; } = [];

        public List<(PluginId Plugin, IPluginAttachment Attachment)> Attachments { get; } = [];

        public List<IGameStatus> Games { get; } = [];

        public List<IContentSortProvider> ContentSortProviders { get; } = [];

        public List<IDoctorProbe> DoctorProbes { get; } = [];

        public void AddGame(IGameStatus game) => Games.Add(game);

        public void AddAccountProvider(IAccountProvider provider)
        {
        }

        public void AddShareGame(IShareGame game) => ShareGames.Add(game);

        public void AddContentSortProvider(IContentSortProvider provider) =>
            ContentSortProviders.Add(provider);

        public void AddPlugin(PluginId id, IPlugin plugin)
        {
        }

        public void AddDoctorProbe(IDoctorProbe probe) => DoctorProbes.Add(probe);

        public void Attach(PluginId plugin, IPluginAttachment attachment) =>
            Attachments.Add((plugin, attachment));

        public void AddDaemonHandler(
            string kind,
            Func<DaemonRequest, CancellationToken, Task<SubmitResolution>> handler)
        {
        }
    }

    /// <summary>Runs the real guest runtime in-process for every fresh worker dispatch.</summary>
    private sealed class InProcessContributionDispatcher : ISandboxModuleDispatcher
    {
        private int _dispatchCount;

        public int DispatchCount => Volatile.Read(ref _dispatchCount);

        public async Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(request);
            Interlocked.Increment(ref _dispatchCount);
            if (request.Guest is null)
                return SandboxModuleDispatchResult.Refused("guest.missing", "no guest launch");
            if (request.HostCallHandler is null)
                return SandboxModuleDispatchResult.Refused("host.calls-missing", "no host calls");

            var transport = new Transport(request.HostCallHandler, ct);
            var bootstrapEnvelope = await transport.CallAsync("guest.bootstrap", null, "{}", ct);
            var bootstrapReply = GuestHostReplyCodec.Parse(bootstrapEnvelope);
            if (!bootstrapReply.Ok || bootstrapReply.Value is not { } bootstrapValue)
            {
                return SandboxModuleDispatchResult.Refused(
                    bootstrapReply.ErrorCode ?? "bootstrap.failed",
                    bootstrapReply.ErrorMessage ?? "bootstrap failed");
            }

            await using var runtime = await GuestModuleRuntime.StartAsync(
                bootstrapValue.GetRawText(),
                transport,
                ct);
            var invokeEnvelope = await transport.CallAsync("guest.invoke", null, "{}", ct);
            var invokeReply = GuestHostReplyCodec.Parse(invokeEnvelope);
            if (!invokeReply.Ok || invokeReply.Value is not { } spec)
            {
                return SandboxModuleDispatchResult.Refused(
                    invokeReply.ErrorCode ?? "invoke.failed",
                    invokeReply.ErrorMessage ?? "invoke failed");
            }

            var kind = spec.GetProperty("kind").GetString();
            switch (kind)
            {
                case "register":
                {
                    var snapshotJson = runtime.GetRegistrationSnapshotJson();
                    using var snapshotDocument = JsonDocument.Parse(snapshotJson);
                    var snapshot = snapshotDocument.RootElement.Clone();
                    var statuses = new List<JsonElement>();
                    foreach (var game in runtime.GetRegistrationSnapshot().Games)
                    {
                        var status = await runtime.InspectGameAsync(game.Id, ct);
                        statuses.Add(JsonSerializer.SerializeToElement(
                            status,
                            GuestModuleSession.JsonOptions));
                    }

                    var value = JsonSerializer.SerializeToElement(
                        new Dictionary<string, object?>
                        {
                            ["registration"] = snapshot,
                            ["statuses"] = statuses,
                        },
                        GuestModuleSession.JsonOptions);
                    return SandboxModuleDispatchResult.Completed(
                        GuestHostReplyCodec.Serialize(new GuestHostCallReply(true, value)));
                }
                case "share-list-targets":
                case "share-capture":
                case "share-preview":
                case "share-apply":
                case "share-fingerprint":
                case "server-browser-list":
                case "server-browser-resolve-join":
                case "netplay-discover-host":
                case "netplay-launch-join":
                case "attachment-suspend":
                case "attachment-resume":
                {
                    var requestJson = spec.GetProperty("request").GetRawText();
                    var result = kind switch
                    {
                        "share-list-targets" => await runtime
                            .InvokeShareListTargetsJsonAsync(requestJson, ct),
                        "share-capture" => await runtime
                            .InvokeShareCaptureJsonAsync(requestJson, ct),
                        "share-preview" => await runtime
                            .InvokeSharePreviewJsonAsync(requestJson, ct),
                        "share-apply" => await runtime
                            .InvokeShareApplyJsonAsync(requestJson, ct),
                        "share-fingerprint" => await runtime
                            .InvokeShareFingerprintJsonAsync(requestJson, ct),
                        "server-browser-list" => await runtime
                            .InvokeServerBrowserListJsonAsync(requestJson, ct),
                        "server-browser-resolve-join" => await runtime
                            .InvokeServerBrowserResolveJoinJsonAsync(requestJson, ct),
                        "netplay-discover-host" => await runtime
                            .InvokeNetplayDiscoverHostJsonAsync(requestJson, ct),
                        "netplay-launch-join" => await runtime
                            .InvokeNetplayLaunchJoinJsonAsync(requestJson, ct),
                        "attachment-suspend" => await runtime
                            .InvokeAttachmentSuspendJsonAsync(requestJson, ct),
                        _ => await runtime.InvokeAttachmentResumeJsonAsync(requestJson, ct),
                    };
                    return SandboxModuleDispatchResult.Completed(result);
                }
                default:
                    return SandboxModuleDispatchResult.Refused(
                        "request.invalid",
                        $"unknown guest invocation kind '{kind}'");
            }
        }

        private sealed class Transport(
            SandboxHostCallHandler handler,
            CancellationToken operationToken) : IGuestHostTransport
        {
            public async ValueTask<string> CallAsync(
                string operation,
                string? resourceId,
                string arguments,
                CancellationToken ct = default)
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                    operationToken,
                    ct);
                var outcome = await handler(
                    new SandboxHostCallRequest(operation, resourceId, arguments),
                    linked.Token);
                if (outcome.Succeeded)
                    return outcome.Value ?? "{\"ok\":true}";
                return GuestHostReplyCodec.Serialize(new GuestHostCallReply(
                    false,
                    null,
                    string.IsNullOrWhiteSpace(outcome.Code)
                        ? "host.call-failed"
                        : outcome.Code,
                    outcome.Message));
            }
        }
    }

    private sealed class ScriptedContributionDispatcher(
        Func<string, JsonElement, string> responder) : ISandboxModuleDispatcher
    {
        public async Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(request);
            ct.ThrowIfCancellationRequested();
            if (request.HostCallHandler is null)
            {
                return SandboxModuleDispatchResult.Refused(
                    "fake.calls-missing",
                    "No host call handler was supplied.");
            }

            var outcome = await request.HostCallHandler(
                    new SandboxHostCallRequest("guest.invoke", null, "{}"),
                    ct)
                .ConfigureAwait(false);
            if (!outcome.Succeeded || outcome.Value is null)
            {
                return SandboxModuleDispatchResult.Refused(
                    outcome.Code ?? "fake.failed",
                    outcome.Message ?? "The scripted guest failed.");
            }

            var envelope = GuestHostReplyCodec.Parse(outcome.Value);
            if (!envelope.Ok
                || envelope.Value is not { } spec
                || !spec.TryGetProperty("kind", out var kindElement)
                || kindElement.ValueKind != JsonValueKind.String
                || !spec.TryGetProperty("request", out var requestElement))
            {
                return SandboxModuleDispatchResult.Refused(
                    "fake.invalid",
                    "Expected a contribution invocation spec.");
            }

            return SandboxModuleDispatchResult.Completed(
                responder(kindElement.GetString()!, requestElement.Clone()));
        }
    }

    private sealed class RegistrationDispatcher(GuestRegistrationSnapshot snapshot)
        : ISandboxModuleDispatcher
    {
        public Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(request);
            ct.ThrowIfCancellationRequested();
            var value = JsonSerializer.SerializeToElement(
                new { registration = snapshot, statuses = Array.Empty<object>() },
                GuestModuleSession.JsonOptions);
            return Task.FromResult(SandboxModuleDispatchResult.Completed(
                GuestHostReplyCodec.Serialize(new GuestHostCallReply(true, value))));
        }
    }
}
