using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using FluentAssertions;
using Re.Application;
using Re.Application.Doctor;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Composition;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.App.Platform;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class GameWorkspaceCatalogHeadlessTests
{
    private static readonly StateStamp Stamp = new("gen-1", 0, "epoch-1");

    private static ContentProfile Profile(params ContentCategory[] categories) =>
        WorkspaceTestData.Profile("eco:test", "default") with { Categories = categories };

    private static ContentPackage Package(string id, string? version = "1.0", string source = "modrinth") =>
        new(id, id, ContentKinds.Mod, version, source);

    private static Page<ContentPackage> CatalogPage(
        IReadOnlyList<ContentPackage> items,
        string? nextCursor = null) =>
        WorkspaceTestData.Page(items, nextCursor, Stamp);

    private static OperationHandle<T> Handle<T>(string operationId, OperationFeed feed) =>
        new(
            operationId,
            alreadyRunning: false,
            wait: _ => Task.FromResult(new OperationOutcome<T>(
                operationId,
                OperationStatus.Succeeded,
                default,
                null,
                [])),
            watch: (after, ct) => feed.Watch(operationId, after, ct));

    private static async Task<CatalogHost> OpenWorkspaceAsync(
        ScriptedApplicationApi api,
        Func<ContentSearchQuery, CancellationToken, Task<Page<ContentPackage>>> search,
        ContentProfile? profile = null)
    {
        if (api.GetOverview is null)
            UiTestHost.ConfigureWorkspace(api, "eco:test");
        if (profile is not null)
        {
            api.QueryContentProfiles = (_, _) => Task.FromResult(
                WorkspaceTestData.Page([profile], null, Stamp));
        }
        var host = await CatalogHost.CreateAsync(api, search);
        await host.PumpUntilAsync(() => host.ViewModel.Library.HasLoaded);
        host.ViewModel.OpenGame("eco:test");
        await host.AwaitProjectedAsync(
            host.Shell.LastGameActivation,
            () => host.ViewModel.IsGameActive
                && host.ViewModel.Workspace.GameId == "eco:test"
                && host.ViewModel.Workspace.HasLoadedWorkspace
                && host.ViewModel.Workspace.SelectedProfile is not null);
        return host;
    }

    private static async Task<ConsentDialogViewModel> WaitDialogAsync(CatalogHost host, bool planned = false)
    {
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        var dialog = host.ViewModel.ConsentDialog!;
        if (planned)
        {
            await dialog.PlanningTask.WaitAsync(TimeSpan.FromSeconds(8));
            await host.PumpUntilAsync(() => dialog.NeedsConsent && !dialog.IsBusy);
        }
        else
        {
            await host.PumpUntilAsync(() => dialog.NeedsConsent && !dialog.IsBusy);
        }
        return dialog;
    }

    [AvaloniaFact]
    public async Task Disabled_project_with_a_different_local_id_is_not_offered_for_duplicate_install()
    {
        var hit = Package("catalog:one");
        var profile = Profile(new ContentCategory(ContentKinds.Mod, "Mods", [new("modrinth", "Community")])) with
        {
            Entries =
            [
                new("local:42", "Installed", ContentKinds.Mod, Enabled: false)
                {
                    Facts = new Dictionary<string, string> { ["catalogId"] = hit.Id },
                },
                new("catalog:two", "Textures", ContentKinds.ResourcePack),
            ],
        };
        await using var host = await OpenWorkspaceAsync(new ScriptedApplicationApi(),
            (_, _) => Task.FromResult(CatalogPage([hit, Package("catalog:two")])), profile);
        var workspace = host.ViewModel.Workspace;
        workspace.SearchCatalog(ContentKinds.Mod, "modrinth");
        await host.PumpUntilAsync(() => workspace.CatalogCards.Count == 2);
        workspace.CatalogCards[0].Installed.Should().BeTrue();
        workspace.CatalogCards[1].Installed.Should().BeFalse("the other match belongs to a different category");
        workspace.Basket.Pick(hit);
        workspace.Basket.HasPicks.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Search_catalog_paginates_and_ignores_superseded_results()
    {
        var api = new ScriptedApplicationApi();
        await using var host = await OpenWorkspaceAsync(
            api,
            SearchPending(out var pending, out var queries, out var tokens),
            Profile(new ContentCategory(
                ContentKinds.Mod,
                "Mods",
                [new ContentCatalog("modrinth", "Modrinth"), new ContentCatalog("curseforge", "CurseForge")])));
        var workspace = host.ViewModel.Workspace;

        workspace.CatalogQuery = "sodium";
        workspace.SearchCatalog("mod", "modrinth");
        await host.PumpAsync();

        workspace.CatalogBusy.Should().BeTrue();
        workspace.CatalogMessage.Should().BeEmpty();
        workspace.CatalogResults.Should().BeEmpty();
        queries.Should().HaveCount(1);
        queries[0].Query.Should().Be("sodium");
        queries[0].GameId.Should().Be("eco:test");
        queries[0].InstanceId.Should().Be("default");
        queries[0].Kind.Should().Be(ContentKinds.Mod);
        queries[0].Source.Should().Be("modrinth");
        queries[0].Page.Should().NotBeNull();
        queries[0].Page!.Cursor.Should().BeNull();

        workspace.CatalogQuery = "iris";
        workspace.SearchCatalog("mod", "curseforge");
        await host.PumpAsync();

        queries.Should().HaveCount(2);
        queries[1].Query.Should().Be("iris");
        queries[1].Source.Should().Be("curseforge");
        queries[1].Page!.Cursor.Should().BeNull();
        tokens[0].IsCancellationRequested.Should().BeTrue();
        workspace.CatalogBusy.Should().BeTrue();

        var stale = Package("stale:first");
        pending[0].SetResult(CatalogPage([stale], "stale-cursor"));
        await host.PumpAsync();
        workspace.CatalogResults.Should().BeEmpty("superseded results must be ignored");
        workspace.CatalogBusy.Should().BeTrue();

        var first = Package("modrinth:sodium") with { Badge = new("Reviewed", "Reviewed by provider") };
        var second = Package("modrinth:lithium") with { Badge = new("Local", "Manual entry") };
        pending[1].SetResult(CatalogPage([first], "next-1"));
        await host.PumpUntilAsync(() => !workspace.CatalogBusy);

        workspace.CatalogResults.Should().Equal(first);
        workspace.CatalogHasMore.Should().BeTrue();
        workspace.CatalogMessage.Should().BeEmpty();
        workspace.CatalogBadge = "Reviewed";

        workspace.LoadMoreCatalog();
        await host.PumpAsync();
        queries.Should().HaveCount(3);
        queries[2].Query.Should().Be("iris");
        queries[2].Kind.Should().Be(ContentKinds.Mod);
        queries[2].Source.Should().Be("curseforge");
        queries[2].Page!.Cursor.Should().Be("next-1");
        workspace.CatalogBusy.Should().BeTrue();
        workspace.CatalogResults.Should().Equal([first], "load-more keeps the visible page while loading");

        pending[2].SetResult(CatalogPage([second]));
        await host.PumpUntilAsync(() => !workspace.CatalogBusy);

        workspace.CatalogResults.Should().Equal(first, second);
        workspace.CatalogMatches.Should().Equal(first);
        workspace.CatalogBadge = "Local";
        workspace.CatalogMatches.Should().Equal(second);
        workspace.CatalogBadge = null;
        workspace.CatalogMatches.Should().Equal(first, second);
        workspace.CatalogHasMore.Should().BeFalse();
        workspace.CatalogMessage.Should().BeEmpty();

        workspace.LoadMoreCatalog();
        await host.PumpAsync();
        queries.Should().HaveCount(3, "no request may start without a next cursor");
    }

    [AvaloniaFact]
    public async Task Reset_catalog_cancels_inflight_request_and_clears_projection()
    {
        var api = new ScriptedApplicationApi();
        await using var host = await OpenWorkspaceAsync(
            api,
            SearchPending(out var pending, out _, out var tokens),
            Profile(new ContentCategory(
                ContentKinds.Mod,
                "Mods",
                [new ContentCatalog("modrinth", "Modrinth")])));
        var workspace = host.ViewModel.Workspace;

        workspace.CatalogQuery = "sodium";
        workspace.SearchCatalog("mod", "modrinth");
        await host.PumpAsync();
        workspace.CatalogBusy.Should().BeTrue();

        workspace.ResetCatalog();
        await host.PumpAsync();

        tokens[0].IsCancellationRequested.Should().BeTrue();
        workspace.CatalogBusy.Should().BeFalse();
        workspace.CatalogMessage.Should().BeEmpty();
        workspace.CatalogResults.Should().BeEmpty();
        workspace.CatalogHasMore.Should().BeFalse();
        workspace.CatalogQuery.Should().BeEmpty();

        pending[0].SetResult(CatalogPage([Package("stale:after-reset")], "cursor"));
        await host.PumpAsync();
        workspace.CatalogBusy.Should().BeFalse();
        workspace.CatalogMessage.Should().BeEmpty();
        workspace.CatalogResults.Should().BeEmpty();
        workspace.CatalogHasMore.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Catalog_reports_unavailable_empty_and_failed_searches()
    {
        var api = new ScriptedApplicationApi();
        var calls = 0;
        Task<Page<ContentPackage>> Search(ContentSearchQuery query, CancellationToken ct)
        {
            calls++;
            if (query.Query == "broken")
            {
                return Task.FromException<Page<ContentPackage>>(
                    new ApiException(new ApiError(ApiErrorCodes.Failed, "Catalog offline")));
            }
            if (query.Query == "empty")
                return Task.FromResult(CatalogPage([]));
            return Task.FromResult(CatalogPage([Package("modrinth:result")]));
        }
        await using var host = await OpenWorkspaceAsync(
            api,
            Search,
            Profile(new ContentCategory(
                ContentKinds.Mod,
                "Mods",
                [
                    new ContentCatalog("modrinth", "Modrinth"),
                    new ContentCatalog("curseforge", "CurseForge", "Sign in to CurseForge"),
                ])));
        var workspace = host.ViewModel.Workspace;

        workspace.SearchCatalog("mod", "curseforge");
        await host.PumpAsync();
        calls.Should().Be(0, "an unavailable catalog is refused before any host call");
        workspace.CatalogBusy.Should().BeFalse();
        workspace.CatalogMessage.Should().Be("Sign in to CurseForge");
        workspace.CatalogResults.Should().BeEmpty();
        workspace.CatalogHasMore.Should().BeFalse();

        workspace.CatalogQuery = "empty";
        workspace.SearchCatalog("mod", "modrinth");
        await host.PumpUntilAsync(() => !workspace.CatalogBusy);
        calls.Should().Be(1);
        workspace.CatalogMessage.Should().NotBeEmpty();
        workspace.CatalogResults.Should().BeEmpty();
        workspace.CatalogHasMore.Should().BeFalse();

        workspace.CatalogQuery = "broken";
        workspace.SearchCatalog("mod", "modrinth");
        await host.PumpUntilAsync(() => !workspace.CatalogBusy);
        calls.Should().Be(2);
        workspace.CatalogMessage.Should().Contain("Catalog offline");
        workspace.CatalogResults.Should().BeEmpty();
        workspace.CatalogHasMore.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Catalog_results_are_discarded_when_the_workspace_leaves_the_game()
    {
        var api = new ScriptedApplicationApi();
        await using var host = await OpenWorkspaceAsync(
            api,
            SearchPending(out var pending, out _, out _),
            Profile(new ContentCategory(
                ContentKinds.Mod,
                "Mods",
                [new ContentCatalog("modrinth", "Modrinth")])));
        var workspace = host.ViewModel.Workspace;

        workspace.CatalogQuery = "sodium";
        workspace.SearchCatalog("mod", "modrinth");
        await host.PumpAsync();
        workspace.CatalogBusy.Should().BeTrue();

        host.ViewModel.NavigateOverviewCommand.Execute(null);
        await host.PumpUntilAsync(() => !host.ViewModel.IsGameActive);

        pending[0].SetResult(CatalogPage([Package("modrinth:stale")], "next"));
        await host.PumpUntilAsync(() => !workspace.CatalogBusy);

        workspace.CatalogResults.Should().BeEmpty("results for another route are stale");
        workspace.CatalogMessage.Should().BeEmpty();
        workspace.CatalogHasMore.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Batch_across_searches_explains_a_conflict_and_installs_the_compatible_roots_once()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        var a = Package("a");
        var b = Package("b", "2");
        var c = Package("c");
        var shared = Package("lib");
        var writes = new List<ContentApplyCommand>();
        api.PlanContent = (command, _) =>
        {
            var incompatible = command.Selections.Any(s => s.PackageId == c.Id);
            return Task.FromResult(new ContentPlanView("one", "hash", !incompatible,
                [new Effect(EffectKind.Write, "profile"), new Effect(EffectKind.Network, "catalog")],
                [EffectKind.Write, EffectKind.Network], [], "eco:test", "default", "Together",
                incompatible ? [] : [a, b, shared, Package("mod-a")],
                incompatible ? [new ContentConflict(c.Id, "conflict", "C is incompatible with A.")] : [], [], []));
        };
        api.ApplyContent = (command, _, _) =>
        {
            writes.Add(command);
            return Task.FromResult(Handle<ContentApplyOutcome>("one-operation", feed));
        };
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        await using var host = await OpenWorkspaceAsync(api,
            (query, _) => Task.FromResult(CatalogPage(query.Query == "a" ? [a] : [b, c])));
        var vm = host.ViewModel.Workspace;
        vm.CatalogQuery = "a";
        vm.SearchCatalog("mod", "modrinth");
        await host.PumpUntilAsync(() => vm.CatalogResults.Contains(a));
        vm.Basket.Pick(a);
        vm.Basket.Pick(a);
        vm.CatalogQuery = "more";
        vm.SearchCatalog("mod", "modrinth");
        await host.PumpUntilAsync(() => vm.CatalogResults.Contains(b));
        vm.Basket.Pick(b);
        vm.Basket.Pick(c);
        await host.PumpUntilAsync(() => vm.Basket.Alternative == c);
        vm.Basket.Notices.Should().Contain("C is incompatible with A.");
        vm.Basket.Install();
        await host.PumpAsync();
        writes.Should().BeEmpty();
        vm.Basket.Remove(c);
        await host.PumpUntilAsync(() => vm.Basket.CanInstall);
        vm.Basket.Additional.Should().Equal(shared);
        vm.Basket.SetInstallBusy(true);
        vm.Basket.Install();
        await host.PumpAsync();
        writes.Should().BeEmpty("another installation is still writing the workspace");
        vm.Basket.SetInstallBusy(false);
        await host.PumpUntilAsync(() => vm.Basket.CanInstall);
        vm.Basket.Picks.Should().Equal(a, b);
        vm.Basket.Install();
        vm.Basket.Install();
        await host.PumpUntilAsync(() => writes.Count > 0 && host.ViewModel.ConsentDialog is null);
        var apply = writes.Should().ContainSingle().Which;
        apply.Selections.Should().Equal(new ContentSelection("a", "1.0"), new ContentSelection("b", "2"));
        apply.Consent.PlanHash.Should().Be("hash");
        feed.Emit(new OperationFinishedEvent("one-operation", 1, WorkspaceTestData.At, OperationStatus.Succeeded, "done", null, null, []));
        await host.PumpUntilAsync(() => !vm.Basket.HasPicks);
    }

    [AvaloniaFact]
    public async Task Single_install_does_not_apply_a_late_result_after_leaving_the_game()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        var package = Package("modrinth:sodium");
        var response = new TaskCompletionSource<ContentPlanView>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken? pending = null;
        api.PlanContent = (_, token) =>
        {
            pending = token;
            return response.Task;
        };
        var applies = 0;
        api.ApplyContent = (_, _, _) =>
        {
            applies++;
            return Task.FromResult(Handle<ContentApplyOutcome>("stale", new OperationFeed()));
        };
        await using var host = await OpenWorkspaceAsync(api, (_, _) => Task.FromResult(CatalogPage([package])));
        var workspace = host.ViewModel.Workspace;
        workspace.SearchCatalog("mod", "modrinth");
        await host.PumpUntilAsync(() => workspace.CatalogResults.Count == 1);
        workspace.InstallPackage(workspace.CatalogResults[0]);
        await host.PumpUntilAsync(() => pending.HasValue);
        host.ViewModel.NavigateOverviewCommand.Execute(null);
        await host.PumpUntilAsync(() => !host.ViewModel.IsGameActive);
        response.SetResult(new ContentPlanView("install", "hash", true,
            [new Effect(EffectKind.Write, "instance:default")], [EffectKind.Write], [],
            "eco:test", "default", "Install Sodium", [package], [], [], []));
        await host.PumpAsync();
        pending!.Value.IsCancellationRequested.Should().BeTrue();
        applies.Should().Be(0);
        host.ViewModel.ConsentDialog.Should().BeNull();
    }

    [AvaloniaFact]
    public async Task Install_package_plans_with_exact_game_profile_selection_and_waits_for_consent()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        var profileReads = 0;
        api.QueryContentProfiles = (_, _) =>
        {
            Interlocked.Increment(ref profileReads);
            return Task.FromResult(WorkspaceTestData.Page(
                [WorkspaceTestData.Profile("eco:test", "default")],
                null,
                Stamp));
        };
        var package = Package("modrinth:sodium", "0.5.1");
        ContentPlanCommand? planned = null;
        ContentApplyCommand? applied = null;
        var planCalls = 0;
        var applyCalls = 0;
        api.PlanContent = (command, _) =>
        {
            planned = command;
            Interlocked.Increment(ref planCalls);
            return Task.FromResult(new ContentPlanView(
                "content-plan",
                "content-hash",
                true,
                [new Effect(EffectKind.Write, "instance:default"), new Effect(EffectKind.Network, "modrinth")],
                [EffectKind.Write, EffectKind.Network],
                [],
                "eco:test",
                "default",
                "Install Sodium",
                [package],
                [],
                [],
                []));
        };
        api.ApplyContent = (command, _, _) =>
        {
            applied = command;
            Interlocked.Increment(ref applyCalls);
            return Task.FromResult(Handle<ContentApplyOutcome>("op-content-apply", feed));
        };
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);

        await using var host = await OpenWorkspaceAsync(
            api,
            (_, _) => Task.FromResult(CatalogPage([package])));
        await host.ViewModel.SetDetailedReviewAsync(true);
        var workspace = host.ViewModel.Workspace;
        workspace.SearchCatalog("mod", "modrinth");
        await host.PumpUntilAsync(() =>
            !workspace.CatalogBusy && workspace.CatalogResults.Count == 1);
        var result = workspace.CatalogResults[0];
        var readsBefore = profileReads;

        workspace.InstallPackage(result);
        var dialog = await WaitDialogAsync(host, planned: true);

        planCalls.Should().Be(1);
        applyCalls.Should().Be(0, "opening a reviewed plan must not write");
        planned.Should().NotBeNull();
        planned!.GameId.Should().Be("eco:test");
        planned.InstanceId.Should().Be("default");
        planned.Selections.Should().ContainSingle();
        planned.Selections[0].PackageId.Should().Be("modrinth:sodium");
        planned.Selections[0].Version.Should().Be("0.5.1");
        planned.Selections[0].Enabled.Should().BeTrue();
        dialog.CanApply.Should().BeFalse("every required grant needs explicit confirmation");
        dialog.Grants.Select(grant => grant.Kind).Should().BeEquivalentTo([EffectKind.Write, EffectKind.Network]);

        foreach (var grant in dialog.Grants)
            grant.IsConfirmed = true;
        dialog.CanApply.Should().BeTrue();
        await dialog.ApplyAsync();
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);

        applyCalls.Should().Be(1);
        applied.Should().NotBeNull();
        applied!.GameId.Should().Be("eco:test");
        applied.InstanceId.Should().Be("default");
        applied.Selections.Should().ContainSingle();
        applied.Selections[0].PackageId.Should().Be("modrinth:sodium");
        applied.Selections[0].Version.Should().Be("0.5.1");
        applied.Selections[0].Enabled.Should().BeTrue();
        applied.Consent.PlanId.Should().Be("content-plan");
        applied.Consent.PlanHash.Should().Be("content-hash");
        applied.Consent.Granted.Should().BeEquivalentTo([EffectKind.Write, EffectKind.Network]);

        feed.Emit(new OperationFinishedEvent(
            "op-content-apply",
            1,
            WorkspaceTestData.At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        await host.PumpUntilAsync(() =>
            profileReads > readsBefore
            && !workspace.IsLoadingWorkspace);
    }

    [AvaloniaFact]
    public async Task Install_package_requires_current_profile_and_never_writes_when_dismissed()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        var package = Package("modrinth:sodium");
        var other = Package("modrinth:other");
        var planCalls = 0;
        var applyCalls = 0;
        api.PlanContent = (_, _) =>
        {
            Interlocked.Increment(ref planCalls);
            return Task.FromResult(new ContentPlanView(
                "content-plan",
                "content-hash",
                true,
                [new Effect(EffectKind.Write, "instance:default")],
                [EffectKind.Write],
                [],
                "eco:test",
                "default",
                "Install Sodium",
                [package],
                [],
                [],
                []));
        };
        api.ApplyContent = (_, _, _) =>
        {
            Interlocked.Increment(ref applyCalls);
            throw new InvalidOperationException("apply must not run");
        };
        await using var host = await OpenWorkspaceAsync(
            api,
            (query, _) => Task.FromResult(CatalogPage([query.Query == "other" ? other : package])));
        await host.ViewModel.SetDetailedReviewAsync(true);
        var workspace = host.ViewModel.Workspace;

        workspace.InstallPackage(new ContentPackage("   ", "Blank", ContentKinds.Mod));
        await host.PumpAsync();
        host.ViewModel.ConsentDialog.Should().BeNull();
        planCalls.Should().Be(0);

        workspace.SearchCatalog("mod", "modrinth");
        await host.PumpUntilAsync(() =>
            !workspace.CatalogBusy && workspace.CatalogResults.Count == 1);
        workspace.InstallPackage(package);
        var dialog = await WaitDialogAsync(host, planned: true);
        planCalls.Should().Be(1);
        dialog.CloseCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);
        applyCalls.Should().Be(0, "dismissing consent never writes");

        workspace.CatalogQuery = "other";
        workspace.SearchCatalog("mod", "modrinth");
        await host.PumpUntilAsync(() =>
            !workspace.CatalogBusy && workspace.CatalogResults.Count == 1);
        workspace.InstallPackage(package);
        await host.PumpAsync();
        host.ViewModel.ConsentDialog.Should().BeNull("a package outside the current results cannot install");
        planCalls.Should().Be(1);

        host.ViewModel.NavigateOverviewCommand.Execute(null);
        await host.PumpUntilAsync(() => !host.ViewModel.IsGameActive);
        workspace.InstallPackage(other);
        await host.PumpAsync();
        host.ViewModel.ConsentDialog.Should().BeNull("a stale selection outside the game cannot install");
        planCalls.Should().Be(1);
        applyCalls.Should().Be(0);
    }

    private static Func<ContentSearchQuery, CancellationToken, Task<Page<ContentPackage>>> SearchPending(
        out List<TaskCompletionSource<Page<ContentPackage>>> pending,
        out List<ContentSearchQuery> queries,
        out List<CancellationToken> tokens)
    {
        var pendingList = new List<TaskCompletionSource<Page<ContentPackage>>>();
        var queryList = new List<ContentSearchQuery>();
        var tokenList = new List<CancellationToken>();
        pending = pendingList;
        queries = queryList;
        tokens = tokenList;
        return (query, ct) =>
        {
            queryList.Add(query);
            tokenList.Add(ct);
            var completion = new TaskCompletionSource<Page<ContentPackage>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            pendingList.Add(completion);
            return completion.Task;
        };
    }

    private sealed class CatalogHost : IAsyncDisposable
    {
        private readonly TempDirectory _temp;

        private CatalogHost(
            TempDirectory temp,
            ScriptedApplicationApi inner,
            DesktopComposition composition,
            StateFeed feed,
            ShellWindowViewModel viewModel)
        {
            _temp = temp;
            Inner = inner;
            Composition = composition;
            Feed = feed;
            ViewModel = viewModel;
        }

        public ScriptedApplicationApi Inner { get; }

        public DesktopComposition Composition { get; }

        public StateFeed Feed { get; }

        public ShellWindowViewModel ViewModel { get; }

        public Rook.Desktop.Core.Navigation.ShellViewModel Shell => Composition.Shell!;

        public static async Task<CatalogHost> CreateAsync(
            ScriptedApplicationApi inner,
            Func<ContentSearchQuery, CancellationToken, Task<Page<ContentPackage>>> search)
        {
            var control = new FakeDaemonControl();
            var feed = new StateFeed();
            ConfigureDefaults(inner, control, feed);
            var api = CatalogSearchProxy.Create(inner, search);
            var temp = new TempDirectory();
            var composition = DesktopComposition.CreateForTests(api, control, new DesktopCompositionOptions
            {
                PreferencesPath = temp.File("desktop.json"),
                AutoStart = false,
            });
            await composition.InitializeAsync().ConfigureAwait(true);
            var viewModel = composition.CreateShellWindowViewModel(new ExternalLinkService());
            var host = new CatalogHost(temp, inner, composition, feed, viewModel);
            await host.PumpAsync().ConfigureAwait(true);
            return host;
        }

        public Task PumpAsync()
        {
            Dispatcher.UIThread.RunJobs();
            Dispatcher.UIThread.RunJobs();
            return Task.CompletedTask;
        }

        public async Task PumpUntilAsync(Func<bool> condition, int timeoutMilliseconds = 8000)
        {
            var clock = Stopwatch.StartNew();
            while (!condition())
            {
                Dispatcher.UIThread.RunJobs();
                if (condition())
                    break;
                if (clock.ElapsedMilliseconds > timeoutMilliseconds)
                    throw new TimeoutException("The headless condition was not met before the timeout.");
                await Task.Delay(2).ConfigureAwait(true);
            }
            Dispatcher.UIThread.RunJobs();
        }

        public async Task AwaitProjectedAsync(Task task, Func<bool>? projected = null, int timeoutMilliseconds = 8000)
        {
            await task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMilliseconds)).ConfigureAwait(true);
            await PumpUntilAsync(projected ?? (() => true), timeoutMilliseconds).ConfigureAwait(true);
        }

        public async ValueTask DisposeAsync()
        {
            await Composition.DisposeAsync().ConfigureAwait(true);
            Dispatcher.UIThread.RunJobs();
            _temp.Dispose();
        }

        private static void ConfigureDefaults(
            ScriptedApplicationApi api,
            FakeDaemonControl control,
            StateFeed feed)
        {
            var stamp = new StateStamp("gen-1", 0, "epoch-1");
            api.WatchState ??= (_, _, ct) => feed.Watch(ct);
            api.GetOverview ??= (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([]));
            api.GetSettings ??= _ => Task.FromResult(
                new SettingsSnapshot([], stamp.CatalogGeneration, stamp.Revision)
                {
                    DaemonEpoch = stamp.DaemonEpoch,
                });
            api.GetLocalIdentity ??= _ => Task.FromResult<LocalIdentity?>(null);
            api.GetDoctorReport ??= _ => Task.FromResult(new DoctorReport([], false));
            api.QueryOperations ??= (_, _) => Task.FromResult(
                WorkspaceTestData.Page<OperationSummary>([], null, stamp));
            api.WatchOperation ??= (_, _, _) => EmptyOperationEvents();
            api.GetOperation ??= (_, _) => Task.FromResult<OperationSummary?>(null);
            api.QueryModules ??= (_, _) => Task.FromResult(new ModulesPage(
                [], null, stamp.CatalogGeneration, stamp.Revision, stamp.DaemonEpoch,
                "permissive", "/tmp/modules", [], new ModuleAuditSummary(true, [], [], "none", "test", "/tmp/trust", 0),
                [], [], true, WorkspaceTestData.At));
            api.QueryModuleRegistry ??= (_, _) => Task.FromResult(new ModuleRegistryPage(
                [], null, stamp.CatalogGeneration, stamp.Revision, stamp.DaemonEpoch,
                "test", "Fixture Registry", WorkspaceTestData.At, WorkspaceTestData.At.AddDays(1),
                false, null, [], 0));
            control.GetStatus ??= _ => Task.FromResult(TestStatus.Running(moduleContractVersion: "5"));
        }

        private static async IAsyncEnumerable<OperationEvent> EmptyOperationEvents()
        {
            await Task.CompletedTask.ConfigureAwait(false);
            yield break;
        }
    }
}

/// <summary>Minimal headless composition that adds a controllable content search delegate to
/// the shared scripted API.</summary>
public class CatalogSearchProxy : DispatchProxy
{
    private ScriptedApplicationApi _inner = null!;
    private Func<ContentSearchQuery, CancellationToken, Task<Page<ContentPackage>>> _search = null!;

    internal static IApplicationApi Create(
        ScriptedApplicationApi inner,
        Func<ContentSearchQuery, CancellationToken, Task<Page<ContentPackage>>> search)
    {
        var api = DispatchProxy.Create<IApplicationApi, CatalogSearchProxy>();
        var proxy = (CatalogSearchProxy)(object)api;
        proxy._inner = inner;
        proxy._search = search;
        return api;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (targetMethod.Name == nameof(IContentApi.SearchContentAsync))
            return _search((ContentSearchQuery)args![0]!, (CancellationToken)args[1]!);
        try
        {
            return targetMethod.Invoke(_inner, args);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }
}
