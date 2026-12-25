using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using Re.Module.Sharing.Desktop;
using Re.Product;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.Headless.Tests;

/// <summary>Narrow outcome tests for Sharing's desktop review, card toggles, paste bounds and
/// embedded party receiver. Only user-visible outcomes are asserted; no wiring or transport
/// placement is inspected.</summary>
public sealed class SharingWorkflowTests
{
    private const string ShareItemId = "sharing.profile.abc";

    private static ModuleSurface Surface(params SurfaceItem[] items) =>
        new("sharing.status", "Sharing", [new SurfaceSection("sharing.games", "Games", items)]);

    private static DesktopSurfaceContext Context(
        ModuleSurface? surface = null,
        Action? openModules = null,
        Func<SurfaceExchangeRequest, CancellationToken, Task<SurfaceExchangeResult>>? exchange = null,
        IDesktopReviewHost? reviewHost = null) =>
        new(
            surface ?? Surface(),
            _ => { },
            () => { },
            () => { },
            false)
        {
            ExchangeAsync = exchange,
            OpenModules = openModules,
            OpenLibrary = () => { },
            ReviewHost = reviewHost,
        };

    private static string? OptionValue(SurfaceExchangeRequest request, string key) =>
        request.Options is not null
        && request.Options.TryGetValue(key, out var value)
            ? value
            : null;

    private static string? OffsetOption(SurfaceExchangeRequest request) =>
        OptionValue(request, "offset");

    private static string ListPageJson(
        string revision,
        int profileCount,
        bool truncated,
        int? nextOffset,
        params object[] profiles)
    {
        var payload = new Dictionary<string, object?>
        {
            ["revision"] = revision,
            ["profileCount"] = profileCount,
            ["truncated"] = truncated,
            ["targetReadFailed"] = false,
            ["recordReadFailed"] = false,
            ["adapterErrorCount"] = 0,
            ["targetCount"] = 1,
            ["profiles"] = profiles,
        };
        if (nextOffset is { } next)
            payload["nextOffset"] = next;
        return JsonSerializer.Serialize(payload);
    }

    private static object ProfileRowJson(
        string id,
        string name,
        string role,
        string gameId = "eco:minecraft",
        string? itemId = null)
    {
        var owned = string.Equals(role, "owned", StringComparison.Ordinal);
        var sharedItem = itemId ?? "sharing.profile." + id;
        return new Dictionary<string, object?>
        {
            ["id"] = id,
            ["itemId"] = sharedItem,
            ["openItemId"] = sharedItem,
            ["revision"] = "write-" + id,
            ["name"] = name,
            ["profileName"] = name,
            ["gameId"] = gameId,
            ["gameName"] = "Minecraft",
            ["role"] = role,
            ["policy"] = "track",
            ["autoApply"] = false,
            ["revisionNumber"] = 1,
            ["revisionId"] = "rev-" + id,
            ["sourceKind"] = "file",
            ["hasFeed"] = false,
            ["approximateBytes"] = 10L,
            ["attachments"] = 0,
            ["published"] = false,
            ["hasPublishedDestination"] = false,
            ["updatedAt"] = "2026-12-23T18:09:46.4451347+00:00",
            ["canSync"] = false,
            ["canPublish"] = owned,
            ["canPublishAgain"] = false,
            ["canRefresh"] = owned,
            ["canRemove"] = true,
            ["canToggleAutoApply"] = false,
            ["canKeepLocalExtras"] = false,
            ["keepLocalExtras"] = false,
            ["gameInstalled"] = true,
            ["manageModules"] = false,
            ["requiredProviders"] = Array.Empty<string>(),
        };
    }

    private static ShareReviewCallbacks Callbacks(
        Action? dismissed = null,
        Action? openModules = null,
        Func<ShareReviewViewModel, CancellationToken, Task>? import = null)
    {
        Func<ShareReviewViewModel, CancellationToken, Task> importCallback =
            import ?? ((_, _) => Task.CompletedTask);
        Action dismissedCallback = dismissed ?? (() => { });
        return new ShareReviewCallbacks(importCallback, dismissedCallback, openModules);
    }

