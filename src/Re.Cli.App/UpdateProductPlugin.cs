using Re.Abi;
using Re.Contracts.Commands;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Surfaces the signed launcher update flow. Checking is read-only; applying verifies the
/// signed manifest and checksums, extracts into a staging tree and swaps the CLI root atomically.</summary>
internal sealed class UpdateProductPlugin(ProductUpdateService updates) : IPlugin
{
    internal static readonly PluginId Id = new("re.update");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<ProductUpdateService>(_ => updates);
        builder.AddCommand<UpdateCheckCommand, UpdateCheckInput, ProductCommandResult>();
        builder.AddCommand<UpdateApplyCommand, UpdateApplyInput, ProductCommandResult>();
        builder.AddCommand<UpdateRollbackCommand, UpdateRollbackInput, ProductCommandResult>();
        builder.AddCommand<DesktopUpdateCheckCommand, DesktopUpdateCheckInput, ProductCommandResult>();
        builder.AddCommand<DesktopUpdateApplyCommand, DesktopUpdateApplyInput, ProductCommandResult>();
        builder.AddCommand<DesktopUpdateRollbackCommand, DesktopUpdateRollbackInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Input for checking the signed update manifest.</summary>
public sealed record UpdateCheckInput();

/// <summary>Input for applying the signed update.</summary>
public sealed record UpdateApplyInput(
    [property: Flag("--repair", help:
        "Reinstall the signed release even when it is the same version as the running launcher.",
        Effect = ParamEffect.Write)]
    bool Repair = false);

/// <summary>Input for restoring the retained launcher tree.</summary>
public sealed record UpdateRollbackInput();

/// <summary>Reads the signed update manifest and reports whether a newer release exists.</summary>
[Payload(typeof(LauncherUpdateView))]
[Command("re.update/update.check", Summary = "Check for a launcher update",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Verifies the signed update manifest against the release key, then compares its version "
        + "and channel with this launcher. A missing source is a successful 'not configured' read.",
    Examples = new[] { "rl update check", "rl --json update check" })]
internal sealed class UpdateCheckCommand(ProductUpdateService updates)
    : ICommand<UpdateCheckInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        UpdateCheckInput input, IExecutionContext context, CancellationToken ct)
    {
        try
        {
            var view = await updates.CheckAsync(ct);
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Current", view.CurrentVersion),
                    new ResultField("Latest", view.LatestVersion),
                    new ResultField("Available", view.Available ? "yes" : "no"),
                    new ResultField("Channel", view.Channel),
                    new ResultField("Verified", view.Verified ? "yes" : "no"),
                    new ResultField("Source", view.Source.Length == 0 ? "not configured" : view.Source),
                    .. string.IsNullOrWhiteSpace(view.Notes)
                        ? Array.Empty<ResultField>()
                        : [new ResultField("Notes", view.Notes.Trim())],
                ],
                view);
        }
        catch (ProductUpdateException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
    }
}

/// <summary>Applies a verified update and swaps the installed CLI tree.</summary>
[Payload(typeof(LauncherUpdateApplyView))]
[Command("re.update/update.apply", Summary = "Apply a launcher update",
    Execution = CommandExecution.LongRunning,
    Description =
        "Downloads the archive named by the signed manifest, verifies its digest and the signed "
        + "SHA256SUMS, extracts into a staging tree, runs the staged launcher once and requires its "
        + "reported version to match the manifest, then atomically replaces the CLI root. "
        + "`--repair` allows reinstalling the same signed version. The replaced tree is kept for "
        + "`rl update rollback`; restart the launcher afterwards.",
    Examples = new[] { "rl update apply", "rl --json update apply" })]
internal sealed class UpdateApplyCommand(ProductUpdateService updates)
    : ICommand<UpdateApplyInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        UpdateApplyInput input, IExecutionContext context, CancellationToken ct)
    {
        try
        {
            var view = await updates.ApplyAsync(ct, input.Repair);
            var daemon = await updates.RestartDaemonIfIdleAsync(ct);
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Version", view.Version),
                    new ResultField("Path", view.Path),
                    new ResultField("Previous", updates.PreviousRoot),
                    new ResultField("Smoke", "staged launcher answered --version"),
                    .. daemon is null
                        ? Array.Empty<ResultField>()
                        : [new ResultField("Daemon", daemon)],
                    new ResultField("Restart", view.RestartRequired ? "required" : "no"),
                ],
                view with { Daemon = daemon });
        }
        catch (ProductUpdateException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
    }
}

/// <summary>Restores the tree replaced by the last successful launcher update.</summary>
[Payload(typeof(LauncherUpdateRollbackView))]
[Command("re.update/update.rollback", Summary = "Roll back a launcher update",
    Execution = CommandExecution.LongRunning,
    Description =
        "Restores the CLI tree retained by the last successful `rl update apply`, keeping the "
        + "replaced tree beside it for diagnosis. Restart the launcher afterwards.",
    Examples = new[] { "rl update rollback", "rl --json update rollback" })]
internal sealed class UpdateRollbackCommand(ProductUpdateService updates)
    : ICommand<UpdateRollbackInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        UpdateRollbackInput input, IExecutionContext context, CancellationToken ct)
    {
        try
        {
            var view = updates.Rollback();
            return Task.FromResult(new ProductCommandResult(
                true,
                [
                    new ResultField("Version", view.Version),
                    new ResultField("Path", view.Path),
                    new ResultField("RestoredFrom", view.RestoredFrom),
                    new ResultField("Previous", view.Previous),
                    new ResultField("Restart", "required"),
                ],
                view));
        }
        catch (ProductUpdateException exception)
        {
            return Task.FromResult(
                ProductCommandResult.Refusal(exception.Code, exception.Message));
        }
    }
}

