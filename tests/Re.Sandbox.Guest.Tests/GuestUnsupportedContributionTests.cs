using System.Text.Json;
using FluentAssertions;
using Re.Sandbox.Guest;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestUnsupportedContributionTests
{
    private static GuestBootstrapConfig UnsupportedContributionConfig(TempRoot temp) =>
        TestSupport.Config(
            temp,
            entry: "Re.Sandbox.Guest.Fixture.UnsupportedContributionFixtureModule",
            moduleId: "fixture-unsupported-contributions");

    [Fact]
    public async Task Snapshot_ClassifiesHostUnsupportedContributionsAndRetainsRecordedSummaries()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            UnsupportedContributionConfig(temp).ToJson(),
            new FakeHostTransport());

        var recorded = runtime.RecordedContributions;
        recorded.Should().Contain(item =>
            item.Kind == "attachment" && item.Id == "fixture.unsupported.plugin");
        recorded.Should().Contain(item =>
            item.Kind == "accountProvider" && item.Id == "fixture.unsupported.account");
        recorded.Should().Contain(item =>
            item.Kind == "shareGame" && item.Id == "eco:fixture-unsupported-share");
        recorded.Should().Contain(item =>
            item.Kind == "launchExtension" && item.Id == "fixture.unsupported.extension");
        recorded.Should().Contain(item =>
            item.Kind == "storeIntegration" && item.Id == "fixture-store");
        recorded.Should().Contain(item =>
            item.Kind == "contentSortProvider" && item.Id == "eco:fixture-unsupported-sort");
        recorded.Should().Contain(item =>
            item.Kind == "doctorProbe" && item.Id == "fixture.unsupported.doctor");
        recorded.Should().NotContain(item => item.Kind == "daemonHandler");

        var unsupported = runtime.UnsupportedContributions;
        unsupported.Should().Contain(item =>
            item.Kind == "accountProvider" && item.Id == "fixture.unsupported.account");
        unsupported.Should().Contain(item =>
            item.Kind == "storeIntegration" && item.Id == "fixture-store");
        unsupported.Should().Contain(item =>
            item.Kind == "daemonHandler" && item.Id == "fixture.unsupported.daemon");
        unsupported.Should().NotContain(item => item.Kind == "attachment");
        unsupported.Should().NotContain(item => item.Kind == "shareGame");
        unsupported.Should().NotContain(item => item.Kind == "launchExtension");
        unsupported.Should().NotContain(item => item.Kind == "contentSortProvider");
        unsupported.Should().NotContain(item => item.Kind == "doctorProbe");

        var snapshot = runtime.GetRegistrationSnapshot();
        var extension = snapshot.LaunchExtensions.Should().ContainSingle().Subject;
        extension.Index.Should().Be(0);
        extension.Id.Should().Be("fixture.unsupported.extension");
        var extended = TestSupport.SuccessValue(
            await runtime.InvokeLaunchExtensionJsonAsync("""
                {"index":0,"method":"extend",
                 "context":{"target":{"subject":"eco:fixture","kind":"eco"},
                   "subject":{"kind":"eco:fixture","id":"one"},"request":{},"gameId":"eco:fixture"},
                 "description":{"executable":"/tmp/game","arguments":["--start"],
                   "workingArea":"/tmp","areas":{},"secrets":{},"ownership":"Platform","caveat":"base"}}
                """));
        extended.GetProperty("arguments").EnumerateArray().Select(item => item.GetString())
            .Should().Contain("fixture-unsupported-extended");
        extended.GetProperty("caveat").GetString().Should().Be("fixture unsupported extension");
        var prepared = TestSupport.SuccessValue(
            await runtime.InvokeLaunchExtensionJsonAsync("""
                {"index":0,"method":"prepare",
                 "context":{"target":{"subject":"eco:fixture","kind":"eco"},
                   "subject":{"kind":"eco:fixture","id":"one"},"request":{},"gameId":"eco:fixture"},
                 "description":{"executable":"/tmp/game","arguments":["--start"],
                   "workingArea":"/tmp","areas":{},"secrets":{},"ownership":"Platform","caveat":"base"}}
                """));
        prepared.ValueKind.Should().Be(JsonValueKind.True);

        var share = snapshot.ShareGames.Should().ContainSingle().Subject;
        share.GameId.Should().Be("eco:fixture-unsupported-share");
        share.DisplayName.Should().Be("Unsupported Fixture Share");
        share.PayloadContract.Should().BeNull(
            "an adapter without IShareGamePayloadContract must not invent a contract");
        var attachment = snapshot.Attachments.Should().ContainSingle().Subject;
        attachment.PluginId.Should().Be("fixture.unsupported.plugin");
        attachment.Kind.Should().Be(GuestAttachmentKinds.Custom);
        attachment.TargetId.Should().BeNull();

        var json = runtime.GetRegistrationSnapshotJson();
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        root.GetProperty("recordedContributions").EnumerateArray().Should().Contain(item =>
            item.GetProperty("kind").GetString() == "contentSortProvider"
            && item.GetProperty("id").GetString() == "eco:fixture-unsupported-sort");
        root.GetProperty("recordedContributions").EnumerateArray().Should().Contain(item =>
            item.GetProperty("kind").GetString() == "doctorProbe"
            && item.GetProperty("id").GetString() == "fixture.unsupported.doctor");
        root.GetProperty("unsupportedContributions").EnumerateArray().Should().NotContain(item =>
            item.GetProperty("kind").GetString() == "attachment");
        root.GetProperty("unsupportedContributions").EnumerateArray().Should().NotContain(item =>
            item.GetProperty("kind").GetString() == "shareGame");
        root.GetProperty("unsupportedContributions").EnumerateArray().Should().Contain(item =>
            item.GetProperty("kind").GetString() == "storeIntegration"
            && item.GetProperty("id").GetString() == "fixture-store");
        root.GetProperty("unsupportedContributions").EnumerateArray().Should().NotContain(item =>
            item.GetProperty("kind").GetString() == "launchExtension");
        root.GetProperty("unsupportedContributions").EnumerateArray().Should().NotContain(item =>
            item.GetProperty("kind").GetString() == "contentSortProvider");
        root.GetProperty("launchExtensions").EnumerateArray().Should().ContainSingle(item =>
            item.GetProperty("index").GetInt32() == 0
            && item.GetProperty("id").GetString() == "fixture.unsupported.extension");

        var roundtrip = JsonSerializer.Deserialize<GuestRegistrationSnapshot>(
            json,
            TestSupport.Json);
        roundtrip.Should().NotBeNull();
        roundtrip!.ModuleId.Should().Be("fixture-unsupported-contributions");
        roundtrip.RecordedContributions.Should().BeEquivalentTo(recorded);
        roundtrip.UnsupportedContributions.Should().BeEquivalentTo(unsupported);
        roundtrip.LaunchExtensions.Should().BeEquivalentTo(snapshot.LaunchExtensions);
    }
}