    private static SharePreviewData SamplePreview(
        string gameId = "eco:minecraft",
        string gameName = "Minecraft",
        string sourceKind = "file",
        string? feedLabel = "Coop.rlshare",
        bool canApply = true,
        bool blocked = false,
        bool manageModules = false,
        bool needsUserData = false,
        string planId = "plan-1",
        string revisionId = "rev-1") =>
        new(
            Name: "Friday Coop",
            ProfileName: "Friday Coop",
            GameId: gameId,
            GameName: gameName,
            Author: "Alex",
            Description: "Weekend build",
            RevisionNumber: 3,
            RevisionId: revisionId,
            CodeLength: 1200,
            SourceKind: sourceKind,
            FeedLabel: feedLabel,
            PlanId: planId,
            CanApply: canApply,
            Blocked: blocked,
            GameInstalled: true,
            RequiredGameId: string.Empty,
            RequiredProviders: [],
            ManageModules: manageModules,
            Summary: "Adds two mods",
            Steps: ["Adds Sodium"],
            Sources: [],
            DownloadBytes: 1024,
            Conflicts: [],
            Warnings: [],
            Files: [],
            NeedsUserData: needsUserData,
            ApproximateBytes: 2048,
            StageText: null,
            PreserveLocalAdditionsSupported: false,
            RefusalCode: string.Empty);

    private static ShareProfileData SampleProfile(
        string role = "followed",
        string policy = "track",
        bool hasFeed = true,
        bool canToggleAutoApply = false,
        bool canKeepExtras = false,
        bool keepExtras = false,
        string id = "profile-1",
        string gameId = "eco:minecraft")
    {
        var owned = string.Equals(role, "owned", StringComparison.Ordinal);
        return new ShareProfileData(
            Id: id,
            ItemId: ShareItemId,
            Revision: "write-1",
            Name: "Coop",
            ProfileName: "Coop",
            GameId: gameId,
            GameName: "Minecraft",
            Role: role,
            Policy: policy,
            AutoApply: false,
            RevisionNumber: 2,
            RevisionId: "rev-2",
            SourceKind: hasFeed ? "file" : "code",
            HasFeed: hasFeed,
            FeedLabel: hasFeed ? "Coop.rlshare" : null,
            ApproximateBytes: 100,
            Attachments: 0,
            Description: null,
            Author: null,
            LocalTarget: "instance-1",
            LocalTargetName: "Default",
            Published: false,
            PublishedRevisionId: null,
            PublishedName: null,
            HasPublishedDestination: false,
            CaptureWarning: null,
            LastError: null,
            UpdatedAt: null,
            LastCheckedAt: null,
            CanSync: !owned && policy == "track" && hasFeed,
            CanPublish: owned,
            CanPublishAgain: false,
            CanRefresh: owned,
            CanRemove: true,
            CanToggleAutoApply: canToggleAutoApply,
            CanKeepLocalExtras: canKeepExtras,
            KeepLocalExtras: keepExtras,
            GameInstalled: true,
            OpenItemId: ShareItemId);
    }

    private static string PreviewJson(string gameId, string gameName) =>
        $$"""
        {
          "name": "Friend Coop",
          "profileName": "Friend Coop",
          "gameId": "{{gameId}}",
          "gameName": "{{gameName}}",
          "author": "",
          "description": "",
          "revisionNumber": 2,
          "revisionId": "rev-2",
          "codeLength": 42,
          "sourceKind": "code",
          "planId": "plan-1",
          "revision": "plan-1",
          "canApply": true,
          "blocked": false,
          "gameInstalled": true,
          "manageModules": false,
          "summary": "Adds a cozy setup",
          "steps": [],
          "sources": [],
          "downloadBytes": 0,
          "conflicts": [],
          "warnings": [],
          "files": [],
          "approximateBytes": 10,
          "needsUserData": false
        }
        """;

    [AvaloniaFact]
    public void Review_requires_explicit_follow_auto_and_user_data_consent_and_codes_cannot_opt_in()
    {
        var file = ShareReviewViewModel.FromPreview(SamplePreview(), Callbacks());
        file.CanFollow.Should().BeTrue();
        file.Follow.Should().BeFalse("following a feed is an explicit choice");
        file.CanAutoApply.Should().BeFalse();
        file.AutoApply.Should().BeFalse("auto-apply starts off");
        file.CanApply.Should().BeTrue();
        file.CanImport.Should().BeTrue();

        file.AutoApply = true;
        file.AutoApply.Should().BeFalse("auto-apply cannot be enabled without following");

        file.Follow = true;
        file.CanAutoApply.Should().BeTrue();
        file.AutoApply.Should().BeFalse();
        file.AutoApply = true;
        file.AutoApply.Should().BeTrue();
        file.Follow = false;
        file.Follow.Should().BeFalse();
        file.AutoApply.Should().BeFalse("turning follow off clears auto-apply");

        var userData = ShareReviewViewModel.FromPreview(
            SamplePreview(needsUserData: true), Callbacks());
        userData.CanIncludeUserData.Should().BeTrue();
        userData.IncludeUserData.Should().BeFalse();
        userData.IncludeUserData = true;
        userData.IncludeUserData.Should().BeTrue();

        var code = ShareReviewViewModel.FromPreview(
            SamplePreview(sourceKind: "code", feedLabel: null), Callbacks());
        code.CanFollow.Should().BeFalse();
        code.Follow = true;
        code.Follow.Should().BeFalse("one-shot codes cannot be followed");
        code.CanAutoApply.Should().BeFalse();
        code.AutoApply = true;
        code.AutoApply.Should().BeFalse();
        code.CanApply.Should().BeTrue();
    }

