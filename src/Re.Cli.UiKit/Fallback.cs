using System.Collections;
using System.Reflection;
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

    /// <summary>Renders labelled values a result described for itself. Takes plain tuples rather than
    /// a vocabulary type on purpose: the UiKit draws, and it should not need to know which vocabulary
    /// version described the fields.</summary>
    /// <param name="fields">Label and value pairs, in display order. A null value shows as a dash.</param>
    public static void RenderFields(IReadOnlyList<(string Label, string? Value)> fields)
    {
        if (fields.Count == 0)
        {
            AnsiConsole.MarkupLine("[grey](none)[/]");
            return;
        }

        Ui.Write(Ui.Pairs(fields.Select(f => (f.Label, f.Value)).ToArray()));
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
            AnsiConsole.MarkupLine(Markup.Escape(Display(items[0])));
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
                return value is null ? "(none)" : Markup.Escape(Display(value));
            });
            table.AddRow(row.ToArray());
        }

        AnsiConsole.Write(table);
    }

    /// <summary>A cell's text: a single-value wrapper renders as the value it wraps.</summary>
    /// <remarks>The ids in this project are record structs over one string, and a record's
    /// synthesized <c>ToString</c> spells out the type and the property name as well —
    /// <c>PluginId { Value = re.cli }</c> is a debugger's answer, not a table cell's. Only that
    /// exact shape is unwrapped, so a type that wrote its own <c>ToString</c> is left to say what it
    /// meant to say, and a record with more than one member is left whole rather than have one of
    /// its members chosen for it.</remarks>
    private static string Display(object value)
    {
        var text = value.ToString() ?? string.Empty;
        var type = value.GetType();
        if (!text.StartsWith($"{type.Name} {{ ", StringComparison.Ordinal))
            return text;

        return type.GetProperties(BindingFlags.Public | BindingFlags.Instance) is [var single]
            && single.GetValue(value) is { } inner
                ? inner.ToString() ?? string.Empty
                : text;
    }
}