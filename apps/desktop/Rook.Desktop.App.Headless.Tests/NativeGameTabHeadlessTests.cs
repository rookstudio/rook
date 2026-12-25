using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Composition;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class NativeGameTabHeadlessTests
{
    private sealed class Editor : IDesktopGameTab
    {
        public string SurfaceId => "fixture.editor";
        public string InitialReadAction => "read";
        public DesktopSurfaceContext? Context { get; private set; }
        public Control CreateView(DesktopSurfaceContext context) => throw new InvalidOperationException();
        public Control CreateGameTab(DesktopSurfaceContext context, SurfaceMount mount, string gameId, string targetId)
        {
            Context = context;
            return new TextBlock { Text = targetId };
        }
    }

    [AvaloniaFact]
    public async Task Game_tab_cannot_edit_other_targets_and_direct_submit_respects_detailed_review()
    {
        var api = new ScriptedApplicationApi();
        const string game = "eco:test";
        var card = UiTestHost.ConfigureWorkspace(api, game);
        var editor = new Editor();
        var surface = new ModuleSurface(editor.SurfaceId, "Editor",
        [
            new SurfaceSection("items", "Settings",
            [
                new SurfaceItem("one", "First", GameId: game) { TargetId = "main" },
                new SurfaceItem("two", "Second", GameId: game) { TargetId = "alt" },
            ]),
        ]) { Mounts = [new("edit", SurfaceSlots.GameTab) { Title = "Edit", SectionId = "items" }] };
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([card], surfaces: [surface]));
        var targets = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.QueryTargets = async (_, ct) =>
        {
            await targets.Task.WaitAsync(ct);
            return WorkspaceTestData.Page<GameTarget>([
                WorkspaceTestData.Target(game, "main", active: true), WorkspaceTestData.Target(game, "alt", active: false),
            ], null, new("gen-1", 0, "epoch-1"));
        };
        api.PlanSurfaceExchange = (_, _) => Task.FromResult(new EffectPlanView("id", "hash", true,
            [new Effect(EffectKind.Write, "game:fixture")], [EffectKind.Write], []));
        var reads = new List<string?>();
        api.ExchangeSurface = (request, _) =>
        {
            reads.Add(request.ItemId);
            return Task.FromResult(new SurfaceExchangeResult($"snapshot {reads.Count}"));
        };
        var writes = new List<string?>();
        api.SubmitSurfaceExchange = (request, grant, _) =>
        {
            grant.PlanHash.Should().Be("hash");
            writes.Add(request.ItemId);
            return Task.FromResult(new SurfaceExchangeResult("saved"));
        };
        await using var host = await UiTestHost.CreateAsync(api,
            options: new DesktopCompositionOptions { DesktopSurfaces = [editor] });
        await host.PumpUntilAsync(() => host.ViewModel.IsLibraryActive && host.ViewModel.SurfaceScreens.Count == 1);
        host.ViewModel.OpenGame(game);
        await host.PumpUntilAsync(() => host.ViewModel.Library.IsOpeningGame);
        host.ViewModel.IsLibraryActive.Should().BeTrue();
        host.ViewModel.IsGameActive.Should().BeFalse("the page must not appear without its target tabs");
        targets.SetResult();
        await host.AwaitProjectedAsync(host.Shell.LastGameActivation, () => host.ViewModel.Workspace.HasLoadedWorkspace);
        var layout = host.Window!.LayoutEditor;
        reads.Should().Equal("one");
        layout.SelectPage(layout.For(SurfaceSlots.GameTab).Single().Key);
        await host.PumpUntilAsync(() => editor.Context is not null);
        var first = editor.Context!.ExchangeAsync!;
        var read = new SurfaceExchangeRequest(editor.SurfaceId, "read", "one");
        (await first(read, default)).Output.Should().Be("snapshot 1");
        (await first(read, default)).Output.Should().Be("snapshot 2");
        reads.Should().Equal("one", "one");
        var save = new SurfaceExchangeRequest(editor.SurfaceId, "save", "one");
        Func<Task> wrong = () => first(save with { ItemId = "two" }, default);
        await wrong.Should().ThrowAsync<OperationCanceledException>();
        (await first(save, default)).Output.Should().Be("saved");
        host.ViewModel.Workspace.SelectTarget("alt");
        await host.PumpUntilAsync(() => host.ViewModel.Workspace.SelectedTargetId == "alt" && editor.Context!.ExchangeAsync != first);
        Func<Task> stale = () => first(save, default);
        await stale.Should().ThrowAsync<OperationCanceledException>();
        await host.ViewModel.SetDetailedReviewAsync(true);
        using var cancel = new CancellationTokenSource();
        var pending = editor.Context!.ExchangeAsync!(save with { ItemId = "two" }, cancel.Token);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        cancel.Cancel();
        await host.PumpUntilAsync(() => pending.IsCompleted);
        pending.IsCanceled.Should().BeTrue();
        writes.Should().Equal("one");
    }
}