    [AvaloniaFact]
    public void Received_paste_refuses_local_paths_and_over_limit_codes_while_browse_previews_a_picked_file()
    {
        var gateway = new FakeGateway();
        var model = new SharingViewModel(Context(), gateway);
        model.IsBusy.Should().BeFalse();
        var changed = new List<string?>();
        model.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        foreach (var pasted in new[]
                 {
                     "/tmp/Coop.rlshare",
                     @"C:\Users\me\Coop.rlshare",
                     "file:///tmp/Coop.rlshare",
                 })
        {
            model.ReceivedInput = pasted;
            model.PreviewCommand.Execute(null);
            model.Review.Should().BeNull($"{pasted} is neither a share code nor an http(s) link");
            model.ShowReview.Should().BeFalse();
            model.HasInputError.Should().BeTrue();
            gateway.PreviewRequests.Should().BeEmpty("a pasted path must never reach the provider");
        }
        changed.Should().Contain(nameof(SharingViewModel.CanPreview),
            "typing into the paste field must re-enable the Preview binding");

        model.ReceivedInput = "RLSHARE1:" + new string('A', SharingLimits.MaxPastedReference);
        model.ReceivedInput.Should().BeEmpty("an over-limit paste is refused, not truncated");
        model.HasInputError.Should().BeTrue();
        model.InputError.Should().Contain(".rlshare");
        gateway.PreviewRequests.Should().BeEmpty();

        model.ReceivedInput = "RLSHARE1:" + new string('中', 90_000);
        model.ReceivedInput.Should().BeEmpty("over the UTF-8 input bound is refused too");
        model.HasInputError.Should().BeTrue();
        gateway.PreviewRequests.Should().BeEmpty();

        gateway.OnPreview = (_, _, _, _) => Task.FromResult(SamplePreview());
        model.AttachView(
            () => Task.FromResult<string?>("/picked/Coop.rlshare"),
            _ => Task.FromResult<string?>(null),
            _ => Task.FromResult(true));
        model.BrowseFileCommand.Execute(null);

        gateway.PreviewRequests.Should().ContainSingle()
            .Which.Should().Be(("/picked/Coop.rlshare", true, false));
        model.Review.Should().NotBeNull();
        model.ShowReview.Should().BeTrue();
        model.HasInputError.Should().BeFalse();
    }

    [AvaloniaFact]
    public void Refused_row_toggles_revert_and_report_the_refusal()
    {
        var profile = SampleProfile(
            policy: "track",
            hasFeed: true,
            canToggleAutoApply: true,
            canKeepExtras: true,
            keepExtras: false);
        var gateway = new FakeGateway
        {
            OnList = _ => Task.FromResult(new ShareListData([profile], "snap-1", false, false, 0, 1, 1, false)),
            OnSetKeepLocalExtras = (_, _, _, _, _) => Task.FromException<ShareProfileData?>(
                new ShareExchangeException(
                    "share.apply-failed",
                    "Local extra mods conflict with the shared build.")),
            OnSetAutoApply = (_, _, _, _, _) => Task.FromException<ShareProfileData?>(
                new ShareExchangeException(
                    "share.auto-apply-unsupported",
                    "Background auto-apply is not allowed here.")),
        };
        var surface = Surface(new SurfaceItem(ShareItemId, "Coop", null, "eco:minecraft"));
        var model = new SharingViewModel(Context(surface), gateway);
        var row = model.ReceivedProfiles.Should().ContainSingle().Subject;
        row.KeepLocalExtras.Should().BeFalse();
        row.SupportsLocalExtras.Should().BeTrue();
        row.CanKeepLocalExtras.Should().BeTrue();

        row.KeepLocalExtras = true;

        row.KeepLocalExtras.Should().BeFalse("a refused local-extras change reverts");
        model.HasError.Should().BeTrue();
        model.ErrorMessage.Should().Contain("conflict");

        model.DismissErrorCommand.Execute(null);
        model.HasError.Should().BeFalse();

        row.AutoApply.Should().BeFalse();
        row.CanAutoApply.Should().BeTrue();
        row.AutoApply = true;

        row.AutoApply.Should().BeFalse("a refused auto-apply change reverts");
        model.HasError.Should().BeTrue();
        model.ErrorMessage.Should().Contain("auto-apply");
        gateway.ItemCalls.Should().Contain(("setKeepLocalExtras", ShareItemId, "profile-1"));
        gateway.ItemCalls.Should().Contain(("setAutoApply", ShareItemId, "profile-1"));
    }

