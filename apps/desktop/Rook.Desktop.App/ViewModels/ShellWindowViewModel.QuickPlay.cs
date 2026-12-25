using Re.Application;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Operations;

namespace Rook.Desktop.App.ViewModels;

public sealed partial class ShellWindowViewModel
{
    internal void ReviewLaunch()
    {
        if (!Workspace.IsStarting && _shell.GameWorkspace.DefaultLaunchCommand is { } command)
            ShowLaunchPlan(command);
    }

    // Play authorizes only starting the selected game. Never remember a grant or
    // silently approve hooks, extra effects, warnings or a replacement plan.
    private static bool OrdinaryLaunch(LaunchCommand request, LaunchPlanView plan) =>
        request is { Executable: null, SubjectKind: null, ServerAddress: null, ServerPort: null, Detach: false }
        && plan.RequiredGrants is [EffectKind.Process]
        && plan.Effects.All(e => e.Kind is EffectKind.Read or EffectKind.Process)
        && plan.Effects.Count(e => e.Kind == EffectKind.Process) == 1
        && plan.Diagnostics.All(d => d.Severity == ApiSeverity.Info);

    private bool LaunchBlocked => _disposed || IsDaemonUnavailable || ConsentDialog is not null || HasPromptDialog || HasReview;

    private void QuickPlay(LaunchCommand command, GameTarget target, Func<bool> selected) =>
        _ = StartGameAsync(command, target, () => IsPlayActive && selected());

    private async Task<bool> PrepareForLaunchAsync(GameTarget target, bool deploy, Func<bool> selected)
    {
        var dialog = deploy
            ? ConsentDialogViewModel.ForPlanned(
                _shell.ContentActions.CreateApplyDeployment(new DeploymentQuery(target.Id, target.GameId)),
                _gate, CreateError, title: $"Apply {target.Name}",
                description: $"Update the game files to match {target.Name}.")
            : ConsentDialogViewModel.ForPlanned(
                _shell.GameActions.CreateTargetSelect(target.GameId, target.Id),
                _gate, CreateError, title: $"Activate {target.Name}",
                description: $"Select {target.Name} before starting the game.");
        dialog.UseDirectAction(deploy ? "Apply changes" : "Activate", EffectKind.Write);
        dialog.StillCurrent = selected;
        var started = new TaskCompletionSource<OperationSession?>(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.OperationStarted += session => started.TrySetResult(session);
        dialog.Closed += () => started.TrySetResult(null);
        ShowConsentDialog(dialog);
        if (await started.Task.ConfigureAwait(true) is not { } session) return false;
        await session.WaitForTerminalAsync().ConfigureAwait(true);
        if (session.Error is not null || session.Status != OperationStatus.Succeeded) return false;
        return deploy || session.TypedOutcome is OperationOutcome<GameTarget> { Value: { Active: true } applied }
            && applied.GameId == target.GameId && applied.Id == target.Id;
    }

    private async Task StartGameAsync(LaunchCommand command, GameTarget? target, Func<bool> selected)
    {
        if (LaunchBlocked || Workspace.IsStarting)
            return;
        var fromWorkspace = IsGameActive;
        Workspace.IsStarting = true;
        try
        {
            if (target is not null)
            {
                if (target.GameId != command.GameId || target.Id != command.TargetId) return;
                if (target.Facts.TryGetValue("launch.prepare", out var surface))
                {
                    var item = target.Facts.GetValueOrDefault("launch.item");
                    if (!_shell.Library.Surfaces.Any(s => s.Id == surface && s.Sections.Any(section =>
                        section.Items.Any(i => i.Id == item && i.GameId == target.GameId && i.TargetId == target.Id))))
                        throw new InvalidOperationException("The selected game's installer is not available. Refresh the game.");
                    await RunSurfaceExchangeAsync(surface, new SurfaceExchangeRequest(surface, "launch.prepare", item,
                        Options: new Dictionary<string, string> { ["offline"] = command.Offline ? "true" : "false" }),
                        CancellationToken.None, directGameAction: !DetailedReview).ConfigureAwait(true);
                    if (LaunchBlocked || !selected()) return;
                }
                if (!target.Active && target.Facts.GetValueOrDefault("launch.select") == "true"
                    && (!target.Rules.CanSelect || !await PrepareForLaunchAsync(target, false, selected).ConfigureAwait(true)
                        || LaunchBlocked || !selected())) return;
                if (target.Facts.GetValueOrDefault("launch.deploy") == "true"
                    && (!await PrepareForLaunchAsync(target, true, selected).ConfigureAwait(true)
                        || LaunchBlocked || !selected())) return;
            }
            var action = _shell.GameActions.CreateLaunch(command);
            var transferred = false;
            try
            {
                var review = await action.PlanAsync().ConfigureAwait(true);
                if (LaunchBlocked || !selected())
                    return;
                if (!DetailedReview
                    && action.CanApply
                    && review is not null
                    && OrdinaryLaunch(command, review.Plan))
                {
                    var session = await action.ApplyAsync(PlanApproval.Confirm(review.Plan)).ConfigureAwait(true);
                    if (session is not null)
                    {
                        ScheduleRefresh();
                        return;
                    }
                    if (LaunchBlocked)
                        return;
                }
                var dialog = ConsentDialogViewModel.ForPlanned(action, _gate, CreateError,
                    title: fromWorkspace ? $"Launch {Workspace.GameTitle}" : "Launch game",
                    description: "This launch needs your attention. Check the details before continuing.");
                if (!DetailedReview)
                {
                    dialog.UseSimpleConfirmation("Launch anyway",
                        "Launching this game needs extra permissions. Allow it to start?");
                }
                if (review?.Plan is { CanApply: false } blocked)
                {
                    dialog.LaunchBlockReason = fromWorkspace && !Workspace.GameReady && Workspace.HasStatusDetail
                        ? Workspace.StatusDetail
                        : blocked.Diagnostics.FirstOrDefault(d => d.Severity == ApiSeverity.Error)?.Message
                            ?? "This game isn’t ready to play yet.";
                }
                ShowConsentDialog(dialog);
                transferred = ReferenceEquals(dialog, ConsentDialog);
            }
            finally
            {
                if (!transferred)
                    action.Dispose();
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await ReportErrorAsync(exception).ConfigureAwait(true);
        }
        finally
        {
            Workspace.IsStarting = false;
        }
    }
}
