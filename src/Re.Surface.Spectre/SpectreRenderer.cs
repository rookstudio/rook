using Re.Abi;
using Re.Contracts.Commands;
using Re.Surface;
using Spectre.Console;

namespace Re.Surface.Spectre;

/// <summary>The terminal surface strategy. Every channel renders through Spectre.Console; the
/// typed-result renders are picked from an <see cref="IRendererRegistry"/>, falling back to a
/// reflective property table. This is a detail behind <see cref="ISurfaceRenderer"/> — replaceable
/// with any other terminal renderer without touching Re.Surface.</summary>
public sealed class SpectreRenderer : ISurfaceRenderer
{
    private readonly IRendererRegistry _registry;
    private readonly TableFallbackRenderer _fallback = new();

    /// <summary>Creates the renderer over the terminal, consulting <paramref name="registry"/> for
    /// typed result renderers.</summary>
    public SpectreRenderer(IRendererRegistry registry) => _registry = registry;

    /// <inheritdoc />
    public Task RenderHelpAsync(IReadOnlyList<CommandDeclaration> commands, CancellationToken ct)
    {
        var table = new Table();
        table.AddColumn(new TableColumn("Command"));
        table.AddColumn(new TableColumn("Summary"));
        table.AddColumn(new TableColumn("Parameters"));

        foreach (var command in commands.OrderBy(c => c.Id.Value))
        {
            var parameters = command.Params.Count == 0
                ? "[grey]—[/]"
                : string.Join(", ", command.Params.Select(p => RenderParam(p)));
            table.AddRow(
                Markup.Escape(command.Id.Value),
                Markup.Escape(command.Summary ?? string.Empty),
                parameters);
        }

        AnsiConsole.Write(table);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RenderResultAsync(object? result, Type resultType, CancellationToken ct)
        => (_registry.TryGet(resultType) ?? _fallback).RenderAsync(result, ct);

    /// <inheritdoc />
    public Task RenderErrorAsync(Exception error, CancellationToken ct)
    {
        AnsiConsole.MarkupLine($"[red]{Escape(error.Message)}[/]");
        if (error.InnerException is { } inner)
            AnsiConsole.MarkupLine($"[red]cause: {Escape(inner.Message)}[/]");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RenderCompletionsAsync(IReadOnlyList<string> completions, CancellationToken ct)
    {
        foreach (var completion in completions)
            AnsiConsole.WriteLine(completion);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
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