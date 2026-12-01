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
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Input for checking the signed update manifest.</summary>
public sealed record UpdateCheckInput();

/// <summary>Input for applying the signed update.</summary>
public sealed record UpdateApplyInput();

/// <summary>Reads the signed update manifest and reports whether a newer release exists.</summary>
[Command("re.update/update.check", Summary = "Check for a launcher update",
    Execution = CommandExecution.ReadOnly,
    PayloadType = "LauncherUpdateView",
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
[Command("re.update/update.apply", Summary = "Apply a launcher update",
    Execution = CommandExecution.LongRunning,
    PayloadType = "LauncherUpdateApplyView",
    Description =
        "Downloads the archive named by the signed manifest, verifies SHA256SUMS and its detached "
        + "signature, extracts into a staging tree and atomically replaces the CLI root. Restart the "
        + "launcher afterwards; the running process keeps its old image.",
    Examples = new[] { "rl update apply", "rl --json update apply" })]
internal sealed class UpdateApplyCommand(ProductUpdateService updates)
    : ICommand<UpdateApplyInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        UpdateApplyInput input, IExecutionContext context, CancellationToken ct)
    {
        try
        {
            var view = await updates.ApplyAsync(ct);
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Version", view.Version),
                    new ResultField("Path", view.Path),
                    new ResultField("Restart", view.RestartRequired ? "required" : "no"),
                ],
                view);
        }
        catch (ProductUpdateException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
    }
}
