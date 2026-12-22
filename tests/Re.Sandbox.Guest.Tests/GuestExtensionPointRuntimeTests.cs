using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Sandbox.Guest;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestExtensionPointRuntimeTests
{
    private const string ModuleId = "fixture-extension-points";
    private const string Entry = "Re.Sandbox.Guest.Fixture.ExtensionPointFixtureModule";
    private const string Point = "fixture/extensions@1";
    private const string HostPoint = "fixture/host-point@1";

    private static GuestBootstrapConfig Config(TempRoot temp) =>
        TestSupport.Config(temp, entry: Entry, moduleId: ModuleId);

    private static string Success(string valueJson) =>
        GuestHostReplyCodec.Serialize(new GuestHostCallReply(
            true,
            JsonDocument.Parse(valueJson).RootElement.Clone()));

    private static string Failure(string code, string message) =>
        GuestHostReplyCodec.Serialize(new GuestHostCallReply(false, null, code, message));

    private static JsonElement Data(string valueJson) =>
        TestSupport.SuccessValue(valueJson);

    [Fact]
    public async Task Snapshot_IncludesContractPointsAndContributions()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(),
            new FakeHostTransport());

        var plugin = runtime.GetRegistrationSnapshot().Plugins
            .Should().ContainSingle(plugin => plugin.Id == "fixture.extensions").Subject;
        var point = plugin.ContractPoints.Should().ContainSingle().Subject;
        point.Point.Should().Be(Point);
        point.ContractId.Should().Be("fixture/extension-contract@1");
        point.Version.Should().Be(1);
        point.Digest.Should().Be("sha256-fixture");
        point.Operations.Should().Equal("plan", "echo", "fail", "invalid", "oversize");
        point.Policy.Cardinality.Should().Be(Cardinality.Many);
        point.Policy.Ordering.Should().Be(Ordering.Priority);

        plugin.ContractContributions.Should().HaveCount(3);
        var planner = plugin.ContractContributions
            .Should().ContainSingle(item => item.Key == "guest-planner").Subject;
        planner.Point.Should().Be(Point);
        planner.Priority.Should().Be(10);
        planner.Descriptor.Should().Be("""{"name":"fixture.guest-planner","kind":"planner"}""");
        plugin.ContractContributions.Should().Contain(item =>
            item.Point == HostPoint && item.Key == "guest-provider");

        using var document = JsonDocument.Parse(runtime.GetRegistrationSnapshotJson());
        var pluginElement = document.RootElement.GetProperty("plugins")[0];
        pluginElement.GetProperty("contractPoints")[0].GetProperty("point").GetString().Should().Be(Point);
        pluginElement.GetProperty("contractPoints")[0].GetProperty("operations")[0]
            .GetString().Should().Be("plan");
        pluginElement.GetProperty("contractContributions")[0].GetProperty("key").GetString()
            .Should().Be("guest-planner");
    }

    [Fact]
    public async Task GuestConsumer_RouteResolveAndInvokeThroughHostCalls()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        var resolveJson = JsonSerializer.Serialize(new
        {
            id = Point,
            contract = new
            {
                point = Point,
                id = "fixture/extension-contract@1",
                version = 1,
                digest = "sha256-fixture",
            },
            operations = new[] { "plan", "echo" },
            contributions = new[]
            {
                new
                {
                    contributionId = "fixture.host/in-process-planner",
                    source = "fixture.host",
                    meta = new { id = "in-process-planner", priority = 5, description = "Host planner" },
                    descriptor = """{"name":"fixture.in-process"}""",
                },
            },
            status = "Ready",
            verdicts = new[]
            {
                new
                {
                    point = Point,
                    source = "fixture.host",
                    verdict = "Honored",
                    reason = (string?)null,
                    contributionId = "fixture.host/in-process-planner",
                    reasonCode = "honored",
                    moduleId = "fixture-host",
                    moduleVersion = "1.0.0",
                },
            },
        }, TestSupport.Json);
        transport.On("extension.resolve", _ => Success(resolveJson));
        transport.On("extension.invoke", _ => Success("""{"value":42}"""));

        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(),
            transport);

        var resolved = runtime.ExtensionContracts.Resolve(new ExtensionPointId(Point));
        resolved.Id.Should().Be(new ExtensionPointId(Point));
        resolved.Contract.Id.Should().Be("fixture/extension-contract@1");
        resolved.Contract.Version.Should().Be(1);
        resolved.Operations.Should().Equal("plan", "echo");
        resolved.Status.Should().Be(ExtensionPointStatus.Ready);
        var contribution = resolved.Contributions.Should().ContainSingle().Subject;
        contribution.ContributionId.Should().Be("fixture.host/in-process-planner");
        contribution.Source.Should().Be(new PluginId("fixture.host"));
        contribution.Meta.Id.Should().Be("in-process-planner");
        contribution.Meta.Priority.Should().Be(5);
        contribution.Descriptor.Should().Be("""{"name":"fixture.in-process"}""");
        resolved.Verdicts.Should().ContainSingle().Which.Verdict
            .Should().Be(ContributionVerdict.Honored);

        var reply = await runtime.ExtensionContracts.InvokeAsync(
            new ExtensionPointId(Point),
            contribution.ContributionId,
            "plan",
            Encoding.UTF8.GetBytes("""{"value":21}"""));
        reply.Ok.Should().BeTrue();
        Encoding.UTF8.GetString(reply.Value.Span).Should().Be("""{"value":42}""");

        var resolveCall = transport.Calls.Single(call => call.Operation == "extension.resolve");
        using (var args = JsonDocument.Parse(resolveCall.Arguments))
        {
            args.RootElement.EnumerateObject().Select(property => property.Name)
                .Should().Equal("point");
            args.RootElement.GetProperty("point").GetString().Should().Be(Point);
        }
        var invokeCall = transport.Calls.Single(call => call.Operation == "extension.invoke");
        using (var args = JsonDocument.Parse(invokeCall.Arguments))
        {
            args.RootElement.EnumerateObject().Select(property => property.Name)
                .Should().Equal("point", "contributionId", "operation", "request");
            args.RootElement.GetProperty("contributionId").GetString()
                .Should().Be("fixture.host/in-process-planner");
            args.RootElement.GetProperty("operation").GetString().Should().Be("plan");
            args.RootElement.GetProperty("request").GetProperty("value").GetInt32().Should().Be(21);
        }
    }

    [Fact]
    public async Task GuestConsumer_PropagatesHostOperationFailuresAndInvalidReplies()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport()
            .Fail("extension.resolve", "extension.point-unknown", "missing point")
            .On("extension.invoke", _ => Failure("extension.operation-unknown", "missing operation"));

        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(),
            transport);

        runtime.ExtensionContracts.TryResolve(new ExtensionPointId("fixture/missing@1"), out _)
            .Should().BeFalse();
        FluentActions.Invoking(() => runtime.ExtensionContracts.Resolve(
                new ExtensionPointId("fixture/missing@1")))
            .Should().Throw<KeyNotFoundException>();

        var reply = await runtime.ExtensionContracts.InvokeAsync(
            new ExtensionPointId(Point),
            "fixture.host/missing",
            "plan",
            Encoding.UTF8.GetBytes("{}"));
        reply.Ok.Should().BeFalse();
        reply.ErrorCode.Should().Be("extension.operation-unknown");
    }

    [Fact]
    public async Task GuestConsumer_RefusesMalformedRequestsBeforeHostCalls()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(),
            transport);

        var invalid = await runtime.ExtensionContracts.InvokeAsync(
            new ExtensionPointId(Point),
            "fixture.host/provider",
            "plan",
            Encoding.UTF8.GetBytes("{bad"));
        invalid.Ok.Should().BeFalse();
        invalid.ErrorCode.Should().Be("extension.request-invalid");

        var duplicate = await runtime.ExtensionContracts.InvokeAsync(
            new ExtensionPointId(Point),
            "fixture.host/provider",
            "plan",
            Encoding.UTF8.GetBytes("""{"a":1,"a":2}"""));
        duplicate.Ok.Should().BeFalse();
        duplicate.ErrorCode.Should().Be("extension.request-invalid");

        var oversized = await runtime.ExtensionContracts.InvokeAsync(
            new ExtensionPointId(Point),
            "fixture.host/provider",
            "plan",
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new string(
                'x', ExtensionContractRules.MaxRequestBytes + 1))));
        oversized.Ok.Should().BeFalse();
        oversized.ErrorCode.Should().Be("extension.request-too-large");

        var badContribution = await runtime.ExtensionContracts.InvokeAsync(
            new ExtensionPointId(Point),
            "bad contribution",
            "plan",
            Encoding.UTF8.GetBytes("{}"));
        badContribution.Ok.Should().BeFalse();
        badContribution.ErrorCode.Should().Be("extension.request-invalid");

        transport.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task WorkerProvider_InvokesLocalHandlerAndValidatesBoundsAndErrors()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(),
            new FakeHostTransport());

        var plan = Data(await runtime.InvokeExtensionOperationJsonAsync(WorkerRequest(
            "fixture.extensions", Point, "guest-planner", "plan", """{"value":21}""")));
        plan.GetProperty("operation").GetString().Should().Be("plan");
        plan.GetProperty("value").GetInt32().Should().Be(42);
        plan.GetProperty("invocation").GetInt32().Should().Be(1);

        var echo = Data(await runtime.InvokeExtensionOperationJsonAsync(WorkerRequest(
            "fixture.extensions", Point, "guest-secondary", "echo", """{"echo":true}""")));
        echo.GetProperty("echo").GetBoolean().Should().BeTrue();

        var foreign = Data(await runtime.InvokeExtensionOperationJsonAsync(WorkerRequest(
            "fixture.extensions", HostPoint, "guest-provider", "value", """{"value":7}""")));
        foreign.GetProperty("value").GetInt32().Should().Be(14);

        TestSupport.ShouldFail(
            await runtime.InvokeExtensionOperationJsonAsync(WorkerRequest(
                "fixture.extensions", Point, "guest-planner", "fail", "{}")),
            "fixture.operation-failed");
        TestSupport.ShouldFail(
            await runtime.InvokeExtensionOperationJsonAsync(WorkerRequest(
                "fixture.extensions", Point, "guest-planner", "invalid", "{}")),
            "extension.reply-invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeExtensionOperationJsonAsync(WorkerRequest(
                "fixture.extensions", Point, "guest-planner", "oversize", "{}")),
            "extension.reply-too-large");
        TestSupport.ShouldFail(
            await runtime.InvokeExtensionOperationJsonAsync(WorkerRequest(
                "fixture.extensions", Point, "guest-planner", "missing", "{}")),
            "extension.operation-unknown");
        TestSupport.ShouldFail(
            await runtime.InvokeExtensionOperationJsonAsync(WorkerRequest(
                "fixture.extensions", Point, "missing", "plan", "{}")),
            "extension.contribution-unknown");
        TestSupport.ShouldFail(
            await runtime.InvokeExtensionOperationJsonAsync(WorkerRequest(
                "fixture.other", Point, "guest-planner", "plan", "{}")),
            "extension.contribution-unknown");
        TestSupport.ShouldFail(
            await runtime.InvokeExtensionOperationJsonAsync(
                """{"pluginId":"fixture.extensions","point":"fixture/extensions@1","contributionKey":"guest-planner","operation":"plan","request":{},"extra":true}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeExtensionOperationJsonAsync(
                """{"pluginId":"fixture.extensions","point":"fixture/extensions@1","contributionKey":"guest-planner","operation":"plan","request":{"a":1,"a":2}}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeExtensionOperationJsonAsync(
                WorkerRequest(
                    "fixture.extensions",
                    Point,
                    "guest-planner",
                    "echo",
                    JsonSerializer.Serialize(new string('r', ExtensionContractRules.MaxRequestBytes + 1)))),
            "extension.request-too-large");
    }

    [Fact]
    public void GuestValidation_RefusesMalformedContractMetadata()
    {
        GuestExtensionPointValidation.ValidatePoint(new GuestContractPointDeclaration(
                "bad point id",
                "contract",
                1,
                null,
                ["op"],
                new ExtensionPointPolicy())).Should().NotBeNull();
        GuestExtensionPointValidation.ValidatePoint(new GuestContractPointDeclaration(
                Point,
                "contract",
                1,
                null,
                ["op", "op"],
                new ExtensionPointPolicy())).Should().Contain("more than once");
        GuestExtensionPointValidation.ValidatePoint(new GuestContractPointDeclaration(
                Point,
                "contract",
                1,
                null,
                Enumerable.Range(0, ExtensionContractRules.MaxOperations + 1)
                    .Select(index => "op" + index)
                    .ToArray(),
                new ExtensionPointPolicy())).Should().Contain("between");
        GuestExtensionPointValidation.ValidateContribution(new GuestContractContribution(
                Point, "bad key", """{"ok":true}""")).Should().Contain("invalid key");
        GuestExtensionPointValidation.ValidateContribution(new GuestContractContribution(
                Point, "provider", "{not-json")).Should().Contain("descriptor");
        GuestExtensionPointValidation.ValidateContribution(new GuestContractContribution(
                Point, "provider", """{"a":1,"a":2}""")).Should().Contain("duplicate");
        GuestExtensionPointValidation.ValidateModule(
        [
            new GuestPluginSnapshot("a", PluginState.Active, TrustLevel.Signed, [])
            {
                ContractPoints =
                [
                    new GuestContractPointDeclaration(
                        Point, "contract", 1, null, ["op"], new ExtensionPointPolicy()),
                ],
            },
            new GuestPluginSnapshot("b", PluginState.Active, TrustLevel.Signed, [])
            {
                ContractPoints =
                [
                    new GuestContractPointDeclaration(
                        Point, "contract", 1, null, ["op"], new ExtensionPointPolicy()),
                ],
            },
        ]).Should().Contain("declared by both");
    }

    [Fact]
    public void GuestValidation_RejectsInvalidPluginIdsDerivedIdsAndDescriptions()
    {
        GuestExtensionPointValidation.ValidatePlugin(new GuestPluginSnapshot(
            "fixture.extensions", PluginState.Active, TrustLevel.Signed, [])
        {
            ContractContributions =
            [
                new GuestContractContribution(Point, "guest-planner", """{"ok":true}"""),
            ],
        }).Should().BeNull();

        GuestExtensionPointValidation.ValidatePlugin(new GuestPluginSnapshot(
            "bad/plugin", PluginState.Active, TrustLevel.Signed, [])).Should().Contain("plugin id");
        GuestExtensionPointValidation.ValidateContribution(
                new GuestContractContribution(Point, "bad/key", """{"ok":true}"""))
            .Should().Contain("invalid key");

        var longPluginId = new string('p', 120);
        GuestExtensionPointValidation.ValidatePlugin(new GuestPluginSnapshot(
            longPluginId, PluginState.Active, TrustLevel.Signed, [])
        {
            ContractContributions =
            [
                new GuestContractContribution(Point, "provider", """{"ok":true}"""),
            ],
        }).Should().Contain("invalid contribution id");

        var longDescription = new string('d', 513);
        GuestExtensionPointValidation.ValidatePlugin(new GuestPluginSnapshot(
            "fixture.extensions", PluginState.Active, TrustLevel.Signed, [])
        {
            ContractContributions =
            [
                new GuestContractContribution(
                    Point, "provider", """{"ok":true}""", Description: longDescription),
            ],
        }).Should().Contain("description");
        GuestExtensionPointValidation.ValidatePlugin(new GuestPluginSnapshot(
            "fixture.extensions", PluginState.Active, TrustLevel.Signed, [])
        {
            ContractContributions =
            [
                new GuestContractContribution(
                    Point, "provider", """{"ok":true}""", Description: "bad\u0001description"),
            ],
        }).Should().Contain("description");

        var runtime = new GuestExtensionPointRuntime(
            new GuestHostCaller(new FakeHostTransport()));
        var invalidPlugin = FluentActions.Invoking(() => runtime.InitializeLocal(
                new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal),
                [
                    new GuestLocalContractContribution(
                        "bad/plugin",
                        Point,
                        "provider",
                        (_, _, _) => ValueTask.FromResult(
                            ExtensionOperationReply.Success("{}"u8.ToArray()))),
                ]))
            .Should().Throw<GuestModuleLoadException>();
        invalidPlugin.Which.Message.Should().Contain("invalid plugin id");

        var invalidDerived = FluentActions.Invoking(() => new GuestExtensionPointRuntime(
                new GuestHostCaller(new FakeHostTransport()))
            .InitializeLocal(
                new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal),
                [
                    new GuestLocalContractContribution(
                        longPluginId,
                        Point,
                        "provider",
                        (_, _, _) => ValueTask.FromResult(
                            ExtensionOperationReply.Success("{}"u8.ToArray()))),
                ]))
            .Should().Throw<GuestModuleLoadException>();
        invalidDerived.Which.Message.Should().Contain("derived contribution id");
    }

    [Fact]
    public async Task LegacyClrExtensionPoint_InGuest_IsRefusedExplicitly()
    {
        using var temp = new TempRoot();
        var config = TestSupport.Config(
            temp,
            entry: "Re.Sandbox.Guest.Fixture.LegacyExtensionPointFixtureModule",
            moduleId: "fixture-legacy-extension");

        var failure = await FluentActions.Awaiting(async () =>
        {
            await using var runtime = await GuestModuleRuntime.StartAsync(
                config.ToJson(),
                new FakeHostTransport());
        }).Should().ThrowAsync<GuestModuleLoadException>();
        failure.Which.Message.Should().Contain("guest.legacy-extension-point");
        failure.Which.Message.Should().Contain("fixture/legacy@1");
    }

    private static string WorkerRequest(
        string pluginId,
        string point,
        string contributionKey,
        string operation,
        string requestJson) =>
        JsonSerializer.Serialize(new
        {
            pluginId,
            point,
            contributionKey,
            operation,
            request = JsonDocument.Parse(requestJson).RootElement.Clone(),
        }, TestSupport.Json);
}
