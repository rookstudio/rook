using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Module.Sharing;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Sharing;
using Re.Sharing;
using Re.Testing;

namespace Re.Sharing.Tests;

/// <summary>The sharing surface keeps management and capture separate: local reads never touch
/// the network or leak codes/paths/feed URLs, capture happens only through the per-target
/// form ("Share via Rook"), and private exchange actions enforce reviewed revisions, exact source
/// permissions, missing-module guidance and the manager's own consent rules across different
/// games and author/recipient compositions.</summary>
public sealed class ShareSurfaceProviderTests : IDisposable
{
    private static readonly string[] ExpectedActions =
    [
        ShareSurfaceProvider.ListAction,
        ShareSurfaceProvider.PreviewAction,
        ShareSurfaceProvider.PreviewFeedAction,
        ShareSurfaceProvider.ImportAction,
        ShareSurfaceProvider.CodeAction,
        ShareSurfaceProvider.PublishAction,
        ShareSurfaceProvider.SyncAction,
        ShareSurfaceProvider.SetAutoApplyAction,
        ShareSurfaceProvider.SetKeepLocalExtrasAction,
        ShareSurfaceProvider.RefreshAction,
        ShareSurfaceProvider.RemoveAction,
    ];

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-sharing-surface-tests", Guid.NewGuid().ToString("n"));

    public ShareSurfaceProviderTests() => Directory.CreateDirectory(_root);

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
    public async Task ModuleRegistersSharingExchangeAndFormCapabilitiesWithTheDrawnGlyph()
    {
        var services = new ModuleServices();
        var games = new ShareGameRegistry();
        games.Add(new FakeShareGame());
        services.Provide(games);
        services.Provide<IShareConsole>(new SilentShareConsole());
        services.Provide(new ProductPaths(
            Path.Combine(_root, "module", "data"),
            Path.Combine(_root, "module", "config"),
            Path.Combine(_root, "module", "cache")));
        services.Provide(new ModuleOptions(
            false,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal)));
        await using var host = await ModuleTestHost.StartAsync(
            new SharingModule(),
            new ModuleTestHostOptions { Services = services });

        var provider = host.Services.Find<IModuleSurfaceRegistry>()!.Snapshot()
            .Should().ContainSingle(registration =>
                registration.Provider is ShareSurfaceProvider)
            .Which.Provider;
        provider.Should().BeAssignableTo<ISurfaceExchangeProvider>();
        provider.Should().BeAssignableTo<ISurfaceFormProvider>();
        var exchange = (ISurfaceExchangeProvider)provider;
        exchange.Exchanges.Keys.Should().BeEquivalentTo(ExpectedActions);
        exchange.Exchanges[ShareSurfaceProvider.ListAction].Should().BeEmpty();
        exchange.Exchanges[ShareSurfaceProvider.PreviewAction].Should().BeEmpty();
        exchange.Exchanges[ShareSurfaceProvider.CodeAction].Should().BeEmpty();
        exchange.Exchanges[ShareSurfaceProvider.PreviewFeedAction].Should()
            .Equal(SurfaceFormEffects.Network);
        exchange.Exchanges[ShareSurfaceProvider.ImportAction].Should()
            .BeEquivalentTo(new[] { SurfaceFormEffects.Network, SurfaceFormEffects.Write });
        exchange.Exchanges[ShareSurfaceProvider.PublishAction].Should()
            .Equal(SurfaceFormEffects.Write);
        exchange.Exchanges[ShareSurfaceProvider.SyncAction].Should()
            .BeEquivalentTo(new[] { SurfaceFormEffects.Network, SurfaceFormEffects.Write });
        exchange.Exchanges[ShareSurfaceProvider.SetAutoApplyAction].Should()
            .Equal(SurfaceFormEffects.Write);
        exchange.Exchanges[ShareSurfaceProvider.SetKeepLocalExtrasAction].Should()
            .Equal(SurfaceFormEffects.Write);
        exchange.Exchanges[ShareSurfaceProvider.RefreshAction].Should()
            .Equal(SurfaceFormEffects.Write);
        exchange.Exchanges[ShareSurfaceProvider.RemoveAction].Should()
            .Equal(SurfaceFormEffects.Delete);

