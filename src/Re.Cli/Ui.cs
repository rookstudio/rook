using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli;

/// <summary>Composable rendering primitives on Spectre.Console: framed panels, side-by-side rows,
/// vertical stacks and key-value grids, plus a skin-head renderer. Authoring rich output with
/// these is a CLI-side concern — built-in and composition-root renderers build an
/// <c>IRenderable</c> and hand it to a <see cref="CliApp.RegisterRenderer{TOut}"/> delegate, so
/// domain output (a skin beside an account table, an instance card, a mod list) needs no
/// renderer seam or plugin-facing interface.</summary>
public static class Ui
{
    /// <summary>A titled panel around <paramref name="content"/>.</summary>
    /// <param name="content">The inner renderable.</param>
    /// <param name="title">Optional panel header; may contain markup.</param>
    /// <param name="borderColor">Optional border color.</param>
    /// <param name="expand">Whether the panel should expand to the full width.</param>
    public static IRenderable Frame(
        IRenderable content, string? title = null, Color? borderColor = null, bool expand = false)
    {
        var panel = new Panel(content);
        if (title is not null)
            panel.Header(title);
        if (borderColor is { } color)
            panel.BorderColor(color);
        if (expand)
            panel.Expand();
        return panel;
    }

    /// <summary>Places <paramref name="columns"/> side by side on one line (a borderless table
    /// with a single row — the side-by-side composition used for skin-next-to-table cards).</summary>
    public static IRenderable Row(params IRenderable[] columns)
    {
        var table = new Table().Border(TableBorder.None);
        for (var i = 0; i < columns.Length; i++)
        {
            var column = new TableColumn(string.Empty);
            if (i < columns.Length - 1)
                column.PadRight(1);
            table.AddColumn(column);
        }

        table.AddRow(columns);
        return table;
    }

    /// <summary>Stacks <paramref name="rows"/> vertically.</summary>
    public static IRenderable Stack(params IRenderable[] rows) => new Rows(rows);

    /// <summary>A two-column key/value grid of <paramref name="pairs"/>. Labels are escaped;
    /// values may contain markup so callers can color them (e.g. <c>[cyan]Ely.by[/]</c>); null
    /// values render as an em dash.</summary>
    public static IRenderable Pairs(params (string Label, string? Value)[] pairs)
    {
        var grid = new Grid().AddColumn().AddColumn();
        foreach (var (label, value) in pairs)
            grid.AddRow(
                $"{Markup.Escape(label)}:",
                value is null ? "[dim]\u2014[/]" : value);
        return grid;
    }

    /// <summary>Writes <paramref name="renderable"/> to the current console.</summary>
    public static void Write(IRenderable renderable) => AnsiConsole.Write(renderable);
}