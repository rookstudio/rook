using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Doctor;
using Re.Application.Operations;
using Re.Contracts.Commands;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform;
using Re.Platform.Local;
using Re.Platform.Local.Sandbox;
using Re.Product;
using Re.Product.Sharing;
using Re.Sandbox.Guest;

namespace Re.Cli.Tests;

public sealed class GuestContributionProxyTests
{
    private static readonly ModuleManifest Manifest = new()
    {
        Id = "contribution-module",
        Assembly = "Contribution.dll",
        Entry = "Contribution.Entry",
        Version = "1.0.0",
        SchemaVersion = ModuleManifest.CurrentSchemaVersion,
    };

    [Fact]
    public async Task StatusProvider_RegistersProxyWrapsGamesAndDispatchesFreshWorkers()
    {
        var summary = new GuestGameSummary("eco:dynamic", "Dynamic Game")
        {
            Capabilities =
            [
                GuestCapabilityNames.Update,
                GuestCapabilityNames.Diagnostics,
                GuestCapabilityNames.ExternalStore,
            ],
            RequiresCurrentVersion = true,
            ExternalStores = ["steam"],
        };
        var plain = new GuestGameSummary("eco:dynamic-plain", "Dynamic Plain");
        var providerResult = new GuestStatusProviderListResult(
            0,
            [
                new GuestStatusProviderGame(
                    summary,
                    new GameStatus("eco:dynamic", "Dynamic Game", true, "dynamic-ready", [])),
                new GuestStatusProviderGame(
                    plain,
                    new GameStatus("eco:dynamic-plain", "Dynamic Plain", true, "plain-ready", [])),
            ]);
        var dispatcher = new ContributionGuestDispatcher((kind, request) => kind switch
        {
            "status-provider-list" => Success(providerResult),
            "game-capability" => request.GetProperty("method").GetString() switch
            {
                "check" => Success(new GameUpdateCheck(
                    "eco:dynamic",
                    "default",
                    "1.0",
                    "2.0",
                    true,
                    false,
                    "Update available")),
                "listSources" => Success(
                    new DiagnosticSource[]
                    {
                        new("log", DiagnosticSourceKinds.GameLog, "/tmp/dynamic.log"),
                    }),
                _ => Failure("game.capability-method", "unexpected capability method"),
            },
            _ => Failure("request.invalid", $"unexpected kind '{kind}'"),
        });
        var session = CreateSession(dispatcher);
        var registry = new CapturingGameStatusRegistry();
        var builder = new CapturingModuleConfiguration();
        builder.Services.Provide<IGameStatusRegistry>(registry);
        var snapshot = new GuestRegistrationSnapshot(
            Manifest.Id,
            [],
            [],
            [],
            [],
            [])
        {
            StatusProviders = [new GuestStatusProviderSummary(0, "ContributionStatusProvider")],
        };
        var shim = new GuestModuleShim(
            Manifest,
            session,
            new GuestRegistrationResult(snapshot, new Dictionary<string, GameStatus>()));
        shim.Configure(builder);

        var provider = registry.Providers.Should().ContainSingle().Subject;
        provider.Should().BeOfType<GuestGameStatusProviderProxy>();
        ((GuestGameStatusProviderProxy)provider).ProviderIndex.Should().Be(0);

        var listed = await registry.ListAsync();
        listed.Select(game => game.Id).Should().Equal("eco:dynamic", "eco:dynamic-plain");
        var dynamicGame = listed[0];
        dynamicGame.Should().BeAssignableTo<IGameUpdate>();
        dynamicGame.Should().BeAssignableTo<IDiagnostics>();
        dynamicGame.Should().BeAssignableTo<IExternalStoreGame>();
        var update = (IGameUpdate)dynamicGame;
        var diagnostics = (IDiagnostics)dynamicGame;
        var externalStore = (IExternalStoreGame)dynamicGame;
        update.RequiresCurrentVersion.Should().BeTrue();
        externalStore.ExternalStores.Should().Equal("steam");
        listed[1].Should().NotBeAssignableTo<IGameUpdate>();
        listed[1].Should().NotBeAssignableTo<IDiagnostics>();
        var warmStatus = await dynamicGame.InspectAsync();
        warmStatus.Id.Should().Be("eco:dynamic");
        warmStatus.Summary.Should().Be("dynamic-ready");
        dispatcher.DispatchCount.Should().Be(1);

        var check = await update.CheckAsync("default");
        check.AvailableVersion.Should().Be("2.0");
        dispatcher.DispatchCount.Should().Be(2);
        var capabilityInvocation = dispatcher.Invocations[1];
        capabilityInvocation.Kind.Should().Be("game-capability");
        capabilityInvocation.Request.GetProperty("gameId").GetString().Should().Be("eco:dynamic");
        capabilityInvocation.Request.GetProperty("providerIndex").GetInt32().Should().Be(0);
        capabilityInvocation.Request.GetProperty("capability").GetString().Should().Be("update");
        capabilityInvocation.Request.GetProperty("method").GetString().Should().Be("check");

        var sources = await diagnostics.ListSourcesAsync("default");
        sources.Should().ContainSingle(source => source.Id == "log");
        dispatcher.InvocationRequests[2].GetProperty("providerIndex").GetInt32().Should().Be(0);

        var firstRead = await provider.ListAsync();
        firstRead.Should().HaveCount(2);
        dispatcher.DispatchCount.Should().Be(4);
        var secondRead = await provider.ListAsync();
        secondRead.Should().HaveCount(2);
        dispatcher.DispatchCount.Should().Be(5);
        ReferenceEquals(firstRead[0], secondRead[0]).Should().BeFalse();
        dispatcher.Invocations[3].Kind.Should().Be("status-provider-list");
        dispatcher.Invocations[3].Request.GetProperty("providerIndex").GetInt32().Should().Be(0);
        dispatcher.Operations.Should().OnlyContain(
            operation => operation == SandboxGuestOperations.Status);
    }

