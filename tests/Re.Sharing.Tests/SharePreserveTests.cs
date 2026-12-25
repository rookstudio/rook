using System.Net;
using FluentAssertions;
using Re.Product;
using Re.Product.Sharing;
using Re.Sharing;
using Re.Testing;

namespace Re.Sharing.Tests;

public sealed class SharePreserveTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-sharing-preserve", Guid.NewGuid().ToString("n"));

    public SharePreserveTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            TestDirectory.Delete(_root);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task PreserveOptInIsPerProfileAndHonoredByAutomaticAndManualUpdates()
    {
        var feed = Feed("feed");
        var ownerGame = new FakeShareGame();
        var owner = Manager("owner", ownerGame);
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        await owner.PublishAsync(created.Id, feed);

        var optInGame = new FakeShareGame();
        var optIn = Manager("opt-in", optInGame);
        var optedIn = await optIn.ImportAsync(
            feed,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                Follow: true)
            {
                PreserveLocalAdditions = true,
            });
        optedIn.Record.PreserveLocalAdditions.Should().BeTrue();
        optInGame.LocalExtras.Add("local/ultrawide");
        optInGame.MutateLocalState();
        (await optIn.SetAutoApplyAsync(optedIn.Record.Id, true)).AutoApply.Should().BeTrue();
        (await optIn.AutoApplyAvailableAsync(optedIn.Record.Id)).Should().BeTrue();

        var optOutGame = new FakeShareGame();
        var optOut = Manager("opt-out", optOutGame);
        var optedOut = await optOut.ImportAsync(
            feed,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                Follow: true));
        optedOut.Record.PreserveLocalAdditions.Should().BeFalse();
        optOutGame.LocalExtras.Add("local/ultrawide");
        optOutGame.MutateLocalState();

        await owner.RefreshAsync(created.Id);
        await owner.PublishAsync(created.Id, feed);

        var automatic = await optIn.SyncAsync(autoApplyOnly: true);
        automatic.Items.Should().ContainSingle()
            .Which.Status.Should().Be(ShareStatuses.Updated);
        var automaticApply = optInGame.LastApply!;
        automaticApply.PreserveLocalAdditions.Should().BeTrue();
        automaticApply.Previous.Should().NotBeNull();
        automaticApply.Previous!.Revision.Should().Be(1);
        var automaticPreview = optInGame.LastPreview!;
        automaticPreview.PreserveLocalAdditions.Should().BeTrue();
        automaticPreview.Previous.Should().NotBeNull();

        var blocked = await optOut.SyncAsync();
        blocked.Items.Should().ContainSingle()
            .Which.Status.Should().Be(ShareStatuses.LocalChanges);
        optOutGame.ApplyCount.Should().Be(1);
        (await optOut.RequireAsync(optedOut.Record.Id))
            .Document.Revision.Should().Be(1);

        await owner.RefreshAsync(created.Id);
        await owner.PublishAsync(created.Id, feed);
        var manual = await optIn.SyncAsync();
        manual.Items.Should().ContainSingle()
            .Which.Status.Should().Be(ShareStatuses.Updated);
        var manualApply = optInGame.LastApply!;
        manualApply.Force.Should().BeFalse();
        manualApply.Previous!.Revision.Should().Be(2);
        (await optIn.RequireAsync(optedIn.Record.Id))
            .Document.Revision.Should().Be(3);
    }

    [Fact]
    public async Task PreserveConflictsStopUpdatesAndForceDoesNotBypassThem()
    {
        var feed = Feed("feed-conflict");
        var ownerGame = new FakeShareGame();
        var owner = Manager("owner-conflict", ownerGame);
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        await owner.PublishAsync(created.Id, feed);

        var followerGame = new FakeShareGame();
        var follower = Manager("follower-conflict", followerGame);
        var imported = await follower.ImportAsync(
            feed,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                Follow: true,
                AutoApply: true)
            {
                PreserveLocalAdditions = true,
            });
        followerGame.PreserveConflict = true;
        await owner.RefreshAsync(created.Id);
        await owner.PublishAsync(created.Id, feed);

        var automatic = await follower.SyncAsync(autoApplyOnly: true, force: true);
        automatic.Succeeded.Should().BeFalse();
        automatic.Items.Should().ContainSingle()
            .Which.Status.Should().Be(ShareStatuses.PreserveConflict);
        followerGame.ApplyCount.Should().Be(1);
        (await follower.RequireAsync(imported.Record.Id))
            .Document.Revision.Should().Be(1);

        var manual = await follower.SyncAsync(force: true);
        manual.Items.Should().ContainSingle()
            .Which.Status.Should().Be(ShareStatuses.PreserveConflict);

        var reimport = () => follower.ImportAsync(
            feed,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                Follow: true,
                Force: true));
        await reimport.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.PreserveConflict);
        followerGame.ApplyCount.Should().Be(1);

        // An apply-time conflict (checked after preview) still must not be bypassed by force.
        var lateGame = new FakeShareGame();
        var late = Manager("late-conflict", lateGame);
        var lateImported = await late.ImportAsync(
            feed,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                Follow: true)
            {
                PreserveLocalAdditions = true,
            });
        var lateRevision = lateImported.Record.Document.Revision;
        await owner.RefreshAsync(created.Id);
        await owner.PublishAsync(created.Id, feed);
        lateGame.PreserveApplyConflict = true;

        var lateResult = await late.SyncAsync(force: true);
        lateResult.Items.Should().ContainSingle()
            .Which.Status.Should().Be(ShareStatuses.PreserveConflict);
        (await late.RequireAsync(lateImported.Record.Id))
            .Document.Revision.Should().Be(lateRevision);
    }

    [Fact]
    public async Task UnknownTargetAndUnsupportedAdapterStopPreservingWithStableCodes()
    {
        var feed = Feed("feed-unknown");
        var ownerGame = new FakeShareGame();
        var owner = Manager("owner-unknown", ownerGame);
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        await owner.PublishAsync(created.Id, feed);

        var unknownGame = new FakeShareGame();
        var unknown = Manager("unknown-target", unknownGame);
        var imported = await unknown.ImportAsync(
            feed,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                Follow: true)
            {
                PreserveLocalAdditions = true,
            });
        unknownGame.FingerprintUnknown = true;
        await owner.RefreshAsync(created.Id);
        await owner.PublishAsync(created.Id, feed);

        var blocked = await unknown.SyncAsync(force: true);
        blocked.Items.Should().ContainSingle().Which.Status
            .Should().Be(ShareStatuses.PreserveConflict);
        blocked.Items[0].Detail.Should().Contain("unknown");
        unknownGame.ApplyCount.Should().Be(1);

        unknownGame.FingerprintUnknown = false;
        var reenabled = await unknown.SetPreserveLocalAdditionsAsync(
            imported.Record.Id, enabled: false);
        reenabled.PreserveLocalAdditions.Should().BeFalse();
        unknownGame.FingerprintUnknown = true;
        var enableUnknown = () => unknown.SetPreserveLocalAdditionsAsync(
            imported.Record.Id, enabled: true);
        await enableUnknown.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.PreserveConflict);

        var unsupportedGame = new FakeShareGame { SupportsLocalAdditions = false };
        var unsupported = Manager("unsupported", unsupportedGame);
        var plain = await unsupported.ImportAsync(
            feed,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                Follow: true));
        var enableUnsupported = () => unsupported.SetPreserveLocalAdditionsAsync(
            plain.Record.Id, enabled: true);
        await enableUnsupported.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.PreserveUnsupported);

        var code = (await owner.CodeAsync(created.Id)).Code;
        var preview = await unsupported.PreviewAsync(code);
        preview.Preview.PreserveLocalAdditionsSupported.Should().BeFalse();
        var preservePreview = () => unsupported.PreviewAsync(
            code,
            new SharePreviewOptions { PreserveLocalAdditions = true });
        await preservePreview.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.PreserveUnsupported);

        var freshGame = new FakeShareGame { SupportsLocalAdditions = false };
        var fresh = Manager("unsupported-import", freshGame);
        var preserveImport = () => fresh.ImportAsync(
            code,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All)
            {
                PreserveLocalAdditions = true,
            });
        await preserveImport.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.PreserveUnsupported);
        freshGame.ApplyCount.Should().Be(0);
    }

    [Fact]
    public async Task PreservePolicyParticipatesInPreviewPlanIdentity()
    {
        var owner = Manager("owner-plan", new FakeShareGame());
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        var code = (await owner.CodeAsync(created.Id)).Code;

        var game = new FakeShareGame();
        var follower = Manager("plan-follower", game);
        var plain = await follower.PreviewAsync(
            code, new SharePreviewOptions { PreserveLocalAdditions = false });
        var preserving = await follower.PreviewAsync(
            code, new SharePreviewOptions { PreserveLocalAdditions = true });
        preserving.PlanId.Should().NotBe(plain.PlanId);
        preserving.Preview.PreserveLocalAdditionsSupported.Should().BeTrue();

        var wrongPlan = () => follower.ImportAsync(
            code,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                ExpectedPlanId: plain.PlanId)
            {
                PreserveLocalAdditions = true,
            });
        await wrongPlan.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.PlanChanged);

        var imported = await follower.ImportAsync(
            code,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                ExpectedPlanId: preserving.PlanId)
            {
                PreserveLocalAdditions = true,
            });
        imported.Record.PreserveLocalAdditions.Should().BeTrue();
        var planApply = game.LastApply!;
        planApply.PreserveLocalAdditions.Should().BeTrue();
        planApply.Previous.Should().BeNull();
    }

    [Fact]
    public async Task UpdatesForTwoDistinctGamesDoNotInterfere()
    {
        var feedA = Feed("feed-game-a");
        var feedB = Feed("feed-game-b");
        var ownerGameA = new FakeShareGame("eco:alpha", "Alpha Game");
        var ownerGameB = new FakeShareGame("eco:beta", "Beta Game");
        var owner = Manager("owner-games", ownerGameA, ownerGameB);
        var createdA = await owner.CreateAsync("eco:alpha", "demo", "AlphaCoop", null, null, false);
        var createdB = await owner.CreateAsync("eco:beta", "demo", "BetaCoop", null, null, false);
        await owner.PublishAsync(createdA.Id, feedA);
        await owner.PublishAsync(createdB.Id, feedB);

        var followerGameA = new FakeShareGame("eco:alpha", "Alpha Game");
        var followerGameB = new FakeShareGame("eco:beta", "Beta Game");
        var follower = Manager("follower-games", followerGameA, followerGameB);
        var importedA = await follower.ImportAsync(
            feedA,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                Follow: true)
            {
                PreserveLocalAdditions = true,
            });
        var importedB = await follower.ImportAsync(
            feedB,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                Follow: true)
            {
                PreserveLocalAdditions = true,
            });
        followerGameA.LocalExtras.Add("alpha/extra");
        followerGameB.LocalExtras.Add("beta/extra");
        followerGameA.MutateLocalState();
        followerGameB.MutateLocalState();
        followerGameA.PreserveConflict = true;

        await owner.RefreshAsync(createdA.Id);
        await owner.PublishAsync(createdA.Id, feedA);
        await owner.RefreshAsync(createdB.Id);
        await owner.PublishAsync(createdB.Id, feedB);

        var sync = await follower.SyncAsync(force: true);
        sync.Items.Should().HaveCount(2);
        sync.Items.Single(item => item.ProfileId == importedA.Record.Id).Status
            .Should().Be(ShareStatuses.PreserveConflict);
        sync.Items.Single(item => item.ProfileId == importedB.Record.Id).Status
            .Should().Be(ShareStatuses.Updated);
        (await follower.RequireAsync(importedA.Record.Id)).Document.Revision.Should().Be(1);
        var updatedB = await follower.RequireAsync(importedB.Record.Id);
        updatedB.Document.Revision.Should().Be(2);
        updatedB.PreserveLocalAdditions.Should().BeTrue();
        followerGameA.ApplyCount.Should().Be(1);
        followerGameB.ApplyCount.Should().Be(2);
        var updatedBApply = followerGameB.LastApply!;
        updatedBApply.Previous.Should().NotBeNull();
        updatedBApply.Previous!.Revision.Should().Be(1);

        followerGameA.PreserveConflict = false;
        var retry = await follower.SyncAsync();
        retry.Items.Single(item => item.ProfileId == importedA.Record.Id).Status
            .Should().Be(ShareStatuses.Updated);
        retry.Items.Single(item => item.ProfileId == importedB.Record.Id).Status
            .Should().Be(ShareStatuses.Current);
        followerGameA.ApplyCount.Should().Be(2);
        followerGameB.ApplyCount.Should().Be(2);
    }

    private string Feed(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private ShareManager Manager(string name, params IShareGame[] games)
    {
        var registry = new ShareGameRegistry();
        foreach (var game in games)
            registry.Add(game);
        var root = Path.Combine(_root, name);
        Directory.CreateDirectory(root);
        return new ShareManager(
            registry,
            new InMemoryStore(),
            root,
            new HttpClient(new NoNetworkHandler()));
    }

    private sealed class NoNetworkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
    }
}
