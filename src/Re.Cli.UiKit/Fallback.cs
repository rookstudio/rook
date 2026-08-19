using System.Collections;
using Spectre.Console;

namespace Re.Cli.UiKit;

/// <summary>The default result renderer when no plugin renderer is registered: a reflective
/// property table (name → value; enums and id-structs as strings). The record itself, or the
/// items of its single collection property, renders one row per item; two collection properties
/// fall back to the whole record so a single row carries both columns.</summary>
public static class Fallback
{
    /// <summary>Renders a command output as a property table, or directly when it is a scalar or
    /// an empty collection.</summary>
    public static Task RenderAsync(object? output, CancellationToken ct)
    {
        if (output is null)
        {
            AnsiConsole.MarkupLine("[grey](none)[/]");
            return Task.CompletedTask;
        }

        RenderRows(ResolveItems(output));
        return Task.CompletedTask;
    }

    /// <summary>The record itself, or the items of its single collection property (a list output
    /// renders one row per list item).</summary>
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

    private static void RenderRows(IReadOnlyList<object> items)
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
            AnsiConsole.MarkupLine(Markup.Escape(items[0].ToString() ?? string.Empty));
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
                return value is null ? "(none)" : Markup.Escape(value.ToString() ?? string.Empty);
            });
            table.AddRow(row.ToArray());
        }

        AnsiConsole.Write(table);
    }
}