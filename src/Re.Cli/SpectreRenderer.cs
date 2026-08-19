using System.Collections;
using Re.Abi;
using Re.Contracts.Commands;
using Spectre.Console;

namespace Re.Cli;

/// <summary>The terminal renderer. Every channel renders through Spectre.Console; a result goes
/// through a renderer registered for its type via <see cref="Register{TOut}"/>, falling back to
/// a reflective property table. A concrete collaborator of <see cref="CliApp"/> — no renderer
/// interface, no registry abstraction.</summary>
public sealed class SpectreRenderer
{
    private readonly Dictionary<Type, Func<object?, CancellationToken, Task>> _renderers = new();

    /// <summary>Registers a typed renderer for <typeparamref name="TOut"/>. A single concrete
    /// registration replaces the old typed-renderer registry: the delegate is invoked for exactly
    /// that output type, before the reflective fallback.</summary>
    public void Register<TOut>(Action<TOut, CancellationToken> renderer)
        => _renderers[typeof(TOut)] = (result, ct) =>
        {
            renderer((TOut)result!, ct);
            return Task.CompletedTask;
        };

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

    /// <summary>Renders a command's typed result: the registered renderer for its type, or the
    /// reflective property-table fallback when none is registered.</summary>
    public Task RenderResultAsync(object? result, Type resultType, CancellationToken ct)
        => _renderers.TryGetValue(resultType, out var renderer)
            ? renderer(result, ct)
            : TableFallbackRenderAsync(result, ct);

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

    /// <summary>The reflective fallback: renders a record as a property table (name → value;
    /// enums and id-structs as strings). The record itself, or the items of its single collection
    /// property, renders one row per item; two collection properties fall back to the whole record
    /// so a single row carries both columns.</summary>
    private static Task TableFallbackRenderAsync(object? output, CancellationToken ct)
    {
        if (output is null)
        {
            AnsiConsole.MarkupLine("[grey](none)[/]");
            return Task.CompletedTask;
        }

        TableFallbackRenderRows(ResolveItems(output));
        return Task.CompletedTask;
    }

    /// <summary>The record itself, or the items of its single collection property (matching the
    /// old fallback's shape: a list output renders one row per list item).</summary>
    private static IReadOnlyList<object> ResolveItems(object output)
    {
        var collectionValue = FindSingleCollection(output);
        if (collectionValue is IEnumerable enumerable && output is not string)
            return enumerable.Cast<object>().ToList();
        return new[] { output };
    }

    private static object? FindSingleCollection(object output)
    {
        var props = output.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        var enumerables = props.Select(p => p.GetValue(output)).Where(v => v is IEnumerable and not string).ToList();
        return enumerables.Count == 1 ? enumerables[0] : null;
    }

    private static void TableFallbackRenderRows(IReadOnlyList<object> items)
    {
        if (items.Count == 0)
        {
            AnsiConsole.MarkupLine("[grey](empty)[/]");
            return;
        }

        var columns = items
            .SelectMany(item => item.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            .Select(p => p.Name)
            .Distinct()
            .ToArray();

        if (columns.Length == 0)
        {
            AnsiConsole.MarkupLine(Escape(items[0].ToString() ?? string.Empty));
            return;
        }

        var table = new Table();
        foreach (var column in columns)
            table.AddColumn(new TableColumn(column));

        foreach (var item in items)
        {
            var props = item.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            var row = columns.Select(column =>
            {
                var prop = props.FirstOrDefault(p => p.Name == column);
                var value = prop?.GetValue(item);
                return value is null ? "(none)" : Escape(value.ToString() ?? string.Empty);
            });
            table.AddRow(row.ToArray());
        }

        AnsiConsole.Write(table);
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