    [Fact]
    public async Task DoctorProbeProxy_ForwardsMetadataFindingsAndFailures()
    {
        var fail = false;
        var findings = new DoctorFinding[]
        {
            new(
                "fixture.ok",
                DoctorSeverity.Information,
                "fixture.remediation",
                DoctorRepairDisposition.ManagedState)
            {
                Message = "Fixture healthy",
                Details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["module"] = "fixture",
                },
            },
            new("fixture.warning", DoctorSeverity.Warning)
            {
                Message = "Fixture warning",
            },
        };
        var dispatcher = new ContributionGuestDispatcher((kind, _) =>
        {
            if (kind != "doctor")
                return Failure("request.invalid", $"unexpected kind '{kind}'");
            return fail
                ? Failure("doctor.failed", "fixture probe boom")
                : Success(findings);
        });
        var session = CreateSession(dispatcher);
        var builder = new CapturingModuleConfiguration();
        var snapshot = new GuestRegistrationSnapshot(
            Manifest.Id,
            [],
            [],
            [],
            [],
            [])
        {
            DoctorProbes =
            [
                new GuestDoctorProbeSummary(0, "fixture.doctor", DoctorArea.Ecosystem),
            ],
        };
        var shim = new GuestModuleShim(
            Manifest,
            session,
            new GuestRegistrationResult(snapshot, new Dictionary<string, GameStatus>()));
        shim.Configure(builder);

        var probe = builder.DoctorProbes.Should().ContainSingle().Subject;
        probe.Should().BeOfType<GuestDoctorProbeProxy>();
        probe.Id.Should().Be("fixture.doctor");
        probe.Area.Should().Be(DoctorArea.Ecosystem);

        var first = await probe.InspectAsync();
        first.Should().HaveCount(2);
        first[0].Code.Should().Be("fixture.ok");
        first[0].Severity.Should().Be(DoctorSeverity.Information);
        first[0].Remediation.Should().Be("fixture.remediation");
        first[0].RepairDisposition.Should().Be(DoctorRepairDisposition.ManagedState);
        first[0].Message.Should().Be("Fixture healthy");
        first[0].Details!["module"].Should().Be("fixture");
        first[1].Code.Should().Be("fixture.warning");
        dispatcher.DispatchCount.Should().Be(1);
        dispatcher.Invocations[0].Kind.Should().Be("doctor");
        dispatcher.Invocations[0].Request.GetProperty("probeIndex").GetInt32().Should().Be(0);

