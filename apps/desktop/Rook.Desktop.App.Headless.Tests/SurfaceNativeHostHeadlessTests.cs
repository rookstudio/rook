using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Application;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Composition;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.App.Views;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class SurfaceNativeHostHeadlessTests
{
    private const string SurfaceId = "gallery.tools";
    private const string ItemId = "offer-1";

    private static ModuleSurface Screen(params SurfaceItem[] offers) =>
        SurfaceTestData.Surface(
            SurfaceId,
            "Gallery tools",
            new[]
            {
                SurfaceTestData.Section(
                    "gallery.installed",
                    "Installed",
                    SurfaceTestData.Item("gallery.no-installed", "No tools installed")),
                SurfaceTestData.Section("gallery.offers", "Available builds", offers),
            });

    private static ModuleSurface ScreenWithOffer(
        string revision = "a",
        bool installed = false,
        bool compatible = true,
        string? target = null,
        bool canRemove = false,
        string? updateFrom = null,
        string title = "Pinned build")
    {
        var package = SurfaceTestData.Package(
            SurfaceTestData.Revision(revision[0]),
            installed: installed,
            compatible: compatible) with
        {
            Target = target,
            CanRemove = canRemove,
            UpdateFrom = updateFrom,
        };
        return Screen(SurfaceTestData.Offer(ItemId, title, package, "Provider build"));
    }

    private static async Task<UiTestHost> OpenSurfaceAsync(
        ScriptedApplicationApi api,
        RecordingDesktopSurface surface)
    {
        api.GetOverview ??= (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [ScreenWithOffer()]));
        var host = await UiTestHost.CreateAsync(
            api,
            options: new DesktopCompositionOptions { DesktopSurfaces = [surface] });
        await host.EnableDetailedReviewAsync();
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.Library.HasLoaded && host.ViewModel.SurfaceScreens.Count == 1);
        host.ViewModel.SurfaceScreens[0].Open.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastSurfaceActivation,
            () => host.ViewModel.IsSurfaceActive
                && host.ViewModel.Surface.SurfaceId == SurfaceId
                && host.ViewModel.HasNativeSurface);
        return host;
    }

    private static OperationHandle<bool> Handle(
        string operationId,
        Func<long, CancellationToken, IAsyncEnumerable<OperationEvent>> watch) =>
        new(
            operationId,
            alreadyRunning: false,
            _ => throw new InvalidOperationException("WaitAsync must stay lazy."),
            watch);

    private static EffectPlanView Plan() =>
        new(
            "surface-plan-1",
            "surface-plan-hash-1",
            CanApply: true,
            [
                new Effect(EffectKind.Write, "package:gallery.tools/offer-1"),
                new Effect(EffectKind.Network, "archive:gallery.tools/offer-1"),
            ],
            [EffectKind.Write, EffectKind.Network],
            []);

    private static EffectPlanView RemovalPlan() =>
        new(
            "surface-remove-plan-1",
            "surface-remove-plan-hash-1",
            CanApply: true,
            [
                new Effect(
                    EffectKind.Delete,
                    $"surface:{SurfaceId}/item:{ItemId}",
                    "Remove GE-Proton 9-20 from Rook"),
            ],
            [EffectKind.Delete],
            []);

    private static void ConfigureRunningOperation(
        ScriptedApplicationApi api,
        OperationFeed feed,
        string operationId,
        string kind = "surface.install",
        string title = "Install package")
    {
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            new OperationSummary(
                id,
                title,
                kind,
                OperationStatus.Running,
                0,
                null,
                WorkspaceTestData.At,
                null,
                0));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
    }

    [AvaloniaFact]
    public async Task Routed_surface_uses_native_view_and_keeps_filters_until_snapshot_changes()
    {
        var api = new ScriptedApplicationApi();
        var current = ScreenWithOffer();
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [current]));
        var native = new RecordingDesktopSurface(SurfaceId, _ => new NativeTestControl());
        await using var host = await OpenSurfaceAsync(api, native);
        var window = host.Window!;
        var surfacePage = window.FindControl<SurfaceView>("SurfacePage")!;
        var nativePage = window.FindControl<ContentControl>("NativeSurfacePage")!;

        native.CreateCalls.Should().Be(1);
        native.LastContext!.Surface.Should().BeSameAs(current);
        native.LastContext.CanGoBack.Should().BeTrue();
        surfacePage.IsEffectivelyVisible.Should().BeFalse("the generic header must not duplicate native content");
        nativePage.IsEffectivelyVisible.Should().BeTrue();
        nativePage.Content.Should().BeSameAs(host.ViewModel.NativeSurfaceView);
        var control = (NativeTestControl)nativePage.Content!;
        control.Filter = "installed";

        host.ViewModel.RefreshNow();
        await host.PumpAsync();
        native.CreateCalls.Should().Be(1, "unrelated property refreshes must not recreate the view");
        control.Filter.Should().Be("installed");

        host.ViewModel.NavigateOverviewCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsOverviewActive);
        host.ViewModel.SurfaceScreens[0].Open.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastSurfaceActivation,
            () => host.ViewModel.IsSurfaceActive && host.ViewModel.HasNativeSurface);
        native.CreateCalls.Should().Be(1, "returning to the same snapshot keeps local view filters");
        host.ViewModel.NativeSurfaceView.Should().BeSameAs(control);
        control.Filter.Should().Be("installed");

        var refreshed = current with { Title = "Gallery tools refreshed" };
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [refreshed]));
        await host.AwaitProjectedAsync(
            host.ViewModel.RefreshCurrentRouteAsync(),
            () => host.ViewModel.Surface.Title == "Gallery tools refreshed" && host.ViewModel.HasNativeSurface);

        native.CreateCalls.Should().Be(2);
        control.Disposed.Should().BeTrue("replacing a snapshot disposes the previous view");
        host.ViewModel.NativeSurfaceView.Should().NotBeSameAs(control);
        native.LastContext!.Surface.Should().BeSameAs(refreshed);
    }

    [AvaloniaFact]
    public async Task Surface_without_renderable_native_factory_keeps_generic_data_fallback()
    {
        var api = new ScriptedApplicationApi();
        var current = ScreenWithOffer();
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [current]));
        var native = new RecordingDesktopSurface(SurfaceId, _ => new NativeTestControl(), _ => false);
        await using var host = await UiTestHost.CreateAsync(
            api,
            options: new DesktopCompositionOptions { DesktopSurfaces = [native] });
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.Library.HasLoaded && host.ViewModel.SurfaceScreens.Count == 1);
        host.ViewModel.SurfaceScreens[0].Open.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastSurfaceActivation,
            () => host.ViewModel.IsSurfaceActive && host.ViewModel.Surface.Sections.Count == 2);

        native.CreateCalls.Should().Be(0);
        host.ViewModel.HasNativeSurface.Should().BeFalse();
        var window = host.Window!;
        window.FindControl<SurfaceView>("SurfacePage")!.IsEffectivelyVisible.Should().BeTrue();
        window.FindControl<ContentControl>("NativeSurfacePage")!.IsEffectivelyVisible.Should().BeFalse();
        var texts = window.FindControl<SurfaceView>("SurfacePage")!
            .GetVisualDescendants()
            .OfType<TextBlock>()
            .Where(block => block.IsEffectivelyVisible)
            .Select(block => block.Text ?? string.Empty)
            .ToArray();
        texts.Should().Contain("Gallery tools");
        texts.Should().Contain("Pinned build");
    }

    [AvaloniaFact]
    public async Task Native_surface_install_requires_grants_tracks_board_and_refreshes_after_leaving()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        var revision = SurfaceTestData.Revision('a');
        var current = ScreenWithOffer();
        var surfaceReads = 0;
        api.GetOverview = (query, _) =>
        {
            if (query?.IncludeSurfaces == true)
                surfaceReads++;
            return Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [current]));
        };
        SurfaceInstallRequest? plannedRequest = null;
        SurfaceInstallRequest? installedRequest = null;
        ConsentGrant? capturedGrant = null;
        string? capturedKey = null;
        var planCalls = 0;
        var installCalls = 0;
        api.PlanSurfaceInstall = (request, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            planCalls++;
            plannedRequest = request;
            return Task.FromResult(Plan());
        };
        api.InstallSurfacePackage = (request, grant, key, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            installCalls++;
            installedRequest = request;
            capturedGrant = grant;
            capturedKey = key;
            return Task.FromResult(Handle(
                "op-surface-install",
                (after, token) => feed.Watch("op-surface-install", after, token)));
        };
        ConfigureRunningOperation(api, feed, "op-surface-install");
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<bool>(id, OperationStatus.Succeeded, true, null, []));
        var native = new RecordingDesktopSurface(SurfaceId, _ => new NativeTestControl());
        await using var host = await OpenSurfaceAsync(api, native);

        native.LastContext!.RequestInstall(ItemId);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        var dialog = host.ViewModel.ConsentDialog!;
        await dialog.PlanningTask.WaitAsync(TimeSpan.FromSeconds(8));
        await host.PumpUntilAsync(() => !dialog.IsBusy);

        plannedRequest.Should().Be(new SurfaceInstallRequest(SurfaceId, ItemId, revision));
        planCalls.Should().Be(1);
        dialog.Grants.Select(item => item.KindToken).Should().Equal("write", "network");
        dialog.Grants.Should().OnlyContain(item => !item.IsConfirmed);
        dialog.CanApply.Should().BeFalse();
        dialog.ApplyCommand.CanExecute(null).Should().BeFalse();

        foreach (var grant in dialog.Grants)
            grant.IsConfirmed = true;
        dialog.CanApply.Should().BeTrue();
        await dialog.ApplyAsync();
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);

        planCalls.Should().Be(1);
        installCalls.Should().Be(1);
        installedRequest.Should().Be(new SurfaceInstallRequest(SurfaceId, ItemId, revision));
        capturedKey.Should().NotBeNullOrWhiteSpace();
        capturedGrant.Should().NotBeNull();
        capturedGrant!.PlanId.Should().Be("surface-plan-1");
        capturedGrant.PlanHash.Should().Be("surface-plan-hash-1");
        capturedGrant.Granted.Should().Equal(EffectKind.Write, EffectKind.Network);
        var session = host.Shell.Operations.GetSession("op-surface-install");
        session.Should().NotBeNull();
        host.ViewModel.OperationDock.Items.Should().Contain(item => item.OperationId == "op-surface-install");

        host.ViewModel.NavigateOverviewCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsOverviewActive);
        current = ScreenWithOffer(installed: true);
        feed.Emit(new OperationFinishedEvent(
            "op-surface-install",
            1,
            WorkspaceTestData.At,
            OperationStatus.Succeeded,
            "installed",
            null,
            null,
            []));
        await host.PumpUntilAsync(() => surfaceReads >= 2 && host.ViewModel.IsOverviewActive);

        host.Shell.Library.Surfaces.Single()
            .Sections.Single(section => section.Id == "gallery.offers")
            .Items.Single(item => item.Id == ItemId)
            .Package!.Installed.Should().BeTrue();
        host.ViewModel.ErrorBanner.Should().BeNull();
    }

    [AvaloniaFact]
    public async Task Stale_snapshot_rejects_request_and_plan_change_before_apply()
    {
        var api = new ScriptedApplicationApi();
        var revision = SurfaceTestData.Revision('a');
        var current = ScreenWithOffer();
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [current]));
        var planCalls = 0;
        var installCalls = 0;
        api.PlanSurfaceInstall = (request, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            planCalls++;
            return Task.FromResult(Plan());
        };
        api.InstallSurfacePackage = (request, grant, key, ct) =>
        {
            installCalls++;
            throw new InvalidOperationException("A stale offer must never reach install.");
        };
        var native = new RecordingDesktopSurface(SurfaceId, _ => new NativeTestControl());
        await using var host = await OpenSurfaceAsync(api, native);
        var staleContext = native.LastContext!;

        current = ScreenWithOffer(installed: true);
        await host.AwaitProjectedAsync(
            host.ViewModel.RefreshCurrentRouteAsync(),
            () => host.ViewModel.HasNativeSurface && native.CreateCalls == 2);
        staleContext.RequestInstall(ItemId);
        await host.PumpAsync();
        host.ViewModel.ConsentDialog.Should().BeNull();
        host.ViewModel.ErrorBanner.Should().NotBeNull();
        host.ViewModel.ErrorBanner!.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
        host.ViewModel.ErrorBanner.Message.Should().Contain("already installed");
        planCalls.Should().Be(0);
        installCalls.Should().Be(0);
        host.ViewModel.DismissErrorCommand.Execute(null);

        current = ScreenWithOffer();
        await host.AwaitProjectedAsync(
            host.ViewModel.RefreshCurrentRouteAsync(),
            () => host.ViewModel.HasNativeSurface && native.CreateCalls == 3);
        native.LastContext!.RequestInstall(ItemId);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        var dialog = host.ViewModel.ConsentDialog!;
        await dialog.PlanningTask.WaitAsync(TimeSpan.FromSeconds(8));
        await host.PumpUntilAsync(() => !dialog.IsBusy);
        planCalls.Should().Be(1);

        current = ScreenWithOffer(revision: "b");
        await host.AwaitProjectedAsync(
            host.ViewModel.RefreshCurrentRouteAsync(),
            () => host.ViewModel.HasNativeSurface && native.CreateCalls == 4);
        foreach (var grant in dialog.Grants)
            grant.IsConfirmed = true;
        dialog.CanApply.Should().BeTrue();
        await dialog.ApplyAsync();
        await host.PumpUntilAsync(() => dialog.IsStale && !dialog.CanApply);

        installCalls.Should().Be(0, "apply revalidates the reviewed revision against the live snapshot");
        dialog.Error.Should().NotBeNull();
        dialog.Error!.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
        dialog.Error.Message.Should().Contain("changed after it was reviewed");
    }

    [AvaloniaFact]
    public async Task Only_live_compatible_uninstalled_offers_open_consent()
    {
        var api = new ScriptedApplicationApi();
        var current = Screen(
            SurfaceTestData.Offer(
                "compatible",
                "Compatible",
                SurfaceTestData.Package(SurfaceTestData.Revision('a'))),
            SurfaceTestData.Offer(
                "installed",
                "Installed",
                SurfaceTestData.Package(SurfaceTestData.Revision('b'), installed: true)),
            SurfaceTestData.Offer(
                "incompatible",
                "Incompatible",
                SurfaceTestData.Package(SurfaceTestData.Revision('c'), compatible: false)));
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [current]));
        var planCalls = 0;
        api.PlanSurfaceInstall = (_, _) =>
        {
            planCalls++;
            return Task.FromResult(Plan());
        };
        var native = new RecordingDesktopSurface(SurfaceId, _ => new NativeTestControl());
        await using var host = await OpenSurfaceAsync(api, native);

        native.LastContext!.RequestInstall("installed");
        await host.PumpAsync();
        host.ViewModel.ConsentDialog.Should().BeNull();
        host.ViewModel.ErrorBanner!.Message.Should().Contain("already installed");
        host.ViewModel.DismissErrorCommand.Execute(null);

        native.LastContext.RequestInstall("incompatible");
        await host.PumpAsync();
        host.ViewModel.ConsentDialog.Should().BeNull();
        host.ViewModel.ErrorBanner!.Message.Should().Contain("not compatible");
        host.ViewModel.DismissErrorCommand.Execute(null);

        native.LastContext.RequestInstall("missing");
        await host.PumpAsync();
        host.ViewModel.ConsentDialog.Should().BeNull();
        host.ViewModel.ErrorBanner!.Code.Should().Be(ApiErrorCodes.NotFound);
        host.ViewModel.DismissErrorCommand.Execute(null);

        native.LastContext.RequestInstall("compatible");
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        await host.ViewModel.ConsentDialog!.PlanningTask.WaitAsync(TimeSpan.FromSeconds(8));
        planCalls.Should().Be(1);
    }

    [AvaloniaFact]
    public async Task Failed_install_operation_reports_error_without_refreshing()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        var current = ScreenWithOffer();
        var surfaceReads = 0;
        api.GetOverview = (query, _) =>
        {
            if (query?.IncludeSurfaces == true)
                surfaceReads++;
            return Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [current]));
        };
        api.PlanSurfaceInstall = (_, _) => Task.FromResult(Plan());
        api.InstallSurfacePackage = (_, _, _, _) => Task.FromResult(Handle(
            "op-surface-fail",
            (after, token) => feed.Watch("op-surface-fail", after, token)));
        ConfigureRunningOperation(api, feed, "op-surface-fail");
        var failure = new ApiError("surface.install-failed", "The archive checksum did not match.");
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<bool>(id, OperationStatus.Failed, false, failure, []));
        var native = new RecordingDesktopSurface(SurfaceId, _ => new NativeTestControl());
        await using var host = await OpenSurfaceAsync(api, native);
        var readsBefore = surfaceReads;

        native.LastContext!.RequestInstall(ItemId);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        var dialog = host.ViewModel.ConsentDialog!;
        await dialog.PlanningTask.WaitAsync(TimeSpan.FromSeconds(8));
        await host.PumpUntilAsync(() => !dialog.IsBusy);
        foreach (var grant in dialog.Grants)
            grant.IsConfirmed = true;
        await dialog.ApplyAsync();
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);

        feed.Emit(new OperationFinishedEvent(
            "op-surface-fail",
            1,
            WorkspaceTestData.At,
            OperationStatus.Failed,
            "failed",
            failure,
            null,
            []));
        await host.PumpUntilAsync(() =>
            host.ViewModel.ErrorBanner is { } banner
            && banner.Code == "surface.install-failed");

        surfaceReads.Should().Be(readsBefore, "a failed install must not requery the surface");
        host.Shell.Operations.GetSession("op-surface-fail")!.Error.Should().Be(failure);
    }

    [AvaloniaFact]
    public async Task Removable_installed_item_opens_shared_removal_consent_with_exact_identity_and_refreshes_after_removal()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        var revision = SurfaceTestData.Revision('a');
        var current = ScreenWithOffer(installed: true, canRemove: true, target: "Rook", title: "GE-Proton 9-20");
        var surfaceReads = 0;
        api.GetOverview = (query, _) =>
        {
            if (query?.IncludeSurfaces == true)
                surfaceReads++;
            return Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [current]));
        };
        SurfaceInstallRequest? plannedRequest = null;
        SurfaceInstallRequest? installedRequest = null;
        ConsentGrant? capturedGrant = null;
        string? capturedKey = null;
        var planCalls = 0;
        var installCalls = 0;
        api.PlanSurfaceInstall = (request, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            planCalls++;
            plannedRequest = request;
            return Task.FromResult(RemovalPlan());
        };
        api.InstallSurfacePackage = (request, grant, key, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            installCalls++;
            installedRequest = request;
            capturedGrant = grant;
            capturedKey = key;
            return Task.FromResult(Handle(
                "op-surface-remove",
                (after, token) => feed.Watch("op-surface-remove", after, token)));
        };
        ConfigureRunningOperation(api, feed, "op-surface-remove", "surface.remove", "Remove package");
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<bool>(id, OperationStatus.Succeeded, true, null, []));
        var native = new RecordingDesktopSurface(SurfaceId, _ => new NativeTestControl());
        await using var host = await OpenSurfaceAsync(api, native);

        native.LastContext!.RequestRemove.Should().NotBeNull();
        native.LastContext.RequestRemove!(ItemId);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        var dialog = host.ViewModel.ConsentDialog!;
        await dialog.PlanningTask.WaitAsync(TimeSpan.FromSeconds(8));
        await host.PumpUntilAsync(() => !dialog.IsBusy);

        var expected = new SurfaceInstallRequest(SurfaceId, ItemId, revision) { Remove = true };
        plannedRequest.Should().Be(expected);
        plannedRequest!.Remove.Should().BeTrue();
        planCalls.Should().Be(1);
        dialog.Title.Should().Be("Remove GE-Proton 9-20 from Rook");
        dialog.Description.Should().Contain("GE-Proton 9-20").And.Contain("Rook");
        dialog.Grants.Select(item => item.KindToken).Should().Equal("delete");
        dialog.Grants.Should().OnlyContain(item => !item.IsConfirmed);
        dialog.CanApply.Should().BeFalse();
        dialog.ApplyCommand.CanExecute(null).Should().BeFalse();

        foreach (var grant in dialog.Grants)
            grant.IsConfirmed = true;
        dialog.CanApply.Should().BeTrue();
        await dialog.ApplyAsync();
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);

        planCalls.Should().Be(1);
        installCalls.Should().Be(1);
        installedRequest.Should().Be(expected);
        capturedKey.Should().NotBeNullOrWhiteSpace();
        capturedGrant.Should().NotBeNull();
        capturedGrant!.PlanId.Should().Be("surface-remove-plan-1");
        capturedGrant.PlanHash.Should().Be("surface-remove-plan-hash-1");
        capturedGrant.Granted.Should().Equal(EffectKind.Delete);
        host.Shell.Operations.GetSession("op-surface-remove").Should().NotBeNull();
        host.ViewModel.OperationDock.Items.Should().Contain(item => item.OperationId == "op-surface-remove");

        host.ViewModel.NavigateOverviewCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsOverviewActive);
        current = ScreenWithOffer(installed: false, target: "Rook", title: "GE-Proton 9-20");
        feed.Emit(new OperationFinishedEvent(
            "op-surface-remove",
            1,
            WorkspaceTestData.At,
            OperationStatus.Succeeded,
            "removed",
            null,
            null,
            []));
        await host.PumpUntilAsync(() => surfaceReads >= 2 && host.ViewModel.IsOverviewActive);

        host.Shell.Library.Surfaces.Single()
            .Sections.Single(section => section.Id == "gallery.offers")
            .Items.Single(item => item.Id == ItemId)
            .Package!.Installed.Should().BeFalse();
        host.ViewModel.ErrorBanner.Should().BeNull();
    }

    [AvaloniaFact]
    public async Task Removal_only_accepts_installed_removable_managed_items_with_exact_target_and_title()
    {
        var api = new ScriptedApplicationApi();
        static SurfaceItem Offer(
            string id,
            string title,
            char revision,
            bool installed,
            bool canRemove,
            string? target) =>
            SurfaceTestData.Offer(
                id,
                title,
                SurfaceTestData.Package(SurfaceTestData.Revision(revision), installed: installed) with
                {
                    Target = target,
                    CanRemove = canRemove,
                });
        var current = Screen(
            Offer("available", "Available build", 'a', installed: false, canRemove: true, target: "Rook"),
            Offer("unmanaged", "Unmanaged build", 'b', installed: true, canRemove: false, target: "Steam"),
            Offer("untargeted", "Untargeted build", 'c', installed: true, canRemove: true, target: null),
            Offer("untitled", " ", 'd', installed: true, canRemove: true, target: "Rook"),
            Offer("removable", "Managed build", 'e', installed: true, canRemove: true, target: "Rook"));
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [current]));
        var planCalls = 0;
        api.PlanSurfaceInstall = (_, _) =>
        {
            planCalls++;
            return Task.FromResult(RemovalPlan());
        };
        var native = new RecordingDesktopSurface(SurfaceId, _ => new NativeTestControl());
        await using var host = await OpenSurfaceAsync(api, native);

        async Task RefuseAsync(string itemId, string message)
        {
            native.LastContext!.RequestRemove!(itemId);
            await host.PumpAsync();
            host.ViewModel.ConsentDialog.Should().BeNull();
            host.ViewModel.ErrorBanner.Should().NotBeNull();
            host.ViewModel.ErrorBanner!.Message.Should().Contain(message);
            host.ViewModel.DismissErrorCommand.Execute(null);
        }

        await RefuseAsync("available", "Only an installed package");
        await RefuseAsync("unmanaged", "not removable");
        await RefuseAsync("untargeted", "target");
        await RefuseAsync("untitled", "title");
        await RefuseAsync("missing", "no longer available");
        host.ViewModel.ErrorBanner.Should().BeNull("the missing item refusal must not leave a banner");
        planCalls.Should().Be(0);

        native.LastContext!.RequestRemove!("removable");
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        await host.ViewModel.ConsentDialog!.PlanningTask.WaitAsync(TimeSpan.FromSeconds(8));
        planCalls.Should().Be(1);
    }

    [AvaloniaFact]
    public async Task Removal_rejects_stale_snapshots_and_changed_revision_before_apply()
    {
        var api = new ScriptedApplicationApi();
        var current = ScreenWithOffer(installed: true, canRemove: true, target: "Rook", title: "Managed build");
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [current]));
        var planCalls = 0;
        var installCalls = 0;
        api.PlanSurfaceInstall = (request, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            planCalls++;
            return Task.FromResult(RemovalPlan());
        };
        api.InstallSurfacePackage = (_, _, _, _) =>
        {
            installCalls++;
            throw new InvalidOperationException("A changed package must never reach removal.");
        };
        var native = new RecordingDesktopSurface(SurfaceId, _ => new NativeTestControl());
        await using var host = await OpenSurfaceAsync(api, native);
        var staleContext = native.LastContext!;

        current = ScreenWithOffer(revision: "b", installed: false, target: "Rook", title: "Managed build");
        await host.AwaitProjectedAsync(
            host.ViewModel.RefreshCurrentRouteAsync(),
            () => host.ViewModel.HasNativeSurface && native.CreateCalls == 2);
        staleContext.RequestRemove!(ItemId);
        await host.PumpAsync();
        host.ViewModel.ConsentDialog.Should().BeNull();
        host.ViewModel.ErrorBanner.Should().NotBeNull();
        host.ViewModel.ErrorBanner!.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
        host.ViewModel.ErrorBanner.Message.Should().Contain("Only an installed package");
        planCalls.Should().Be(0);
        host.ViewModel.DismissErrorCommand.Execute(null);

        current = ScreenWithOffer(revision: "c", installed: true, canRemove: true, target: "Rook", title: "Managed build");
        await host.AwaitProjectedAsync(
            host.ViewModel.RefreshCurrentRouteAsync(),
            () => host.ViewModel.HasNativeSurface && native.CreateCalls == 3);
        native.LastContext!.RequestRemove!(ItemId);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        var dialog = host.ViewModel.ConsentDialog!;
        await dialog.PlanningTask.WaitAsync(TimeSpan.FromSeconds(8));
        await host.PumpUntilAsync(() => !dialog.IsBusy);
        planCalls.Should().Be(1);

        current = ScreenWithOffer(revision: "d", installed: true, canRemove: true, target: "Rook", title: "Managed build");
        await host.AwaitProjectedAsync(
            host.ViewModel.RefreshCurrentRouteAsync(),
            () => host.ViewModel.HasNativeSurface && native.CreateCalls == 4);
        foreach (var grant in dialog.Grants)
            grant.IsConfirmed = true;
        dialog.CanApply.Should().BeTrue();
        await dialog.ApplyAsync();
        await host.PumpUntilAsync(() => dialog.IsStale && !dialog.CanApply);

        installCalls.Should().Be(0, "apply revalidates the reviewed revision against the live snapshot");
        dialog.Error.Should().NotBeNull();
        dialog.Error!.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
        dialog.Error.Message.Should().Contain("changed after it was reviewed");
    }

    [AvaloniaFact]
    public async Task Update_offer_opens_exact_consent_and_installs_alongside_without_removal()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        var revision = SurfaceTestData.Revision('a');
        var current = ScreenWithOffer(
            installed: false,
            compatible: true,
            target: "Rook",
            updateFrom: "GE-Proton 8-30",
            title: "GE-Proton 9-20");
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [current]));
        SurfaceInstallRequest? plannedRequest = null;
        SurfaceInstallRequest? installedRequest = null;
        ConsentGrant? capturedGrant = null;
        var planCalls = 0;
        var installCalls = 0;
        api.PlanSurfaceInstall = (request, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            planCalls++;
            plannedRequest = request;
            return Task.FromResult(Plan());
        };
        api.InstallSurfacePackage = (request, grant, key, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            installCalls++;
            installedRequest = request;
            capturedGrant = grant;
            return Task.FromResult(Handle(
                "op-surface-update",
                (after, token) => feed.Watch("op-surface-update", after, token)));
        };
        ConfigureRunningOperation(api, feed, "op-surface-update", "surface.install", "Update package");
        var native = new RecordingDesktopSurface(SurfaceId, _ => new NativeTestControl());
        await using var host = await OpenSurfaceAsync(api, native);

        native.LastContext!.RequestInstall(ItemId);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        var dialog = host.ViewModel.ConsentDialog!;
        await dialog.PlanningTask.WaitAsync(TimeSpan.FromSeconds(8));
        await host.PumpUntilAsync(() => !dialog.IsBusy);

        plannedRequest.Should().Be(new SurfaceInstallRequest(SurfaceId, ItemId, revision));
        plannedRequest!.Remove.Should().BeFalse();
        planCalls.Should().Be(1);
        dialog.Title.Should().Be("Update GE-Proton 9-20 for Rook");
        dialog.Description.Should().Contain("GE-Proton 9-20").And.Contain("Rook")
            .And.Contain("alongside").And.Contain("preserving current pins");
        dialog.Grants.Select(item => item.KindToken).Should().Equal("write", "network");

        foreach (var grant in dialog.Grants)
            grant.IsConfirmed = true;
        await dialog.ApplyAsync();
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);

        planCalls.Should().Be(1);
        installCalls.Should().Be(1);
        installedRequest.Should().Be(new SurfaceInstallRequest(SurfaceId, ItemId, revision));
        installedRequest!.Remove.Should().BeFalse();
        capturedGrant.Should().NotBeNull();
        capturedGrant!.Granted.Should().Equal(EffectKind.Write, EffectKind.Network);
    }

    private sealed class RecordingDesktopSurface : IDesktopSurface
    {
        private readonly Func<DesktopSurfaceContext, Control> _create;
        private readonly Func<ModuleSurface, bool> _canRender;

        public RecordingDesktopSurface(
            string surfaceId,
            Func<DesktopSurfaceContext, Control> create,
            Func<ModuleSurface, bool>? canRender = null)
        {
            SurfaceId = surfaceId;
            _create = create;
            _canRender = canRender ?? (_ => true);
        }

        public string SurfaceId { get; }
        public int CreateCalls { get; private set; }
        public DesktopSurfaceContext? LastContext { get; private set; }

        public bool CanRender(ModuleSurface surface) => _canRender(surface);

        public Control CreateView(DesktopSurfaceContext context)
        {
            CreateCalls++;
            LastContext = context;
            return _create(context);
        }
    }

    private sealed class NativeTestControl : UserControl, IDisposable
    {
        public string Filter { get; set; } = "all";
        public bool Disposed { get; private set; }

        void IDisposable.Dispose() => Disposed = true;
    }
}
