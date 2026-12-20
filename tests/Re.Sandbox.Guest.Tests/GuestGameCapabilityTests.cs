using System.Text.Json;
using FluentAssertions;
using Re.Product;
using Re.Sandbox.Guest;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestGameCapabilityTests
{
    private static GuestBootstrapConfig CapabilityConfig(TempRoot temp) =>
        TestSupport.Config(
            temp,
            entry: "Re.Sandbox.Guest.Fixture.CapabilityFixtureModule",
            moduleId: "fixture-capabilities");

    [Fact]
    public async Task Snapshot_ReportsCapabilitiesAndMetadataFromActualGameObjects()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            CapabilityConfig(temp).ToJson(),
            new FakeHostTransport());

        var snapshot = runtime.GetRegistrationSnapshot();
        var capable = snapshot.Games.Should().ContainSingle(game => game.Id == "eco:capability").Subject;
        capable.DisplayName.Should().Be("Capability Game");
        capable.Capabilities.Should().Equal(
            GuestCapabilityNames.Update,
            GuestCapabilityNames.Verify,
            GuestCapabilityNames.Diagnostics,
            GuestCapabilityNames.Capture,
            GuestCapabilityNames.ExternalStore);
        capable.RequiresCurrentVersion.Should().BeTrue();
        capable.ExternalStores.Should().Equal("steam", "hoyoplay");

        var plain = snapshot.Games.Should().ContainSingle(game => game.Id == "eco:capability-plain").Subject;
        plain.Capabilities.Should().BeEmpty();
        plain.RequiresCurrentVersion.Should().BeFalse();
        plain.ExternalStores.Should().BeEmpty();

        using var document = JsonDocument.Parse(runtime.GetRegistrationSnapshotJson());
        var capableJson = document.RootElement.GetProperty("games")
            .EnumerateArray()
            .Single(game => game.GetProperty("id").GetString() == "eco:capability");
        capableJson.GetProperty("capabilities")
            .EnumerateArray()
            .Select(item => item.GetString())
            .Should()
            .Equal(
                GuestCapabilityNames.Update,
                GuestCapabilityNames.Verify,
                GuestCapabilityNames.Diagnostics,
                GuestCapabilityNames.Capture,
                GuestCapabilityNames.ExternalStore);
        capableJson.GetProperty("requiresCurrentVersion").GetBoolean().Should().BeTrue();
        capableJson.GetProperty("externalStores")
            .EnumerateArray()
            .Select(item => item.GetString())
            .Should()
            .Equal("steam", "hoyoplay");

        var plainJson = document.RootElement.GetProperty("games")
            .EnumerateArray()
            .Single(game => game.GetProperty("id").GetString() == "eco:capability-plain");
        plainJson.GetProperty("capabilities").GetArrayLength().Should().Be(0);
        plainJson.GetProperty("requiresCurrentVersion").GetBoolean().Should().BeFalse();
        plainJson.GetProperty("externalStores").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Invocation_DispatchesEveryKnownCapabilityMethod()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            CapabilityConfig(temp).ToJson(),
            new FakeHostTransport());

        var check = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "update",
            "check",
            "\"default\""));
        check.GetProperty("gameId").GetString().Should().Be("eco:capability");
        check.GetProperty("instanceId").GetString().Should().Be("default");
        check.GetProperty("installedVersion").GetString().Should().Be("1.0");
        check.GetProperty("availableVersion").GetString().Should().Be("2.0");
        check.GetProperty("available").GetBoolean().Should().BeTrue();
        check.GetProperty("mandatory").GetBoolean().Should().BeTrue();
        check.GetProperty("source").GetString().Should().Be("official");
        check.GetProperty("changes")[0].GetString().Should().Be("one");

        var apply = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "update",
            "apply",
            """{"gameId":"eco:capability","instanceId":"default","confirmed":true,"allowDownload":true,"version":"2.0"}"""));
        apply.GetProperty("updated").GetBoolean().Should().BeTrue();
        apply.GetProperty("fromVersion").GetString().Should().Be("1.0");
        apply.GetProperty("toVersion").GetString().Should().Be("2.0");
        apply.GetProperty("steps")[0].GetString().Should().Be("download");
        apply.GetProperty("warnings")[0].GetString().Should().Be("restart-game");

        var verify = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "verify",
            "verify",
            "\"default\""));
        verify.GetProperty("complete").GetBoolean().Should().BeTrue();
        verify.GetProperty("checked").GetInt32().Should().Be(3);
        verify.GetProperty("warnings")[0].GetString().Should().Be("no-hashes");

        var repair = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "verify",
            "repair",
            """{"gameId":"eco:capability","instanceId":"default","confirmed":true,"allowDownload":true}"""));
        repair.GetProperty("repaired").GetInt32().Should().Be(1);
        repair.GetProperty("findings")[0].GetProperty("kind").GetString().Should().Be("missing");
        repair.GetProperty("findings")[0].GetProperty("repaired").GetBoolean().Should().BeTrue();

        var sources = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "diagnostics",
            "listSources",
            "\"default\""));
        sources.GetArrayLength().Should().Be(1);
        sources[0].GetProperty("id").GetString().Should().Be("log");
        sources[0].GetProperty("root").GetString().Should().Be("/var/log");

        var report = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "diagnostics",
            "diagnose",
            """{"instanceId":"default","sourceId":"log","tailLines":50}"""));
        report.GetProperty("gameId").GetString().Should().Be("eco:capability");
        report.GetProperty("instanceId").GetString().Should().Be("default");
        report.GetProperty("findings")[0].GetProperty("code").GetString().Should().Be("capability.test");
        report.GetProperty("warnings")[0].GetString().Should().Be("fixture-warning");

        var roots = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "capture",
            "listRoots",
            """{"instanceId":"default"}"""));
        roots.GetArrayLength().Should().Be(1);
        roots[0].GetProperty("id").GetString().Should().Be("screenshots");
        roots[0].GetProperty("path").GetString().Should().Be("/var/captures");
        roots[0].GetProperty("mediaKind").GetString().Should().Be(CaptureMediaKinds.Image);

        var stores = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "externalStore",
            "stores",
            null));
        stores.EnumerateArray().Select(item => item.GetString()).Should().Equal("steam", "hoyoplay");
    }

    [Fact]
    public async Task Invocation_PreservesTypedErrorsAndBoundsGenericFailures()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            CapabilityConfig(temp).ToJson(),
            new FakeHostTransport());

        var running = await InvokeFailureAsync(runtime, "update", "check", "\"fail\"");
        running.ErrorCode.Should().Be(GameUpdateErrorCodes.GameRunning);
        running.ErrorMessage.Should().Contain("capability fixture game is running");

        var notOwned = await InvokeFailureAsync(
            runtime,
            "update",
            "apply",
            """{"gameId":"eco:capability","instanceId":"fail","confirmed":true}""");
        notOwned.ErrorCode.Should().Be(GameUpdateErrorCodes.NotOwned);
        notOwned.ErrorMessage.Should().Contain("external store owns");

        var generic = await InvokeFailureAsync(
            runtime,
            "update",
            "apply",
            """{"gameId":"eco:capability","instanceId":"throw","confirmed":true}""");
        generic.ErrorCode.Should().Be("game.capability-failed");
        generic.ErrorMessage.Should().Contain("capability apply boom");

        var verify = await InvokeFailureAsync(runtime, "verify", "verify", "\"fail\"");
        verify.ErrorCode.Should().Be(GameUpdateErrorCodes.VerifyFailed);
        verify.ErrorMessage.Should().Contain("Verification refused");

        var repair = await InvokeFailureAsync(
            runtime,
            "verify",
            "repair",
            """{"gameId":"eco:capability","instanceId":"fail","confirmed":true}""");
        repair.ErrorCode.Should().Be(GameUpdateErrorCodes.RepairRequired);
        repair.ErrorMessage.Should().Contain("Repair refused");

        var noInstance = await InvokeFailureAsync(runtime, "diagnostics", "listSources", "\"missing\"");
        noInstance.ErrorCode.Should().Be(DiagnosticErrorCodes.NoInstance);
        noInstance.ErrorMessage.Should().Contain("instance is missing");

        var noSource = await InvokeFailureAsync(
            runtime,
            "diagnostics",
            "diagnose",
            """{"instanceId":"default","sourceId":"bad"}""");
        noSource.ErrorCode.Should().Be(DiagnosticErrorCodes.NoSource);
        noSource.ErrorMessage.Should().Contain("source is missing");

        var noCapture = await InvokeFailureAsync(
            runtime,
            "capture",
            "listRoots",
            """{"instanceId":"fail"}""");
        noCapture.ErrorCode.Should().Be(CaptureErrorCodes.NoSource);
        noCapture.ErrorMessage.Should().Contain("no capture root");
    }

    [Fact]
    public async Task Invocation_RejectsMalformedRequestsMissingCapabilitiesAndCancellation()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            CapabilityConfig(temp).ToJson(),
            new FakeHostTransport());

        TestSupport.ShouldFail(
            await runtime.InvokeGameCapabilityJsonAsync(
                """{"gameId":"eco:missing","capability":"update","method":"check","arguments":[null]}"""),
            "game.not-found");
        TestSupport.ShouldFail(
            await runtime.InvokeGameCapabilityJsonAsync(
                """{"gameId":"eco:capability-plain","capability":"update","method":"check","arguments":[null]}"""),
            "game.capability-missing");
        TestSupport.ShouldFail(
            await runtime.InvokeGameCapabilityJsonAsync(
                """{"gameId":"eco:capability","capability":"unknown","method":"check","arguments":[]}"""),
            "game.capability-unknown");
        TestSupport.ShouldFail(
            await runtime.InvokeGameCapabilityJsonAsync(
                """{"gameId":"eco:capability","capability":"update","method":"bogus","arguments":[]}"""),
            "game.capability-method");
        TestSupport.ShouldFail(
            await runtime.InvokeGameCapabilityJsonAsync(
                """{"gameId":"eco:capability","capability":"update","method":"check","arguments":[]}"""),
            "game.argument-invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeGameCapabilityJsonAsync(
                """{"gameId":"eco:capability","capability":"update","method":"check","arguments":[5]}"""),
            "game.argument-invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeGameCapabilityJsonAsync(
                """{"gameId":"eco:capability","capability":"diagnostics","method":"listSources","arguments":[null]}"""),
            "game.argument-invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeGameCapabilityJsonAsync(
                """{"gameId":"eco:capability","capability":"update","method":"check","arguments":[null],"extra":true}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeGameCapabilityJsonAsync(
                """{"gameId":"eco:capability","gameId":"eco:capability","capability":"update","method":"check","arguments":[null]}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeGameCapabilityJsonAsync("{"),
            "request.invalid");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await FluentActions.Awaiting(() => runtime.InvokeGameCapabilityJsonAsync(
                """{"gameId":"eco:capability","capability":"update","method":"check","arguments":[null]}""",
                cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    private static Task<string> InvokeAsync(
        GuestModuleRuntime runtime,
        string capability,
        string method,
        string? argumentJson)
    {
        var arguments = argumentJson is null ? "[]" : $"[{argumentJson}]";
        return runtime.InvokeGameCapabilityJsonAsync(
            $$"""{"gameId":"eco:capability","capability":"{{capability}}","method":"{{method}}","arguments":{{arguments}}}""");
    }

    private static async Task<GuestHostCallReply> InvokeFailureAsync(
        GuestModuleRuntime runtime,
        string capability,
        string method,
        string argumentJson)
    {
        var reply = TestSupport.Reply(await InvokeAsync(runtime, capability, method, argumentJson));
        reply.Ok.Should().BeFalse();
        return reply;
    }
}
