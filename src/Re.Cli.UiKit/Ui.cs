using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli.UiKit;

/// <summary>Composable rendering primitives — the vocabulary a plugin's <c>IRenderable</c> is
/// built from, so every surface renders in one style. Theme-aware: defaults come from
/// <see cref="Theme"/>.</summary>
public static class Ui
{
    /// <summary>A titled panel around <paramref name="content"/>; the border color defaults to the
    /// theme's.</summary>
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

    /// <summary>Places <paramref name="columns"/> side by side on one line.</summary>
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

    /// <summary>A two-column key/value grid of <paramref name="pairs"/>; labels are dimmed to the
    /// theme's muted colour and escaped, values may contain markup, and null renders as a dimmed
    /// dash.</summary>
    public static IRenderable Pairs(params (string Label, string? Value)[] pairs)
    {
        var labelStyle = new Style(foreground: Theme.Current.MutedColor);
        var grid = new Grid().AddColumn().AddColumn();
        foreach (var (label, value) in pairs)
            grid.AddRow(
                new Markup($"{Markup.Escape(label)}:", labelStyle),
                new Markup(value ?? "[dim]\u2014[/]"));
        return grid;
    }

    /// <summary>Writes <paramref name="renderable"/> to the current console.</summary>
    public static void Write(IRenderable renderable) => AnsiConsole.Write(renderable);
}