    [AvaloniaFact]
    public void Missing_adapter_offers_manage_modules_but_malformed_input_does_not()
    {
        var openModulesCalls = 0;
        var missing = new FakeGateway
        {
            OnPreview = (_, _, _, _) => Task.FromException<SharePreviewData>(
                new ShareExchangeException(
                    "share.game-unsupported",
                    "No share adapter is installed for game 'eco:example'.")),
        };
        var blocked = new SharingViewModel(
            Context(openModules: () => openModulesCalls++), missing);
        blocked.ReceivedInput = "RLSHARE1:AAAA";
        blocked.PreviewCommand.Execute(null);

        blocked.Review.Should().NotBeNull();
        blocked.Review!.IsBlocked.Should().BeTrue();
        blocked.Review.CanImport.Should().BeFalse();
        blocked.Review.ShowManageModules.Should().BeTrue();
        blocked.Review.OpenModulesCommand.Execute(null);
        openModulesCalls.Should().Be(1);

        var malformed = new FakeGateway
        {
            OnPreview = (_, _, _, _) => Task.FromException<SharePreviewData>(
                new ShareExchangeException(
                    "share.invalid-profile",
                    "This share code or file is damaged or incomplete.")),
        };
        var model = new SharingViewModel(
            Context(openModules: () => openModulesCalls++), malformed);
        model.ReceivedInput = "RLSHARE1:broken";
        model.PreviewCommand.Execute(null);

        model.Review.Should().BeNull();
        model.ShowReview.Should().BeFalse();
        model.HasInputError.Should().BeTrue();
        model.InputError.Should().Contain("damaged");
        openModulesCalls.Should().Be(1, "malformed input is not a module handoff");
    }

    [AvaloniaFact]
    public void Truncated_list_warns_only_when_profile_rows_are_missing()
    {
        static ShareListData ListData(int shown, int total, bool truncated)
        {
            IReadOnlyList<ShareProfileData> profiles = [];
            if (shown > 0)
                profiles = [SampleProfile()];
            return new ShareListData(
                profiles,
                "rev-1",
                TargetReadFailed: false,
                RecordReadFailed: false,
                AdapterErrorCount: 0,
                TargetCount: 1,
                ProfileCount: total,
                Truncated: truncated);
        }

        var allDropped = new SharingViewModel(
            Context(),
            new FakeGateway { OnList = _ => Task.FromResult(ListData(0, 2, truncated: true)) });
        allDropped.HasReceivedProfiles.Should().BeFalse();
        allDropped.HasPublishedProfiles.Should().BeFalse();
        allDropped.HasListWarning.Should().BeTrue();
        allDropped.ListWarning.Should().Contain("2 shared profiles").And.Contain("rl share list");

        var allIncluded = new SharingViewModel(
            Context(),
            new FakeGateway { OnList = _ => Task.FromResult(ListData(1, 1, truncated: true)) });
        allIncluded.ReceivedProfiles.Should().ContainSingle();
        allIncluded.HasListWarning.Should().BeFalse(
            "truncated empty groups unrelated to included profiles need no warning");

        var brandNew = new SharingViewModel(
            Context(),
            new FakeGateway { OnList = _ => Task.FromResult(ListData(0, 0, truncated: true)) });
        brandNew.HasReceivedProfiles.Should().BeFalse();
        brandNew.HasListWarning.Should().BeFalse("a new profile with no rows needs no warning");
    }

    [AvaloniaFact]
    public void Truncated_exchange_list_without_rows_surfaces_the_warning()
    {
        const string json = """
            {"revision":"rev-1","profiles":[],"profileCount":2,"truncated":true,
             "targetReadFailed":false,"recordReadFailed":false,"adapterErrorCount":0,"targetCount":1}
            """;
        var context = Context(
            exchange: (_, _) => Task.FromResult(new SurfaceExchangeResult(Output: json)));
        var model = new SharingViewModel(context, new SharingExchangeGateway(context));

        model.HasReceivedProfiles.Should().BeFalse();
        model.HasPublishedProfiles.Should().BeFalse();
        model.HasListWarning.Should().BeTrue();
        model.ListWarning.Should().Contain("2 shared profiles").And.Contain("rl share list");
    }

