using Re.Cli.UiKit;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;
using Spectre.Console;

namespace Re.Cli;

/// <summary>The one compatibility adapter for contract-4 module handlers that still return the old
/// <see cref="ProductCommandResult"/>/<see cref="RichProductResult"/>/<see cref="FetchProductResult"/>
/// or expose the neutral presentation interfaces directly. It is the only place in Re.Cli that
/// reads those result types; new commands return typed outputs with their own presenters.
/// Removable once the contract-5 module cut migrates every module handler.</summary>
internal sealed class LegacyModuleResultPresenter : ICliPresenter
{
    /// <summary>Registered by concrete type in the registry; <see cref="Handles"/> identifies the
    /// old result family when a presentation interface is implemented directly.</summary>
    public Type ResultType => typeof(ProductCommandResult);

    /// <summary>Whether <paramref name="resultType"/> belongs to the old contract-4 result family.</summary>
    public static bool Handles(Type resultType) =>
        typeof(ProductCommandResult).IsAssignableFrom(resultType)
        || typeof(IPresentableResult).IsAssignableFrom(resultType)
        || typeof(IRichlyPresentable).IsAssignableFrom(resultType)
        || typeof(IFetchPresentable).IsAssignableFrom(resultType)
        || typeof(ICommandOutcome).IsAssignableFrom(resultType);

    public ICliResult ToResult(object result)
    {
        // Only the typed payload crosses the machine boundary. Flat label bags are terminal
        // presentation for legacy modules, never JSON; the structured error becomes a typed
        // refusal and its prose Next hint is dropped rather than parsed into argv.
        var payload = (result as ProductCommandResult)?.Payload;
        var succeeded = result is not ICommandOutcome { Succeeded: false };
        if (succeeded)
            return CliResult.Success(payload);

        var error = (result as ProductCommandResult)?.Error;
        var apiError = error is null
            ? new ApiError("command.failed", "The command did not succeed.")
            : new ApiError(
                string.IsNullOrWhiteSpace(error.Code) ? "command.failed" : error.Code,
                string.IsNullOrWhiteSpace(error.Message) ? "The command did not succeed." : error.Message,
                error.Details);
        return CliResult.Failure(payload, apiError);
    }

    public void Render(
        IAnsiConsole console, object result, ICliResult presented, CliRenderContext context)
    {
        var succeeded = presented.Outcome == CliOutcome.Success;
        switch (result)
        {
            case IFetchPresentable fetch:
                FetchPageRenderer.Render(console, fetch.Fetch());
                break;
            case IRichlyPresentable rich:
                RichViewRenderer.Render(console, rich.Present());
                break;
            case IPresentableResult presentable:
                var fields = presentable.Describe()
                    .Select(field => (field.Label, field.Value))
                    .ToArray();
                var preview = fields.Any(field => field.Label == "Consent");
                var title = preview ? "Preview" : context.Summary;
                FactsRenderer.Write(console, fields, succeeded, title);
                if (!succeeded
                    && context.NextCommands.Count > 0
                    && !fields.Any(field => field.Label is "Next" or "Advice"))
                {
                    ResultLayout.Write(console, new Rows(
                        Text.Empty,
                        PageChrome.Next(
                            NextActionResolver.Format(
                                context.ApplicationName, context.NextCommands[0]),
                            console.Profile.Width)));
                }
                break;
            default:
                if (presented.Error is { } error)
                    FactsRenderer.Write(console, [("Error", error.Message)], succeeded: false);
                break;
        }
    }
}
