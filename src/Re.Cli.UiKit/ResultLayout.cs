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
        var prose = new List<IRenderable>();
        var notes = new List<IRenderable>();
        var actions = new List<IRenderable>();
        foreach (var (label, value, tone) in fields)
        {
            if (label.Length == 0 && value is not null)
                prose.Add(PageChrome.Ink(value, tone));
            else if (label == "Next" && !string.IsNullOrWhiteSpace(value))
                actions.Add(PageChrome.Next(value, width));
            else if (label is "Warning" or "Caveat" or "Consent" or "Advice" && !string.IsNullOrEmpty(value))
            {
                var accent = label == "Advice" ? Tone.Info : Tone.Warning;
                var heading = PageChrome.Ink(label, accent, bold: true);
                var content = PageChrome.Ink(value, tone);
                var size = label.GetCellWidth();
                notes.Add(width - size >= 28
                    ? PageChrome.Columns(size, 2, width).AddRow(heading, content)
                    : new Rows(heading, content));
            }
            else
            {
                var ink = tone != Tone.Neutral ? tone : label switch
                {
                    "Error" or "Refusal" or "Error code" or "Finding" => Tone.Negative,
                    "Details" when value?.StartsWith("rl ", StringComparison.Ordinal) == true => Tone.Accent,
                    _ => Tone.Neutral,
                };
                pairs.Add((label, value is null ? Empty("—") : PageChrome.Ink(value, ink)));
            }
        }
        var body = new List<IRenderable>();
        if (pairs.Count > 0)
            body.Add(Pairs(width, pairs));
        body.AddRange(prose);
        if (notes.Count > 0 || actions.Count > 0)
        {
            if (pairs.Count > 0 && prose.Count == 0)
                body.Add(Text.Empty);
            body.AddRange(notes);
            body.AddRange(actions);
        }
        return body.Count == 0 ? Empty("No details.") : new Rows(body);
    }

    internal static IRenderable Pairs(int width, IReadOnlyList<(string Label, IRenderable Value)> pairs)
    {
        if (pairs.Count == 0)
            return Empty("No details.");
        // Long identifiers use a line of their own without pushing every other value down.
        var tab = pairs.Select(pair => pair.Label.GetCellWidth() + 1)
            .Where(size => size + 2 <= width / 2).DefaultIfEmpty().Max();
        var rows = new List<IRenderable>();
        foreach (var (label, value) in pairs)
        {
            if (label.GetCellWidth() + 1 <= tab)
                rows.Add(PageChrome.Columns(tab, 2, width).AddRow(PageChrome.Ink(label + ":", Tone.Muted), value));
            else
                rows.Add(new Rows(PageChrome.Ink(label, Tone.Muted, bold: true),
                    PageChrome.Inset(value, PageChrome.Gutter(width))));
        }
        return new Rows(rows);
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
        IAnsiConsole console, int width, IReadOnlyList<string> labels, IReadOnlyList<IRenderable[]> rows)
    {
        if (rows.Count == 0 || labels.Count == 0)
            return Empty("No entries.");

        // Headers fitting on one line is not enough: a wrapped invocation or diagnostic is
        // harder to read in a column than in a labelled record. Measure the actual cells.
        var renderOptions = RenderOptions.Create(console, null);
        var widths = labels.Select(label => label.GetCellWidth()).ToArray();
        foreach (var row in rows)
        {
            for (var i = 0; i < widths.Length; i++)
                widths[i] = Math.Max(widths[i], row[i].Measure(renderOptions, width).Max);
        }
        var overflow = widths.Sum() + 2 * (labels.Count - 1) - width;
        // A description can flow under itself. Keep identifiers, paths and shell lines
        // intact, even when another column in the same row contains prose.
        if (overflow > 0 && labels[^1] is "Description" or "Summary" or "Reason" or "Detail" or "Message"
            && widths[^1] - overflow >= 26 && rows.All(row => row[^1] is WrappedText text
                && text.CanFlow && text.Measure(renderOptions, width).Min <= widths[^1] - overflow))
        {
            widths[^1] -= overflow;
            overflow = 0;
        }
        if (overflow > 0)
        {
            var withIcon = labels.Count >= 2 && string.IsNullOrWhiteSpace(labels[0]);
            var tab = labels.Select(label => label.GetCellWidth()).Where(size => size <= width / 3)
                .DefaultIfEmpty().Max();
            return Blocks(rows.Select(row =>
            {
                var fields = new List<IRenderable>();
                for (var i = withIcon ? 1 : 0; i < labels.Count; i++)
                {
                    var value = withIcon && i == 1 ? Ui.Row(row[0], row[1]) : row[i];
                    var label = PageChrome.Ink(labels[i], Tone.Muted, bold: i == (withIcon ? 1 : 0));
                    var labelWidth = labels[i].GetCellWidth();
                    // Decide per field: short data remains on one line; an overlong value gets
                    // the whole width rather than wrapping under a permanent label column.
                    var room = width - value.Measure(renderOptions, width).Max - 2;
                    fields.Add(labelWidth <= room && labelWidth > 0
                        ? PageChrome.Columns(Math.Max(labelWidth, Math.Min(tab, room)), 2, width).AddRow(label, value)
                        : new Rows(label, value));
                }
                return (IRenderable)new Rows(fields);
            }));
        }

        var table = new Grid();
        for (var i = 0; i < labels.Count; i++)
            table.AddColumn(new GridColumn { Width = widths[i], Padding = new Padding(0, 0, i + 1 == labels.Count ? 0 : 2, 0) });
        table.AddRow(labels.Select(label => PageChrome.Ink(label, Tone.Info, bold: true)).ToArray());
        if (PageChrome.HasInk(console) && console.Profile.Capabilities.Unicode)
            table.AddRow(widths.Select(size => PageChrome.Ink(new string('─', size), Tone.Muted)).ToArray());
        foreach (var row in rows)
            table.AddRow(row);
        return table;
    }
}
