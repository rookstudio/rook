using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Module.Sharing.Desktop;
using Re.Product;
using Respect.Avalonia.UI;
using Rook.Desktop.App.Composition;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.Headless.Tests;

/// <summary>Lifecycle and pending-state edges for sidebar navigation indicators supplied by
/// native module surfaces.</summary>
public sealed class SidebarNavigationStatusHeadlessTests
{
    private const string SurfaceId = "gallery.tools";

    [AvaloniaFact]
    public async Task Native_surface_status_mirrors_badge_and_activity_only_while_route_is_active()
    {
        var api = new ScriptedApplicationApi();
        var current = Screen();
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [current]));
        var view = new StatusView();
        var native = new StatusSurface(() => view);
        await using var host = await UiTestHost.CreateAsync(
            api,
            options: new DesktopCompositionOptions { DesktopSurfaces = [native] });
        await OpenSurfaceAsync(host);
        await host.PumpAsync();
        var link = FindLink(host, "Tools");

        view.Badge = "3";
        view.IsBusy = true;
        link.Badge.Should().Be("3");
        link.IsBusy.Should().BeTrue();
        var custom = new TextBlock { Text = "custom badge" };
        view.Badge = custom;
        link.Badge.Should().BeSameAs(custom);
        view.Badge = "3";

        host.ViewModel.NavigateOverviewCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsOverviewActive && !host.ViewModel.IsSurfaceActive);
        link.Badge.Should().BeNull();
        link.IsBusy.Should().BeFalse();

        view.Badge = "4";
        link.Badge.Should().BeNull("status updates are released when the surface route goes inactive");

        host.ViewModel.SurfaceScreens[0].Open.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsSurfaceActive && host.ViewModel.HasNativeSurface);
        link.Badge.Should().Be("4");
        link.IsBusy.Should().BeTrue();
        native.CreateCalls.Should().Be(1, "returning to the same snapshot keeps the native view");

        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: []));
        await host.AwaitProjectedAsync(
            host.ViewModel.RefreshCurrentRouteAsync(),
            () => host.ViewModel.SurfaceScreens.Count == 0 && !host.ViewModel.HasNativeSurface);
        link.Badge.Should().BeNull("removing the surface detaches and clears the link");
        link.IsBusy.Should().BeFalse();
        view.Disposed.Should().BeTrue("removing the native surface disposes its view");
    }

    [AvaloniaFact]
    public async Task Native_surface_status_follows_data_context_models_across_view_rebuild_and_disposes_previous()
    {
        var api = new ScriptedApplicationApi();
        var current = Screen();
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [current]));
        var model1 = new StatusModel();
        var model2 = new StatusModel { Badge = "5", IsBusy = true };
        var first = new ModelView();
        var second = new ModelView { DataContext = model2 };
        var queue = new Queue<Control>([first, second]);
        var native = new StatusSurface(() => queue.Dequeue());
        await using var host = await UiTestHost.CreateAsync(
            api,
            options: new DesktopCompositionOptions { DesktopSurfaces = [native] });
        await OpenSurfaceAsync(host);
        await host.PumpAsync();
        var link = FindLink(host, "Tools");
        link.Badge.Should().BeNull();

        first.DataContext = model1;
        model1.Badge = "2";
        model1.IsBusy = true;
        link.Badge.Should().Be("2", "a late data context change starts tracking its model");
        link.IsBusy.Should().BeTrue();
        model1.Badge = "3";
        link.Badge.Should().Be("3");

        current = Screen();
        await host.ViewModel.RefreshCurrentRouteAsync();
        await host.PumpAsync();
        first.Disposed.Should().BeFalse("an equivalent snapshot must not unmount the active view");
        link.Badge.Should().Be("3");
        current = SurfaceTestData.Surface(SurfaceId, "Tools",
            [SurfaceTestData.Section("gallery.info", "Info", SurfaceTestData.Item("gallery.empty", "Updated"))]);
        await host.AwaitProjectedAsync(
            host.ViewModel.RefreshCurrentRouteAsync(),
            () => host.ViewModel.HasNativeSurface && native.CreateCalls == 2);
        first.Disposed.Should().BeTrue("replacing the snapshot disposes the previous view");
        FindLink(host, "Tools").Should().BeSameAs(link);
        link.Badge.Should().Be("5");
        link.IsBusy.Should().BeTrue();

        model1.Badge = "stale";
        link.Badge.Should().Be("5", "the replaced model is released");
        model2.Badge = "6";
        link.Badge.Should().Be("6");
    }

    [AvaloniaFact]
    public async Task Sharing_passive_loading_and_refresh_stay_out_of_pending_row_and_keep_empty_hints_steady()
    {
        var profile = Profile();
        var list = new ShareListData([profile], "rev-1", false, false, 0, 1, 1, false);
        var initialGate = new TaskCompletionSource<ShareListData>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshGate = new TaskCompletionSource<ShareListData>(TaskCreationOptions.RunContinuationsAsynchronously);
        var syncGate = new TaskCompletionSource<ShareSyncData>(TaskCreationOptions.RunContinuationsAsynchronously);
        var listCalls = 0;
        var gateway = new GatedGateway
        {
            OnList = _ =>
            {
                listCalls++;
                return listCalls == 1
                    ? initialGate.Task
                    : listCalls == 2 ? refreshGate.Task : Task.FromResult(list);
            },
            OnSync = (_, _, _, _) => syncGate.Task,
        };
        using var model = new SharingViewModel(SharingContext(), gateway);
        var changes = 0;
        model.Changed += (_, _) => changes++;
        model.IsBusy.Should().BeTrue();
        model.IsLoading.Should().BeTrue();
        model.ShowPendingAction.Should().BeFalse("initial loading is passive");
        model.PendingText.Should().BeEmpty();
        model.ShowReceivedEmpty.Should().BeTrue("empty hints stay steady while loading");
        model.ShowPublishedEmpty.Should().BeTrue();
        model.Badge.Should().BeNull();

        initialGate.SetResult(list);
        await WaitUntilAsync(() => !model.IsBusy);
        changes.Should().BeGreaterThan(0, "badge and activity changes notify the sidebar hook");
        model.IsLoading.Should().BeFalse();
        model.ShowPendingAction.Should().BeFalse();
        model.Badge.Should().Be("1");
        model.ShowReceivedEmpty.Should().BeFalse();
        model.ShowPublishedEmpty.Should().BeTrue();
        var row = model.ReceivedProfiles.Should().ContainSingle().Subject;

        model.RefreshCommand.Execute(null);
        model.IsRefreshing.Should().BeTrue();
        model.IsBusy.Should().BeTrue();
        model.ShowPendingAction.Should().BeFalse("refresh is passive");
        model.PendingText.Should().BeEmpty();
        model.ShowReceivedEmpty.Should().BeFalse("the existing profile stays steady while refreshing");
        model.ShowPublishedEmpty.Should().BeTrue();
        refreshGate.SetResult(list);
        await WaitUntilAsync(() => !model.IsBusy && !model.IsRefreshing);
        model.ShowPendingAction.Should().BeFalse();
        model.ShowReceivedEmpty.Should().BeFalse();
        model.ShowPublishedEmpty.Should().BeTrue();
        row = model.ReceivedProfiles.Should().ContainSingle().Subject;

        row.SyncCommand.Execute(null);
        model.IsBusy.Should().BeTrue();
        model.ShowPendingAction.Should().BeTrue("an explicit cancellable operation still shows pending");
        model.PendingText.Should().Contain("Syncing");
        model.CanCancel.Should().BeTrue();
        syncGate.SetResult(new ShareSyncData(null, "current", null, false, false, null, [], []));
        await WaitUntilAsync(() => !model.IsBusy);
        model.ShowPendingAction.Should().BeFalse();
        model.PendingText.Should().BeEmpty();
        model.NoticeMessage.Should().Contain("already up to date");
    }

    private static ModuleSurface Screen() =>
        SurfaceTestData.Surface(
            SurfaceId,
            "Tools",
            [SurfaceTestData.Section("gallery.info", "Info", SurfaceTestData.Item("gallery.empty", "Nothing yet"))]);

    private static async Task OpenSurfaceAsync(UiTestHost host)
    {
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.Library.HasLoaded && host.ViewModel.SurfaceScreens.Count == 1);
        host.ViewModel.SurfaceScreens[0].Open.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastSurfaceActivation,
            () => host.ViewModel.IsSurfaceActive && host.ViewModel.HasNativeSurface);
    }

    private static NavigationItem FindLink(UiTestHost host, string content) =>
        host.Window!.GetVisualDescendants().OfType<NavigationItem>()
            .Single(item => string.Equals(item.Content as string, content, StringComparison.Ordinal));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > 8000)
                throw new TimeoutException("The condition was not met before the timeout.");
            await Task.Delay(2);
        }
    }

    private static DesktopSurfaceContext SharingContext() =>
        new(
            SurfaceTestData.Surface(
                "sharing.status",
                "Sharing",
                [SurfaceTestData.Section("sharing.games", "Games", SurfaceTestData.Item("sharing.profile.abc", "Coop"))]),
            _ => { },
            () => { },
            () => { },
            false);

    private static ShareProfileData Profile() =>
        new(
            Id: "profile-1",
            ItemId: "sharing.profile.abc",
            Revision: "write-1",
            Name: "Coop",
            ProfileName: "Coop",
            GameId: "eco:minecraft",
            GameName: "Minecraft",
            Role: "followed",
            Policy: "track",
            AutoApply: false,
            RevisionNumber: 2,
            RevisionId: "rev-2",
            SourceKind: "file",
            HasFeed: true,
            FeedLabel: "Coop.rlshare",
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
            CanSync: true,
            CanPublish: false,
            CanPublishAgain: false,
            CanRefresh: false,
            CanRemove: true,
            CanToggleAutoApply: false,
            CanKeepLocalExtras: false,
            KeepLocalExtras: false,
            GameInstalled: true,
            OpenItemId: "sharing.profile.abc");

    private sealed class StatusSurface(Func<Control> create) : IDesktopSurface
    {
        public int CreateCalls { get; private set; }

        public string SurfaceId => SidebarNavigationStatusHeadlessTests.SurfaceId;

        public bool CanRender(ModuleSurface surface) => surface.Id == SurfaceId;

        public Control CreateView(DesktopSurfaceContext context)
        {
            CreateCalls++;
            return create();
        }
    }

    private sealed class StatusView : UserControl, IDesktopNavigationStatus, IDisposable
    {
        private object? _badge;
        private bool _isBusy;

        public object? Badge
        {
            get => _badge;
            set
            {
                if (Equals(_badge, value))
                    return;
                _badge = value;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        public bool IsBusy
        {
            get => _isBusy;
            set
            {
                if (_isBusy == value)
                    return;
                _isBusy = value;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        public bool Disposed { get; private set; }

        public event EventHandler? Changed;

        public void Dispose() => Disposed = true;
    }

    private sealed class ModelView : UserControl, IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }

    private sealed class StatusModel : IDesktopNavigationStatus
    {
        private object? _badge;
        private bool _isBusy;

        public object? Badge
        {
            get => _badge;
            set
            {
                if (Equals(_badge, value))
                    return;
                _badge = value;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        public bool IsBusy
        {
            get => _isBusy;
            set
            {
                if (_isBusy == value)
                    return;
                _isBusy = value;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        public event EventHandler? Changed;
    }

    private sealed class GatedGateway : IShareGateway
    {
        public Func<CancellationToken, Task<ShareListData>> OnList { get; set; } =
            _ => Task.FromResult(ShareListData.Empty);

        public Func<string, string, string, CancellationToken, Task<ShareSyncData>> OnSync { get; set; } =
            (_, _, _, _) => Task.FromException<ShareSyncData>(new NotSupportedException());

        public Task<ShareListData> ListAsync(CancellationToken ct) => OnList(ct);

        public Task<ShareSyncData> SyncAsync(
            string itemId, string profileId, string writeRevision, CancellationToken ct) =>
            OnSync(itemId, profileId, writeRevision, ct);

        public Task<SharePreviewData> PreviewAsync(
            string reference, bool fromFile, bool feed, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<ShareImportData> ImportAsync(ShareImportRequest request, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<string> CodeAsync(string itemId, string profileId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<SharePublishData> PublishAsync(
            string itemId,
            string profileId,
            string writeRevision,
            bool update,
            string? destination,
            CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<ShareProfileData?> SetAutoApplyAsync(
            string itemId,
            string profileId,
            string writeRevision,
            bool enabled,
            CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<ShareProfileData?> SetKeepLocalExtrasAsync(
            string itemId,
            string profileId,
            string writeRevision,
            bool enabled,
            CancellationToken ct) =>
            throw new NotSupportedException();

        public Task RemoveAsync(
            string itemId, string profileId, string writeRevision, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
