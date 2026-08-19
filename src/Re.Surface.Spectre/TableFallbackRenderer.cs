using System.Collections;
using Re.Surface;
using Spectre.Console;

namespace Re.Surface.Spectre;

/// <summary>The reflective fallback renderer: renders a command output as a Spectre table of its
/// record properties (name → value; enums and id-structs as strings). A single-wrapped collection
/// property (e.g. a command's list output) renders one row per item. Registered by the renderer
/// when no domain <see cref="IRenderer{T}"/> exists for the result type.</summary>
internal sealed class TableFallbackRenderer : IRenderer<object?>
{
    public Task RenderAsync(object? output, CancellationToken ct)
    {
        if (output is null)
        {
            AnsiConsole.MarkupLine("[grey](none)[/]");
            return Task.CompletedTask;
        }

        var items = ResolveItems(output);
        if (items.Count == 0)
        {
            AnsiConsole.MarkupLine("[grey](empty)[/]");
            return Task.CompletedTask;
        }

        var columns = items
            .SelectMany(item => item.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            .Select(p => p.Name)
            .Distinct()
            .ToArray();

        if (columns.Length == 0)
        {
            AnsiConsole.MarkupLine(Escape(items[0].ToString() ?? string.Empty));
            return Task.CompletedTask;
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
                return value is null ? "(none)" : Escape(Stringify(value));
            });
            table.AddRow(row.ToArray());
        }

        AnsiConsole.Write(table);
        return Task.CompletedTask;
    }

    /// <summary>The record itself, or the items of its single collection property.</summary>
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
        var enumerable = props.Select(p => p.GetValue(output)).FirstOrDefault(v => v is IEnumerable and not string);
        return enumerable;
    }

    private static string Stringify(object value)
        => value.ToString() ?? string.Empty;

    private static string Escape(string text) => Markup.Escape(text);
}