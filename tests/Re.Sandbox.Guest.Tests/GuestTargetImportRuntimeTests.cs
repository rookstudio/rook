using FluentAssertions;
using Re.Sandbox.Guest;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestTargetImportRuntimeTests
{
    private static GuestBootstrapConfig Config(TempRoot temp) =>
        TestSupport.Config(
            temp,
            entry: "Re.Sandbox.Guest.Fixture.BroadCapabilityFixtureModule",
            moduleId: "fixture-broad");

    private static async Task<GuestHostCallReply> InvokeCreateAsync(
        GuestModuleRuntime runtime,
        string requestJson)
    {
        var json = await runtime.InvokeGameCapabilityJsonAsync(
            $$"""
              {"gameId":"eco:broad","capability":"targetLifecycle","method":"create","arguments":[{{requestJson}}]}
              """);
        return TestSupport.Reply(json);
    }

    [Fact]
    public async Task Sandboxed_target_lifecycle_refuses_archive_paths_and_download_grants()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(),
            new FakeHostTransport());

        var path = await InvokeCreateAsync(
            runtime,
            """{"name":"Imported","kind":"Instance","importPath":"/tmp/pack.mrpack"}""");
        path.Ok.Should().BeFalse();
        path.ErrorCode.Should().Be("game.argument-invalid");

        var download = await InvokeCreateAsync(
            runtime,
            """{"name":"Imported","allowDownload":true}""");
        download.Ok.Should().BeFalse();
        download.ErrorCode.Should().Be("game.argument-invalid");

        var plain = await InvokeCreateAsync(runtime, """{"name":"Plain"}""");
        plain.Ok.Should().BeTrue(plain.ErrorMessage);
    }
}
