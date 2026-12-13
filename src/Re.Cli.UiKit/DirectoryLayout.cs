using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli.UiKit;

/// <summary>A directory is a set of things one can type, not a table of properties. Keep the
/// terms intact when they fit the page, even if they do not fit the common tab stop.</summary>
internal static class DirectoryLayout
{
    internal readonly record struct Entry(string Term, string? Description = null, string? Note = null);

    internal static int Tab(int width, IEnumerable<Entry> entries)
    {
        // If most terms need a full line, use one consistent stacked layout for the menu.
        var lengths = entries.Select(entry => entry.Term.GetCellWidth()).ToArray();
        var fits = lengths.Where(cells => cells <= Math.Min(36, width - 24)).ToArray();
        return fits.Length * 2 < lengths.Length ? 0 : fits.DefaultIfEmpty().Max();
    }

    internal static IRenderable Rows(int width, IReadOnlyList<Entry> entries, int? commonTab = null, string? parent = null)
    {
        var tab = commonTab ?? Tab(width, entries);
        var rows = new List<IRenderable>();
        foreach (var entry in entries)
        {
            var term = Term(entry.Term, parent);
            if (string.IsNullOrEmpty(entry.Description) && string.IsNullOrEmpty(entry.Note))
            {
                rows.Add(term);
                continue;
            }
            var copy = new Paragraph();
            if (!string.IsNullOrEmpty(entry.Description))
                copy.Append(entry.Description);
            if (!string.IsNullOrEmpty(entry.Note))
                copy.Append((string.IsNullOrEmpty(entry.Description) ? "" : "  ") + $"({entry.Note})",
                    new Style(Theme.Current.MutedColor));
            if (entry.Term.GetCellWidth() <= tab)
                rows.Add(PageChrome.Columns(tab, 2, width).AddRow(term, copy));
            else
            {
                rows.Add(term);
                rows.Add(PageChrome.Inset(copy, PageChrome.Gutter(width)));
            }
        }
        return new Rows(rows);
    }

    // A menu repeats the same path on every line to make it copyable. Pull the changing
    // verb forward visually; operands and switches are not part of the command's name.
    internal static IRenderable Term(string value, string? parent)
    {
        if (parent is null || !value.StartsWith(parent + " ", StringComparison.Ordinal))
            return PageChrome.Ink(value, Tone.Accent, bold: true);
        var verb = parent.Length + 1;
        var tail = value.IndexOf(' ', verb);
        var text = new Paragraph().Append(value[..verb], new Style(Theme.Current.MutedColor))
            .Append(tail < 0 ? value[verb..] : value[verb..tail], new Style(Theme.Current.AccentColor, decoration: Decoration.Bold));
        return tail < 0 ? text : text.Append(value[tail..], new Style(Theme.Current.InfoColor));
    }
}
