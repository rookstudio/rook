using System.Collections;
using System.Reflection;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli.UiKit;

/// <summary>Displays results that describe plain fields or expose ordinary record properties.</summary>
public static class Fallback
{
    /// <summary>Renders scalars directly, records as details and collections as listings.</summary>
    public static Task RenderAsync(object? output, CancellationToken ct) => RenderAsync(AnsiConsole.Console, output, ct);

    internal static Task RenderAsync(IAnsiConsole console, object? output, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (output is null || IsScalar(output))
        {
            ResultLayout.Write(console, new Rows(Value(output)));
            return Task.CompletedTask;
        }

        if (output is IEnumerable items)
            ResultLayout.Write(console, RenderItems(console, console.Profile.Width, items.Cast<object?>().ToArray()));
        else
        {
            var fields = Properties(output).Select(p => (p.Name, Value: p.GetValue(output))).ToArray();
            var collections = fields.Where(f => f.Value is IEnumerable and not string).ToArray();
            if (collections.Length == 0)
                RenderFields(console, fields.Select(f => (f.Name, Display(f.Value))).ToArray());
            else if (fields.Length == 1)
                ResultLayout.Write(console, RenderItems(console, console.Profile.Width, ((IEnumerable)collections[0].Value!).Cast<object?>().ToArray()));
            else
            {
                // A collection does not replace its siblings: flags such as Truncated and
                // continuation cursors matter precisely when there are rows to show.
                var width = console.Profile.Width;
                var blocks = new List<IRenderable>();
                var facts = fields.Except(collections).Select(f => (f.Name, Display(f.Value), Tone.Neutral)).ToArray();
                if (facts.Length > 0)
                    blocks.Add(ResultLayout.Facts(width, facts));
                foreach (var (name, value) in collections)
                    blocks.Add(ResultLayout.Section(console, name, RenderItems(console, width - PageChrome.Gutter(width),
                        ((IEnumerable)value!).Cast<object?>().ToArray())));
                ResultLayout.Write(console, ResultLayout.Blocks(blocks));
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>Renders labelled facts with the next action beneath the detail. Failed results
    /// retain every diagnostic and an explicit failure heading, including in plain text.</summary>
    public static void RenderFields(
        IReadOnlyList<(string Label, string? Value)> fields, bool succeeded = true)
        => RenderFields(AnsiConsole.Console, fields, succeeded);

    internal static void RenderFields(IAnsiConsole console,
        IReadOnlyList<(string Label, string? Value)> fields, bool succeeded = true, string? title = null)
    {
        var width = console.Profile.Width;
        var heading = succeeded ? title : "Error";
        var inset = string.IsNullOrEmpty(heading) ? 0 : PageChrome.Gutter(width);
        var body = ResultLayout.Facts(width - inset, fields.Select(field =>
            (!succeeded && field.Label == "Error" ? "" : field.Label, field.Value, Tone.Neutral)));
        if (!string.IsNullOrEmpty(heading))
            body = new Rows(PageChrome.Heading(console, heading, succeeded ? Tone.Neutral : Tone.Negative),
                PageChrome.Inset(body, inset));
        ResultLayout.Write(console, new Rows(body));
    }

    private static IRenderable RenderItems(IAnsiConsole console, int width, object?[] items)
    {
        if (items.Length == 0)
            return new Rows(ResultLayout.Empty("No entries."));
        if (items.All(item => item is null || IsScalar(item)))
            return new Rows(items.Select(Value));

        var rows = items.Select(item => item is null || IsScalar(item)
            ? new Dictionary<string, object?> { ["Value"] = item }
            : Properties(item).ToDictionary(p => p.Name, p => p.GetValue(item))).ToArray();
        var columns = rows.SelectMany(row => row.Keys).Distinct().ToArray();
        if (columns.Length == 0)
            return new Rows(items.Select(Value));
        return ResultLayout.Listing(console, width, columns,
            rows.Select(row => columns.Select(c => Value(row.GetValueOrDefault(c))).ToArray()).ToArray());
    }

    private static PropertyInfo[] Properties(object item) => item.GetType()
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.GetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0).ToArray();

    private static bool IsScalar(object value) => value is string or decimal or Guid or DateTime
        or DateTimeOffset or TimeSpan or Enum || value.GetType().IsPrimitive;

    private static IRenderable Value(object? value) =>
        Display(value) is { } text ? PageChrome.Ink(text) : ResultLayout.Empty("—");

    private static string? Display(object? value)
    {
        if (value is null)
            return null;
        var text = value.ToString() ?? string.Empty;
        if (!text.StartsWith($"{value.GetType().Name} {{ ", StringComparison.Ordinal))
            return text;

        return Properties(value) is [var single] && single.GetValue(value) is { } inner
            ? inner.ToString() : text;
    }
}
