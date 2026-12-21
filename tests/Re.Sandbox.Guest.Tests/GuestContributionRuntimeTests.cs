using System.Text.Json;
using FluentAssertions;
using Re.Application.Doctor;
using Re.Product;
using Re.Sandbox.Guest;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestContributionRuntimeTests
{
    private static GuestBootstrapConfig ContributionConfig(TempRoot temp) =>
        TestSupport.Config(
            temp,
            entry: "Re.Sandbox.Guest.Fixture.ContributionFixtureModule",
            moduleId: "fixture-contributions");

    private static GuestBootstrapConfig FailingProbeConfig(TempRoot temp) =>
        TestSupport.Config(
            temp,
            entry: "Re.Sandbox.Guest.Fixture.FailingProbeFixtureModule",
            moduleId: "fixture-doctor-fail");

    private static GuestBootstrapConfig SortModesConfig(TempRoot temp) =>
        TestSupport.Config(
            temp,
            entry: "Re.Sandbox.Guest.Fixture.DiagnosticSortFixtureModule",
            moduleId: "fixture-sort-modes");

    [Fact]
    public async Task Snapshot_ReportsStatusProviderAndDoctorProbeDescriptors()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            ContributionConfig(temp).ToJson(),
            new FakeHostTransport());

        var snapshot = runtime.GetRegistrationSnapshot();
        var provider = snapshot.StatusProviders.Should().ContainSingle().Subject;
        provider.Index.Should().Be(0);
        provider.TypeName.Should().Be("ContributionStatusProvider");

        var probe = snapshot.DoctorProbes.Should().ContainSingle().Subject;
        probe.Index.Should().Be(0);
        probe.Id.Should().Be("fixture.doctor");
        probe.Area.Should().Be(DoctorArea.Ecosystem);

        var sortProvider = snapshot.ContentSortProviders.Should().ContainSingle().Subject;
        sortProvider.Index.Should().Be(0);
        sortProvider.GameId.Should().Be("eco:fixture-static");

        snapshot.Games.Should().ContainSingle(game => game.Id == "eco:fixture-static");
        runtime.RecordedContributions.Should().Contain(item =>
            item.Kind == "doctorProbe" && item.Id == "fixture.doctor");
        runtime.RecordedContributions.Should().Contain(item =>
            item.Kind == "contentSortProvider" && item.Id == "eco:fixture-static");
        runtime.UnsupportedContributions.Should().NotContain(item => item.Kind == "doctorProbe");
        runtime.UnsupportedContributions.Should().NotContain(item =>
            item.Kind == "contentSortProvider");

        using var document = JsonDocument.Parse(runtime.GetRegistrationSnapshotJson());
        var root = document.RootElement;
        root.GetProperty("statusProviders").GetArrayLength().Should().Be(1);
        root.GetProperty("doctorProbes")[0].GetProperty("id").GetString().Should().Be("fixture.doctor");
        root.GetProperty("doctorProbes")[0].GetProperty("area").GetString().Should().Be("Ecosystem");
        root.GetProperty("contentSortProviders").GetArrayLength().Should().Be(1);
        root.GetProperty("contentSortProviders")[0].GetProperty("index").GetInt32().Should().Be(0);
        root.GetProperty("contentSortProviders")[0].GetProperty("gameId").GetString()
            .Should().Be("eco:fixture-static");
    }

    [Fact]
    public async Task StatusProvider_RunsFreshAndReturnsDedupedGamesWithCapabilities()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            ContributionConfig(temp).ToJson(),
            new FakeHostTransport());

        var first = TestSupport.SuccessValue(
            await runtime.InvokeStatusProviderListJsonAsync("""{"providerIndex":0}"""));
        first.GetProperty("providerIndex").GetInt32().Should().Be(0);
        var games = first.GetProperty("games");
        games.GetArrayLength().Should().Be(2);

        var dynamic = games[0];
        dynamic.GetProperty("game").GetProperty("id").GetString().Should().Be("eco:fixture-dynamic");
        dynamic.GetProperty("game").GetProperty("displayName").GetString()
            .Should().Be("Contribution Dynamic Game");
        dynamic.GetProperty("game").GetProperty("capabilities").EnumerateArray()
            .Select(item => item.GetString())
            .Should()
            .Equal(
                GuestCapabilityNames.Update,
                GuestCapabilityNames.Diagnostics,
                GuestCapabilityNames.ExternalStore);
        dynamic.GetProperty("game").GetProperty("requiresCurrentVersion").GetBoolean().Should().BeTrue();
        dynamic.GetProperty("game").GetProperty("externalStores")[0].GetString().Should().Be("steam");
        dynamic.GetProperty("status").GetProperty("id").GetString().Should().Be("eco:fixture-dynamic");
        dynamic.GetProperty("status").GetProperty("summary").GetString().Should().Be("dynamic-ready");

        var plain = games[1];
        plain.GetProperty("game").GetProperty("id").GetString().Should().Be("eco:fixture-dynamic-plain");
        plain.GetProperty("game").GetProperty("capabilities").GetArrayLength().Should().Be(0);
        plain.GetProperty("status").GetProperty("summary").GetString().Should().Be("dynamic-plain-ready");

        var second = TestSupport.SuccessValue(
            await runtime.InvokeStatusProviderListJsonAsync("""{"providerIndex":0}"""));
        second.GetProperty("games").GetArrayLength().Should().Be(2);

        TestSupport.ShouldFail(
            await runtime.InvokeStatusProviderListJsonAsync("""{"providerIndex":1}"""),
            "status-provider.not-found");
        TestSupport.ShouldFail(
            await runtime.InvokeStatusProviderListJsonAsync("""{"providerIndex":"0"}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeStatusProviderListJsonAsync("""{"providerIndex":0,"extra":true}"""),
            "request.invalid");
    }

    [Fact]
    public async Task ProviderGame_StatusAndCapabilitiesResolveThroughProviderIndex()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            ContributionConfig(temp).ToJson(),
            new FakeHostTransport());

        var status = TestSupport.SuccessValue(
            await runtime.InvokeGameStatusJsonAsync(
                """{"gameId":"eco:fixture-dynamic","providerIndex":0}"""));
        status.GetProperty("id").GetString().Should().Be("eco:fixture-dynamic");
        status.GetProperty("summary").GetString().Should().Be("dynamic-ready");

        var check = TestSupport.SuccessValue(
            await runtime.InvokeGameCapabilityJsonAsync(
                """{"gameId":"eco:fixture-dynamic","providerIndex":0,"capability":"update","method":"check","arguments":["default"]}"""));
        check.GetProperty("gameId").GetString().Should().Be("eco:fixture-dynamic");
        check.GetProperty("availableVersion").GetString().Should().Be("2.0");

        var sources = TestSupport.SuccessValue(
            await runtime.InvokeGameCapabilityJsonAsync(
                """{"gameId":"eco:fixture-dynamic","providerIndex":0,"capability":"diagnostics","method":"listSources","arguments":["default"]}"""));
        sources.GetArrayLength().Should().Be(1);
        sources[0].GetProperty("id").GetString().Should().Be("dynamic-log");

        TestSupport.ShouldFail(
            await runtime.InvokeGameCapabilityJsonAsync(
                """{"gameId":"eco:fixture-dynamic-plain","providerIndex":0,"capability":"update","method":"check","arguments":[null]}"""),
            "game.capability-missing");
        TestSupport.ShouldFail(
            await runtime.InvokeGameStatusJsonAsync(
                """{"gameId":"eco:missing","providerIndex":0}"""),
            "game.not-found");
        TestSupport.ShouldFail(
            await runtime.InvokeGameStatusJsonAsync(
                """{"gameId":"eco:fixture-dynamic","providerIndex":16}"""),
            "request.invalid");
    }

    [Fact]
    public async Task DoctorProbe_ReturnsFindingsAndPropagatesFailuresAndCancellation()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            ContributionConfig(temp).ToJson(),
            new FakeHostTransport());

        var findings = TestSupport.SuccessValue(
            await runtime.InvokeDoctorProbeJsonAsync("""{"probeIndex":0}"""));
        findings.ValueKind.Should().Be(JsonValueKind.Array);
        findings.GetArrayLength().Should().Be(2);
        findings[0].GetProperty("code").GetString().Should().Be("fixture.ok");
        findings[0].GetProperty("severity").GetString().Should().Be("Information");
        findings[0].GetProperty("remediation").GetString().Should().Be("fixture.remediation");
        findings[0].GetProperty("repairDisposition").GetString().Should().Be("ManagedState");
        findings[0].GetProperty("message").GetString().Should().Be("Fixture probe healthy");
        findings[0].GetProperty("details").GetProperty("module").GetString().Should().Be("fixture");
        findings[1].GetProperty("code").GetString().Should().Be("fixture.warning");
        findings[1].GetProperty("severity").GetString().Should().Be("Warning");

        TestSupport.ShouldFail(
            await runtime.InvokeDoctorProbeJsonAsync("""{"probeIndex":1}"""),
            "doctor.not-found");
        TestSupport.ShouldFail(
            await runtime.InvokeDoctorProbeJsonAsync("""{"probeIndex":-1}"""),
            "request.invalid");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await FluentActions.Awaiting(() =>
                runtime.InvokeDoctorProbeJsonAsync("""{"probeIndex":0}""", cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        using var failingTemp = new TempRoot();
        await using var failing = await GuestModuleRuntime.StartAsync(
            FailingProbeConfig(failingTemp).ToJson(),
            new FakeHostTransport());
        TestSupport.ShouldFail(
            await failing.InvokeDoctorProbeJsonAsync("""{"probeIndex":0}"""),
            "doctor.failed");
        TestSupport.Reply(await failing.InvokeDoctorProbeJsonAsync("""{"probeIndex":0}"""))
            .ErrorMessage.Should().Contain("fixture probe boom");
    }

    [Fact]
    public async Task ContentSortProvider_PlansAndValidatesRequestsAndCancellation()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            ContributionConfig(temp).ToJson(),
            new FakeHostTransport());

        var plan = TestSupport.SuccessValue(
            await runtime.InvokeContentSortProviderPlanJsonAsync(
                """{"providerIndex":0,"request":{"instanceId":"main","entries":[{"id":"b"},{"id":"off","enabled":false},{"id":"a"}]}}"""));
        plan.GetProperty("instanceId").GetString().Should().Be("main");
        plan.GetProperty("order").EnumerateArray().Select(item => item.GetString())
            .Should().Equal("b", "a");
        plan.GetProperty("conflicts").GetArrayLength().Should().Be(0);
        plan.GetProperty("warnings").GetArrayLength().Should().Be(0);

        TestSupport.ShouldFail(
            await runtime.InvokeContentSortProviderPlanJsonAsync("not json"),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeContentSortProviderPlanJsonAsync("""{"providerIndex":0}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeContentSortProviderPlanJsonAsync(
                """{"providerIndex":0,"request":{"instanceId":"main","entries":[]},"extra":true}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeContentSortProviderPlanJsonAsync(
                """{"providerIndex":0,"providerIndex":0,"request":{"instanceId":"main","entries":[]}}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeContentSortProviderPlanJsonAsync(
                """{"providerIndex":1,"request":{"instanceId":"main","entries":[]}}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeContentSortProviderPlanJsonAsync(
                """{"providerIndex":0,"request":{"instanceId":"","entries":[]}}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeContentSortProviderPlanJsonAsync(
                """{"providerIndex":0,"request":{"instanceId":"main","entries":[],"bogus":1}}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeContentSortProviderPlanJsonAsync(
                """{"providerIndex":0,"request":{"instanceId":"main","entries":[{"id":"a","bogus":1}]}}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeContentSortProviderPlanJsonAsync(
                """{"providerIndex":0,"request":{"instanceId":"main","entries":[{"id":"bad\nid"}]}}"""),
            "request.invalid");

        var tooManyEntries = string.Join(
            ",",
            Enumerable.Range(0, GuestContributionLimits.MaxContentSortEntries + 1)
                .Select(index => $"{{\"id\":\"e{index}\"}}"));
        TestSupport.ShouldFail(
            await runtime.InvokeContentSortProviderPlanJsonAsync(
                $"{{\"providerIndex\":0,\"request\":{{\"instanceId\":\"main\",\"entries\":[{tooManyEntries}]}}}}"),
            "request.invalid");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await FluentActions.Awaiting(() => runtime.InvokeContentSortProviderPlanJsonAsync(
                """{"providerIndex":0,"request":{"instanceId":"main","entries":[]}}""",
                cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ContentSortProvider_RejectsMalformedPlansFailClosed()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            SortModesConfig(temp).ToJson(),
            new FakeHostTransport());

        var snapshot = runtime.GetRegistrationSnapshot();
        snapshot.ContentSortProviders.Should().ContainSingle().Which.GameId
            .Should().Be("eco:fixture-sort-modes");

        static string Request(string mode) =>
            "{\"providerIndex\":0,\"request\":{\"instanceId\":\"" + mode
            + "\",\"entries\":[{\"id\":\"a\"}]}}";

        foreach (var mode in new[]
                 {
                     "bad-instance",
                     "bad-order",
                     "duplicate-order",
                     "disabled-order",
                     "bad-conflict",
                     "null",
                 })
        {
            TestSupport.ShouldFail(
                await runtime.InvokeContentSortProviderPlanJsonAsync(Request(mode)),
                "guest.invalid-result");
        }

        TestSupport.ShouldFail(
            await runtime.InvokeContentSortProviderPlanJsonAsync(Request("too-many-conflicts")),
            "result.too-large");
        TestSupport.ShouldFail(
            await runtime.InvokeContentSortProviderPlanJsonAsync(Request("oversized")),
            "result.too-large");
        TestSupport.ShouldFail(
            await runtime.InvokeContentSortProviderPlanJsonAsync(Request("throw")),
            "content-sort.failed");

        var missingRef = TestSupport.SuccessValue(
            await runtime.InvokeContentSortProviderPlanJsonAsync(Request("missing-ref")));
        missingRef.GetProperty("conflicts")[0].GetProperty("kind").GetString()
            .Should().Be(ContentSortConflictKinds.MissingMaster);
        missingRef.GetProperty("conflicts")[0].GetProperty("entryIds")[1].GetString()
            .Should().Be("absent");
    }
}
