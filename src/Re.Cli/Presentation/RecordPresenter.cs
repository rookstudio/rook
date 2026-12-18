using System.Text.Json.Nodes;
using Re.Cli.UiKit;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli;

/// <summary>The default presenter for a typed command result record that has no explicit presenter.
/// The record itself is the machine payload; the terminal view is built from its serialized shape
/// (scalars as labelled facts, arrays as sections), with no reflection walk over the CLR object and
/// no legacy presentation interface.</summary>
internal sealed class RecordPresenter : ICliPresenter
{
    public Type ResultType => typeof(object);

    public ICliResult ToResult(object result) => CliResult.Success(result);

    public void Render(
        IAnsiConsole console, object result, ICliResult presented, CliRenderContext context)
    {
        var node = CliJson.ToNode(result);
        var content = RenderNode(console, node);
        ResultLayout.Write(console, content);
    }

    private static IRenderable RenderNode(IAnsiConsole console, JsonNode? node)
    {
        if (node is JsonArray array)
            return RenderItems(console, console.Profile.Width, array);
        if (node is not JsonObject obj)
            return new Rows(Cell(node));

        var properties = obj.ToArray();
        if (properties.Length == 0)
            return ResultLayout.Empty("No details.");

        var collections = properties.Where(item => item.Value is JsonArray).ToArray();
        if (collections.Length == 0)
        {
            return ResultLayout.Facts(
                console.Profile.Width,
                properties.Select(item => (Label(item.Key), TextOf(item.Value), Tone.Neutral)));
        }

        if (properties.Length == 1)
            return RenderItems(console, console.Profile.Width, (JsonArray)collections[0].Value!);

        var width = console.Profile.Width;
        var blocks = new List<IRenderable>();
        var facts = properties
            .Where(item => item.Value is not JsonArray)
            .Select(item => (Label(item.Key), TextOf(item.Value), Tone.Neutral))
            .ToArray();
        if (facts.Length > 0)
            blocks.Add(ResultLayout.Facts(width, facts));
        foreach (var (name, value) in collections)
        {
            var inner = width - PageChrome.Gutter(width);
            blocks.Add(ResultLayout.Section(console, Label(name),
                RenderItems(console, inner, (JsonArray)value!)));
        }

        return ResultLayout.Blocks(blocks);
    }

    private static IRenderable RenderItems(IAnsiConsole console, int width, JsonArray items)
    {
        if (items.Count == 0)
            return new Rows(ResultLayout.Empty("No entries."));
        if (items.All(item => item is null or JsonValue))
        {
            return new Rows(items.Select(Cell));
        }

        var rows = items.Select(item => item as JsonObject ?? new JsonObject { ["value"] = item }).ToArray();
        var columns = rows.SelectMany(row => row.Select(pair => pair.Key)).Distinct(StringComparer.Ordinal).ToArray();
        if (columns.Length == 0)
            return new Rows(items.Select(Cell));
        return ResultLayout.Listing(
            console,
            width,
            columns.Select(Label).ToArray(),
            rows.Select(row => columns.Select(column =>
                Cell(row.TryGetPropertyValue(column, out var value) ? value : null)).ToArray()).ToArray());
    }

    private static IRenderable Cell(JsonNode? value)
    {
        var text = TextOf(value);
        return text is null ? ResultLayout.Empty("—") : PageChrome.Ink(text);
    }

    private static string? TextOf(JsonNode? value)
    {
        if (value is null)
            return null;
        if (value is JsonValue scalar)
        {
            if (scalar.TryGetValue<string>(out var text))
                return text;
            if (scalar.TryGetValue<bool>(out var flag))
                return flag ? "True" : "False";
            return scalar.ToJsonString();
        }

        return value.ToJsonString();
    }

    private static string Label(string name) =>
        name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..];
}