    [AvaloniaFact]
    public async Task List_pages_aggregate_all_profiles_and_clear_truncation_when_complete()
    {
        var requests = new List<SurfaceExchangeRequest>();
        var context = Context(exchange: (request, _) =>
        {
            requests.Add(request);
            var offset = OffsetOption(request);
            var json = offset switch
            {
                null => ListPageJson("rev-1", 3, truncated: true, nextOffset: 64,
                    ProfileRowJson("owned-1", "My Coop", "owned"),
                    ProfileRowJson("followed-1", "Weekend Coop", "followed")),
                "64" => ListPageJson("rev-1", 3, truncated: false, nextOffset: null,
                    ProfileRowJson("followed-2", "Friend Coop", "followed")),
                _ => throw new InvalidOperationException($"Unexpected list offset '{offset}'."),
            };
            return Task.FromResult(new SurfaceExchangeResult(Output: json));
        });

        var list = await new SharingExchangeGateway(context).ListAsync(CancellationToken.None);

        list.Revision.Should().Be("rev-1");
        list.ProfileCount.Should().Be(3);
        list.Truncated.Should().BeFalse("all declared profiles were fetched");
        list.Profiles.Select(profile => profile.Id)
            .Should().Equal("owned-1", "followed-1", "followed-2");
        requests.Should().HaveCount(2);
        requests[0].SurfaceId.Should().Be("sharing.status");
        requests[0].Action.Should().Be("list");
        requests[0].ItemId.Should().BeNull();
        requests[0].Input.Should().BeNull();
        requests[0].Revision.Should().BeNull();
        requests[0].Options.Should().BeNull();
        requests[1].Options!.TryGetValue("offset", out var secondOffset).Should().BeTrue();
        secondOffset.Should().Be("64");
    }

