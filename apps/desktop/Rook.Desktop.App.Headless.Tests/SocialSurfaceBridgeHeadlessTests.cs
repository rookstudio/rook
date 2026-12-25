using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Product;
using Re.Product.Api;
using Respect.Avalonia.UI;
using Rook.Desktop.App.Composition;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class SocialSurfaceBridgeHeadlessTests
{
    private const string PrimaryGameId = "fixture:game";

    private static ModuleSurface StatusSurface(
        string surfaceId = "fixture.status",
        string title = "Fixture",
        string itemTitle = "Connected",
        string subtitle = "2 items")
    {
        var sectionId = surfaceId;
        return new ModuleSurface(surfaceId, title,
        [
            new SurfaceSection(sectionId, title, [new SurfaceItem(sectionId + ".row", itemTitle, subtitle)]),
        ])
        {
            Mounts = [new SurfaceMount(surfaceId + ".appbar", SurfaceSlots.AppBar) { Title = title, Order = 50 }],
        };
    }

    private static ModuleSurface AppBarScreen(string surfaceId, string title, int order)
    {
        return new ModuleSurface(surfaceId, title,
        [
            new SurfaceSection(surfaceId + ".a", "A", [new SurfaceItem(surfaceId + ".a.row", "Row A")]),
            new SurfaceSection(surfaceId + ".b", "B", [new SurfaceItem(surfaceId + ".b.row", "Row B")]),
        ])
        {
            Mounts = [new SurfaceMount(surfaceId + ".appbar", SurfaceSlots.AppBar) { Title = title, Order = order }],
        };
    }

    private static ModuleSurface ProfileSurface(string surfaceId = "fixture.sharing") =>
        new(surfaceId, "Sharing fixture",
        [
            new SurfaceSection(surfaceId, "Sharing", [new SurfaceItem(surfaceId + ".row", "Shared profile")]),
        ])
        {
            Mounts = [new SurfaceMount(surfaceId + ".sidebar", SurfaceSlots.Sidebar)],
        };

    private static ModuleSurface PartySurface(string surfaceId = "fixture.party", string title = "Party fixture") =>
        new(surfaceId, title,
        [
            new SurfaceSection(surfaceId, "Party",
                [new SurfaceItem(surfaceId + ".game", "Open game", null, PrimaryGameId)]),
        ])
        {
            Mounts = [new SurfaceMount(surfaceId + ".sidebar", SurfaceSlots.Sidebar)],
        };

    private static EffectPlanView Plan(
        string planId,
        string planHash,
        params (EffectKind Kind, string Scope)[] effects)
    {
        var declared = effects.Select(pair => new Effect(pair.Kind, pair.Scope)).ToArray();
        return new EffectPlanView(
            planId,
            planHash,
            CanApply: true,
            declared,
            declared.Select(effect => effect.Kind).Distinct().OrderBy(kind => kind).ToArray(),
            []);
    }

    [AvaloniaFact]
    public async Task Appbar_status_only_surface_opens_generic_flyout_without_navigating_and_other_shapes_still_navigate()
    {
        var api = new ScriptedApplicationApi();
        var status = StatusSurface();
        var normal = AppBarScreen("fixture.control", "Control fixture", 60);
        api.GetOverview = (_, _) => Task.FromResult(
            WorkspaceTestData.Snapshot([], surfaces: [status, normal]));
        await using var host = await UiTestHost.CreateAsync(
            api,
            options: new DesktopCompositionOptions { DesktopSurfaces = [] });
        await host.PumpUntilAsync(() =>
            host.ViewModel.Library.HasLoaded && host.ViewModel.SurfaceScreens.Count == 2);
        var window = host.Window!;
        var appTools = window.FindControl<StackPanel>("AppTools")!;
        var statusItem = status.Sections[0].Items[0];
        var statusButton = appTools.Children.OfType<Button>()
            .Single(button => ToolTip.GetTip(button) as string == "Fixture");
        statusButton.Tag.Should().BeSameAs(statusItem);
        statusButton.Classes.Contains("contribution").Should().BeTrue();
        AutomationProperties.GetName(statusButton).Should().Be("Fixture");

        var flyout = StatusFlyout.CreateFlyout(appTools, statusItem, "Fixture");
        var content = flyout.Content.Should().BeOfType<ContentControl>().Which;
        content.Content.Should().BeSameAs(statusItem);
        content.ContentTemplate.Should().NotBeNull("the host ModuleStatus template is resolved");
        StatusFlyout.IsStatusOnly(status, out var detected).Should().BeTrue();
        detected.Should().BeSameAs(statusItem);
        StatusFlyout.IsStatusOnly(normal, out _).Should().BeFalse("multiple sections are not a status-only surface");

        statusButton.Command!.Execute(null);
        await host.PumpAsync();
        host.ViewModel.IsSurfaceActive.Should().BeFalse("status clicks open the anchored flyout instead of a route");
        host.ViewModel.Surface.SurfaceId.Should().NotBe(status.Id);

        var normalButton = appTools.Children.OfType<Button>()
            .Single(button => ToolTip.GetTip(button) as string == "Control fixture");
        normalButton.Tag.Should().BeNull();
        normalButton.Command!.Execute(null);
        await host.PumpUntilAsync(() =>
            host.ViewModel.IsSurfaceActive && host.ViewModel.Surface.SurfaceId == normal.Id);
    }

    [AvaloniaFact]
    public async Task Appbar_status_surface_in_overflow_keeps_its_flyout_action()
    {
        var api = new ScriptedApplicationApi();
        var first = AppBarScreen("fixture.first", "First fixture", 10);
        var second = AppBarScreen("fixture.second", "Second fixture", 20);
        var status = StatusSurface();
        api.GetOverview = (_, _) => Task.FromResult(
            WorkspaceTestData.Snapshot([], surfaces: [first, second, status]));
        await using var host = await UiTestHost.CreateAsync(
            api,
            options: new DesktopCompositionOptions { DesktopSurfaces = [] });
        await host.PumpUntilAsync(() =>
            host.ViewModel.Library.HasLoaded && host.ViewModel.SurfaceScreens.Count == 3);
        var window = host.Window!;
        var appTools = window.FindControl<StackPanel>("AppTools")!;
        appTools.Children.OfType<Button>()
            .Where(button => ToolTip.GetTip(button) as string == "Fixture")
            .Should().BeEmpty();
        window.LayoutEditor.Overflow.Should().Contain(part => part.Title == "Fixture");

        var more = window.GetVisualDescendants().OfType<Button>()
            .Single(button => button.IsEffectivelyVisible && ToolTip.GetTip(button) as string == "More options");
        var openings = new List<ContextMenu>();
        using var listener = ContextMenu.OpenedEvent.AddClassHandler<ContextMenu>((menu, _) => openings.Add(menu));
        var center = more.TranslatePoint(new Point(more.Bounds.Width / 2, more.Bounds.Height / 2), window)
            ?? throw new InvalidOperationException("The More options button is not attached.");
        window.MouseMove(center);
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        await host.PumpUntilAsync(() => openings.Count == 1 && openings[0].IsOpen);
        var item = openings[0].Items.OfType<MenuItem>().Single(entry => entry.Header as string == "Fixture");
        item.Command!.Execute(null);
        await host.PumpAsync();
        host.ViewModel.IsSurfaceActive.Should().BeFalse("overflow status actions still open the flyout, not a route");
    }

    [AvaloniaFact]
    public async Task Registered_private_profile_exchange_and_review_host_are_scoped_to_live_trusted_surface()
    {
        var api = new ScriptedApplicationApi();
        var card = UiTestHost.ConfigureWorkspace(api, PrimaryGameId, targetId: "main");
        var stamp = new Rook.Desktop.Core.State.StateStamp("gen-1", 0, "epoch-1");
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page<GameTarget>(
            [
                WorkspaceTestData.Target(PrimaryGameId, "main", active: true),
                WorkspaceTestData.Target(PrimaryGameId, "alt"),
            ],
            null,
            stamp));
        var sharing = ProfileSurface();
        var party = PartySurface();
        api.GetOverview = (_, _) => Task.FromResult(
            WorkspaceTestData.Snapshot([card], surfaces: [sharing, party]));
        var profileFactory = new FakeProfileSurface(ProfileSurface().Id);
        var partyNative = new FakeNativeSurface(party.Id);
        await using var host = await UiTestHost.CreateAsync(
            api,
            options: new DesktopCompositionOptions { DesktopSurfaces = [profileFactory, partyNative] });
        await host.EnableDetailedReviewAsync();
        await host.PumpUntilAsync(() =>
            host.ViewModel.Library.HasLoaded && host.ViewModel.SurfaceScreens.Count == 2);
        host.ViewModel.SurfaceScreens.Single(screen => screen.Id == party.Id).Open.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastSurfaceActivation,
            () => host.ViewModel.IsSurfaceActive && host.ViewModel.HasNativeSurface);

        profileFactory.FactoryCalls.Should().Be(1, "the bundled Sharing factory binds to the live surface even off-route");
        profileFactory.FactoryContext!.Surface.Should().BeSameAs(sharing);
        var context = partyNative.LastContext!;
        context.Profiles.Should().BeSameAs(profileFactory.Exchange);
        context.ReviewHost.Should().NotBeNull();
        context.ExchangeAsync.Should().NotBeNull();
        context.OpenGame.Should().NotBeNull();
        context.OpenGameAtTarget.Should().NotBeNull();
        context.OpenModules.Should().NotBeNull();
        context.OpenLibrary.Should().NotBeNull();
        context.Profiles!.Profiles(PrimaryGameId).Should().ContainSingle()
            .Which.Should().Be(new DesktopProfileOption("owned-1", "Owned fixture"));

        // Game item opens the game and selects the local target in desktop session state only.
        context.OpenGameAtTarget!("fixture.party.game", "alt");
        await host.PumpUntilAsync(() => host.ViewModel.IsGameActive
            && host.ViewModel.Workspace.HasLoadedWorkspace
            && host.ViewModel.Workspace.SelectedTargetId == "alt");
        host.ViewModel.Workspace.SelectedTargetId.Should().Be("alt");
        host.ViewModel.Workspace.Targets.Single(target => target.IsSelected).Id.Should().Be("alt");

        host.ViewModel.SurfaceScreens.Single(screen => screen.Id == party.Id).Open.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsSurfaceActive && host.ViewModel.HasNativeSurface);
        context = partyNative.LastContext!;
        partyNative.CreateCalls.Should().Be(1, "the same live snapshot keeps the view and its scoped context");

        // Read-only exchanges bypass the host consent dialog.
        api.PlanSurfaceExchange = (_, _) => Task.FromResult(Plan("plan-read", "hash-read"));
        api.ExchangeSurface = (request, _) => Task.FromResult(
            new SurfaceExchangeResult(Output: "read:" + request.Action));
        var read = await context.ExchangeAsync!(
            new SurfaceExchangeRequest(party.Id, "query", Input: "value"),
            CancellationToken.None);
        read.Output.Should().Be("read:query");
        host.ViewModel.ConsentDialog.Should().BeNull();
        var wrongSurface = await FluentActions.Awaiting(() => context.ExchangeAsync!(
                new SurfaceExchangeRequest(sharing.Id, "query"),
                CancellationToken.None))
            .Should().ThrowAsync<ApiException>();
        wrongSurface.Which.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);

        // The same surface's effectful action waits for exact host review; mutation refresh must
        // keep both the live view and the pending consent intact.
        var writePlan = Plan("plan-write", "hash-write", (EffectKind.Write, "surface:fixture.party"));
        var submit = new TaskCompletionSource<SurfaceExchangeResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        SurfaceExchangeRequest? planned = null;
        ConsentGrant? granted = null;
        api.PlanSurfaceExchange = (request, _) =>
        {
            planned = request;
            return Task.FromResult(writePlan);
        };
        api.SubmitSurfaceExchange = (_, grant, _) =>
        {
            granted = grant;
            return submit.Task;
        };
        var writeRequest = new SurfaceExchangeRequest(party.Id, "mutate", Input: "payload", Revision: "rev-1");
        var exchangeTask = context.ExchangeAsync!(writeRequest, CancellationToken.None);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        var dialog = host.ViewModel.ConsentDialog!;
        dialog.Title.Should().Be("Review action");
        dialog.Grants.Should().ContainSingle(item => item.Kind == EffectKind.Write);
        dialog.Grants.Single().IsConfirmed = true;
        await host.PumpAsync();
        dialog.CanApply.Should().BeTrue();
        var applyTask = dialog.ApplyAsync();
        await host.PumpUntilAsync(() => granted is not null);
        planned.Should().BeSameAs(writeRequest);
        granted!.PlanId.Should().Be("plan-write");
        granted.PlanHash.Should().Be("hash-write");
        granted.Granted.Should().Equal(EffectKind.Write);

        var rewritten = PartySurface(title: "Party while consent");
        api.GetOverview = (_, _) => Task.FromResult(
            WorkspaceTestData.Snapshot([card], surfaces: [sharing, rewritten]));
        await host.AwaitProjectedAsync(
            host.ViewModel.RefreshCurrentRouteAsync(),
            () => host.ViewModel.Surface.Title == "Party while consent");
        host.ViewModel.ConsentDialog.Should().BeSameAs(dialog);
        partyNative.CreateCalls.Should().Be(1, "an active consent dialog defers replacing the owning native view");
        partyNative.Views[0].Disposed.Should().BeFalse();

        submit.SetResult(new SurfaceExchangeResult(Output: "done", Revision: "rev-2"));
        await host.PumpUntilAsync(() => exchangeTask.IsCompleted && applyTask.IsCompleted);
        var exchange = await exchangeTask;
        exchange.Output.Should().Be("done");
        await applyTask;
        await host.PumpUntilAsync(() =>
            host.ViewModel.ConsentDialog is null && partyNative.CreateCalls == 2);
        partyNative.Views[0].Disposed.Should().BeTrue("deferred reconciliation replaces the view after consent closes");

        // The pending private review overlay survives a surface refresh and is not disposed early.
        var reviewContext = partyNative.LastContext!;
        var reviewControl = new Border();
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reviewTask = reviewContext.ReviewHost!.ShowReviewAsync(reviewControl, decision.Task, CancellationToken.None);
        await host.PumpUntilAsync(() =>
            host.ViewModel.HasReview && ReferenceEquals(host.ViewModel.ReviewContent, reviewControl));
        var reviewed = PartySurface(title: "Party while review");
        api.GetOverview = (_, _) => Task.FromResult(
            WorkspaceTestData.Snapshot([card], surfaces: [sharing, reviewed]));
        await host.AwaitProjectedAsync(
            host.ViewModel.RefreshCurrentRouteAsync(),
            () => host.ViewModel.Surface.Title == "Party while review");
        host.ViewModel.HasReview.Should().BeTrue();
        host.ViewModel.ReviewContent.Should().BeSameAs(reviewControl);
        partyNative.CreateCalls.Should().Be(2, "the pending review keeps its view alive across mutation refresh");
        partyNative.Views[1].Disposed.Should().BeFalse();
        decision.TrySetResult(true).Should().BeTrue();
        await host.PumpUntilAsync(() => reviewTask.IsCompleted);
        (await reviewTask).Should().BeTrue();
        await host.PumpUntilAsync(() =>
            !host.ViewModel.HasReview && partyNative.CreateCalls == 3);
        partyNative.Views[1].Disposed.Should().BeTrue();

        // Disabling the sharing surface removes export/profile access for the next trusted context.
        var finalContext = partyNative.LastContext!;
        var factoryCallsBeforeRemoval = profileFactory.FactoryCalls;
        var latestParty = PartySurface(title: "Party after sharing removed");
        api.GetOverview = (_, _) => Task.FromResult(
            WorkspaceTestData.Snapshot([card], surfaces: [latestParty]));
        await host.AwaitProjectedAsync(
            host.ViewModel.RefreshCurrentRouteAsync(),
            () => host.ViewModel.Surface.Title == "Party after sharing removed"
                && partyNative.CreateCalls == 4);
        finalContext.Profiles.Should().NotBeNull("the old context was scoped to the prior live snapshot");
        partyNative.LastContext!.Profiles.Should().BeNull("no live Sharing surface means no profile exchange");
        profileFactory.FactoryCalls.Should().Be(factoryCallsBeforeRemoval);

        partyNative.LastContext!.OpenModules!();
        await host.PumpUntilAsync(() => host.ViewModel.IsModulesActive);
        partyNative.LastContext!.OpenLibrary!();
        await host.PumpUntilAsync(() => host.ViewModel.IsLibraryActive && host.ViewModel.IsLibraryRouteActive);
    }

    [AvaloniaFact]
    public async Task Native_surface_automatic_focus_follows_actual_input_modality()
    {
        var api = new ScriptedApplicationApi();
        var surface = new ModuleSurface("fixture.native", "Native fixture",
        [
            new SurfaceSection("fixture.native", "Native", [new SurfaceItem("fixture.native.row", "Row")]),
        ]);
        api.GetOverview = (_, _) => Task.FromResult(
            WorkspaceTestData.Snapshot([], surfaces: [surface]));
        var native = new FocusRecordingSurface(surface.Id);
        await using var host = await UiTestHost.CreateAsync(
            api,
            options: new DesktopCompositionOptions { DesktopSurfaces = [native] });
        await host.PumpUntilAsync(() =>
            host.ViewModel.Library.HasLoaded && host.ViewModel.SurfaceScreens.Count == 1);
        var window = host.Window!;
        await host.PumpAsync();
        var nav = window.GetVisualDescendants().OfType<NavigationItem>()
            .Single(item => item.IsEffectivelyVisible && item.Content as string == "Native fixture");

        Click(window, nav);
        await host.PumpUntilAsync(() =>
            host.ViewModel.IsSurfaceActive && host.ViewModel.HasNativeSurface && native.LastFocusMethod is not null);
        native.LastFocusMethod.Should().Be(NavigationMethod.Pointer,
            "opening by mouse must not generate keyboard/directional focus state or hints");

        host.ViewModel.NavigateOverviewCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsOverviewActive && !host.ViewModel.IsSurfaceActive);
        native.ResetFocusMethod();
        nav.Focus(NavigationMethod.Tab);
        await host.PumpAsync();
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        await host.PumpUntilAsync(() =>
            host.ViewModel.IsSurfaceActive
            && host.ViewModel.HasNativeSurface
            && native.LastFocusMethod is not null);
        native.LastFocusMethod.Should().Be(NavigationMethod.Tab,
            "keyboard activation still places visible focus on the native view");
    }

    private static void Click(TopLevel topLevel, Control control)
    {
        var point = control.TranslatePoint(
            new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), topLevel)
            ?? throw new InvalidOperationException("The control is not connected to the test window.");
        topLevel.MouseMove(point);
        topLevel.MouseDown(point, MouseButton.Left);
        topLevel.MouseUp(point, MouseButton.Left);
    }

    private sealed class FakeProfileExchange : IDesktopProfileExchange
    {
        public int ReceiveCalls { get; private set; }
        public int ExportCalls { get; private set; }

        public IReadOnlyList<DesktopProfileOption> Profiles(string gameId) =>
            gameId == PrimaryGameId ? [new DesktopProfileOption("owned-1", "Owned fixture")] : [];

        public Task<bool> ReceiveAsync(string code, string gameId, CancellationToken ct)
        {
            ReceiveCalls++;
            return Task.FromResult(false);
        }

        public Task<string> ExportAsync(string profileId, CancellationToken ct)
        {
            ExportCalls++;
            return Task.FromResult(string.Empty);
        }
    }

    private sealed class FakeProfileSurface(string surfaceId) : IDesktopSurface, IDesktopProfileExchangeFactory
    {
        public FakeProfileExchange Exchange { get; } = new();
        public string SurfaceId { get; } = surfaceId;
        public int FactoryCalls { get; private set; }
        public DesktopSurfaceContext? FactoryContext { get; private set; }

        public Control CreateView(DesktopSurfaceContext context) => new Border();

        public IDesktopProfileExchange CreateProfileExchange(DesktopSurfaceContext context)
        {
            FactoryCalls++;
            FactoryContext = context;
            return Exchange;
        }
    }

    private sealed class FocusRecordingSurface(string surfaceId) : IDesktopSurface
    {
        public string SurfaceId { get; } = surfaceId;
        public NavigationMethod? LastFocusMethod { get; private set; }

        public Control CreateView(DesktopSurfaceContext context)
        {
            var view = new FocusableNativeControl();
            view.GotFocus += (_, args) => LastFocusMethod = args.NavigationMethod;
            return view;
        }

        public void ResetFocusMethod() => LastFocusMethod = null;
    }

    private sealed class FocusableNativeControl : UserControl
    {
        public FocusableNativeControl() => Focusable = true;
    }

    private sealed class FakeNativeSurface(string surfaceId) : IDesktopSurface
    {
        public string SurfaceId { get; } = surfaceId;
        public int CreateCalls { get; private set; }
        public DesktopSurfaceContext? LastContext { get; private set; }
        public List<RecordingControl> Views { get; } = [];

        public Control CreateView(DesktopSurfaceContext context)
        {
            CreateCalls++;
            LastContext = context;
            var view = new RecordingControl();
            Views.Add(view);
            return view;
        }
    }

    private sealed class RecordingControl : UserControl, IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }
}
