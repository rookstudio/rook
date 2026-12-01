using System.Text;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli.UiKit;

/// <summary>Page elements shared by declared views and the reflection fallback.</summary>
internal static class ResultLayout
{
    // Spectre's legacy backend resets the system console colors on every style change,
    // even under NoColors. Write the measured text segments directly for plain output.
    internal static void Write(IAnsiConsole console, IRenderable content)
    {
        if (console.Profile.Capabilities.ColorSystem != ColorSystem.NoColors)
        {
            console.Write(content);
            return;
        }
        var writer = console.Profile.Out.Writer;
        var line = new StringBuilder();
        void EndLine()
        {
            // Grid padding aligns cells on screen; it is not content in a pipe or a log.
            writer.WriteLine(line.ToString().TrimEnd(' ', '\r'));
            line.Clear();
        }
        foreach (var segment in content.GetSegments(console))
        {
            if (segment.IsLineBreak)
                EndLine();
            else if (!segment.IsControlCode)
            {
                // Adjacent runs of one style may have been merged across line breaks.
                var text = segment.Text.AsSpan();
                int index;
                while ((index = text.IndexOf('\n')) >= 0)
                {
                    line.Append(text[..index]);
                    EndLine();
                    text = text[(index + 1)..];
                }
                line.Append(text);
            }
        }
        if (line.Length != 0)
            writer.Write(line.ToString().TrimEnd(' '));
    }

    internal static IRenderable Section(IAnsiConsole console, string? title, IRenderable body) =>
        string.IsNullOrEmpty(title) ? body : new Rows(PageChrome.Heading(console, title),
            PageChrome.Inset(body, PageChrome.Gutter(console.Profile.Width)));

    internal static IRenderable Facts(int width, IEnumerable<(string Label, string? Value, Tone Tone)> fields)
    {
        var pairs = new List<(string Label, IRenderable Value)>();
        var actions = new List<IRenderable>();
        foreach (var (label, value, tone) in fields)
        {
            if (label == "Next" && !string.IsNullOrWhiteSpace(value))
                actions.Add(PageChrome.Next(value, width));
            else if (label == "Advice")
                // Advice is prose, never a command: it stays plain text beside the copyable Next.
                pairs.Add((label, value is null ? Empty("—") : PageChrome.Ink(value, Tone.Muted)));
            else
                pairs.Add((label, value is null ? Empty("—") : PageChrome.Ink(value, tone)));
        }
        if (pairs.Count > 0)
            actions.Insert(0, Pairs(width, pairs));
        return actions.Count == 0 ? Empty("No details.") : Blocks(actions);
    }

    internal static IRenderable Pairs(int width, IReadOnlyList<(string Label, IRenderable Value)> pairs)
    {
        if (pairs.Count == 0)
            return Empty("No details.");
        var labels = pairs.Max(pair => pair.Label.GetCellWidth()) + 1;
        if (labels + 2 > width / 2)
            return Blocks(pairs.Select(pair => new Rows(PageChrome.Ink(pair.Label, Tone.Muted),
                PageChrome.Inset(pair.Value, PageChrome.Gutter(width)))));

        var grid = PageChrome.Columns(labels, 2);
        foreach (var (label, value) in pairs)
            grid.AddRow(PageChrome.Ink(label + ":", Tone.Muted), value);
        return grid;
    }

    internal static IRenderable Empty(string message) =>
        new WrappedText(message, new Style(Theme.Current.ColorOf(Tone.Muted)));

    internal static IRenderable Blocks(IEnumerable<IRenderable> blocks)
    {
        var rows = new List<IRenderable>();
        foreach (var block in blocks)
        {
            if (rows.Count > 0)
                rows.Add(Text.Empty);
            rows.Add(block);
        }
        return new Rows(rows);
    }

    internal static IRenderable Listing(
        int width, IReadOnlyList<string> labels, IReadOnlyList<IRenderable[]> rows)
    {
        if (rows.Count == 0 || labels.Count == 0)
            return Empty("No entries.");

        // Leave room for real values. A checkmark column needs far less than a named column.
        var minimumWidth = labels.Sum(label => string.IsNullOrWhiteSpace(label)
            ? 3 : Math.Max(14, label.GetCellWidth() + 2));
        if (width < minimumWidth)
        {
            return Blocks(rows.Select(row =>
            {
                var stacked = labels.Any(label => label.GetCellWidth() + 2 > width / 2) || width < 24;
                var grid = stacked ? new Grid().AddColumn() : new Grid().AddColumn().AddColumn();
                // Status tables can start with an unlabelled glyph. Keep it next to the
                // record identity when the wide row becomes a vertical block.
                var withIcon = labels.Count >= 2 && string.IsNullOrWhiteSpace(labels[0]);
                for (var i = withIcon ? 1 : 0; i < labels.Count; i++)
                {
                    var value = withIcon && i == 1 ? Ui.Row(row[0], row[1]) : row[i];
                    var label = PageChrome.Ink(labels[i], Tone.Muted);
                    if (stacked)
                    {
                        grid.AddRow(label);
                        grid.AddRow(PageChrome.Inset(value, PageChrome.Gutter(width)));
                    }
                    else
                        grid.AddRow(label, value);
                }
                return (IRenderable)grid;
            }));
        }

        var table = new Grid();
        for (var i = 0; i < labels.Count; i++)
            table.AddColumn(new GridColumn { Padding = new Padding(0, 0, i + 1 == labels.Count ? 0 : 2, 0) });
        table.AddRow(labels.Select(label => PageChrome.Ink(label, Tone.Muted, bold: true)).ToArray<IRenderable>());
        foreach (var row in rows)
            table.AddRow(row);
        return table;
    }
}