/// <summary>Input for checking the desktop bundle named by the signed manifest.</summary>
public sealed record DesktopUpdateCheckInput();

/// <summary>Input for applying the desktop bundle named by the signed manifest.</summary>
public sealed record DesktopUpdateApplyInput(
    [property: Flag("--stage", help:
        "Stage the bundle beside app and let run.sh swap it on the next launch.",
        Effect = ParamEffect.Write)]
    bool Stage = false,
    [property: Flag("--allow-running", help:
        "Allow an immediate swap while rook_desktop is running; restart is still required.",
        Effect = ParamEffect.Write)]
    bool AllowRunning = false);

/// <summary>Input for restoring the retained desktop bundle.</summary>
public sealed record DesktopUpdateRollbackInput(
    [property: Flag("--allow-running", help:
        "Allow restoring while rook_desktop is running; restart is still required.",
        Effect = ParamEffect.Write)]
    bool AllowRunning = false);

/// <summary>Reads the signed manifest and reports whether a newer desktop bundle exists.</summary>
[Payload(typeof(LauncherUpdateView))]
[Command("re.update/update.desktop.check", Summary = "Check for a desktop bundle update",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Verifies the signed update manifest, then compares the installed desktop bundle's VERSION "
        + "with the optional desktop artifact in the manifest. The CLI tree is not changed.",
    Examples = new[] { "rl update desktop check" })]
internal sealed class DesktopUpdateCheckCommand(ProductUpdateService updates)
    : ICommand<DesktopUpdateCheckInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        DesktopUpdateCheckInput input, IExecutionContext context, CancellationToken ct)
    {
        try
        {
            var view = await updates.CheckDesktopAsync(ct);
            var payload = new LauncherUpdateView(
                view.Channel,
                view.CurrentVersion,
                view.LatestVersion,
                view.Available,
                view.Verified,
                view.Source,
                view.Notes)
            {
                Path = view.Path,
            };
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Current", view.CurrentVersion),
                    new ResultField("Latest", view.LatestVersion),
                    new ResultField("Available", view.Available ? "yes" : "no"),
                    new ResultField("Channel", view.Channel),
                    new ResultField("Verified", view.Verified ? "yes" : "no"),
                    new ResultField("Path", view.Path),
                    new ResultField("Source", view.Source.Length == 0 ? "not configured" : view.Source),
                    .. string.IsNullOrWhiteSpace(view.Notes)
                        ? Array.Empty<ResultField>()
                        : [new ResultField("Notes", view.Notes.Trim())],
                ],
                payload);
        }
        catch (ProductUpdateException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
    }
}

/// <summary>Applies the desktop artifact from the verified signed manifest.</summary>
[Payload(typeof(LauncherUpdateApplyView))]
[Command("re.update/update.desktop.apply", Summary = "Apply a desktop bundle update",
    Execution = CommandExecution.LongRunning,
    Description =
        "Downloads the desktop archive named by the signed manifest, verifies its digest against "
        + "the signed SHA256SUMS and the manifest, checks VERSION/run.sh/rook_desktop, and swaps "
        + "the desktop tree journaled. The previous bundle stays for `rl update desktop rollback`. "
        + "Quit the desktop shell before applying; restart it afterwards.",
    Examples = new[] { "rl update desktop apply", "rl --json update desktop apply" })]
internal sealed class DesktopUpdateApplyCommand(ProductUpdateService updates)
    : ICommand<DesktopUpdateApplyInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        DesktopUpdateApplyInput input, IExecutionContext context, CancellationToken ct)
    {
        try
        {
            var view = await updates.ApplyDesktopAsync(
                ct, input.AllowRunning, input.Stage);
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Version", view.Version),
                    new ResultField("Path", view.Path),
                    new ResultField("Previous", updates.DesktopPreviousRoot),
                    new ResultField("Restart", view.RestartRequired ? "required" : "no"),
                ],
                new LauncherUpdateApplyView(
                    view.Version,
                    view.Path,
                    view.Source,
                    view.RestartRequired));
        }
        catch (ProductUpdateException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
    }
}

/// <summary>Restores the desktop bundle retained by the last successful update.</summary>
[Payload(typeof(LauncherUpdateRollbackView))]
[Command("re.update/update.desktop.rollback", Summary = "Roll back a desktop bundle update",
    Execution = CommandExecution.LongRunning,
    Description =
        "Restores the desktop tree retained by the last successful `rl update desktop apply`, "
        + "keeping the replaced tree beside it for diagnosis. Restart the desktop afterwards.",
    Examples = new[] { "rl update desktop rollback" })]
internal sealed class DesktopUpdateRollbackCommand(ProductUpdateService updates)
    : ICommand<DesktopUpdateRollbackInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        DesktopUpdateRollbackInput input, IExecutionContext context, CancellationToken ct)
    {
        try
        {
            var view = updates.RollbackDesktop(input.AllowRunning);
            return Task.FromResult(new ProductCommandResult(
                true,
                [
                    new ResultField("Version", view.Version),
                    new ResultField("Path", view.Path),
                    new ResultField("RestoredFrom", view.RestoredFrom),
                    new ResultField("Previous", view.Previous),
                    new ResultField("Restart", "required"),
                ],
                new LauncherUpdateRollbackView(
                    view.Version,
                    view.Path,
                    view.RestoredFrom,
                    view.Previous)));
        }
        catch (ProductUpdateException exception)
        {
            return Task.FromResult(
                ProductCommandResult.Refusal(exception.Code, exception.Message));
        }
    }
}
