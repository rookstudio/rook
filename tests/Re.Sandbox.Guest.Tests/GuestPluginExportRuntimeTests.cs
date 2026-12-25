using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Kernel.Contracts;
using Re.Product;
using Re.Sandbox.Guest;
using Re.Vocab.Core;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestPluginExportRuntimeTests
{
    private static GuestBootstrapConfig ExportConfig(TempRoot temp) =>
        TestSupport.Config(
            temp,
            entry: "Re.Sandbox.Guest.Fixture.ExportFixtureModule",
            moduleId: "fixture-exports",
            configuration: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["fixture.root"] = temp.State,
            },
            declaredSettings: ["fixture.root"]);

    [Fact]
    public async Task Snapshot_CapturesVocabularyContributionsAndExportTokens()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            ExportConfig(temp).ToJson(),
            new FakeHostTransport());

        var snapshot = runtime.GetRegistrationSnapshot();
        var plugin = snapshot.Plugins.Should().ContainSingle().Subject;
        plugin.Id.Should().Be("fixture.exports");
        plugin.SubjectKinds.Should().ContainSingle(contribution =>
            contribution.Kind == "eco:fixture-exports"
            && contribution.DisplayName == "Fixture Export Ecosystem"
            && contribution.Aspects.SequenceEqual(
                new[]
                {
                    Aspects.Reconcilable.Value,
                    Aspects.Launchable.Value,
                    Aspects.Snapshotable.Value,
                    Aspects.Presentable.Value,
                }));
        plugin.Sources.Should().ContainSingle(contribution =>
            contribution.Kind == "net"
            && contribution.Prefix == "https://fixture.example/"
            && contribution.Purpose == "Fixture source");
        plugin.Exports.Should().Equal(
            GuestPluginExportNames.StorageBoundary,
            GuestPluginExportNames.Reconcilable,
            GuestPluginExportNames.Launchable,
            GuestPluginExportNames.Snapshotable,
            GuestPluginExportNames.Presentable);

        using var document = JsonDocument.Parse(runtime.GetRegistrationSnapshotJson());
        var root = document.RootElement.GetProperty("plugins")[0];
        root.GetProperty("subjectKinds")[0].GetProperty("kind").GetString()
            .Should().Be("eco:fixture-exports");
        root.GetProperty("sources")[0].GetProperty("prefix").GetString()
            .Should().Be("https://fixture.example/");
        root.GetProperty("exports").EnumerateArray().Select(item => item.GetString())
            .Should().Equal(plugin.Exports);
    }

    [Fact]
    public async Task Snapshot_ModuleWithoutVocabularyContributionsStillRegisters()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            TestSupport.Config(temp).ToJson(),
            new FakeHostTransport());

        var plugin = runtime.GetRegistrationSnapshot().Plugins.Should().ContainSingle().Subject;
        plugin.SubjectKinds.Should().BeEmpty();
        plugin.Sources.Should().BeEmpty();
        plugin.Exports.Should().BeEmpty();
        runtime.Groups.Should().Contain(group => group.Name == "fixture");
    }

    [Fact]
    public async Task ExportedCapabilities_InvokeGuestPluginAndValidateResults()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            ExportConfig(temp).ToJson(),
            transport);

        var boundary = TestSupport.SuccessValue(await runtime.InvokePluginExportJsonAsync(
            Request("storageBoundary", "describe", "ok")));
        boundary.GetProperty("writableRoots")[0].GetProperty("target").GetString()
            .Should().Be(temp.State);
        boundary.GetProperty("writableRoots")[0].GetProperty("custody").GetString()
            .Should().Be("Owned");
        boundary.GetProperty("sealedSubtrees")[0].GetProperty("reason").GetString()
            .Should().Be("fixture-seal");

        var launch = TestSupport.SuccessValue(await runtime.InvokePluginExportJsonAsync(
            Request("launchable", "describe", "ok", request: new LaunchRequest())));
        launch.GetProperty("executable").GetString()
            .Should().Be(Path.Combine(temp.State, "launcher"));
        launch.GetProperty("workingArea").GetString().Should().Be(temp.State);
        launch.GetProperty("ownership").GetString().Should().Be("Platform");

        var plan = TestSupport.SuccessValue(await runtime.InvokePluginExportJsonAsync(
            Request("snapshotable", "describe", "ok")));
        plan.GetProperty("targets")[0].GetString().Should().Be(Path.Combine(temp.State, "saves"));
        plan.GetProperty("custody").GetString().Should().Be("Owned");
        plan.GetProperty("verification").GetString().Should().Be("ByteExact");
        plan.GetProperty("excluded")[0].GetProperty("reason").GetString()
            .Should().Be("fixture exclusion");

        var fields = TestSupport.SuccessValue(await runtime.InvokePluginExportJsonAsync(
            Request("presentable", "describe", "ok")));
        fields.GetArrayLength().Should().Be(2);
        fields[0].GetProperty("name").GetString().Should().Be("fixture.root");
        fields[0].GetProperty("type").GetString().Should().Be("string");

        foreach (var (capability, method, subjectId) in new[]
                 {
                     ("storageBoundary", "describe", "null-boundary"),
                     ("storageBoundary", "describe", "foreign-root"),
                     ("storageBoundary", "describe", "relative-root"),
                     ("storageBoundary", "describe", "bad-target"),
                     ("launchable", "describe", "invalid-description"),
                     ("launchable", "describe", "dangerous-env"),
                     ("snapshotable", "describe", "invalid-snapshot"),
                     ("presentable", "describe", "invalid-presentable"),
                 })
        {
            var request = Request(
                capability,
                method,
                subjectId,
                request: capability == "launchable" ? new LaunchRequest() : null);
            TestSupport.ShouldFail(
                await runtime.InvokePluginExportJsonAsync(request),
                "guest.invalid-result");
        }

        TestSupport.ShouldFail(
            await runtime.InvokePluginExportJsonAsync("""
                {"pluginId":"fixture.exports","capability":"storageBoundary","method":"describe",
                 "subject":{"kind":"eco:fixture-exports","id":"ok"},"unexpected":true}
                """),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokePluginExportJsonAsync("""
                {"pluginId":"missing.plugin","capability":"storageBoundary","method":"describe",
                 "subject":{"kind":"eco:fixture-exports","id":"ok"}}
                """),
            "plugin.not-found");
        TestSupport.ShouldFail(
            await runtime.InvokePluginExportJsonAsync("""
                {"pluginId":"fixture.exports","capability":"unknown","method":"describe",
                 "subject":{"kind":"eco:fixture-exports","id":"ok"}}
                """),
            "request.invalid");
    }

    [Fact]
    public async Task LaunchableStart_ForwardsOpaqueStarterTokenAndProcessSpec()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport().On("launchable.process-start", _ =>
        {
            return Success(new ProcessOutcome(
                true,
                true,
                0,
                "started",
                null,
                null,
                TimeSpan.FromSeconds(1),
                ProcessId: 77));
        });
        await using var runtime = await GuestModuleRuntime.StartAsync(
            ExportConfig(temp).ToJson(),
            transport);

        var request = Request(
            "launchable",
            "start",
            "ok",
            request: new LaunchRequest(),
            approved: new LaunchDescription(
                Path.Combine(temp.State, "launcher"),
                ["--start"],
                temp.State,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["game"] = temp.State },
                new Dictionary<string, SecretRef>(StringComparer.Ordinal),
                ProcessOwnership.Platform,
                "fixture caveat")
            {
                Environment = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["FIXTURE_FLAG"] = "1",
                },
            },
            starterToken: "starter-token-1");

        var outcome = TestSupport.SuccessValue(
            await runtime.InvokePluginExportJsonAsync(request));
        outcome.GetProperty("started").GetBoolean().Should().BeTrue();
        outcome.GetProperty("processId").GetInt32().Should().Be(77);

        var calls = transport.Calls.Should().ContainSingle(call =>
            call.Operation == "launchable.process-start").Subject;
        calls.ResourceId.Should().Be("starter-token-1");
        using var spec = JsonDocument.Parse(calls.Arguments);
        spec.RootElement.GetProperty("executable").GetString()
            .Should().Be(Path.Combine(temp.State, "launcher"));
        spec.RootElement.GetProperty("waitForExit").GetBoolean().Should().BeTrue();
        spec.RootElement.GetProperty("ownership").GetString().Should().Be("Platform");
    }

    [Fact]
    public async Task ProcessSessionsStart_ForwardsStrictSpecAndReturnsSession()
    {
        using var temp = new TempRoot();
        var calls = new List<HostCall>();
        var transport = new FakeHostTransport()
            .On("process-session.start", arguments =>
            {
                calls.Add(new HostCall("process-session.start", null, arguments));
                return Success(new
                {
                    id = "proc-1",
                    processId = 42,
                    hasExited = false,
                    exitCode = (int?)null,
                });
            })
            .On("process-session.stop", _ => GuestHostReplyCodec.Serialize(
                new GuestHostCallReply(true, null)));
        await using var runtime = await GuestModuleRuntime.StartAsync(
            ExportConfig(temp).ToJson(),
            transport);

        var reply = TestSupport.SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture-exports.process","values":{"allow-process":true}}"""));
        reply.GetProperty("payload").GetProperty("sessionId").GetString().Should().Be("proc-1");

        var start = calls.Should().ContainSingle().Subject;
        using var spec = JsonDocument.Parse(start.Arguments);
        spec.RootElement.GetProperty("executable").GetString()
            .Should().Be(Path.Combine(temp.State, "launcher"));
        spec.RootElement.GetProperty("arguments")[0].GetString().Should().Be("--serve");
        spec.RootElement.GetProperty("workingDirectory").GetString().Should().Be(temp.State);
    }

    private static string Request(
        string capability,
        string method,
        string subjectId,
        LaunchRequest? request = null,
        LaunchDescription? approved = null,
        string? starterToken = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["pluginId"] = "fixture.exports",
            ["capability"] = capability,
            ["method"] = method,
            ["subject"] = new { kind = "eco:fixture-exports", id = subjectId },
        };
        if (request is not null)
            payload["request"] = request;
        if (approved is not null)
            payload["approved"] = approved;
        if (starterToken is not null)
            payload["starterToken"] = starterToken;
        return JsonSerializer.Serialize(payload, TestSupport.Json);
    }

    private static string Success(object value) =>
        GuestHostReplyCodec.Serialize(new GuestHostCallReply(
            true,
            JsonSerializer.SerializeToElement(
                value,
                value.GetType(),
                TestSupport.Json)));
}
