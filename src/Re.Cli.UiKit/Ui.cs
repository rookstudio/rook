using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli.UiKit;

/// <summary>Composable rendering primitives: framed panels, side-by-side rows, vertical stacks
/// and key-value grids. These are the shared visual vocabulary a plugin's <c>IRenderable</c> is
/// built from and handed to its registered <see cref="RendererRegistry"/> renderer — so every
/// surface (CLI, GUI, TUI, web) and every plugin renders domain output in one unified style.
/// Theme-aware: default border and emphasis colors come from <see cref="Theme"/>.</summary>
public static class Ui
{
    /// <summary>A titled panel around <paramref name="content"/>.</summary>
    /// <param name="content">The inner renderable.</param>
    /// <param name="title">Optional panel header; may contain markup.</param>
    /// <param name="borderColor">Optional border color; defaults to the theme's border color.</param>
    /// <param name="expand">Whether the panel should expand to the full width.</param>
    public static IRenderable Frame(
        IRenderable content, string? title = null, Color? borderColor = null, bool expand = false)
    {
        var panel = new Panel(content);
        if (title is not null)
            panel.Header(title);
        if (borderColor is { } color)
            panel.BorderColor(color);
        else if (Theme.Current.BorderColor is { } themed)
            panel.BorderColor(themed);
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
    /// values render as a themed dimmed dash.</summary>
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