    [AvaloniaFact]
    public async Task List_pages_reject_changed_revision_or_total_without_mixing()
    {
        DesktopSurfaceContext ContextWith(string first, string second) => Context(
            exchange: (request, _) =>
            {
                var offset = OffsetOption(request);
                return Task.FromResult(
                    new SurfaceExchangeResult(Output: offset is null ? first : second));
            });

        var revisionFirst = ListPageJson(
            "rev-1", 2, true, 64, ProfileRowJson("p1", "One", "followed"));
        var revisionSecond = ListPageJson(
            "rev-2", 2, false, null, ProfileRowJson("p2", "Two", "followed"));
        await FluentActions.Awaiting(() =>
                new SharingExchangeGateway(ContextWith(revisionFirst, revisionSecond))
                    .ListAsync(CancellationToken.None))
            .Should().ThrowAsync<ShareExchangeException>()
            .Where(exception => exception.Code == "sharing.list-changed"
                && exception.Message.Contains("Refresh", StringComparison.Ordinal));

        var totalFirst = ListPageJson(
            "rev-1", 2, true, 64, ProfileRowJson("p1", "One", "followed"));
        var totalSecond = ListPageJson(
            "rev-1", 3, false, null, ProfileRowJson("p2", "Two", "followed"));
        await FluentActions.Awaiting(() =>
                new SharingExchangeGateway(ContextWith(totalFirst, totalSecond))
                    .ListAsync(CancellationToken.None))
            .Should().ThrowAsync<ShareExchangeException>()
            .Where(exception => exception.Code == "sharing.list-changed"
                && exception.Message.Contains("Refresh", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task List_pages_reject_non_advancing_offsets_without_looping()
    {
        var repeatedCalls = 0;
        var repeated = Context(exchange: (request, _) =>
        {
            repeatedCalls++;
            var offset = OffsetOption(request);
            var json = offset is null
                ? ListPageJson("rev-1", 3, true, 64, ProfileRowJson("p1", "One", "followed"))
                : ListPageJson("rev-1", 3, true, 64, ProfileRowJson("p2", "Two", "followed"));
            return Task.FromResult(new SurfaceExchangeResult(Output: json));
        });
        await FluentActions.Awaiting(() =>
                new SharingExchangeGateway(repeated).ListAsync(CancellationToken.None))
            .Should().ThrowAsync<ShareExchangeException>()
            .Where(exception => exception.Code == "sharing.list-invalid");
        repeatedCalls.Should().Be(2);

        var zeroCalls = 0;
        var zero = Context(exchange: (_, _) =>
        {
            zeroCalls++;
            var json = ListPageJson(
                "rev-1", 2, true, 0, ProfileRowJson("p1", "One", "followed"));
            return Task.FromResult(new SurfaceExchangeResult(Output: json));
        });
        await FluentActions.Awaiting(() =>
                new SharingExchangeGateway(zero).ListAsync(CancellationToken.None))
            .Should().ThrowAsync<ShareExchangeException>()
            .Where(exception => exception.Code == "sharing.list-invalid");
        zeroCalls.Should().Be(1);
    }

    [AvaloniaFact]
    public void Party_profile_listing_uses_paginated_owned_profiles()
    {
        var offsets = new List<string?>();
        var context = Context(exchange: (request, _) =>
        {
            var offset = OffsetOption(request);
            offsets.Add(offset);
            var json = offset is null
                ? ListPageJson("rev-1", 2, true, 64,
                    ProfileRowJson("other-owned", "Other Game Coop", "owned", "eco:other"))
                : ListPageJson("rev-1", 2, false, null,
                    ProfileRowJson("target-owned", "Terraria Coop", "owned", "minecraft"));
            return Task.FromResult(new SurfaceExchangeResult(Output: json));
        });

        var options = new SharingDesktop().CreateProfileExchange(context).Profiles("eco:minecraft");

        options.Should().ContainSingle();
        options[0].Id.Should().Be("target-owned");
        options[0].Name.Should().Be("Terraria Coop");
        offsets.Should().HaveCount(2);
        offsets[0].Should().BeNull();
        offsets[1].Should().Be("64");
    }

    [AvaloniaFact]
    public async Task Row_actions_send_shared_item_id_and_profile_id_option()
    {
        const string sharedItem = "sharing.game.shared";
        const string profileId = "profile-a";
        const string revision = "write-a";
        var requests = new List<SurfaceExchangeRequest>();
        var context = Context(exchange: (request, _) =>
        {
            requests.Add(request);
            var json = request.Action == "code"
                ? """{"code":"RLSHARE1:CONFIRMED"}"""
                : "{}";
            return Task.FromResult(new SurfaceExchangeResult(Output: json));
        });
        var gateway = new SharingExchangeGateway(context);

        (await gateway.CodeAsync(sharedItem, profileId, CancellationToken.None))
            .Should().Be("RLSHARE1:CONFIRMED");
        await gateway.PublishAsync(
            sharedItem, profileId, revision, update: false, "out.rlshare", CancellationToken.None);
        await gateway.PublishAsync(
            sharedItem, profileId, revision, update: true, destination: null, CancellationToken.None);
        await gateway.SyncAsync(sharedItem, profileId, revision, CancellationToken.None);
        await gateway.SetAutoApplyAsync(sharedItem, profileId, revision, true, CancellationToken.None);
        await gateway.SetKeepLocalExtrasAsync(
            sharedItem, profileId, revision, false, CancellationToken.None);
        await gateway.RemoveAsync(sharedItem, profileId, revision, CancellationToken.None);

        requests.Should().HaveCount(7);
        requests.Select(request => request.ItemId).Should().OnlyContain(item => item == sharedItem);
        requests.Select(request => OptionValue(request, "profileId"))
            .Should().OnlyContain(id => id == profileId);

        var code = requests[0];
        code.Action.Should().Be("code");
        code.Revision.Should().BeNull("code is read-only and takes no revision");
        code.Input.Should().BeNull();
        code.Options!.Count.Should().Be(1);

        var publishNew = requests[1];
        publishNew.Action.Should().Be("publish");
        publishNew.Revision.Should().Be(revision);
        publishNew.Input.Should().Be("out.rlshare");
        publishNew.Options!.Count.Should().Be(1);

        var publishUpdate = requests[2];
        publishUpdate.Action.Should().Be("publish");
        publishUpdate.Revision.Should().Be(revision);
        publishUpdate.Input.Should().BeNull();
        publishUpdate.Options!.Count.Should().Be(2);
        OptionValue(publishUpdate, "update").Should().Be("true");

        var sync = requests[3];
        sync.Action.Should().Be("sync");
        sync.Revision.Should().Be(revision);
        sync.Options!.Count.Should().Be(1);

        var auto = requests[4];
        auto.Action.Should().Be("setAutoApply");
        auto.Revision.Should().Be(revision);
        auto.Options!.Count.Should().Be(2);
        OptionValue(auto, "enabled").Should().Be("true");

        var keep = requests[5];
        keep.Action.Should().Be("setKeepLocalExtras");
        keep.Revision.Should().Be(revision);
        keep.Options!.Count.Should().Be(2);
        OptionValue(keep, "enabled").Should().Be("false");

        var remove = requests[6];
        remove.Action.Should().Be("remove");
        remove.Revision.Should().Be(revision);
        remove.Options!.Count.Should().Be(1);
    }

    [AvaloniaFact]
    public async Task List_dedupes_by_profile_id_and_keeps_rows_sharing_one_item_id()
    {
        const string sharedItem = "sharing.game.shared";
        var context = Context(exchange: (request, _) =>
        {
            var offset = OffsetOption(request);
            var json = offset is null
                ? ListPageJson("rev-1", 3, true, 64,
                    ProfileRowJson("p1", "One", "followed", itemId: sharedItem),
                    ProfileRowJson("p2", "Two", "owned", itemId: sharedItem))
                : ListPageJson("rev-1", 3, false, null,
                    ProfileRowJson("p1", "One duplicate", "followed", itemId: sharedItem),
                    ProfileRowJson("p3", "Three", "followed", itemId: sharedItem));
            return Task.FromResult(new SurfaceExchangeResult(Output: json));
        });

        var list = await new SharingExchangeGateway(context).ListAsync(CancellationToken.None);

        list.Profiles.Select(profile => profile.Id).Should().Equal("p1", "p2", "p3");
        list.Profiles.Select(profile => profile.ItemId)
            .Should().OnlyContain(item => item == sharedItem);
        list.ProfileCount.Should().Be(3);
        list.Truncated.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Export_selects_owned_profile_by_profile_id_only_and_passes_profile_id_option()
    {
        var requests = new List<SurfaceExchangeRequest>();
        var context = Context(exchange: (request, _) =>
        {
            requests.Add(request);
            if (request.Action == "list")
            {
                var offset = OffsetOption(request);
                var json = offset is null
                    ? ListPageJson("rev-1", 2, true, 64,
                        ProfileRowJson("other-owned", "Other Coop", "owned", "eco:other",
                            itemId: "sharing.game.other"))
                    : ListPageJson("rev-1", 2, false, null,
                        ProfileRowJson("target-owned", "Target Coop", "owned", "minecraft",
                            itemId: "sharing.game.shared"));
                return Task.FromResult(new SurfaceExchangeResult(Output: json));
            }
            if (request.Action == "code")
            {
                return Task.FromResult(new SurfaceExchangeResult(
                    Output: """{"code":"RLSHARE1:EXPORTED"}"""));
            }
            throw new InvalidOperationException($"Unexpected action '{request.Action}'.");
        });
        var exchange = new SharingDesktop().CreateProfileExchange(context);

        var code = await exchange.ExportAsync("target-owned", CancellationToken.None);

        code.Should().Be("RLSHARE1:EXPORTED");
        var codeRequest = requests.Last();
        codeRequest.Action.Should().Be("code");
        codeRequest.ItemId.Should().Be("sharing.game.shared");
        codeRequest.Revision.Should().BeNull();
        codeRequest.Options!.Count.Should().Be(1);
        OptionValue(codeRequest, "profileId").Should().Be("target-owned");

        var codeCalls = requests.Count(request => request.Action == "code");
        await FluentActions.Awaiting(() => exchange.ExportAsync("sharing.game.shared", CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>();
        requests.Count(request => request.Action == "code").Should().Be(codeCalls,
            "a shared item id must not select a profile");
    }

    [AvaloniaFact]
    public async Task Party_wrong_game_shows_an_error_review_and_never_imports()
    {
        var actions = new List<string>();
        var host = new CaptureReviewHost();
        var json = PreviewJson(gameId: "eco:othergame", gameName: "Other Game");
        var context = Context(
            exchange: (request, _) =>
            {
                actions.Add(request.Action);
                return Task.FromResult(new SurfaceExchangeResult(Output: json));
            },
            reviewHost: host);
        var exchange = new SharingDesktop().CreateProfileExchange(context);

        var accepted = await exchange.ReceiveAsync("RLSHARE1:FRIEND", "eco:minecraft", CancellationToken.None);

        accepted.Should().BeFalse();
        actions.Should().Equal("preview");
        host.Calls.Should().Be(1);
        host.Captured.Should().NotBeNull();
        host.HasErrorAtShow.Should().BeTrue();
        host.ErrorMessageAtShow.Should().Contain("Other Game");
        host.IsBlockedAtShow.Should().BeTrue();
        host.CanImportAtShow.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Party_eco_prefix_matches_and_never_imports_without_confirmation()
    {
        var actions = new List<string>();
        var host = new CaptureReviewHost();
        var json = PreviewJson(gameId: "minecraft", gameName: "Minecraft");
        var context = Context(
            exchange: (request, _) =>
            {
                actions.Add(request.Action);
                return Task.FromResult(new SurfaceExchangeResult(Output: json));
            },
            reviewHost: host);
        var exchange = new SharingDesktop().CreateProfileExchange(context);

        var accepted = await exchange.ReceiveAsync("RLSHARE1:FRIEND", "eco:minecraft", CancellationToken.None);

        accepted.Should().BeFalse("a dismissed review never imports");
        actions.Should().Equal("preview");
        host.Calls.Should().Be(1);
        host.Captured.Should().NotBeNull();
        host.HasErrorAtShow.Should().BeFalse();
        host.IsBlockedAtShow.Should().BeFalse();
        host.CanImportAtShow.Should().BeTrue("the active review offers import before confirmation");
    }

    private sealed class CaptureReviewHost : IDesktopReviewHost
    {
        public int Calls { get; private set; }

        public ShareReviewViewModel? Captured { get; private set; }

        public bool CanImportAtShow { get; private set; }

        public bool IsBlockedAtShow { get; private set; }

        public bool HasErrorAtShow { get; private set; }

        public string? ErrorMessageAtShow { get; private set; }

        public Task<bool> ShowReviewAsync(
            Control content, Task<bool> decision, CancellationToken ct = default)
        {
            Calls++;
            var review = content.DataContext as ShareReviewViewModel;
            Captured = review;
            if (review is not null)
            {
                // Record the state while the host presenter is showing the review; the caller
                // disposes the view model when the presenter returns.
                CanImportAtShow = review.CanImport;
                IsBlockedAtShow = review.IsBlocked;
                HasErrorAtShow = review.HasError;
                ErrorMessageAtShow = review.ErrorMessage;
            }
            return Task.FromResult(false);
        }
    }

    private sealed class FakeGateway : IShareGateway
    {
        public Func<CancellationToken, Task<ShareListData>> OnList { get; set; } =
            _ => Task.FromResult(ShareListData.Empty);

        public Func<string, bool, bool, CancellationToken, Task<SharePreviewData>> OnPreview
        {
            get;
            set;
        } = (_, _, _, _) => Task.FromResult(SamplePreview());

        public Func<ShareImportRequest, CancellationToken, Task<ShareImportData>> OnImport { get; set; } =
            (_, _) => Task.FromException<ShareImportData>(new NotSupportedException());

        public Func<string, string, CancellationToken, Task<string>> OnCode { get; set; } =
            (_, _, _) => Task.FromException<string>(new NotSupportedException());

        public Func<string, string, string, bool, string?, CancellationToken, Task<SharePublishData>> OnPublish
        {
            get;
            set;
        } = (_, _, _, _, _, _) => Task.FromException<SharePublishData>(new NotSupportedException());

        public Func<string, string, string, CancellationToken, Task<ShareSyncData>> OnSync { get; set; } =
            (_, _, _, _) => Task.FromException<ShareSyncData>(new NotSupportedException());

        public Func<string, string, string, bool, CancellationToken, Task<ShareProfileData?>> OnSetAutoApply
        {
            get;
            set;
        } = (_, _, _, _, _) => Task.FromException<ShareProfileData?>(new NotSupportedException());

        public Func<string, string, string, bool, CancellationToken, Task<ShareProfileData?>> OnSetKeepLocalExtras
        {
            get;
            set;
        } = (_, _, _, _, _) => Task.FromException<ShareProfileData?>(new NotSupportedException());

        public Func<string, string, string, CancellationToken, Task> OnRemove { get; set; } =
            (_, _, _, _) => Task.FromException(new NotSupportedException());

        public List<(string Reference, bool FromFile, bool Feed)> PreviewRequests { get; } = [];

        public List<(string Action, string ItemId, string ProfileId)> ItemCalls { get; } = [];

        public Task<ShareListData> ListAsync(CancellationToken ct) => OnList(ct);

        public Task<SharePreviewData> PreviewAsync(
            string reference, bool fromFile, bool feed, CancellationToken ct)
        {
            PreviewRequests.Add((reference, fromFile, feed));
            return OnPreview(reference, fromFile, feed, ct);
        }

        public Task<ShareImportData> ImportAsync(ShareImportRequest request, CancellationToken ct) =>
            OnImport(request, ct);

        public Task<string> CodeAsync(string itemId, string profileId, CancellationToken ct)
        {
            ItemCalls.Add(("code", itemId, profileId));
            return OnCode(itemId, profileId, ct);
        }

        public Task<SharePublishData> PublishAsync(
            string itemId,
            string profileId,
            string writeRevision,
            bool update,
            string? destination,
            CancellationToken ct)
        {
            ItemCalls.Add(("publish", itemId, profileId));
            return OnPublish(itemId, profileId, writeRevision, update, destination, ct);
        }

        public Task<ShareSyncData> SyncAsync(
            string itemId, string profileId, string writeRevision, CancellationToken ct)
        {
            ItemCalls.Add(("sync", itemId, profileId));
            return OnSync(itemId, profileId, writeRevision, ct);
        }

        public Task<ShareProfileData?> SetAutoApplyAsync(
            string itemId,
            string profileId,
            string writeRevision,
            bool enabled,
            CancellationToken ct)
        {
            ItemCalls.Add(("setAutoApply", itemId, profileId));
            return OnSetAutoApply(itemId, profileId, writeRevision, enabled, ct);
        }

        public Task<ShareProfileData?> SetKeepLocalExtrasAsync(
            string itemId,
            string profileId,
            string writeRevision,
            bool enabled,
            CancellationToken ct)
        {
            ItemCalls.Add(("setKeepLocalExtras", itemId, profileId));
            return OnSetKeepLocalExtras(itemId, profileId, writeRevision, enabled, ct);
        }

        public Task RemoveAsync(
            string itemId, string profileId, string writeRevision, CancellationToken ct)
        {
            ItemCalls.Add(("remove", itemId, profileId));
            return OnRemove(itemId, profileId, writeRevision, ct);
        }
    }
}