        var surface = await provider.ReadAsync(CancellationToken.None);
        surface.Id.Should().Be(ShareSurfaceProvider.SurfaceId);
        surface.Title.Should().Be("Sharing");
        surface.Sections.Select(section => section.Id).Should()
            .Equal(ShareSurfaceProvider.OverviewSectionId, ShareSurfaceProvider.GamesSectionId);
        Items(surface).Should().Contain(item => item.GameId == "eco:fake");
        surface.Mounts.Should().NotBeNull();
        var glyph = surface.Mounts!.Should()
            .ContainSingle(mount => mount.Slot == SurfaceSlots.Sidebar).Which.Glyph;
        glyph.Should().Be(new SurfaceGlyph("Folder")
        {
            Outline = "M8 11L16 6M8 13L16 18M2 12C2 8 8 8 8 12C8 16 2 16 2 12Z",
            Detail = "M16 5C16 1 22 1 22 5C22 9 16 9 16 5ZM16 19C16 15 22 15 22 19C22 23 16 23 16 19Z",
            Lift = 1,
        });
        surface.Mounts!.Should().ContainSingle(mount =>
            mount.Slot == SurfaceSlots.GameMenu
            && mount.Title == "Share…"
            && mount.SectionId == ShareSurfaceProvider.GamesSectionId);
        surface.Mounts!.Should().NotContain(mount => mount.Slot == SurfaceSlots.GameTab);
    }

    [Fact]
    public async Task SurfaceReadsLocalStateAndCapturesOnlyThroughTheTargetForm()
    {
        var harness = CreateHarness(registry => registry.Add(new FakeShareGame()));
        var surface = await harness.Provider.ReadAsync(CancellationToken.None);

        harness.Handler.Requests.Should().Be(0, "a surface read has no remote side effects");
        surface.Id.Should().Be(ShareSurfaceProvider.SurfaceId);
        surface.Title.Should().Be("Sharing");
        surface.Version.Should().Be(1);
        surface.Catalog.Should().BeNull();
        surface.Sections.Select(section => section.Id).Should()
            .Equal(ShareSurfaceProvider.OverviewSectionId, ShareSurfaceProvider.GamesSectionId);
        var sidebar = surface.Mounts!.Should()
            .ContainSingle(mount => mount.Slot == SurfaceSlots.Sidebar).Which;
        sidebar.Glyph.Should().NotBeNull();
        surface.Mounts!.Should().NotContain(mount => mount.Slot == SurfaceSlots.GameTab);
        var menu = surface.Mounts!.Should()
            .ContainSingle(mount => mount.Slot == SurfaceSlots.GameMenu).Which;
        menu.Title.Should().Be("Share…");
        menu.SectionId.Should().Be(ShareSurfaceProvider.GamesSectionId);
        menu.Glyph.Should().Be(sidebar.Glyph);

        var items = Items(surface);
        items.Select(item => item.Id).Should().OnlyHaveUniqueItems();
        items.Should().OnlyContain(item => item.Package == null);
        items.Should().Contain(item =>
            item.Id == "sharing.overview.empty" && item.Title == "No shared profiles yet");
        items.Should().Contain(item => item.Subtitle == "1 available to share");
        items.Should().Contain(item =>
            item.Title == "Fake Game" && item.GameId == "eco:fake" && item.Form == null);
        var target = items.Should()
            .ContainSingle(item => item.Title == "Demo Target").Subject;
        target.GameId.Should().Be("eco:fake");
        target.TargetId.Should().Be("demo");
        target.Form.Should().NotBeNull();
        var form = target.Form!;
        form.Submit.Should().Be(ShareSurfaceProvider.CreateSubmit);
        form.Submit.Should().Be("Share via Rook");
        form.Revision!.Should().MatchRegex("^[0-9a-f]{64}$");
        form.Effects.Should().Equal(SurfaceFormEffects.Write);
        form.Fields.Select(field => field.Name).Should().Equal("name", "includeUserFiles");
        form.Fields[0].Type.Should().Be("string");
        form.Fields[0].Default.Should().Be("Demo Target");
        form.Fields[0].ReadOnly.Should().BeFalse();
        form.Fields[1].Type.Should().Be("bool");
        form.Fields[1].Default.Should().Be("false");
        items.Should().NotContain(item =>
            item.Id.StartsWith("sharing.profile.", StringComparison.Ordinal));

        var visible = VisibleText(surface);
        visible.Should().NotContain(harness.Root).And.NotContain("RLSHARE1:");
        var emptyList = Parse(await ExchangeAsync(harness.Provider, ShareSurfaceProvider.ListAction));
        emptyList.GetProperty("profiles").GetArrayLength().Should().Be(0);
        emptyList.GetProperty("targetCount").GetInt32().Should().Be(1);
        emptyList.GetProperty("adapterErrorCount").GetInt32().Should().Be(0);
        emptyList.GetProperty("targetReadFailed").GetBoolean().Should().BeFalse();
        emptyList.GetProperty("recordReadFailed").GetBoolean().Should().BeFalse();
        harness.Handler.Requests.Should().Be(0);

        await FluentActions.Awaiting(() => harness.Provider.SubmitAsync(
                FormRequest(surface, target, form.Revision!, "   ", "false"),
                CancellationToken.None))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "surface.invalid-values");
        await FluentActions.Awaiting(() => harness.Provider.SubmitAsync(
                FormRequest(surface, target, form.Revision!, "Coop", "yes"),
                CancellationToken.None))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "surface.invalid-values");
        await FluentActions.Awaiting(() => harness.Provider.SubmitAsync(
                new SurfaceFormRequest(
                    surface.Id,
                    target.Id,
                    form.Revision!,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["name"] = "Coop",
                        ["includeUserFiles"] = "false",
                        ["extra"] = "1",
                    }),
                CancellationToken.None))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "surface.invalid-values");
        await FluentActions.Awaiting(() => harness.Provider.SubmitAsync(
                new SurfaceFormRequest(
                    "other.surface",
                    target.Id,
                    form.Revision!,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["name"] = "Coop",
                        ["includeUserFiles"] = "false",
                    }),
                CancellationToken.None))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == SurfaceErrorCodes.SurfaceNotFound);
        await FluentActions.Awaiting(() => harness.Provider.SubmitAsync(
                FormRequest(surface, target, new string('0', 64), "Coop", "false"),
                CancellationToken.None))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "surface.stale-revision");
        (await harness.Manager.ListAsync()).Should().BeEmpty();
        harness.Handler.Requests.Should().Be(0);

        await harness.Provider.SubmitAsync(
            FormRequest(surface, target, form.Revision!, "Coop", "false"),
            CancellationToken.None);
        harness.Handler.Requests.Should().Be(0, "capturing a local share never publishes or downloads");
        var created = (await harness.Manager.ListAsync()).Should().ContainSingle().Subject;
        created.Name.Should().Be("Coop");
        created.Role.Should().Be(ShareRole.Owned);
        created.Document.Revision.Should().Be(1);
        created.PublishedPath.Should().BeNull();

        var after = await harness.Provider.ReadAsync(CancellationToken.None);
        var afterItems = Items(after);
        var profileItem = afterItems.Should()
            .ContainSingle(item => item.Id.StartsWith("sharing.profile.", StringComparison.Ordinal))
            .Subject;
        profileItem.GameId.Should().Be("eco:fake");
        profileItem.Form.Should().BeNull();
        profileItem.Title.Should().Be("Coop");
        profileItem.Subtitle.Should().Contain("Owned").And.Contain("not published");
        var groupItem = afterItems.Should()
            .ContainSingle(item =>
                item.Id.StartsWith("sharing.game.", StringComparison.Ordinal)
                && item.GameId == "eco:fake")
            .Subject;
        VisibleText(after).Should().NotContain(harness.Root).And.NotContain("RLSHARE1:");

        var list = Parse(await ExchangeAsync(harness.Provider, ShareSurfaceProvider.ListAction));
        var row = ProfileRow(list, "Coop");
        row.GetProperty("itemId").GetString().Should().Be(groupItem.Id);
        row.GetProperty("openItemId").GetString().Should().Be(groupItem.Id);
        row.GetProperty("role").GetString().Should().Be("owned");
        row.GetProperty("published").GetBoolean().Should().BeFalse();
        row.GetProperty("canPublish").GetBoolean().Should().BeTrue();
        row.GetProperty("canPublishAgain").GetBoolean().Should().BeFalse();
        row.GetProperty("canRefresh").GetBoolean().Should().BeTrue();
        row.GetProperty("canSync").GetBoolean().Should().BeFalse();
        row.GetProperty("canRemove").GetBoolean().Should().BeTrue();
        row.GetProperty("gameInstalled").GetBoolean().Should().BeTrue();
        row.GetProperty("manageModules").GetBoolean().Should().BeFalse();
        row.GetProperty("requiredProviders").EnumerateArray()
            .Should().BeEmpty("FakeShareGame's provider field is ordinary content source metadata, not a required integration");

        harness.Games.Remove("eco:fake");
        await FluentActions.Awaiting(() => harness.Provider.SubmitAsync(
                FormRequest(surface, target, form.Revision!, "Coop 2", "false"),
                CancellationToken.None))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "surface.item-not-found");
        (await harness.Manager.ListAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task EmptyBrokenAndMissingAdapterStatesStayHonestAndActionable()
    {
        var empty = CreateHarness(_ => { });
        var emptySurface = await empty.Provider.ReadAsync(CancellationToken.None);
        emptySurface.Mounts!.Select(mount => mount.Slot).Should().Equal(SurfaceSlots.Sidebar);
        var emptyItems = Items(emptySurface);
        emptyItems.Should().Contain(item =>
            item.Id == "sharing.overview.no-adapters" && item.Title == "No sharing adapters");
        emptyItems.Should().Contain(item => item.Id == "sharing.games.empty");
        emptyItems.Should().OnlyContain(item => item.Form == null && item.GameId == null);

        var brokenRoot = Path.Combine(_root, "adapter-secret-root");
        var broken = CreateHarness(registry => registry.Add(new TestShareGame(
            "eco:broken",
            "Broken Game")
        {
            ListError = new InvalidOperationException("list exploded at " + brokenRoot),
        }));
        var brokenSurface = await broken.Provider.ReadAsync(CancellationToken.None);
        brokenSurface.Mounts!.Select(mount => mount.Slot).Should()
            .Equal([SurfaceSlots.Sidebar], "no capture form means no game action");
        var brokenItems = Items(brokenSurface);
        brokenItems.Should().Contain(item =>
            item.Id == "sharing.overview.target-warning"
            && item.Subtitle!.Contains("1 adapter", StringComparison.Ordinal));
        brokenItems.Should().Contain(item =>
            item.Title == "Broken Game"
            && item.GameId == "eco:broken"
            && item.Subtitle!.Contains("no local targets yet", StringComparison.Ordinal));
        brokenItems.Should().OnlyContain(item => item.Form == null);
        VisibleText(brokenSurface).Should().NotContain(brokenRoot)
            .And.NotContain("list exploded");
        var brokenList = Parse(await ExchangeAsync(broken.Provider, ShareSurfaceProvider.ListAction));
        brokenList.GetProperty("adapterErrorCount").GetInt32().Should().Be(1);
        brokenList.GetRawText().Should().NotContain(brokenRoot).And.NotContain("list exploded");

        var noTargets = CreateHarness(registry => registry.Add(new TestShareGame(
            "eco:empty",
            "Empty Game")
        {
            NoTargets = true,
        }));
        var noTargetsSurface = await noTargets.Provider.ReadAsync(CancellationToken.None);
        Items(noTargetsSurface).Should().Contain(item =>
            item.Id == "sharing.overview.empty"
            && item.Subtitle!.Contains("No local targets", StringComparison.Ordinal));
        Items(noTargetsSurface).Should().Contain(item =>
            item.Title == "Empty Game"
            && item.Subtitle!.Contains("no local targets yet", StringComparison.Ordinal));

        var harness = CreateHarness(registry => registry.Add(new FakeShareGame()));
        await CaptureViaFormAsync(harness, "eco:fake", "Orphan Profile");
        harness.Games.Remove("eco:fake");
        var disabledSurface = await harness.Provider.ReadAsync(CancellationToken.None);
        Items(disabledSurface).Should().Contain(item =>
            item.Title == "Orphan Profile"
            && item.Subtitle!.Contains("game module not installed", StringComparison.Ordinal));
        Items(disabledSurface).Should().Contain(item =>
            item.Title == "Fake Game"
            && item.Subtitle!.Contains("share adapter not installed", StringComparison.Ordinal));
        var disabledRow = ProfileRow(
            Parse(await ExchangeAsync(harness.Provider, ShareSurfaceProvider.ListAction)),
            "Orphan Profile");
        disabledRow.GetProperty("gameInstalled").GetBoolean().Should().BeFalse();
        disabledRow.GetProperty("manageModules").GetBoolean().Should().BeTrue();
        disabledRow.GetProperty("canRefresh").GetBoolean().Should().BeFalse();
        disabledRow.GetProperty("gameName").GetString().Should().Be("Fake Game");
    }

    [Fact]
    public async Task ListRedactsFeedsPathsAndCodesAndReportsPerProfileActions()
    {
        var harness = CreateHarness(registry => registry.Add(
            new FakeShareGame { SupportsLocalAdditions = false }));
        await CaptureViaFormAsync(harness, "eco:fake", "Published Coop");
        await CaptureViaFormAsync(harness, "eco:fake", "Received Coop");
        var received = (await harness.Manager.ListAsync()).Single(record => record.Name == "Received Coop");
        await new ShareStore(harness.Store).SaveAsync(received with
        {
            Role = ShareRole.Followed,
            Policy = PolicyNames.Track,
            Feed = "https://reader:super-secret@feed.example.invalid/private/token.rlshare?token=query-secret",
            AutoApply = false,
        });

        var surface = await harness.Provider.ReadAsync(CancellationToken.None);
        var groupItem = Items(surface).Should()
            .ContainSingle(item =>
                item.Id.StartsWith("sharing.game.", StringComparison.Ordinal)
                && item.GameId == "eco:fake")
            .Subject;
        var publishFile = Path.Combine(_root, "secret-folder", "published-coop.rlshare");
        var publishRow = ProfileRow(
            Parse(await ExchangeAsync(harness.Provider, ShareSurfaceProvider.ListAction)),
            "Published Coop");
        var publishResult = await ExchangeAsync(
            harness.Provider,
            ShareSurfaceProvider.PublishAction,
            publishRow.GetProperty("itemId").GetString()!,
            publishFile,
            options: RowOptions(publishRow),
            revision: publishRow.GetProperty("revision").GetString()!);
        var publishJson = Parse(publishResult);
        publishJson.GetProperty("path").GetString().Should().Be(publishFile);

        var listResult = await ExchangeAsync(harness.Provider, ShareSurfaceProvider.ListAction);
        var listJson = Parse(listResult);
        var raw = listResult.Output!;
        raw.Should().NotContain(harness.Root)
            .And.NotContain("secret-folder")
            .And.NotContain("RLSHARE1:")
            .And.NotContain("super-secret")
            .And.NotContain("query-secret")
            .And.NotContain("/private/token");
        raw.Should().Contain("published-coop.rlshare");
        raw.Should().Contain("feed.example.invalid");

        var publishedRow = ProfileRow(listJson, "Published Coop");
        publishedRow.GetProperty("role").GetString().Should().Be("owned");
        publishedRow.GetProperty("published").GetBoolean().Should().BeTrue();
        publishedRow.GetProperty("publishedRevisionId").GetString()
            .Should().Be(publishedRow.GetProperty("revisionId").GetString());
        publishedRow.GetProperty("publishedName").GetString().Should().Be("published-coop.rlshare");
        publishedRow.GetProperty("hasPublishedDestination").GetBoolean().Should().BeTrue();
        publishedRow.GetProperty("canPublish").GetBoolean().Should().BeTrue();
        publishedRow.GetProperty("canPublishAgain").GetBoolean().Should().BeTrue();
        publishedRow.GetProperty("canRefresh").GetBoolean().Should().BeTrue();
        publishedRow.GetProperty("canRemove").GetBoolean().Should().BeTrue();
        publishedRow.GetProperty("canSync").GetBoolean().Should().BeFalse();
        publishedRow.GetProperty("itemId").GetString().Should().Be(groupItem.Id);
        publishedRow.GetProperty("openItemId").GetString().Should().Be(groupItem.Id);

        var receivedRow = ProfileRow(listJson, "Received Coop");
        receivedRow.GetProperty("role").GetString().Should().Be("followed");
        receivedRow.GetProperty("policy").GetString().Should().Be(PolicyNames.Track);
        receivedRow.GetProperty("hasFeed").GetBoolean().Should().BeTrue();
        receivedRow.GetProperty("feedLabel").GetString().Should()
            .Contain("feed.example.invalid")
            .And.NotContain("super-secret")
            .And.NotContain("query-secret")
            .And.NotContain("/private");
        receivedRow.GetProperty("canSync").GetBoolean().Should().BeTrue();
        receivedRow.GetProperty("canUpdate").GetBoolean().Should().BeTrue();
        receivedRow.GetProperty("canToggleAutoApply").GetBoolean().Should().BeTrue();
        receivedRow.GetProperty("canPublish").GetBoolean().Should().BeFalse();
        receivedRow.GetProperty("canPublishAgain").GetBoolean().Should().BeFalse();
        receivedRow.GetProperty("canRefresh").GetBoolean().Should().BeFalse();
        receivedRow.GetProperty("canKeepLocalExtras").GetBoolean().Should().BeFalse();
        receivedRow.GetProperty("keepLocalExtras").GetBoolean().Should().BeFalse();
        receivedRow.GetProperty("itemId").GetString().Should().Be(groupItem.Id);
        receivedRow.GetProperty("openItemId").GetString().Should().Be(groupItem.Id);
        receivedRow.GetProperty("revision").GetString().Should().MatchRegex("^[0-9a-f]{64}$");

        var firstRevision = listJson.GetProperty("revision").GetString();
        listResult.Revision.Should().Be(firstRevision);
        var toggle = await ExchangeAsync(
            harness.Provider,
            ShareSurfaceProvider.SetAutoApplyAction,
            receivedRow.GetProperty("itemId").GetString()!,
            options: RowOptions(receivedRow, ("enabled", "true")),
            revision: receivedRow.GetProperty("revision").GetString()!);
        Parse(toggle).GetProperty("profile").GetProperty("autoApply").GetBoolean().Should().BeTrue();
        var afterToggle = Parse(await ExchangeAsync(harness.Provider, ShareSurfaceProvider.ListAction));
        afterToggle.GetProperty("revision").GetString().Should().NotBe(firstRevision);
        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.SetAutoApplyAction,
                receivedRow.GetProperty("itemId").GetString()!,
                options: RowOptions(receivedRow, ("enabled", "false")),
                revision: receivedRow.GetProperty("revision").GetString()!))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "surface.stale-revision");

        var visible = VisibleText(surface);
        visible.Should().NotContain(harness.Root)
            .And.NotContain("super-secret")
            .And.NotContain("query-secret")
            .And.NotContain("RLSHARE1:");
    }

    [Fact]
    public async Task AuthorAndRecipientPreviewImportSyncAcrossTwoDifferentGames()
    {
        var alpha = new TestShareGame("eco:alpha", "Alpha Game", "alpha-target", "Alpha Target");
        var beta = new TestShareGame("eco:beta", "Beta Game", "beta-target", "Beta Target");
        var author = CreateHarness(registry =>
        {
            registry.Add(alpha);
            registry.Add(beta);
        });
        var recipient = CreateHarness(registry =>
        {
            registry.Add(new TestShareGame("eco:alpha", "Alpha Game", "alpha-target", "Alpha Target"));
            registry.Add(new TestShareGame("eco:beta", "Beta Game", "beta-target", "Beta Target"));
        });

        await CaptureViaFormAsync(author, "eco:alpha", "Alpha Coop");
        await CaptureViaFormAsync(author, "eco:beta", "Beta Coop");
        var authorList = Parse(await ExchangeAsync(author.Provider, ShareSurfaceProvider.ListAction));
        var alphaRow = ProfileRow(authorList, "Alpha Coop");
        var betaRow = ProfileRow(authorList, "Beta Coop");
        var alphaFile = Path.Combine(_root, "feeds", "alpha.rlshare");
        var betaFile = Path.Combine(_root, "feeds", "beta.rlshare");
        await PublishAsync(author, alphaRow, alphaFile);
        await PublishAsync(author, betaRow, betaFile);
        File.Exists(alphaFile).Should().BeTrue();
        File.Exists(betaFile).Should().BeTrue();

        var alphaPreview = await PreviewAsync(recipient, alphaFile, "file");
        alphaPreview.GetProperty("canApply").GetBoolean().Should().BeTrue();
        alphaPreview.GetProperty("blocked").GetBoolean().Should().BeFalse();
        alphaPreview.GetProperty("gameInstalled").GetBoolean().Should().BeTrue();
        alphaPreview.GetProperty("manageModules").GetBoolean().Should().BeFalse();
        alphaPreview.GetProperty("name").GetString().Should().Be("Alpha Coop");
        alphaPreview.GetProperty("gameId").GetString().Should().Be("eco:alpha");
        alphaPreview.GetProperty("gameName").GetString().Should().Be("Alpha Game");
        alphaPreview.GetProperty("sourceKind").GetString().Should().Be("file");
        alphaPreview.GetProperty("feedLabel").GetString().Should().Be("alpha.rlshare");
        alphaPreview.GetProperty("updatesExisting").GetBoolean().Should().BeFalse();
        alphaPreview.GetProperty("needsUserData").GetBoolean().Should().BeFalse();
        alphaPreview.GetProperty("preserveLocalAdditionsSupported").GetBoolean().Should().BeFalse();
        var alphaPlanId = alphaPreview.GetProperty("planId").GetString();
        alphaPlanId.Should().StartWith("sha256:");
        alphaPreview.GetProperty("revision").GetString().Should().Be(alphaPlanId);
        alphaPreview.GetProperty("files").GetArrayLength().Should().Be(2);
        alphaPreview.GetProperty("sources").EnumerateArray()
            .Select(source => source.GetProperty("prefix").GetString())
            .Should().Contain("https://example.invalid/");
        alphaPreview.GetRawText().Should().NotContain(recipient.Root)
            .And.NotContain("RLSHARE1:");

        await FluentActions.Awaiting(() => ImportAsync(
                recipient,
                alphaFile,
                alphaPreview,
                "file",
                ("follow", "false"),
                ("autoApply", "false"),
                ("sources", string.Empty)))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == ShareCodes.SourcesNotAllowed);
        (await recipient.Manager.ListAsync()).Should().BeEmpty();
        recipient.Handler.Requests.Should().Be(0);

        var alphaImport = Parse(await ImportAsync(
            recipient,
            alphaFile,
            alphaPreview,
            "file",
            ("follow", "false"),
            ("autoApply", "false"),
            ("sources", "https://example.invalid/")));
        var importedAlpha = alphaImport.GetProperty("profile");
        importedAlpha.GetProperty("role").GetString().Should().Be("followed");
        importedAlpha.GetProperty("policy").GetString().Should().Be(PolicyNames.Pinned);
        importedAlpha.GetProperty("autoApply").GetBoolean().Should().BeFalse();
        importedAlpha.GetProperty("localTarget").GetString().Should().Be("alpha-target");
        importedAlpha.GetProperty("revisionNumber").GetInt32().Should().Be(1);
        var alphaRecord = (await recipient.Manager.ListAsync()).Should().ContainSingle().Subject;
        alphaRecord.Role.Should().Be(ShareRole.Followed);
        alphaRecord.Policy.Should().Be(PolicyNames.Pinned);
        alphaRecord.AutoApply.Should().BeFalse();
        (recipient.Games.Find("eco:alpha") as TestShareGame)!.ApplyCount.Should().Be(1);

        await FluentActions.Awaiting(() => ExchangeAsync(
                recipient.Provider,
                ShareSurfaceProvider.SyncAction,
                importedAlpha.GetProperty("itemId").GetString()!,
                options: RowOptions(importedAlpha),
                revision: importedAlpha.GetProperty("revision").GetString()!))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == ShareCodes.NoFeed);

        var betaPreview = await PreviewAsync(recipient, betaFile, "file");
        betaPreview.GetProperty("canApply").GetBoolean().Should().BeTrue();
        var betaPlanId = betaPreview.GetProperty("planId").GetString()!;
        betaPreview.GetProperty("revisionId").GetString().Should().NotBeNullOrEmpty();

        var betaCurrentRow = ProfileRow(
            Parse(await ExchangeAsync(author.Provider, ShareSurfaceProvider.ListAction)),
            "Beta Coop");
        var authorRefresh = await ExchangeAsync(
            author.Provider,
            ShareSurfaceProvider.RefreshAction,
            betaCurrentRow.GetProperty("itemId").GetString()!,
            options: RowOptions(betaCurrentRow),
            revision: betaCurrentRow.GetProperty("revision").GetString()!);
        var refreshedBetaRow = Parse(authorRefresh).GetProperty("profile");
        refreshedBetaRow.GetProperty("revisionNumber").GetInt32().Should().Be(2);
        var betaPublish = await PublishAsync(
            author,
            refreshedBetaRow,
            betaFile,
            updateExisting: true);
        betaPublish.GetProperty("refreshed").GetBoolean().Should().BeFalse();
        betaPublish.GetProperty("path").GetString().Should().Be(betaFile);

        await FluentActions.Awaiting(() => ImportAsync(
                recipient,
                betaFile,
                betaPreview,
                "file",
                ("follow", "true"),
                ("autoApply", "false"),
                ("sources", "all")))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == ShareCodes.PlanChanged);
        (await recipient.Manager.ListAsync()).Should().ContainSingle();

        var betaPreview2 = await PreviewAsync(recipient, betaFile, "file");
        betaPreview2.GetProperty("revisionNumber").GetInt32().Should().Be(2);
        betaPreview2.GetProperty("planId").GetString().Should().NotBe(betaPlanId);
        var betaImport = Parse(await ImportAsync(
            recipient,
            betaFile,
            betaPreview2,
            "file",
            ("follow", "true"),
            ("autoApply", "false"),
            ("sources", "all")));
        var importedBeta = betaImport.GetProperty("profile");
        importedBeta.GetProperty("role").GetString().Should().Be("followed");
        importedBeta.GetProperty("policy").GetString().Should().Be(PolicyNames.Track);
        importedBeta.GetProperty("autoApply").GetBoolean().Should().BeFalse();
        importedBeta.GetProperty("revisionNumber").GetInt32().Should().Be(2);
        importedBeta.GetProperty("canSync").GetBoolean().Should().BeTrue();
        importedBeta.GetProperty("feedLabel").GetString().Should().Be("beta.rlshare");
        var betaRecord = (await recipient.Manager.ListAsync())
            .Single(record => record.Name == "Beta Coop");
        betaRecord.Policy.Should().Be(PolicyNames.Track);
        betaRecord.AutoApply.Should().BeFalse();
        (recipient.Games.Find("eco:beta") as TestShareGame)!.ApplyCount.Should().Be(1);

        var betaSyncCurrent = Parse(await ExchangeAsync(
            recipient.Provider,
            ShareSurfaceProvider.SyncAction,
            importedBeta.GetProperty("itemId").GetString()!,
            options: RowOptions(importedBeta),
            revision: importedBeta.GetProperty("revision").GetString()!));
        betaSyncCurrent.GetProperty("status").GetString().Should().Be(ShareStatuses.Current);
        betaSyncCurrent.GetProperty("updated").GetBoolean().Should().BeFalse();
        betaSyncCurrent.GetProperty("blocked").GetBoolean().Should().BeFalse();

        var betaRow2 = ProfileRow(
            Parse(await ExchangeAsync(author.Provider, ShareSurfaceProvider.ListAction)),
            "Beta Coop");
        var betaRefresh2 = await ExchangeAsync(
            author.Provider,
            ShareSurfaceProvider.RefreshAction,
            betaRow2.GetProperty("itemId").GetString()!,
            options: RowOptions(betaRow2),
            revision: betaRow2.GetProperty("revision").GetString()!);
        var betaRow3 = Parse(betaRefresh2).GetProperty("profile");
        betaRow3.GetProperty("revisionNumber").GetInt32().Should().Be(3);
        var betaPublish3 = await PublishAsync(author, betaRow3, betaFile, updateExisting: true);
        betaPublish3.GetProperty("profile").GetProperty("published").GetBoolean().Should().BeTrue();

        var betaCurrentProfile = betaSyncCurrent.GetProperty("profile");
        var betaSyncUpdate = Parse(await ExchangeAsync(
            recipient.Provider,
            ShareSurfaceProvider.SyncAction,
            betaCurrentProfile.GetProperty("itemId").GetString()!,
            options: RowOptions(betaCurrentProfile),
            revision: betaCurrentProfile.GetProperty("revision").GetString()!));
        betaSyncUpdate.GetProperty("status").GetString().Should().Be(ShareStatuses.Updated);
        betaSyncUpdate.GetProperty("updated").GetBoolean().Should().BeTrue();
        betaSyncUpdate.GetProperty("blocked").GetBoolean().Should().BeFalse();
        betaSyncUpdate.GetProperty("profile").GetProperty("revisionNumber").GetInt32().Should().Be(3);
        var updatedBetaRecord = (await recipient.Manager.ListAsync())
            .Single(record => record.Name == "Beta Coop");
        updatedBetaRecord.Document.Revision.Should().Be(3);
        updatedBetaRecord.AutoApply.Should().BeFalse();
        (recipient.Games.Find("eco:beta") as TestShareGame)!.ApplyCount.Should().Be(2);

        var untouchedAlpha = (await recipient.Manager.ListAsync())
            .Single(record => record.Name == "Alpha Coop");
        untouchedAlpha.Document.Revision.Should().Be(1);
        (recipient.Games.Find("eco:alpha") as TestShareGame)!.ApplyCount.Should().Be(1);
        var alphaCurrentRow = ProfileRow(
            Parse(await ExchangeAsync(recipient.Provider, ShareSurfaceProvider.ListAction)),
            "Alpha Coop");
        await FluentActions.Awaiting(() => ExchangeAsync(
                recipient.Provider,
                ShareSurfaceProvider.SyncAction,
                alphaCurrentRow.GetProperty("itemId").GetString()!,
                options: RowOptions(alphaCurrentRow),
                revision: alphaCurrentRow.GetProperty("revision").GetString()!))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == ShareCodes.NoFeed);
        author.Handler.Requests.Should().Be(0);
        recipient.Handler.Requests.Should().Be(0);
    }

    [Fact]
    public async Task PreviewShowsMissingModuleProvidersBlockedConflictsAndUserDataGrant()
    {
        var drg = new TestShareGame("eco:drgish", "DRG-like Game", "drg-target", "DRG Target");
        drg.ExtraEntries.Add(new ShareContentEntry(
            "provider:drg-mint",
            "DRG integration provider drg-mint",
            "provider",
            Version: "0.1.0-pre",
            Provider: "drg-mint",
            ProjectId: "0.1.0-pre",
            Required: true));
        var author = CreateHarness(registry => registry.Add(drg));
        await CaptureViaFormAsync(author, "eco:drgish", "DRG Coop");
        var authorRow = ProfileRow(
            Parse(await ExchangeAsync(author.Provider, ShareSurfaceProvider.ListAction)),
            "DRG Coop");
        var feedFile = Path.Combine(_root, "feeds", "drg.rlshare");
        await PublishAsync(author, authorRow, feedFile);

        var missing = CreateHarness(_ => { });
        var blocked = await PreviewAsync(missing, feedFile, "file");
        blocked.GetProperty("canApply").GetBoolean().Should().BeFalse();
        blocked.GetProperty("blocked").GetBoolean().Should().BeTrue();
        blocked.GetProperty("gameInstalled").GetBoolean().Should().BeFalse();
        blocked.GetProperty("gameName").GetString().Should().Be("DRG-like Game");
        blocked.GetProperty("gameId").GetString().Should().Be("eco:drgish");
        blocked.GetProperty("requiredGameId").GetString().Should().Be("eco:drgish");
        blocked.GetProperty("manageModules").GetBoolean().Should().BeTrue();
        blocked.GetProperty("planId").ValueKind.Should().Be(JsonValueKind.Null);
        var requiredProviders = blocked.GetProperty("requiredProviders").EnumerateArray()
            .Select(value => value.GetString()).ToArray();
        requiredProviders.Should().Equal(new[] { "DRG Mint" });
        blocked.GetProperty("conflicts")[0].GetString().Should()
            .Contain("DRG-like Game").And.Contain("not installed");
        blocked.GetProperty("files").GetArrayLength().Should().Be(3);
        blocked.GetProperty("sources").GetArrayLength().Should().Be(1);
        blocked.GetProperty("sourceKind").GetString().Should().Be("file");
        blocked.GetProperty("feedLabel").GetString().Should().Be("drg.rlshare");
        blocked.GetRawText().Should().NotContain(missing.Root).And.NotContain("RLSHARE1:");

        await FluentActions.Awaiting(() => ImportWithPlanAsync(
                missing,
                feedFile,
                "file",
                "sha256:" + new string('0', 64),
                "sha256:" + new string('a', 64),
                ("follow", "false"),
                ("sources", "all")))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception =>
                exception.Code == ShareCodes.GameUnsupported
                && exception.Message.Contains("Manage modules", StringComparison.Ordinal));
        (await missing.Manager.ListAsync()).Should().BeEmpty();
        missing.Games.Games.Should().BeEmpty();

        var conflictedGame = new TestShareGame("eco:drgish", "DRG-like Game", "drg-target", "DRG Target");
        conflictedGame.ExtraEntries.Add(new ShareContentEntry(
            "provider:drg-mint",
            "DRG integration provider drg-mint",
            "provider",
            Version: "0.1.0-pre",
            Provider: "drg-mint",
            ProjectId: "0.1.0-pre",
            Required: true));
        conflictedGame.PreviewConflict = "Missing integration provider drg-mint.";
        conflictedGame.PreviewRefusalCode = ShareCodes.ApplyFailed;
        var conflicted = CreateHarness(registry => registry.Add(conflictedGame));
        var conflictPreview = await PreviewAsync(conflicted, feedFile, "file");
        conflictPreview.GetProperty("canApply").GetBoolean().Should().BeFalse();
        conflictPreview.GetProperty("blocked").GetBoolean().Should().BeTrue();
        conflictPreview.GetProperty("gameInstalled").GetBoolean().Should().BeTrue();
        conflictPreview.GetProperty("manageModules").GetBoolean().Should().BeTrue();
        conflictPreview.GetProperty("refusalCode").GetString().Should().Be(ShareCodes.ApplyFailed);
        conflictPreview.GetProperty("conflicts")[0].GetString().Should()
            .Contain("Missing integration provider drg-mint.");
        conflictPreview.GetProperty("requiredProviders").EnumerateArray()
            .Select(value => value.GetString()).ToArray()
            .Should().Equal(new[] { "DRG Mint" });
        var conflictPlan = conflictPreview.GetProperty("planId").GetString();
        conflictPlan.Should().NotBeNullOrEmpty();
        await FluentActions.Awaiting(() => ImportAsync(
                conflicted,
                feedFile,
                conflictPreview,
                "file",
                ("sources", "all")))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception =>
                exception.Code == ShareCodes.ApplyFailed
                && exception.Message.Contains("drg-mint", StringComparison.Ordinal));
        conflictedGame.ApplyCount.Should().Be(0);
        (await conflicted.Manager.ListAsync()).Should().BeEmpty();

        var userDataGame = new TestShareGame("eco:alpha", "Alpha Game", "alpha-target", "Alpha Target")
        {
            PreviewRequiresUserData = true,
        };
        var userDataAuthor = CreateHarness(registry => registry.Add(
            new TestShareGame("eco:alpha", "Alpha Game", "alpha-target", "Alpha Target")));
        await CaptureViaFormAsync(userDataAuthor, "eco:alpha", "User Data Coop");
        var userDataRow = ProfileRow(
            Parse(await ExchangeAsync(userDataAuthor.Provider, ShareSurfaceProvider.ListAction)),
            "User Data Coop");
        var userDataFile = Path.Combine(_root, "feeds", "userdata.rlshare");
        await PublishAsync(userDataAuthor, userDataRow, userDataFile);
        var userDataRecipient = CreateHarness(registry => registry.Add(userDataGame));
        var userDataPreview = await PreviewAsync(userDataRecipient, userDataFile, "file");
        userDataPreview.GetProperty("needsUserData").GetBoolean().Should().BeTrue();
        userDataPreview.GetProperty("canApply").GetBoolean().Should().BeTrue();
        await FluentActions.Awaiting(() => ImportAsync(
                userDataRecipient,
                userDataFile,
                userDataPreview,
                "file",
                ("sources", "all")))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == ShareCodes.WriteNotAllowed);
        (await userDataRecipient.Manager.ListAsync()).Should().BeEmpty();
        userDataGame.ApplyCount.Should().Be(0);
        var userDataImport = Parse(await ImportAsync(
            userDataRecipient,
            userDataFile,
            userDataPreview,
            "file",
            ("sources", "all"),
            ("allowUserData", "true")));
        userDataImport.GetProperty("profile").GetProperty("role").GetString().Should().Be("followed");
        userDataGame.ApplyCount.Should().Be(1);
        userDataGame.LastApply!.AllowUserData.Should().BeTrue();
    }

    [Fact]
    public async Task PublishCodeRefreshAndRemoveGuardRevisionsAndKeepLocalTargets()
    {
        var game = new TestShareGame("eco:alpha", "Alpha Game", "alpha-target", "Alpha Target");
        var harness = CreateHarness(registry => registry.Add(game));
        await CaptureViaFormAsync(harness, "eco:alpha", "Coop");
        var surface = await harness.Provider.ReadAsync(CancellationToken.None);
        Items(surface).Should()
            .ContainSingle(item => item.Id.StartsWith("sharing.profile.", StringComparison.Ordinal));
        var row = ProfileRow(
            Parse(await ExchangeAsync(harness.Provider, ShareSurfaceProvider.ListAction)),
            "Coop");

        var codeResult = Parse(await ExchangeAsync(
            harness.Provider,
            ShareSurfaceProvider.CodeAction,
            row.GetProperty("itemId").GetString()!,
            options: RowOptions(row)));
        var code = codeResult.GetProperty("code").GetString();
        code.Should().StartWith(ShareCodec.Prefix);
        ShareCodec.Decode(code!).ProfileId.Should().Be(row.GetProperty("id").GetString());
        var rawList = (await ExchangeAsync(harness.Provider, ShareSurfaceProvider.ListAction)).Output!;
        rawList.Should().NotContain("RLSHARE1:")
            .And.NotContain(code!);
        var rawPreviewSurface = VisibleText(await harness.Provider.ReadAsync(CancellationToken.None));
        rawPreviewSurface.Should().NotContain("RLSHARE1:");

        var unknown = await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                "unknownAction",
                row.GetProperty("itemId").GetString()!))
            .Should().ThrowAsync<SurfaceEditException>();
        unknown.Which.Code.Should().Be("surface.exchange-unsupported");
        await FluentActions.Awaiting(() => harness.Provider.ExchangeAsync(
                new SurfaceExchangeRequest("other.surface", ShareSurfaceProvider.ListAction),
                CancellationToken.None))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == SurfaceErrorCodes.SurfaceNotFound);

        var destination = Path.Combine(_root, "published", "coop.rlshare");
        var published = await PublishAsync(harness, row, destination);
        published.GetProperty("path").GetString().Should().Be(destination);
        published.GetProperty("refreshed").GetBoolean().Should().BeFalse();
        published.GetProperty("profile").GetProperty("published").GetBoolean().Should().BeTrue();
        published.GetProperty("profile").GetProperty("hasPublishedDestination").GetBoolean().Should().BeTrue();
        File.Exists(destination).Should().BeTrue();
        ShareCodec.Decode(File.ReadAllText(destination).Trim()).Revision.Should().Be(1);
        var publishedRow = ProfileRow(
            Parse(await ExchangeAsync(harness.Provider, ShareSurfaceProvider.ListAction)),
            "Coop");
        publishedRow.GetProperty("publishedName").GetString().Should().Be("coop.rlshare");

        game.MutateLocalState();
        var currentRow = ProfileRow(
            Parse(await ExchangeAsync(harness.Provider, ShareSurfaceProvider.ListAction)),
            "Coop");
        var republished = await PublishAsync(
            harness,
            currentRow,
            destination,
            updateExisting: true);
        republished.GetProperty("refreshed").GetBoolean().Should().BeTrue();
        republished.GetProperty("path").GetString().Should().Be(destination);
        republished.GetProperty("profile").GetProperty("revisionNumber").GetInt32().Should().Be(2);
        republished.GetProperty("profile").GetProperty("published").GetBoolean().Should().BeTrue();
        ShareCodec.Decode(File.ReadAllText(destination).Trim()).Revision.Should().Be(2);
        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.PublishAction,
                row.GetProperty("itemId").GetString()!,
                destination,
                options: RowOptions(row),
                revision: row.GetProperty("revision").GetString()!))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "surface.stale-revision");

        var refreshedInput = ProfileRow(
            Parse(await ExchangeAsync(harness.Provider, ShareSurfaceProvider.ListAction)),
            "Coop");
        var refreshed = Parse(await ExchangeAsync(
            harness.Provider,
            ShareSurfaceProvider.RefreshAction,
            refreshedInput.GetProperty("itemId").GetString()!,
            options: RowOptions(refreshedInput),
            revision: refreshedInput.GetProperty("revision").GetString()!));
        refreshed.GetProperty("profile").GetProperty("revisionNumber").GetInt32().Should().Be(3);
        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.RefreshAction,
                refreshedInput.GetProperty("itemId").GetString()!,
                options: RowOptions(refreshedInput),
                revision: refreshedInput.GetProperty("revision").GetString()!))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "surface.stale-revision");
        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.CodeAction,
                null!,
                options: RowOptions(refreshedInput)))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "sharing.invalid-options");
        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.PublishAction,
                refreshedInput.GetProperty("itemId").GetString()!,
                destination,
                options: RowOptions(refreshedInput, ("update", "true")),
                revision: refreshedInput.GetProperty("revision").GetString()!))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "surface.stale-revision");

        var removable = ProfileRow(
            Parse(await ExchangeAsync(harness.Provider, ShareSurfaceProvider.ListAction)),
            "Coop");
        var removed = Parse(await ExchangeAsync(
            harness.Provider,
            ShareSurfaceProvider.RemoveAction,
            removable.GetProperty("itemId").GetString()!,
            options: RowOptions(removable),
            revision: removable.GetProperty("revision").GetString()!));
        removed.GetProperty("removed").GetBoolean().Should().BeTrue();
        (await harness.Manager.ListAsync()).Should().BeEmpty();
        (await harness.Manager.ListTargetsAsync()).Targets.Should()
            .ContainSingle(target => target.Id == "alpha-target");
        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.RemoveAction,
                removable.GetProperty("itemId").GetString()!,
                options: RowOptions(removable),
                revision: removable.GetProperty("revision").GetString()!))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "surface.item-not-found");
        harness.Handler.Requests.Should().Be(0);
    }

    [Fact]
    public async Task TrackedProfilesSupportAutoApplyLocalExtrasAndPreserveConflictRefusals()
    {
        var authorGame = new TestShareGame("eco:alpha", "Alpha Game", "alpha-target", "Alpha Target")
        {
            SupportsLocalAdditions = true,
        };
        var author = CreateHarness(registry => registry.Add(authorGame));
        await CaptureViaFormAsync(author, "eco:alpha", "Preserve Coop");
        var authorRow = ProfileRow(
            Parse(await ExchangeAsync(author.Provider, ShareSurfaceProvider.ListAction)),
            "Preserve Coop");
        var feedFile = Path.Combine(_root, "feeds", "preserve.rlshare");
        await PublishAsync(author, authorRow, feedFile);

        var recipientGame = new TestShareGame("eco:alpha", "Alpha Game", "alpha-target", "Alpha Target")
        {
            SupportsLocalAdditions = true,
        };
        var recipient = CreateHarness(registry => registry.Add(recipientGame));
        var preview = await PreviewAsync(recipient, feedFile, "file");
        preview.GetProperty("preserveLocalAdditionsSupported").GetBoolean().Should().BeTrue();
        var imported = Parse(await ImportAsync(
            recipient,
            feedFile,
            preview,
            "file",
            ("follow", "true"),
            ("autoApply", "false"),
            ("sources", "all")));
        var profile = imported.GetProperty("profile");
        var itemId = profile.GetProperty("itemId").GetString()!;
        profile.GetProperty("keepLocalExtras").GetBoolean().Should().BeFalse();
        profile.GetProperty("canKeepLocalExtras").GetBoolean().Should().BeTrue();
        profile.GetProperty("canToggleAutoApply").GetBoolean().Should().BeTrue();

        var autoOn = Parse(await ExchangeAsync(
            recipient.Provider,
            ShareSurfaceProvider.SetAutoApplyAction,
            itemId,
            options: RowOptions(profile, ("enabled", "true")),
            revision: profile.GetProperty("revision").GetString()!));
        autoOn.GetProperty("profile").GetProperty("autoApply").GetBoolean().Should().BeTrue();
        await FluentActions.Awaiting(() => ExchangeAsync(
                recipient.Provider,
                ShareSurfaceProvider.SetAutoApplyAction,
                itemId,
                options: RowOptions(profile, ("enabled", "false")),
                revision: profile.GetProperty("revision").GetString()!))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "surface.stale-revision");

        var preserveOn = Parse(await ExchangeAsync(
            recipient.Provider,
            ShareSurfaceProvider.SetKeepLocalExtrasAction,
            itemId,
            options: RowOptions(profile, ("enabled", "true")),
            revision: autoOn.GetProperty("profile").GetProperty("revision").GetString()!));
        preserveOn.GetProperty("profile").GetProperty("keepLocalExtras").GetBoolean().Should().BeTrue();
        var preserveRevision = preserveOn.GetProperty("profile").GetProperty("revision").GetString()!;
        await FluentActions.Awaiting(() => ExchangeAsync(
                recipient.Provider,
                ShareSurfaceProvider.SetKeepLocalExtrasAction,
                itemId,
                options: RowOptions(profile, ("enabled", "false")),
                revision: autoOn.GetProperty("profile").GetProperty("revision").GetString()!))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "surface.stale-revision");

        recipientGame.PreserveConflict = true;
        var authorCurrentRow = ProfileRow(
            Parse(await ExchangeAsync(author.Provider, ShareSurfaceProvider.ListAction)),
            "Preserve Coop");
        var authorRefresh = await ExchangeAsync(
            author.Provider,
            ShareSurfaceProvider.RefreshAction,
            authorCurrentRow.GetProperty("itemId").GetString()!,
            options: RowOptions(authorCurrentRow),
            revision: authorCurrentRow.GetProperty("revision").GetString()!);
        var nextAuthorRow = Parse(authorRefresh).GetProperty("profile");
        await PublishAsync(author, nextAuthorRow, feedFile, updateExisting: true);

        var preservePreview = await PreviewAsync(
            recipient,
            feedFile,
            "file",
            ("preserveLocalAdditions", "true"));
        preservePreview.GetProperty("canApply").GetBoolean().Should().BeFalse();
        preservePreview.GetProperty("blocked").GetBoolean().Should().BeTrue();
        preservePreview.GetProperty("refusalCode").GetString()
            .Should().Be(ShareCodes.PreserveConflict);
        preservePreview.GetProperty("preserveLocalAdditions").GetBoolean().Should().BeTrue();
        preservePreview.GetProperty("conflicts")[0].GetString().Should()
            .Contain("Local addition conflict");
        await FluentActions.Awaiting(() => ImportAsync(
                recipient,
                feedFile,
                preservePreview,
                "file",
                ("follow", "true"),
                ("sources", "all"),
                ("preserveLocalAdditions", "true")))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == ShareCodes.PreserveConflict);
        recipientGame.ApplyCount.Should().Be(1);

        var sync = Parse(await ExchangeAsync(
            recipient.Provider,
            ShareSurfaceProvider.SyncAction,
            itemId,
            options: RowOptions(profile),
            revision: preserveRevision));
        sync.GetProperty("status").GetString().Should().Be(ShareStatuses.PreserveConflict);
        sync.GetProperty("blocked").GetBoolean().Should().BeTrue();
        sync.GetProperty("updated").GetBoolean().Should().BeFalse();
        sync.GetProperty("detail").GetString().Should().Contain("Local addition conflict");
        recipientGame.ApplyCount.Should().Be(1);

        var unsupported = CreateHarness(registry => registry.Add(
            new FakeShareGame { SupportsLocalAdditions = false }));
        var unsupportedCreated = await unsupported.Manager.CreateAsync(
            "eco:fake", "demo", "Unsupported Preserve", null, null, false);
        await new ShareStore(unsupported.Store).SaveAsync(unsupportedCreated with
        {
            Role = ShareRole.Followed,
            Policy = PolicyNames.Track,
            Feed = feedFile,
            AutoApply = false,
        });
        var unsupportedRow = ProfileRow(
            Parse(await ExchangeAsync(unsupported.Provider, ShareSurfaceProvider.ListAction)),
            "Unsupported Preserve");
        unsupportedRow.GetProperty("canKeepLocalExtras").GetBoolean().Should().BeFalse();
        await FluentActions.Awaiting(() => ExchangeAsync(
                unsupported.Provider,
                ShareSurfaceProvider.SetKeepLocalExtrasAction,
                unsupportedRow.GetProperty("itemId").GetString()!,
                options: RowOptions(unsupportedRow, ("enabled", "true")),
                revision: unsupportedRow.GetProperty("revision").GetString()!))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == ShareCodes.PreserveUnsupported);
        (await unsupported.Manager.RequireAsync(unsupportedCreated.Id))
            .PreserveLocalAdditions.Should().BeFalse();

        var disallowed = CreateHarness(
            registry => registry.Add(new FakeShareGame()),
            targets: new FakeTargets(allowsAutoApply: false));
        var disallowedCreated = await disallowed.Manager.CreateAsync(
            "eco:fake", "demo", "Disallowed", null, null, false);
        await new ShareStore(disallowed.Store).SaveAsync(disallowedCreated with
        {
            Role = ShareRole.Followed,
            Policy = PolicyNames.Track,
            Feed = feedFile,
            AutoApply = false,
        });
        var disallowedRow = ProfileRow(
            Parse(await ExchangeAsync(disallowed.Provider, ShareSurfaceProvider.ListAction)),
            "Disallowed");
        disallowedRow.GetProperty("canToggleAutoApply").GetBoolean().Should().BeFalse();
        await FluentActions.Awaiting(() => ExchangeAsync(
                disallowed.Provider,
                ShareSurfaceProvider.SetAutoApplyAction,
                disallowedRow.GetProperty("itemId").GetString()!,
                options: RowOptions(disallowedRow, ("enabled", "true")),
                revision: disallowedRow.GetProperty("revision").GetString()!))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == ShareCodes.AutoApplyUnsupported);
        (await disallowed.Manager.RequireAsync(disallowedCreated.Id)).AutoApply.Should().BeFalse();
    }

    [Fact]
    public async Task SyncReportsLocalChangesNewSourcesAndConsentBoundary()
    {
        var authorGame = new TestShareGame("eco:alpha", "Alpha Game", "alpha-target", "Alpha Target");
        var author = CreateHarness(registry => registry.Add(authorGame));
        await CaptureViaFormAsync(author, "eco:alpha", "Tracked Coop");
        var authorRow = ProfileRow(
            Parse(await ExchangeAsync(author.Provider, ShareSurfaceProvider.ListAction)),
            "Tracked Coop");
        var feedFile = Path.Combine(_root, "feeds", "tracked.rlshare");
        await PublishAsync(author, authorRow, feedFile);

        var localGame = new TestShareGame("eco:alpha", "Alpha Game", "alpha-target", "Alpha Target");
        var local = CreateHarness(registry => registry.Add(localGame));
        var preview = await PreviewAsync(local, feedFile, "file");
        var imported = Parse(await ImportAsync(
            local,
            feedFile,
            preview,
            "file",
            ("follow", "true"),
            ("autoApply", "false"),
            ("sources", "https://example.invalid/")));
        var row = imported.GetProperty("profile");
        var localAuthorRow = ProfileRow(
            Parse(await ExchangeAsync(author.Provider, ShareSurfaceProvider.ListAction)),
            "Tracked Coop");
        var localAuthorRefresh = await ExchangeAsync(
            author.Provider,
            ShareSurfaceProvider.RefreshAction,
            localAuthorRow.GetProperty("itemId").GetString()!,
            options: RowOptions(localAuthorRow),
            revision: localAuthorRow.GetProperty("revision").GetString()!);
        await PublishAsync(
            author,
            Parse(localAuthorRefresh).GetProperty("profile"),
            feedFile,
            updateExisting: true);
        localGame.MutateLocalState();
        var localChanged = Parse(await ExchangeAsync(
            local.Provider,
            ShareSurfaceProvider.SyncAction,
            row.GetProperty("itemId").GetString()!,
            options: RowOptions(row),
            revision: row.GetProperty("revision").GetString()!));
        localChanged.GetProperty("status").GetString().Should().Be(ShareStatuses.LocalChanges);
        localChanged.GetProperty("blocked").GetBoolean().Should().BeTrue();
        localChanged.GetProperty("updated").GetBoolean().Should().BeFalse();
        localGame.ApplyCount.Should().Be(1);

        var sourceGame = new TestShareGame("eco:alpha", "Alpha Game", "alpha-target", "Alpha Target");
        var sourceRecipient = CreateHarness(registry => registry.Add(sourceGame));
        var sourcePreview = await PreviewAsync(sourceRecipient, feedFile, "file");
        var sourceImported = Parse(await ImportAsync(
            sourceRecipient,
            feedFile,
            sourcePreview,
            "file",
            ("follow", "true"),
            ("autoApply", "false"),
            ("sources", "https://example.invalid/")));
        var sourceRow = sourceImported.GetProperty("profile");

        authorGame.AddSource("https://extra.invalid/");
        var currentAuthor = ProfileRow(
            Parse(await ExchangeAsync(author.Provider, ShareSurfaceProvider.ListAction)),
            "Tracked Coop");
        var refreshed = await ExchangeAsync(
            author.Provider,
            ShareSurfaceProvider.RefreshAction,
            currentAuthor.GetProperty("itemId").GetString()!,
            options: RowOptions(currentAuthor),
            revision: currentAuthor.GetProperty("revision").GetString()!);
        await PublishAsync(author, Parse(refreshed).GetProperty("profile"), feedFile, updateExisting: true);

        var nextPreview = await PreviewAsync(sourceRecipient, feedFile, "file");
        nextPreview.GetProperty("sources").EnumerateArray()
            .Select(source => source.GetProperty("prefix").GetString())
            .Should().BeEquivalentTo(new[] { "https://example.invalid/", "https://extra.invalid/" });
        var consent = Parse(await ExchangeAsync(
            sourceRecipient.Provider,
            ShareSurfaceProvider.SyncAction,
            sourceRow.GetProperty("itemId").GetString()!,
            options: RowOptions(sourceRow),
            revision: sourceRow.GetProperty("revision").GetString()!));
        consent.GetProperty("status").GetString().Should().Be(ShareStatuses.ConsentRequired);
        consent.GetProperty("blocked").GetBoolean().Should().BeTrue();
        consent.GetProperty("updated").GetBoolean().Should().BeFalse();
        sourceGame.ApplyCount.Should().Be(1);

        var consentImport = Parse(await ImportAsync(
            sourceRecipient,
            feedFile,
            nextPreview,
            "file",
            ("follow", "true"),
            ("autoApply", "false"),
            ("sources", "all")));
        consentImport.GetProperty("profile").GetProperty("revisionNumber").GetInt32().Should().Be(3);
        sourceGame.ApplyCount.Should().Be(2);
        var stored = (await sourceRecipient.Manager.ListAsync()).Should().ContainSingle().Subject;
        stored.ConsentSourcePrefixes.Should().BeEquivalentTo(
            new[] { "https://example.invalid/", "https://extra.invalid/" });
    }

    [Fact]
    public async Task PreviewValidationRedactsSecretsAndRefusesPastedPaths()
    {
        var harness = CreateHarness(_ => { });
        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.PreviewAction,
                input: Path.Combine(_root, "not-picked.rlshare"),
                options: Options(("source", "paste"))))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "sharing.invalid-source");
        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.PreviewAction,
                input: ThisCode(),
                options: Options(("source", "disk"))))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "sharing.invalid-options");
        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.PreviewAction,
                input: "https://feed.example.invalid/secret?token=topsecret",
                options: Options(("source", "paste"))))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "sharing.feed-needs-network");
        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.PreviewFeedAction,
                input: Path.Combine(_root, "feed.rlshare"),
                options: Options(("source", "url"))))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "sharing.invalid-source");
        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.ImportAction,
                input: Path.Combine(_root, "feed.rlshare"),
                options: Options(
                    ("source", "paste"),
                    ("planId", "sha256:" + new string('0', 64)),
                    ("allowWrite", "true")),
                revision: "sha256:" + new string('0', 64)))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "sharing.invalid-source");
        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.PreviewAction,
                input: ThisCode(),
                options: Options(("source", "file"))))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "sharing.invalid-source");
        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.PreviewAction,
                input: "RLSHARE1:" + new string('A', 128 * 1024),
                options: Options(("source", "paste"))))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "sharing.input-too-large");
        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.PreviewAction,
                input: ThisCode(),
                options: Options(("source", "paste"), ("unexpected", "1"))))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "sharing.invalid-options");

        var feed = await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.PreviewFeedAction,
                input: "https://reader:super-secret@feed.example.invalid/private/coop.rlshare?token=topsecret",
                options: Options(("source", "url"))))
            .Should().ThrowAsync<SurfaceEditException>();
        feed.Which.Code.Should().Be(ShareCodes.FeedUnreachable);
        feed.Which.Message.Should().NotContain("super-secret")
            .And.NotContain("topsecret")
            .And.NotContain("/private")
            .And.NotContain("reader");
        harness.Handler.Requests.Should().Be(1);

        var missingPath = Path.Combine(_root, "secret-missing-folder", "absent.rlshare");
        var missing = await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.PreviewAction,
                input: missingPath,
                options: Options(("source", "file"))))
            .Should().ThrowAsync<SurfaceEditException>();
        missing.Which.Code.Should().Be(ShareCodes.InvalidProfile);
        missing.Which.Message.Should().NotContain(missingPath)
            .And.NotContain("secret-missing-folder");
    }

    [Fact]
    public async Task PasteCodeAndFeedUrlImportRespectSourceBoundariesAndRedaction()
    {
        var author = CreateHarness(registry => registry.Add(
            new TestShareGame("eco:alpha", "Alpha Game", "alpha-target", "Alpha Target")));
        await CaptureViaFormAsync(author, "eco:alpha", "Code Coop");
        var authorRow = ProfileRow(
            Parse(await ExchangeAsync(author.Provider, ShareSurfaceProvider.ListAction)),
            "Code Coop");
        var code = Parse(await ExchangeAsync(
                author.Provider,
                ShareSurfaceProvider.CodeAction,
                authorRow.GetProperty("itemId").GetString()!,
                options: RowOptions(authorRow)))
            .GetProperty("code").GetString()!;
        code.Should().StartWith(ShareCodec.Prefix);

        var codeRecipient = CreateHarness(registry => registry.Add(
            new TestShareGame("eco:alpha", "Alpha Game", "alpha-target", "Alpha Target")));
        var codePreview = await PreviewAsync(codeRecipient, code, "paste");
        codePreview.GetProperty("canApply").GetBoolean().Should().BeTrue();
        codePreview.GetProperty("sourceKind").GetString().Should().Be("code");
        codePreview.GetProperty("feedLabel").ValueKind.Should().Be(JsonValueKind.Null);
        codePreview.GetRawText().Should().NotContain("RLSHARE1:")
            .And.NotContain(codeRecipient.Root);
        await FluentActions.Awaiting(() => ImportAsync(
                codeRecipient,
                code,
                codePreview,
                "paste",
                ("follow", "true"),
                ("sources", "all")))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == ShareCodes.NoFeed);
        var codeImport = Parse(await ImportAsync(
            codeRecipient,
            code,
            codePreview,
            "paste",
            ("follow", "false"),
            ("sources", "https://example.invalid/")));
        var codeImportedProfile = codeImport.GetProperty("profile");
        codeImportedProfile.GetProperty("role").GetString().Should().Be("followed");
        codeImportedProfile.GetProperty("policy").GetString().Should().Be(PolicyNames.Pinned);
        codeImportedProfile.GetProperty("hasFeed").GetBoolean().Should().BeFalse();
        await FluentActions.Awaiting(() => ExchangeAsync(
                codeRecipient.Provider,
                ShareSurfaceProvider.SyncAction,
                codeImportedProfile.GetProperty("itemId").GetString()!,
                options: RowOptions(codeImportedProfile),
                revision: codeImportedProfile.GetProperty("revision").GetString()!))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == ShareCodes.NoFeed);

        var feedRecipient = CreateHarness(registry => registry.Add(
            new TestShareGame("eco:alpha", "Alpha Game", "alpha-target", "Alpha Target")));
        feedRecipient.Handler.ResponseBody = code;
        var feedUrl = "https://reader:super-secret@feed.example.invalid/private/coop.rlshare?token=topsecret";
        var feedPreviewResult = await ExchangeAsync(
            feedRecipient.Provider,
            ShareSurfaceProvider.PreviewFeedAction,
            input: feedUrl,
            options: Options(("source", "url"), ("replace", "false")));
        var feedPreview = Parse(feedPreviewResult);
        feedPreview.GetProperty("canApply").GetBoolean().Should().BeTrue();
        feedPreview.GetProperty("sourceKind").GetString().Should().Be("url");
        feedPreview.GetProperty("feedLabel").GetString().Should().Be("https://feed.example.invalid");
        feedPreview.GetRawText().Should().NotContain("super-secret")
            .And.NotContain("topsecret")
            .And.NotContain("/private")
            .And.NotContain("reader");
        feedRecipient.Handler.Requests.Should().Be(1);
        feedRecipient.Handler.LastRequestUri!.AbsoluteUri.Should().Be(feedUrl);

        var feedImport = Parse(await ImportAsync(
            feedRecipient,
            feedUrl,
            feedPreview,
            "url",
            ("follow", "true"),
            ("autoApply", "false"),
            ("sources", "all")));
        feedImport.GetProperty("profile").GetProperty("policy").GetString().Should().Be(PolicyNames.Track);
        feedImport.GetProperty("profile").GetProperty("feedLabel").GetString().Should()
            .Be("https://feed.example.invalid");
        var feedRawList = (await ExchangeAsync(feedRecipient.Provider, ShareSurfaceProvider.ListAction)).Output!;
        feedRawList.Should().NotContain("super-secret")
            .And.NotContain("topsecret")
            .And.NotContain("/private")
            .And.NotContain("reader");
        feedRecipient.Handler.Requests.Should().Be(2);
        feedRecipient.Handler.LastRequestUri!.AbsoluteUri.Should().Be(feedUrl);
        author.Handler.Requests.Should().Be(0);
    }

    [Fact]
    public async Task ListRejectsMalformedOffsetsAndUsesPositiveOffsetPages()
    {
        var harness = CreateHarness(registry => registry.Add(
            new TestShareGame("eco:alpha", "Alpha Game", "alpha-target", "Alpha Target")));
        await CaptureViaFormAsync(harness, "eco:alpha", "Coop");
        foreach (var invalid in new[] { "0", "-1", "abc", " 1", "1.5", "+1" })
        {
            var bad = await FluentActions.Awaiting(() => ExchangeAsync(
                    harness.Provider,
                    ShareSurfaceProvider.ListAction,
                    options: Options(("offset", invalid))))
                .Should().ThrowAsync<SurfaceEditException>();
            bad.Which.Code.Should().Be("sharing.invalid-offset");
        }
        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.ListAction,
                options: Options(("offset", "1"), ("extra", "1"))))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "sharing.invalid-options");

        var first = Parse(await ExchangeAsync(harness.Provider, ShareSurfaceProvider.ListAction));
        first.GetProperty("profileCount").GetInt32().Should().Be(1);
        first.GetProperty("nextOffset").ValueKind.Should().Be(JsonValueKind.Null);
        first.GetProperty("truncated").GetBoolean().Should().BeFalse();
        var past = Parse(await ExchangeAsync(
            harness.Provider,
            ShareSurfaceProvider.ListAction,
            options: Options(("offset", "5"))));
        past.GetProperty("profileCount").GetInt32().Should().Be(1);
        past.GetProperty("profiles").GetArrayLength().Should().Be(0);
        past.GetProperty("nextOffset").ValueKind.Should().Be(JsonValueKind.Null);
        past.GetProperty("truncated").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task ProfileActionsRequireProfileIdAndMatchingGroup()
    {
        var harness = CreateHarness(registry =>
        {
            registry.Add(new TestShareGame("eco:alpha", "Alpha Game", "alpha-target", "Alpha Target"));
            registry.Add(new TestShareGame("eco:beta", "Beta Game", "beta-target", "Beta Target"));
        });
        await CaptureViaFormAsync(harness, "eco:alpha", "Alpha Coop");
        var surface = await harness.Provider.ReadAsync(CancellationToken.None);
        var row = ProfileRow(
            Parse(await ExchangeAsync(harness.Provider, ShareSurfaceProvider.ListAction)),
            "Alpha Coop");
        var itemId = row.GetProperty("itemId").GetString()!;
        var revision = row.GetProperty("revision").GetString()!;
        var otherGroup = Items(surface).Should()
            .ContainSingle(item =>
                item.Id.StartsWith("sharing.game.", StringComparison.Ordinal)
                && item.GameId == "eco:beta")
            .Subject;
        var profileItem = Items(surface).Should()
            .ContainSingle(item => item.Id.StartsWith("sharing.profile.", StringComparison.Ordinal))
            .Subject;

        var missingProfile = await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.CodeAction,
                itemId))
            .Should().ThrowAsync<SurfaceEditException>();
        missingProfile.Which.Code.Should().Be("sharing.invalid-options");

        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.CodeAction,
                itemId,
                options: Options(("profileId", "no-such-profile"))))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "surface.item-not-found");

        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.CodeAction,
                otherGroup.Id,
                options: RowOptions(row)))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "sharing.group-mismatch");

        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.CodeAction,
                profileItem.Id,
                options: RowOptions(row)))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "sharing.group-mismatch");

        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.RefreshAction,
                otherGroup.Id,
                options: RowOptions(row),
                revision: revision))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "sharing.group-mismatch");

        await FluentActions.Awaiting(() => ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.RemoveAction,
                itemId,
                options: RowOptions(row)))
            .Should().ThrowAsync<SurfaceEditException>()
            .Where(exception => exception.Code == "surface.stale-revision");

        var code = Parse(await ExchangeAsync(
            harness.Provider,
            ShareSurfaceProvider.CodeAction,
            itemId,
            options: RowOptions(row)));
        code.GetProperty("code").GetString().Should().StartWith(ShareCodec.Prefix);
    }

    [Fact]
    public async Task ListPagesAllProfilesWithinBudgetAndKeepsLaterItemsActionable()
    {
        var game = new TestShareGame(
            "eco:active",
            new string('g', 96),
            "demo",
            new string('t', 96));
        for (var index = 0; index < 8; index++)
        {
            game.ExtraEntries.Add(new ShareContentEntry(
                $"provider:long-{index}",
                $"Provider {index}",
                "provider",
                Version: "1.0",
                Provider: $"provider{index}-" + new string((char)('a' + index), 54),
                ProjectId: "1.0",
                Required: true));
        }
        var harness = CreateHarness(registry => registry.Add(game));
        var names = Enumerable.Range(0, 70)
            .Select(index => $"P{index:000}-" + new string('n', 70))
            .ToArray();
        var escapedDescription = new string('"', 160);
        var escapedAuthor = new string('\\', 160);
        foreach (var name in names)
        {
            await harness.Manager.CreateAsync(
                "eco:active",
                "demo",
                name,
                escapedDescription,
                escapedAuthor,
                false);
        }

        var before = await CollectPagesAsync(harness);
        before.First.GetProperty("profileCount").GetInt32().Should().Be(70);
        before.First.GetProperty("profiles").GetArrayLength().Should().BeLessThan(64,
            "the per-call byte budget must trim a page of large rows");
        before.First.GetProperty("truncated").GetBoolean().Should().BeTrue();
        before.First.GetProperty("nextOffset").ValueKind.Should().Be(JsonValueKind.Number);
        before.Rows.Should().HaveCount(70);
        before.Rows.Select(row => row.GetProperty("name").GetString()!).Should().Equal(names);
        before.Rows.Select(row => row.GetProperty("id").GetString()!).Should().OnlyHaveUniqueItems();

        var surface = await harness.Provider.ReadAsync(CancellationToken.None);
        var surfaceItems = Items(surface);
        surfaceItems.Count(item => item.Id.StartsWith("sharing.profile.", StringComparison.Ordinal))
            .Should().Be(64, "the generic catalog keeps its bounded 64-profile cap");
        var groupItem = surfaceItems.Should()
            .ContainSingle(item =>
                item.Id.StartsWith("sharing.game.", StringComparison.Ordinal)
                && item.GameId == "eco:active")
            .Subject;
        var surfaceIds = surfaceItems.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var row in before.Rows)
        {
            var itemId = row.GetProperty("itemId").GetString()!;
            itemId.Should().Be(groupItem.Id);
            surfaceIds.Contains(itemId).Should().BeTrue();
            row.GetProperty("openItemId").GetString().Should().Be(itemId);
        }

        var laterRow = before.Rows[before.Rows.Count - 1];
        var laterName = laterRow.GetProperty("name").GetString()!;
        var laterItemId = laterRow.GetProperty("itemId").GetString()!;
        Items(surface).Should().Contain(item =>
            item.Id == laterItemId && item.GameId == "eco:active");
        var code = Parse(await ExchangeAsync(
            harness.Provider,
            ShareSurfaceProvider.CodeAction,
            laterItemId,
            options: RowOptions(laterRow)));
        code.GetProperty("code").GetString().Should().StartWith(ShareCodec.Prefix);
        var refreshed = Parse(await ExchangeAsync(
            harness.Provider,
            ShareSurfaceProvider.RefreshAction,
            laterItemId,
            options: RowOptions(laterRow),
            revision: laterRow.GetProperty("revision").GetString()!));
        refreshed.GetProperty("profile").GetProperty("revisionNumber").GetInt32().Should().Be(2);
        refreshed.GetProperty("profile").GetProperty("name").GetString().Should().Be(laterName);

        var removedRow = before.Rows[before.Rows.Count - 2];
        var removedName = removedRow.GetProperty("name").GetString()!;
        var removed = Parse(await ExchangeAsync(
            harness.Provider,
            ShareSurfaceProvider.RemoveAction,
            removedRow.GetProperty("itemId").GetString()!,
            options: RowOptions(removedRow),
            revision: removedRow.GetProperty("revision").GetString()!));
        removed.GetProperty("removed").GetBoolean().Should().BeTrue();

        var after = await CollectPagesAsync(harness);
        after.Revision.Should().NotBe(before.Revision);
        after.Rows.Should().HaveCount(69);
        after.Rows.Select(row => row.GetProperty("id").GetString()!).Should().OnlyHaveUniqueItems();
        var afterNames = after.Rows.Select(row => row.GetProperty("name").GetString()!).ToArray();
        afterNames.Should().NotContain(removedName);
        afterNames.Should().Contain(laterName);
    }

    [Fact]
    public async Task RequiredProvidersExposeOnlyExplicitFriendlyProvidersOnce()
    {
        var game = new TestShareGame("eco:drgish", "DRG-like Game", "drg-target", "DRG Target");
        game.ExtraEntries.AddRange(
        [
            new ShareContentEntry(
                "mods/local-a.jar",
                "local-a.jar",
                ShareContentKinds.Mod,
                Version: "1.0",
                Provider: "local",
                ProjectId: "local-pack",
                Sha256: new string('c', 64),
                Size: 256,
                Required: true),
            new ShareContentEntry(
                "mods/modio-b.jar",
                "modio-b.jar",
                ShareContentKinds.Mod,
                Version: "1.0",
                Provider: "modio",
                ProjectId: "12345",
                Sha256: new string('d', 64),
                Size: 256,
                Required: false),
            new ShareContentEntry(
                "provider:drg-mint",
                "DRG integration provider drg-mint",
                "provider",
                Version: "0.1.0-pre",
                Provider: "drg-mint",
                ProjectId: "0.1.0-pre",
                Required: true),
            new ShareContentEntry(
                "provider:drg-mint-again",
                "Duplicate DRG provider",
                "provider",
                Version: "0.2.0",
                Provider: "drg-mint",
                ProjectId: "0.2.0",
                Required: true),
            new ShareContentEntry(
                "provider:provider",
                "Placeholder provider",
                "provider",
                Provider: "provider",
                ProjectId: "provider",
                Required: true),
            new ShareContentEntry(
                "provider:example-mint",
                "Prefixed provider",
                "provider",
                Version: "1.0",
                Provider: "provider:example-mint",
                ProjectId: "1.0",
                Required: true),
        ]);
        game.ExtraReferences.AddRange(
        [
            new ShareContentEntry(
                "provider:drg-mint-reference",
                "Reference DRG provider",
                "provider",
                Version: "0.3.0",
                Provider: "drg-mint",
                ProjectId: "0.3.0",
                Required: true),
            new ShareContentEntry(
                "modio:12345",
                "modio reference",
                ShareContentKinds.Mod,
                Version: "1.0",
                Provider: "modio",
                ProjectId: "12345",
                Required: false),
        ]);
        var author = CreateHarness(registry => registry.Add(game));
        await CaptureViaFormAsync(author, "eco:drgish", "Provider Coop");
        var authorRow = ProfileRow(
            Parse(await ExchangeAsync(author.Provider, ShareSurfaceProvider.ListAction)),
            "Provider Coop");
        authorRow.GetProperty("requiredProviders").EnumerateArray()
            .Select(value => value.GetString()).ToArray()
            .Should().Equal(new[] { "DRG Mint", "Example Mint" });
        var feedFile = Path.Combine(_root, "feeds", "providers.rlshare");
        await PublishAsync(author, authorRow, feedFile);
        var missing = CreateHarness(_ => { });
        var preview = await PreviewAsync(missing, feedFile, "file");
        preview.GetProperty("requiredProviders").EnumerateArray()
            .Select(value => value.GetString()).ToArray()
            .Should().Equal(new[] { "DRG Mint", "Example Mint" });
    }

    [Fact]
    public async Task ActiveProfileGroupsPrecedeEmptyAdaptersAndListTruncatesOnlyOnProfileOmission()
    {
        var emptyOnly = CreateHarness(registry =>
        {
            for (var index = 0; index < 30; index++)
            {
                registry.Add(new TestShareGame(
                    $"eco:empty{index:00}",
                    $"AAA Empty {index:00}",
                    $"empty-target-{index:00}",
                    "Empty Target")
                {
                    NoTargets = true,
                });
            }
        });
        var emptyList = Parse(await ExchangeAsync(emptyOnly.Provider, ShareSurfaceProvider.ListAction));
        emptyList.GetProperty("profileCount").GetInt32().Should().Be(0);
        emptyList.GetProperty("profiles").GetArrayLength().Should().Be(0);
        emptyList.GetProperty("targetCount").GetInt32().Should().Be(0);
        emptyList.GetProperty("truncated").GetBoolean().Should().BeFalse(
            "hiding empty adapters is not profile omission");
        var emptySurface = await emptyOnly.Provider.ReadAsync(CancellationToken.None);
        Items(emptySurface).Should().Contain(item => item.Id == "sharing.games.more");

        var harness = CreateHarness(registry =>
        {
            for (var index = 0; index < 30; index++)
            {
                registry.Add(new TestShareGame(
                    $"eco:empty{index:00}",
                    $"AAA Empty {index:00}",
                    $"empty-target-{index:00}",
                    "Empty Target")
                {
                    NoTargets = true,
                });
            }
            registry.Add(new TestShareGame(
                "eco:active",
                "Zzz Active Game",
                "active-target",
                "Active Target"));
        });
        await harness.Manager.CreateAsync(
            "eco:active", "active-target", "Active One", null, null, false);
        await harness.Manager.CreateAsync(
            "eco:active", "active-target", "Active Two", null, null, false);
        var surface = await harness.Provider.ReadAsync(CancellationToken.None);
        var list = Parse(await ExchangeAsync(harness.Provider, ShareSurfaceProvider.ListAction));
        list.GetProperty("profileCount").GetInt32().Should().Be(2);
        list.GetProperty("targetCount").GetInt32().Should().Be(1);
        list.GetProperty("truncated").GetBoolean().Should().BeFalse();
        var profiles = list.GetProperty("profiles").EnumerateArray().ToArray();
        profiles.Should().HaveCount(2);
        foreach (var row in profiles)
        {
            var name = row.GetProperty("name").GetString();
            (name == "Active One" || name == "Active Two").Should().BeTrue();
            var itemId = row.GetProperty("itemId").GetString();
            itemId.Should().NotBeNullOrWhiteSpace();
            row.GetProperty("openItemId").GetString().Should().Be(itemId);
            row.GetProperty("canRefresh").GetBoolean().Should().BeTrue();
            row.GetProperty("canPublish").GetBoolean().Should().BeTrue();
            row.GetProperty("canRemove").GetBoolean().Should().BeTrue();
            Items(surface).Should().Contain(item => item.Id == itemId && item.GameId == "eco:active");
        }
        Items(surface).Should().Contain(item =>
            item.GameId == "eco:active"
            && item.Form != null
            && item.Form.Submit == ShareSurfaceProvider.CreateSubmit);
    }

    private static Task<SurfaceExchangeResult> ExchangeAsync(
        ShareSurfaceProvider provider,
        string action,
        string? itemId = null,
        string? input = null,
        IReadOnlyDictionary<string, string>? options = null,
        string? revision = null) =>
        provider.ExchangeAsync(
            new SurfaceExchangeRequest(
                ShareSurfaceProvider.SurfaceId,
                action,
                itemId,
                input,
                options,
                revision),
            CancellationToken.None);

    private static IReadOnlyDictionary<string, string> Options(params (string Key, string Value)[] pairs)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
            options[key] = value;
        return options;
    }

    private static IReadOnlyDictionary<string, string> RowOptions(
        JsonElement row,
        params (string Key, string Value)[] extra)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["profileId"] = row.GetProperty("id").GetString()!,
        };
        foreach (var (key, value) in extra)
            options[key] = value;
        return options;
    }

    private static JsonElement Parse(SurfaceExchangeResult result)
    {
        result.Output.Should().NotBeNullOrWhiteSpace();
        using var document = JsonDocument.Parse(result.Output!);
        return document.RootElement.Clone();
    }

    private static JsonElement ProfileRow(JsonElement list, string name) =>
        list.GetProperty("profiles").EnumerateArray().Single(row =>
            string.Equals(row.GetProperty("name").GetString(), name, StringComparison.Ordinal));

    private async Task<(List<JsonElement> Rows, string Revision, JsonElement First)> CollectPagesAsync(
        Harness harness)
    {
        var firstResult = await ExchangeAsync(
            harness.Provider,
            ShareSurfaceProvider.ListAction).ConfigureAwait(false);
        var first = Parse(firstResult);
        var revision = first.GetProperty("revision").GetString()!;
        firstResult.Revision.Should().Be(revision);
        var rows = new List<JsonElement>();
        var page = first;
        var offset = 0;
        var pages = 0;
        while (true)
        {
            var items = page.GetProperty("profiles").EnumerateArray().ToArray();
            items.Length.Should().BeLessThanOrEqualTo(64);
            rows.AddRange(items);
            var next = page.GetProperty("nextOffset");
            if (next.ValueKind == JsonValueKind.Null)
            {
                page.GetProperty("truncated").GetBoolean().Should().BeFalse();
                break;
            }
            next.ValueKind.Should().Be(JsonValueKind.Number);
            var nextOffset = next.GetInt32();
            nextOffset.Should().BeGreaterThan(offset);
            page.GetProperty("truncated").GetBoolean().Should().BeTrue();
            offset = nextOffset;
            var result = await ExchangeAsync(
                harness.Provider,
                ShareSurfaceProvider.ListAction,
                options: Options(("offset", offset.ToString(CultureInfo.InvariantCulture))))
                .ConfigureAwait(false);
            result.Revision.Should().Be(revision);
            page = Parse(result);
            page.GetProperty("revision").GetString().Should().Be(revision);
            page.GetProperty("profileCount").GetInt32().Should().Be(
                first.GetProperty("profileCount").GetInt32());
            pages++;
            pages.Should().BeLessThan(20);
        }
        return (rows, revision, first);
    }

    private async Task<JsonElement> PreviewAsync(
        Harness harness,
        string reference,
        string source,
        params (string Key, string Value)[] extra)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["source"] = source,
            ["replace"] = "false",
        };
        foreach (var (key, value) in extra)
            options[key] = value;
        var result = await ExchangeAsync(
            harness.Provider,
            ShareSurfaceProvider.PreviewAction,
            input: reference,
            options: options).ConfigureAwait(false);
        return Parse(result);
    }

    private static async Task<SurfaceExchangeResult> ImportAsync(
        Harness harness,
        string reference,
        JsonElement preview,
        string source,
        params (string Key, string Value)[] extra)
    {
        var planId = preview.GetProperty("planId").GetString()!;
        return await ImportWithPlanAsync(
            harness,
            reference,
            source,
            planId,
            preview.GetProperty("revisionId").GetString()!,
            extra).ConfigureAwait(false);
    }

    private static Task<SurfaceExchangeResult> ImportWithPlanAsync(
        Harness harness,
        string reference,
        string source,
        string planId,
        string expectedRevision,
        params (string Key, string Value)[] extra)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["source"] = source,
            ["planId"] = planId,
            ["expectedRevision"] = expectedRevision,
            ["allowWrite"] = "true",
            ["replace"] = "false",
        };
        foreach (var (key, value) in extra)
            options[key] = value;
        return harness.Provider.ExchangeAsync(
            new SurfaceExchangeRequest(
                ShareSurfaceProvider.SurfaceId,
                ShareSurfaceProvider.ImportAction,
                ItemId: null,
                Input: reference,
                Options: options,
                Revision: planId),
            CancellationToken.None);
    }

    private static async Task<JsonElement> PublishAsync(
        Harness harness,
        JsonElement profileRow,
        string destination,
        bool updateExisting = false)
    {
        var result = await ExchangeAsync(
            harness.Provider,
            ShareSurfaceProvider.PublishAction,
            profileRow.GetProperty("itemId").GetString()!,
            updateExisting ? null : destination,
            updateExisting
                ? RowOptions(profileRow, ("update", "true"))
                : RowOptions(profileRow),
            profileRow.GetProperty("revision").GetString()!).ConfigureAwait(false);
        return Parse(result);
    }

    private static async Task CaptureViaFormAsync(Harness harness, string gameId, string name)
    {
        var surface = await harness.Provider.ReadAsync(CancellationToken.None).ConfigureAwait(false);
        var target = Items(surface).Should()
            .ContainSingle(item =>
                item.GameId == gameId
                && item.Form != null
                && item.Form.Submit == ShareSurfaceProvider.CreateSubmit).Subject;
        await harness.Provider.SubmitAsync(
                FormRequest(surface, target, target.Form!.Revision!, name, "false"),
                CancellationToken.None)
            .ConfigureAwait(false);
    }

    private static SurfaceFormRequest FormRequest(
        ModuleSurface surface,
        SurfaceItem item,
        string revision,
        string name,
        string includeUserFiles) =>
        new(
            surface.Id,
            item.Id,
            revision,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["name"] = name,
                ["includeUserFiles"] = includeUserFiles,
            });

    private static string ThisCode()
    {
        var bytes = Encoding.UTF8.GetBytes("config");
        var attachment = new ShareAttachment(
            "fake/config.txt",
            Convert.ToHexStringLower(SHA256.HashData(bytes)),
            bytes.LongLength,
            Convert.ToBase64String(bytes));
        var now = DateTimeOffset.UtcNow;
        var document = new ShareProfileDocument(
            ShareCodec.SchemaVersion,
            Guid.NewGuid().ToString("N"),
            "Validation",
            null,
            null,
            "eco:fake",
            "Fake Game",
            1,
            string.Empty,
            now,
            now,
            new ShareGamePayload("fake/v1", "{\"version\":\"1.0\"}"),
            [attachment],
            [],
            128);
        document = ShareCodec.Sort(document);
        document = document with { RevisionId = ShareCodec.ComputeRevisionId(document) };
        return ShareCodec.Encode(document);
    }

    private static SurfaceItem[] Items(ModuleSurface surface) =>
        surface.Sections.SelectMany(section => section.Items).ToArray();

    private static string VisibleText(ModuleSurface surface) =>
        string.Join(
            " ",
            Items(surface).SelectMany(item => new[]
            {
                item.Id,
                item.Title,
                item.Subtitle ?? string.Empty,
                item.GameId ?? string.Empty,
                item.Form?.Submit ?? string.Empty,
                item.Form?.Revision ?? string.Empty,
                string.Join(",", item.Form?.Effects ?? Array.Empty<string>()),
                string.Join(
                    " ",
                    item.Form?.Fields.SelectMany(field => new[]
                    {
                        field.Name,
                        field.Label,
                        field.Default ?? string.Empty,
                    }) ?? Array.Empty<string>()),
            }));

    private Harness CreateHarness(
        Action<ShareGameRegistry> configure,
        IGameTargetRegistry? targets = null,
        IGameTargetCheckpoints? checkpoints = null)
    {
        var registry = new ShareGameRegistry();
        configure(registry);
        var store = new InMemoryStore();
        var handler = new CountingHandler();
        var root = Path.Combine(_root, "harness-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        var manager = new ShareManager(
            registry,
            store,
            root,
            new HttpClient(handler),
            targets: targets,
            checkpoints: checkpoints);
        return new Harness(
            manager,
            registry,
            store,
            handler,
            root,
            new ShareSurfaceProvider(manager, registry));
    }

    private sealed class Harness(
        ShareManager manager,
        ShareGameRegistry games,
        IStore store,
        CountingHandler handler,
        string root,
        ShareSurfaceProvider provider)
    {
        public ShareManager Manager { get; } = manager;
        public ShareGameRegistry Games { get; } = games;
        public IStore Store { get; } = store;
        public CountingHandler Handler { get; } = handler;
        public string Root { get; } = root;
        public ShareSurfaceProvider Provider { get; } = provider;
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Requests { get; private set; }

        public string? ResponseBody { get; set; }

        public Uri? LastRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            LastRequestUri = request.RequestUri;
            if (ResponseBody is null)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ResponseBody, Encoding.UTF8, "text/plain"),
            });
        }
    }

    private sealed class SilentShareConsole : IShareConsole
    {
        public bool IsStdoutRedirected => true;

        public void WriteStdout(string text)
        {
        }

        public void WriteStderr(string text)
        {
        }
    }

    private sealed class TestShareGame(
        string gameId,
        string displayName,
        string targetId = "demo",
        string targetName = "Demo Target") : IShareGame, IShareGamePayloadContract, IShareGameLocalAdditions
    {
        private string _fingerprint = "initial";

        public SharePayloadContract PayloadContract => SharePayloadContract.Normalized;

        public string GameId { get; } = gameId;

        public string DisplayName { get; } = displayName;

        public string TargetId { get; } = targetId;

        public string TargetName { get; } = targetName;

        public bool SupportsLocalAdditions { get; set; }

        public bool PreviewRequiresUserData { get; set; }

        public bool PreserveConflict { get; set; }

        public string? PreviewConflict { get; set; }

        public string? PreviewRefusalCode { get; set; }

        public Exception? ListError { get; set; }

        public bool NoTargets { get; set; }

        public bool TargetMissing { get; set; }

        public string? CaptureWarning { get; set; }

        public ShareStagePlan? StagePlan { get; set; } = new(GameTargetKind.Profile, "Imported profile");

        public List<ShareSource> Sources { get; } =
        [
            new ShareSource("net", "https://example.invalid/", "fixture downloads"),
        ];

        public List<ShareContentEntry> ExtraEntries { get; } = [];

        public List<ShareContentEntry> ExtraReferences { get; } = [];

        public int ApplyCount { get; private set; }

        public ShareApplyRequest? LastApply { get; private set; }

        public void AddSource(string prefix) =>
            Sources.Add(new ShareSource("net", prefix, "extra source"));

        public void MutateLocalState() => _fingerprint = "changed-" + Guid.NewGuid().ToString("N");

        public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(CancellationToken ct = default)
        {
            var error = ListError;
            if (error is not null)
                return Task.FromException<IReadOnlyList<ShareLocalTarget>>(error);
            if (NoTargets)
                return Task.FromResult<IReadOnlyList<ShareLocalTarget>>(
                    Array.Empty<ShareLocalTarget>());
            return Task.FromResult<IReadOnlyList<ShareLocalTarget>>(
                new[]
                {
                    new ShareLocalTarget(
                        GameId,
                        DisplayName,
                        TargetId,
                        TargetName,
                        "1.0",
                        "fixture instance",
                        3),
                });
        }

        public Task<ShareCapture> CaptureAsync(
            ShareCaptureRequest request,
            CancellationToken ct = default)
        {
            var bytes = Encoding.UTF8.GetBytes("config contents " + GameId + " " + request.Target.Id);
            var attachment = new ShareAttachment(
                "fake/" + GameId.Replace(':', '-') + "/config.txt",
                Convert.ToHexStringLower(SHA256.HashData(bytes)),
                bytes.LongLength,
                Convert.ToBase64String(bytes));
            var payload = JsonSerializer.Serialize(
                new { version = "1.0", game = GameId, target = request.Target.Id });
            var entries = new List<ShareContentEntry>
            {
                new(
                    "mods/a.jar",
                    "a.jar",
                    ShareContentKinds.Mod,
                    Version: "1.0",
                    Provider: "fixture",
                    Sha256: new string('a', 64),
                    Size: 4096,
                    Required: true),
                new(
                    "mods/b.jar",
                    "b.jar",
                    ShareContentKinds.Mod,
                    Version: "1.0",
                    Provider: "fixture",
                    Sha256: new string('b', 64),
                    Size: 1024,
                    Required: false),
            };
            entries.AddRange(ExtraEntries);
            var payloadEntry = new ShareGamePayload("fixture/v1", payload)
            {
                References = ExtraReferences.Count > 0 ? ExtraReferences.ToArray() : null,
            };
            return Task.FromResult(new ShareCapture(
                payloadEntry,
                [attachment],
                Sources.ToArray(),
                ApproximateBytes: 4096,
                Warning: CaptureWarning)
            {
                Manifest = new ShareContentManifest(entries),
            });
        }

        public Task<SharePreview> PreviewAsync(
            SharePreviewRequest request,
            CancellationToken ct = default)
        {
            var preserveBlocked = PreserveConflict && request.PreserveLocalAdditions;
            var conflict = preserveBlocked
                ? "Local addition conflict: managed file changed."
                : PreviewConflict;
            var canApply = conflict is null;
            var files = request.Profile.Manifest?.Entries.Select(entry => new ShareFileChange(
                entry.Id,
                preserveBlocked && entry.Id == "mods/b.jar"
                    ? ShareFileChanges.Preserve
                    : ShareFileChanges.Add,
                entry.Name,
                entry.Version,
                entry.Size,
                entry.Required,
                entry.Sha256 is not null,
                preserveBlocked && entry.Id == "mods/b.jar"
                    ? "local addition preserved"
                    : null)).ToArray() ?? Array.Empty<ShareFileChange>();
            return Task.FromResult(new SharePreview(
                canApply,
                canApply
                    ? $"Would materialize {request.Profile.Name} r{request.Profile.Revision}"
                    : "Blocked",
                ["create local target", "write config"],
                request.Profile.Sources,
                DownloadBytes: 4096,
                Conflicts: conflict is null ? Array.Empty<string>() : new[] { conflict },
                Warnings: Array.Empty<string>())
            {
                Files = files,
                Stage = StagePlan,
                RequiresUserData = PreviewRequiresUserData,
                RefusalCode = preserveBlocked
                    ? ShareCodes.PreserveConflict
                    : PreviewRefusalCode,
            });
        }

        public Task<ShareApplyResult> ApplyAsync(
            ShareApplyRequest request,
            CancellationToken ct = default)
        {
            ApplyCount++;
            LastApply = request;
            if (PreviewConflict is not null)
            {
                return Task.FromResult(new ShareApplyResult(
                    false,
                    request.LocalTargetId,
                    "the fixture adapter refused the write",
                    [],
                    []));
            }
            _fingerprint = request.Profile.RevisionId;
            return Task.FromResult(new ShareApplyResult(
                true,
                request.LocalTargetId ?? TargetId,
                "materialized",
                ["wrote config"],
                []));
        }

        public Task<string?> FingerprintAsync(
            string localTargetId,
            CancellationToken ct = default) =>
            Task.FromResult<string?>(TargetMissing ? null : _fingerprint);
    }

    private sealed class FakeTargets(bool allowsAutoApply) : IGameTargetRegistry
    {
        private readonly GameTarget _target = new(
            "eco:fake",
            "Fake Game",
            "demo",
            "Platform Demo",
            GameTargetKind.Profile,
            GameTargetIsolation.Switched,
            "1.0",
            3,
            Active: true)
        {
            Capabilities = [GameTargetCapabilities.Share],
            Rules = new GameTargetRules(CanSelect: true, AllowsAutoApply: allowsAutoApply),
        };

        public Task<IReadOnlyList<GameTarget>> ListAsync(
            string? gameId = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GameTarget>>([_target]);

        public Task<GameTarget?> FindAsync(
            string gameId, string targetId, CancellationToken ct = default) =>
            Task.FromResult<GameTarget?>(
                string.Equals(targetId, _target.Id, StringComparison.Ordinal) ? _target : null);

        public Task<GameTarget> SelectAsync(
            string gameId, string targetId, CancellationToken ct = default) =>
            Task.FromResult(_target);

        public Task<GameTarget> CreateAsync(
            string gameId, GameTargetCreateRequest request, CancellationToken ct = default) =>
            Task.FromException<GameTarget>(new NotSupportedException());

        public Task DeleteAsync(
            string gameId, string targetId, CancellationToken ct = default) =>
            Task.FromException(new NotSupportedException());
    }
}
