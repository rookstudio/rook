using Re.Abi;
using Re.Cli.UiKit;
using Re.Contracts.Commands;
using Spectre.Console;

namespace Re.Cli;

/// <summary>The terminal renderer. Every channel renders through Spectre.Console; a command
/// result goes through the plugin-registered renderer from <see cref="RendererRegistry.Default"/>,
/// falling back to the UiKit property table. Registration lives in the shared UiKit registry so
/// plugins and the CLI agree on one renderer per output type.</summary>
public sealed class SpectreRenderer
{
    private readonly RendererRegistry _registry;

    /// <summary>Creates the renderer over the shared <see cref="RendererRegistry.Default"/>.</summary>
    public SpectreRenderer()
        : this(RendererRegistry.Default)
    {
    }

    /// <summary>Creates the renderer over an explicit registry (test seam).</summary>
    public SpectreRenderer(RendererRegistry registry) => _registry = registry;

    /// <summary>Registers a typed renderer for <typeparamref name="TOut"/> in the shared registry.
    /// Convenience for the composition root; plugins register via
    /// <see cref="RendererRegistry.Default"/> directly.</summary>
    public void Register<TOut>(Action<TOut, CancellationToken> renderer)
        => _registry.Register(renderer);

    /// <summary>Renders the help surface: a table of commands with their parameters.</summary>
    public Task RenderHelpAsync(IReadOnlyList<CommandDeclaration> commands, CancellationToken ct)
    {
        var table = new Table();
        table.AddColumn(new TableColumn("Command"));
        table.AddColumn(new TableColumn("Summary"));
        table.AddColumn(new TableColumn("Parameters"));

        foreach (var command in commands.OrderBy(c => c.Id.Value))
        {
            var parameters = command.Params.Count == 0
                ? "[grey]\u2014[/]"
                : string.Join(", ", command.Params.Select(RenderParam));
            table.AddRow(
                Markup.Escape(command.Id.Value),
                Markup.Escape(command.Summary ?? string.Empty),
                parameters);
        }

        AnsiConsole.Write(table);
        return Task.CompletedTask;
    }

    /// <summary>Renders a command's typed result: the renderer registered for its type in the
    /// shared registry, or the UiKit property-table fallback when none is registered.</summary>
    public Task RenderResultAsync(object? result, Type resultType, CancellationToken ct)
        => _registry.TryGet(resultType) is { } renderer
            ? renderer(result, ct)
            : Fallback.RenderAsync(result, ct);

    /// <summary>Renders a failure message, plus the inner cause when present.</summary>
    public Task RenderErrorAsync(Exception error, CancellationToken ct)
    {
        AnsiConsole.MarkupLine($"[red]{Escape(error.Message)}[/]");
        if (error.InnerException is { } inner)
            AnsiConsole.MarkupLine($"[red]cause: {Escape(inner.Message)}[/]");
        return Task.CompletedTask;
    }

    /// <summary>Renders completion suggestions, one per line.</summary>
    public Task RenderCompletionsAsync(IReadOnlyList<string> completions, CancellationToken ct)
    {
        foreach (var completion in completions)
            AnsiConsole.WriteLine(completion);
        return Task.CompletedTask;
    }

    /// <summary>Renders a job progress snapshot through a Spectre progress bar.</summary>
    public Task RenderProgressAsync(JobProgress progress, CancellationToken ct)
    {
        AnsiConsole.Progress()
            .AutoClear(false)
            .Columns(new TaskDescriptionColumn(), new ProgressBarColumn(), new PercentageColumn())
            .Start(ctx =>
            {
                var task = ctx.AddTask(progress.Stage ?? "working");
                if (progress.Fraction is { } fraction)
                    task.Value = fraction * 100;
                else if (progress.Done is { } done && progress.Total is { } total && total > 0)
                    task.Value = done * 100.0 / total;
                task.StopTask();
            });

        if (progress.Done is { } finished && progress.Total is { } overall)
            AnsiConsole.MarkupLine($"[grey]{finished}/{overall}[/]");
        return Task.CompletedTask;
    }

    /// <summary>Renders a status string; callers apply redaction rules before invoking.</summary>
    public Task RenderStatusAsync(string message, CancellationToken ct)
    {
        AnsiConsole.MarkupLine(Markup.Escape(message));
        return Task.CompletedTask;
    }

    private static string RenderParam(ParamDeclaration parameter)
        => parameter.Kind switch
        {
            ParamKind.Argument => parameter.Required
                ? $"<{parameter.Name}>"
                : $"[{parameter.Name}]",
            ParamKind.Flag => parameter.LongName ?? parameter.Name,
            ParamKind.Option => $"{parameter.LongName ?? parameter.Name} <{parameter.Name}>",
            _ => parameter.Name,
        };

    private static string Escape(string text) => Markup.Escape(text);
}