        var second = await probe.InspectAsync();
        second.Should().HaveCount(2);
        dispatcher.DispatchCount.Should().Be(2);

        fail = true;
        var failure = await FluentActions.Awaiting(() => probe.InspectAsync())
            .Should().ThrowAsync<GuestModuleFailure>();
        failure.Which.Should().BeAssignableTo<InvalidOperationException>();
        failure.Which.Code.Should().Be("doctor.failed");
        failure.Which.Message.Should().Be("fixture probe boom");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await FluentActions.Awaiting(() => probe.InspectAsync(cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ProviderAndDoctorMalformedOrOversizedResponses_FailClosed()
    {
        var manyGames = Enumerable.Range(0, GuestContributionLimits.MaxStatusProviderGames + 1)
            .Select(index => new GuestStatusProviderGame(
                new GuestGameSummary($"eco:dynamic-{index}", $"Dynamic {index}"),
                new GameStatus($"eco:dynamic-{index}", $"Dynamic {index}", true, "ready", [])))
            .ToArray();
        var dispatcher = new ContributionGuestDispatcher((kind, _) => kind switch
        {
            "status-provider-list" => Success(new GuestStatusProviderListResult(0, manyGames)),
            "doctor" => Success(Enumerable.Range(0, GuestContributionLimits.MaxDoctorFindings + 1)
                .Select(index => new DoctorFinding(
                    $"fixture.finding-{index}",
                    DoctorSeverity.Information))
                .ToArray()),
            _ => Failure("request.invalid", $"unexpected kind '{kind}'"),
        });
        var session = CreateSession(dispatcher);
        var provider = new GuestGameStatusProviderProxy(session, 0);
        var providerFailure = await FluentActions.Awaiting(() => provider.ListAsync())
            .Should().ThrowAsync<GuestModuleFailure>();
        providerFailure.Which.Should().BeAssignableTo<InvalidOperationException>();
        providerFailure.Which.Code.Should().Be("guest.invalid-result");
        providerFailure.Which.Message.Should().Contain("more than 16 games");

        var probe = new GuestDoctorProbeProxy(
            session,
            new GuestDoctorProbeSummary(0, "fixture.doctor", DoctorArea.Ecosystem));
        var doctorFailure = await FluentActions.Awaiting(() => probe.InspectAsync())
            .Should().ThrowAsync<GuestModuleFailure>();
        doctorFailure.Which.Code.Should().Be("guest.invalid-result");
        doctorFailure.Which.Message.Should().Contain("more than 64 findings");

        var malformedDispatcher = new ContributionGuestDispatcher((kind, _) => kind switch
        {
            "status-provider-list" => Raw("{\"ok\":true,\"value\":{\"providerIndex\":1,\"games\":[]}}"),
            "doctor" => Raw("{\"ok\":true,\"value\":[{\"code\":\"fixture.bad\",\"severity\":\"Bogus\"}]}"),
            _ => Failure("request.invalid", $"unexpected kind '{kind}'"),
        });
        var malformedSession = CreateSession(malformedDispatcher);
        var malformedProvider = new GuestGameStatusProviderProxy(malformedSession, 0);
        var mismatched = await FluentActions.Awaiting(() => malformedProvider.ListAsync())
            .Should().ThrowAsync<GuestModuleFailure>();
        mismatched.Which.Code.Should().Be("guest.invalid-result");

        var malformedProbe = new GuestDoctorProbeProxy(
            malformedSession,
            new GuestDoctorProbeSummary(0, "fixture.doctor", DoctorArea.Ecosystem));
        var badFinding = await FluentActions.Awaiting(() => malformedProbe.InspectAsync())
            .Should().ThrowAsync<GuestModuleFailure>();
        badFinding.Which.Code.Should().Be("guest.invalid-result");

        var oversizedDispatcher = new ContributionGuestDispatcher((_, _) =>
            "{\"ok\":true,\"value\":\"" + new string('x', GuestHostReplyCodec.MaxReplyBytes + 1024) + "\"}");
        var oversizedSession = CreateSession(oversizedDispatcher);
        var oversizedProvider = new GuestGameStatusProviderProxy(oversizedSession, 0);
        var oversized = await FluentActions.Awaiting(() => oversizedProvider.ListAsync())
            .Should().ThrowAsync<GuestModuleFailure>();
        oversized.Which.Code.Should().Be("guest.invalid-result");
    }

    [Fact]
    public async Task ContentSortProviderProxy_DispatchesFreshWorkersAndMapsFailures()
    {
        var plan = new ContentSortPlan(
            "main",
            ["a", "b"],
            [
                new ContentSortConflict(
                    ContentSortConflictKinds.MissingReference,
                    ["a", "absent"],
                    "missing reference"),
            ],
            ["warn"]);
        var fail = false;
        var dispatcher = new ContributionGuestDispatcher((kind, _) =>
        {
            if (kind != "content-sort-provider-plan")
                return Failure("request.invalid", $"unexpected kind '{kind}'");
            return fail ? Failure("content-sort.failed", "fixture sort boom") : Success(plan);
        });
        var session = CreateSession(dispatcher);
        var builder = new CapturingModuleConfiguration();
        var snapshot = new GuestRegistrationSnapshot(
            Manifest.Id,
            [],
            [],
            [],
            [],
            [])
        {
            ContentSortProviders =
            [
                new GuestContentSortProviderSummary(0, "eco:fixture-static"),
            ],
        };
        var shim = new GuestModuleShim(
            Manifest,
            session,
            new GuestRegistrationResult(snapshot, new Dictionary<string, GameStatus>()));
        shim.Configure(builder);

        var provider = builder.ContentSortProviders.Should().ContainSingle().Subject;
        provider.Should().BeOfType<GuestContentSortProviderProxy>();
        provider.GameId.Should().Be("eco:fixture-static");

        var request = new ContentSortProviderRequest(
            "main",
            [
                new ContentSortEntry("a"),
                new ContentSortEntry("b"),
                new ContentSortEntry("off", Enabled: false),
            ]);
        var first = await provider.PlanAsync(request);
        first.InstanceId.Should().Be("main");
        first.Order.Should().Equal("a", "b");
        first.Conflicts.Should().ContainSingle();
        first.Conflicts[0].Kind.Should().Be(ContentSortConflictKinds.MissingReference);
        first.Conflicts[0].EntryIds.Should().Equal("a", "absent");
        first.Warnings.Should().Equal("warn");
        dispatcher.DispatchCount.Should().Be(1);
        dispatcher.Operations.Should().OnlyContain(
            operation => operation == SandboxGuestOperations.Status);
        var invocation = dispatcher.Invocations[0];
        invocation.Kind.Should().Be("content-sort-provider-plan");
        invocation.Request.GetProperty("providerIndex").GetInt32().Should().Be(0);
        var sent = invocation.Request.GetProperty("request");
        sent.GetProperty("instanceId").GetString().Should().Be("main");
        sent.GetProperty("entries")[0].GetProperty("id").GetString().Should().Be("a");

        var second = await provider.PlanAsync(request);
        second.InstanceId.Should().Be("main");
        dispatcher.DispatchCount.Should().Be(2);

        await FluentActions.Awaiting(() => provider.PlanAsync(null!))
            .Should().ThrowAsync<ArgumentNullException>();
        dispatcher.DispatchCount.Should().Be(2);

        var tooMany = new ContentSortProviderRequest(
            "main",
            Enumerable.Range(0, GuestContributionLimits.MaxContentSortEntries + 1)
                .Select(index => new ContentSortEntry($"e{index}"))
                .ToArray());
        var requestFailure = await FluentActions.Awaiting(() => provider.PlanAsync(tooMany))
            .Should().ThrowAsync<GuestModuleFailure>();
        requestFailure.Which.Code.Should().Be("request.invalid");
        dispatcher.DispatchCount.Should().Be(2);

        fail = true;
        var failure = await FluentActions.Awaiting(() => provider.PlanAsync(request))
            .Should().ThrowAsync<GuestModuleFailure>();
        failure.Which.Should().BeAssignableTo<InvalidOperationException>();
        failure.Which.Code.Should().Be("content-sort.failed");
        failure.Which.Message.Should().Be("fixture sort boom");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await FluentActions.Awaiting(() => provider.PlanAsync(request, cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void ContentSortProviderShim_RejectsInvalidDescriptors()
    {
        var dispatcher = new ContributionGuestDispatcher(
            (_, _) => Failure("request.invalid", "unexpected"));
        var session = CreateSession(dispatcher);
        foreach (var providers in InvalidContentSortDescriptors())
        {
            var builder = new CapturingModuleConfiguration();
            var snapshot = new GuestRegistrationSnapshot(
                Manifest.Id,
                [],
                [],
                [],
                [],
                [])
            {
                ContentSortProviders = providers,
            };
            var shim = new GuestModuleShim(
                Manifest,
                session,
                new GuestRegistrationResult(snapshot, new Dictionary<string, GameStatus>()));
            FluentActions.Invoking(() => shim.Configure(builder))
                .Should().Throw<InvalidOperationException>();
            builder.ContentSortProviders.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task ContentSortProvider_AcceptsConstrainedOrderAndPlannerSizedConflictLists()
    {
        var constrainedRequest = new ContentSortProviderRequest(
            "main",
            [new ContentSortEntry("a", Masters: ["b"]), new ContentSortEntry("b")]);
        var constrainedPlan = new ContentSortPlan("main", ["b", "a"], [], []);
        var constrainedDispatcher = new ContributionGuestDispatcher((kind, _) =>
            kind == "content-sort-provider-plan"
                ? Success(constrainedPlan)
                : Failure("request.invalid", $"unexpected kind '{kind}'"));
        var constrainedProvider = new GuestContentSortProviderProxy(
            CreateSession(constrainedDispatcher),
            new GuestContentSortProviderSummary(0, "eco:fixture-static"));

        var constrained = await constrainedProvider.PlanAsync(constrainedRequest);

        constrained.CanApply.Should().BeTrue();
        constrained.Order.Should().Equal("b", "a");

        var manyRequest = new ContentSortProviderRequest(
            "main",
            Enumerable.Range(0, 65)
                .Select(index => new ContentSortEntry($"e{index}", Masters: ["missing"]))
                .ToArray());
        var manyPlan = new ContentSortPlan(
            "main",
            manyRequest.Entries.Select(entry => entry.Id).ToArray(),
            manyRequest.Entries
                .Select(entry => new ContentSortConflict(
                    ContentSortConflictKinds.MissingMaster,
                    [entry.Id, "missing"],
                    "missing master"))
                .ToArray(),
            []);
        var manyDispatcher = new ContributionGuestDispatcher((kind, _) =>
            kind == "content-sort-provider-plan"
                ? Success(manyPlan)
                : Failure("request.invalid", $"unexpected kind '{kind}'"));
        var manyProvider = new GuestContentSortProviderProxy(
            CreateSession(manyDispatcher),
            new GuestContentSortProviderSummary(0, "eco:fixture-static"));

        var many = await manyProvider.PlanAsync(manyRequest);

        many.Conflicts.Should().HaveCount(65);
        many.CanApply.Should().BeFalse();
    }

    [Fact]
    public async Task ContentSortProvider_MalformedMismatchedOrOversizedPlansFailClosed()
    {
        var request = new ContentSortProviderRequest("main", [new ContentSortEntry("a")]);

        static async Task AssertInvalid(ContentSortPlan plan, ContentSortProviderRequest request)
        {
            var dispatcher = new ContributionGuestDispatcher((kind, _) =>
                kind == "content-sort-provider-plan"
                    ? Success(plan)
                    : Failure("request.invalid", $"unexpected kind '{kind}'"));
            var session = CreateSession(dispatcher);
            var provider = new GuestContentSortProviderProxy(
                session,
                new GuestContentSortProviderSummary(0, "eco:fixture-static"));
            var failure = await FluentActions.Awaiting(() => provider.PlanAsync(request))
                .Should().ThrowAsync<GuestModuleFailure>();
            failure.Which.Code.Should().Be("guest.invalid-result");
        }

        await AssertInvalid(new ContentSortPlan("other", ["a"], [], []), request);
        await AssertInvalid(new ContentSortPlan("main", ["a", "missing"], [], []), request);
        await AssertInvalid(new ContentSortPlan("main", ["a", "a"], [], []), request);
        await AssertInvalid(new ContentSortPlan("main", ["off"], [], []), request);
        await AssertInvalid(
            new ContentSortPlan(
                "main",
                ["a"],
                [new ContentSortConflict("bogus", ["a"], "bad")],
                []),
            request);
        await AssertInvalid(
            new ContentSortPlan(
                "main",
                ["a"],
                [],
                ["bad\nwarning"]),
            request);
        await AssertInvalid(
            new ContentSortPlan("main", ["a", "b"], [], []),
            new ContentSortProviderRequest(
                "main",
                [
                    new ContentSortEntry("a", Masters: ["b"]),
                    new ContentSortEntry("b"),
                ]));
        await AssertInvalid(
            new ContentSortPlan("main", ["a", "b"], [], []),
            new ContentSortProviderRequest(
                "main",
                [
                    new ContentSortEntry("a") { ForceAfter = ["absent"] },
                    new ContentSortEntry("b"),
                ]));
        await AssertInvalid(
            new ContentSortPlan("main", ["a"], [], []),
            new ContentSortProviderRequest(
                "main",
                [new ContentSortEntry("a", Masters: ["absent"])]));
        await AssertInvalid(
            new ContentSortPlan(
                "main",
                ["b", "a"],
                [
                    new ContentSortConflict(
                        ContentSortConflictKinds.MissingMaster,
                        ["a", "missing"],
                        "missing master"),
                ],
                []),
            new ContentSortProviderRequest(
                "main",
                [
                    new ContentSortEntry("a", Masters: ["missing"]),
                    new ContentSortEntry("b", Masters: ["a"]),
                ]));

        var malformedDispatcher = new ContributionGuestDispatcher((kind, _) =>
            kind == "content-sort-provider-plan"
                ? Raw("{\"ok\":true,\"value\":{\"instanceId\":\"main\",\"order\":[123],\"conflicts\":[],\"warnings\":[]}}")
                : Failure("request.invalid", $"unexpected kind '{kind}'"));
        var malformedProvider = new GuestContentSortProviderProxy(
            CreateSession(malformedDispatcher),
            new GuestContentSortProviderSummary(0, "eco:fixture-static"));
        var malformed = await FluentActions.Awaiting(() => malformedProvider.PlanAsync(request))
            .Should().ThrowAsync<GuestModuleFailure>();
        malformed.Which.Code.Should().Be("guest.invalid-result");

        var oversizedDispatcher = new ContributionGuestDispatcher((_, _) =>
            "{\"ok\":true,\"value\":\"" + new string('x', GuestHostReplyCodec.MaxReplyBytes + 1024) + "\"}");
        var oversizedProvider = new GuestContentSortProviderProxy(
            CreateSession(oversizedDispatcher),
            new GuestContentSortProviderSummary(0, "eco:fixture-static"));
        var oversized = await FluentActions.Awaiting(() => oversizedProvider.PlanAsync(request))
            .Should().ThrowAsync<GuestModuleFailure>();
        oversized.Which.Code.Should().Be("guest.invalid-result");

        var failureDispatcher = new ContributionGuestDispatcher((kind, _) =>
            kind == "content-sort-provider-plan"
                ? Failure("result.too-large", "The content-sort plan is too large.")
                : Failure("request.invalid", $"unexpected kind '{kind}'"));
        var failedProvider = new GuestContentSortProviderProxy(
            CreateSession(failureDispatcher),
            new GuestContentSortProviderSummary(0, "eco:fixture-static"));
        var forwarded = await FluentActions.Awaiting(() => failedProvider.PlanAsync(request))
            .Should().ThrowAsync<GuestModuleFailure>();
        forwarded.Which.Code.Should().Be("result.too-large");
        forwarded.Which.Message.Should().Be("The content-sort plan is too large.");
    }

    [Fact]
    public async Task SessionRegistration_ValidatesContentSortDescriptors()
    {
        foreach (var providers in InvalidContentSortDescriptors())
        {
            var session = CreateSession(new RegistrationDispatcher(Snapshot(providers)));
            var failure = await FluentActions.Awaiting(() => session.RegisterAsync(default))
                .Should().ThrowAsync<GuestModuleFailure>();
            failure.Which.Code.Should().Be("registration.invalid");
        }

        var nullSnapshot = Snapshot([new GuestContentSortProviderSummary(0, "eco:a")]);
        nullSnapshot = nullSnapshot with { ContentSortProviders = null! };
        var nullSession = CreateSession(new RegistrationDispatcher(nullSnapshot));
        var nullFailure = await FluentActions.Awaiting(() => nullSession.RegisterAsync(default))
            .Should().ThrowAsync<GuestModuleFailure>();
        nullFailure.Which.Code.Should().Be("registration.invalid");

        var validSession = CreateSession(new RegistrationDispatcher(
            Snapshot([new GuestContentSortProviderSummary(0, "eco:a")])));
        var result = await validSession.RegisterAsync(default);
        result.Snapshot.ContentSortProviders.Should().ContainSingle()
            .Which.GameId.Should().Be("eco:a");
    }

    private static GuestRegistrationSnapshot Snapshot(
        IReadOnlyList<GuestContentSortProviderSummary> providers) =>
        new(Manifest.Id, [], [], [], [], [])
        {
            ContentSortProviders = providers,
        };

    private static IReadOnlyList<GuestContentSortProviderSummary>[] InvalidContentSortDescriptors() =>
    [
        [new GuestContentSortProviderSummary(-1, "eco:a")],
        [new GuestContentSortProviderSummary(1, "eco:a")],
        [new GuestContentSortProviderSummary(GuestContributionLimits.MaxContentSortProviders, "eco:a")],
        [
            new GuestContentSortProviderSummary(0, "eco:a"),
            new GuestContentSortProviderSummary(0, "eco:b"),
        ],
        [
            new GuestContentSortProviderSummary(0, "eco:a"),
            new GuestContentSortProviderSummary(1, "eco:a"),
        ],
        [
            new GuestContentSortProviderSummary(1, "eco:a"),
            new GuestContentSortProviderSummary(0, "eco:b"),
        ],
        [new GuestContentSortProviderSummary(0, " ")],
        [new GuestContentSortProviderSummary(0, "eco:bad\nid")],
        [new GuestContentSortProviderSummary(
            0,
            new string('x', GuestContributionLimits.MaxIdentityLength + 1))],
        Enumerable.Range(0, GuestContributionLimits.MaxContentSortProviders + 1)
            .Select(index => new GuestContentSortProviderSummary(index, $"eco:{index}"))
            .ToArray(),
    ];

    private static GuestModuleSession CreateSession(ISandboxModuleDispatcher dispatcher)
    {
        var bootstrap = new GuestBootstrapConfig
        {
            ModuleId = Manifest.Id,
            ModulePath = AppContext.BaseDirectory,
            Assembly = Manifest.Assembly,
            Entry = Manifest.Entry,
            StateRoot = Path.Combine(Path.GetTempPath(), "rook-contribution-state"),
            CacheRoot = Path.Combine(Path.GetTempPath(), "rook-contribution-cache"),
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
        var grants = new ModuleSandboxGrants(
            [],
            [],
            [new SandboxRootGrant("tmp", "runtime", "read")],
            [],
            [],
            [],
            [],
            []);
        var resolvedRoots = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["tmp"] = "/tmp",
        };
        var launch = new SandboxGuestModule(
            Manifest.Id,
            AppContext.BaseDirectory,
            Manifest.Assembly,
            Manifest.Entry,
            grants,
            resolvedRoots,
            new Dictionary<string, string>(StringComparer.Ordinal),
            ImmutableArray<string>.Empty);
        var services = new ModuleServices();
        var bridge = new GuestHostServiceBridge(
            services,
            grants,
            resolvedRoots,
            new HashSet<string>(StringComparer.Ordinal),
            prompt: null,
            promptBridge: false);
        return new GuestModuleSession(Manifest, bootstrap, launch, dispatcher, "Signed", bridge);
    }

    private static string Success(object result) =>
        GuestHostReplyCodec.Serialize(new GuestHostCallReply(
            true,
            JsonSerializer.SerializeToElement(
                result,
                result.GetType(),
                GuestModuleSession.JsonOptions)));

    private static string Raw(string envelope) => envelope;

    private static string Failure(string code, string message) =>
        GuestHostReplyCodec.Serialize(new GuestHostCallReply(false, null, code, message));

    private sealed record RecordedInvocation(string Kind, JsonElement Request);

    private sealed class ContributionGuestDispatcher(
        Func<string, JsonElement, string> responder) : ISandboxModuleDispatcher
    {
        private readonly List<RecordedInvocation> _invocations = [];
        private readonly List<string> _operations = [];

        public IReadOnlyList<RecordedInvocation> Invocations => _invocations;

        public IReadOnlyList<JsonElement> InvocationRequests =>
            [.. _invocations.Select(invocation => invocation.Request)];

        public IReadOnlyList<string> Operations => _operations;

        public int DispatchCount => _operations.Count;

        public async Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(request);
            ct.ThrowIfCancellationRequested();
            _operations.Add(request.Operation);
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

            GuestHostCallReply envelope;
            try
            {
                envelope = GuestHostReplyCodec.Parse(outcome.Value);
            }
            catch (GuestHostProtocolException exception)
            {
                return SandboxModuleDispatchResult.Refused("fake.invalid", exception.Message);
            }

            if (!envelope.Ok
                || envelope.Value is not { } spec
                || spec.ValueKind != JsonValueKind.Object
                || !spec.TryGetProperty("kind", out var kindElement)
                || kindElement.ValueKind != JsonValueKind.String
                || !spec.TryGetProperty("request", out var requestElement)
                || requestElement.ValueKind != JsonValueKind.Object)
            {
                return SandboxModuleDispatchResult.Refused(
                    "fake.invalid",
                    "Expected a contribution invocation spec.");
            }

            var kind = kindElement.GetString()!;
            var requestCopy = requestElement.Clone();
            _invocations.Add(new RecordedInvocation(kind, requestCopy));
            return SandboxModuleDispatchResult.Completed(responder(kind, requestCopy));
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
                new
                {
                    registration = snapshot,
                    statuses = Array.Empty<object>(),
                },
                GuestModuleSession.JsonOptions);
            return Task.FromResult(SandboxModuleDispatchResult.Completed(
                GuestHostReplyCodec.Serialize(new GuestHostCallReply(true, value))));
        }
    }

    private sealed class CapturingGameStatusRegistry : IGameStatusRegistry
    {
        private readonly GameStatusRegistry _inner = new();

        public List<IGameStatusProvider> Providers { get; } = [];

        public long Revision => _inner.Revision;

        public event EventHandler? Changed
        {
            add => _inner.Changed += value;
            remove => _inner.Changed -= value;
        }

        public void Add(IGameStatus game) => _inner.Add(game);

        public void AddProvider(IGameStatusProvider provider)
        {
            Providers.Add(provider);
            _inner.AddProvider(provider);
        }

        public bool Remove(string gameId) => _inner.Remove(gameId);

        public bool RemoveProvider(IGameStatusProvider provider) =>
            _inner.RemoveProvider(provider);

        public Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default) =>
            _inner.ListAsync(ct);

        public IReadOnlyList<GameStatusConflict> ListConflicts() => _inner.ListConflicts();

        public IReadOnlyCollection<string> StaticIds => _inner.StaticIds;
    }

    private sealed class CapturingModuleConfiguration : IModuleConfiguration
    {
        public CapturingModuleConfiguration() =>
            Services.Provide(new DynamicCommandSourceRegistry());

        public ModuleServices Services { get; } = new();

        public List<IGameStatus> Games { get; } = [];

        public List<IDoctorProbe> DoctorProbes { get; } = [];

        public List<IContentSortProvider> ContentSortProviders { get; } = [];

        public void AddGame(IGameStatus game) => Games.Add(game);

        public void AddAccountProvider(IAccountProvider provider)
        {
        }

        public void AddShareGame(IShareGame game)
        {
        }

        public void AddContentSortProvider(IContentSortProvider provider) =>
            ContentSortProviders.Add(provider);

        public void AddPlugin(PluginId id, IPlugin plugin)
        {
        }

        public void AddDoctorProbe(IDoctorProbe probe) => DoctorProbes.Add(probe);

        public void AddDaemonHandler(
            string kind,
            Func<DaemonRequest, CancellationToken, Task<SubmitResolution>> handler)
        {
        }
    }
}
