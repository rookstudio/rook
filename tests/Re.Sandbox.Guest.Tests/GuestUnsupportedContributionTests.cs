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
            item.Kind == "attachment" && item.Id == "fixture.unsupported.plugin");
        unsupported.Should().Contain(item =>
            item.Kind == "accountProvider" && item.Id == "fixture.unsupported.account");
        unsupported.Should().Contain(item =>
            item.Kind == "shareGame" && item.Id == "eco:fixture-unsupported-share");
        unsupported.Should().Contain(item =>
            item.Kind == "launchExtension" && item.Id == "fixture.unsupported.extension");
        unsupported.Should().Contain(item =>
            item.Kind == "storeIntegration" && item.Id == "fixture-store");
        unsupported.Should().Contain(item =>
            item.Kind == "daemonHandler" && item.Id == "fixture.unsupported.daemon");
        unsupported.Should().NotContain(item => item.Kind == "contentSortProvider");
        unsupported.Should().NotContain(item => item.Kind == "doctorProbe");

        var json = runtime.GetRegistrationSnapshotJson();
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        root.GetProperty("recordedContributions").EnumerateArray().Should().Contain(item =>
            item.GetProperty("kind").GetString() == "contentSortProvider"
            && item.GetProperty("id").GetString() == "eco:fixture-unsupported-sort");
        root.GetProperty("recordedContributions").EnumerateArray().Should().Contain(item =>
            item.GetProperty("kind").GetString() == "doctorProbe"
            && item.GetProperty("id").GetString() == "fixture.unsupported.doctor");
        root.GetProperty("unsupportedContributions").EnumerateArray().Should().Contain(item =>
            item.GetProperty("kind").GetString() == "attachment"
            && item.GetProperty("id").GetString() == "fixture.unsupported.plugin");
        root.GetProperty("unsupportedContributions").EnumerateArray().Should().Contain(item =>
            item.GetProperty("kind").GetString() == "storeIntegration"
            && item.GetProperty("id").GetString() == "fixture-store");
        root.GetProperty("unsupportedContributions").EnumerateArray().Should().NotContain(item =>
            item.GetProperty("kind").GetString() == "contentSortProvider");

        var roundtrip = JsonSerializer.Deserialize<GuestRegistrationSnapshot>(
            json,
            TestSupport.Json);
        roundtrip.Should().NotBeNull();
        roundtrip!.ModuleId.Should().Be("fixture-unsupported-contributions");
        roundtrip.RecordedContributions.Should().BeEquivalentTo(recorded);
        roundtrip.UnsupportedContributions.Should().BeEquivalentTo(unsupported);
    }
}
