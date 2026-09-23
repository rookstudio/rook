using System.Collections;
using System.Reflection;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli.UiKit;

/// <summary>The default renderer when no plugin renderer is registered: a reflective property
/// table; the record itself, or the items of its single collection property, renders one row per
/// item.</summary>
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

    /// <summary>Renders labelled values a result described for itself; takes plain tuples so the
    /// UiKit does not know the vocabulary version. A null value shows as a dash. When
    /// <paramref name="succeeded"/> is false the fields are drawn as a red danger panel so the
    /// diagnostic reads as a failure at a glance.</summary>
    public static void RenderFields(
        IReadOnlyList<(string Label, string? Value)> fields, bool succeeded = true)
    {
        if (fields.Count == 0)
        {
            AnsiConsole.MarkupLine("[grey](none)[/]");
            return;
        }

        // A described value is text, not markup. Brackets turn up in versions, in paths and above
        // all in error messages, and feeding them to a markup parser lets a plugin colour someone
        // else's terminal - or, more usually, kills the very command that was reporting a failure.
        // RenderRows escapes at this same boundary, and for the same reason.
        var escaped = fields
            .Select(f => (f.Label, Value: f.Value is null ? null : Markup.Escape(f.Value)))
            .ToArray();

        if (!succeeded)
        {
            RenderError(escaped);
            return;
        }

        Ui.Write(Ui.Pairs(escaped));
    }

    /// <summary>Draws a failed result as a red-bordered "Error" panel. Every field survives into
    /// the body so no diagnostic detail — least of all a machine-readable code — is dropped: a lone
    /// generically-labelled message shows as bare text under the header, while any further fields
    /// (a code, a hint) keep their labels as a pairs grid. Values are pre-escaped by the caller.</summary>
    private static void RenderError(IReadOnlyList<(string Label, string? Value)> escaped)
    {
        IRenderable body = escaped is [var only] && IsGenericErrorLabel(only.Label)
            ? new Markup(only.Value ?? "[dim]—[/]")
            : Ui.Pairs(escaped.ToArray());

        var panel = new Panel(body);
        panel.Header(Theme.Current.Wrap(Tone.Negative, "Error"));
        panel.Border = BoxBorder.Rounded;
        panel.BorderColor(Theme.Current.DangerColor);
        Ui.Write(panel);
    }

    /// <summary>Whether a field label is the generic "Error" wrapper, so its value can stand alone
    /// under the panel header without repeating the word.</summary>
    private static bool IsGenericErrorLabel(string label) =>
        label.Equals("Error", StringComparison.OrdinalIgnoreCase);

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

    /// <summary>A cell's text: a record struct over one string unwraps to that string — only that
    /// exact synthesized-<c>ToString</c> shape, so a custom <c>ToString</c> or a multi-member record
    /// is left whole.</summary>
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