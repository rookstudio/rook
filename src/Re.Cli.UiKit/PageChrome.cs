using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli.UiKit;

/// <summary>The terminal's own background and typeface are the page. Small marks identify
/// sections; indentation, not colour, associates a heading, its facts and the next command.</summary>
internal static class PageChrome
{
    internal static IAnsiConsole ConsoleFor(TextWriter writer, int width, bool color)
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(writer),
            Ansi = color ? AnsiSupport.Yes : AnsiSupport.No,
            ColorSystem = color ? ColorSystemSupport.Detect : ColorSystemSupport.NoColors,
        });
        console.Profile.Width = Math.Clamp(width, 1, 112);
        return console;
    }

    internal static bool HasInk(IAnsiConsole console) =>
        console.Profile.Capabilities.ColorSystem != ColorSystem.NoColors;

    internal static IRenderable Ink(string text, Tone tone = Tone.Neutral, bool bold = false) =>
        new WrappedText(text, new Style(Theme.Current.ColorOf(tone), decoration: bold ? Decoration.Bold : Decoration.None));

    internal static IRenderable Heading(IAnsiConsole console, string title, Tone tone = Tone.Neutral)
    {
        var line = new Paragraph();
        if (HasInk(console) && console.Profile.Capabilities.Unicode && console.Profile.Width >= 32)
            line.Append(tone == Tone.Negative ? "× " : "╸ ",
                new Style(tone == Tone.Neutral ? Theme.Current.AccentColor : Theme.Current.ColorOf(tone)));
        return line.Append(title, new Style(Theme.Current.ColorOf(tone), decoration: Decoration.Bold));
    }

    // One compact route stamp identifies a screen in scrollback. Its path stays real shell
    // syntax, not a breadcrumb with decorative separators that break copy/paste.
    internal static IRenderable Route(IAnsiConsole console, string path, string? role = null, bool failed = false)
    {
        var width = console.Profile.Width;
        var decorated = HasInk(console) && console.Profile.Capabilities.Unicode && width >= 28;
        var mark = decorated ? "♜  " : "";
        var line = new Paragraph().Append(mark, new Style(Theme.Current.EmphasisColor));
        var split = path.LastIndexOf(' ');
        if (split >= 0)
            line.Append(path[..(split + 1)], new Style(Theme.Current.InfoColor));
        line.Append(path[(split + 1)..], new Style(decoration: Decoration.Bold));
        var tag = failed ? "Failed" : role;
        var gap = width - mark.GetCellWidth() - path.GetCellWidth() - (tag?.GetCellWidth() + 2 ?? 0) - 2;
        if (decorated && gap >= 8)
            line.Append("  " + new string('─', gap), new Style(Theme.Current.BorderColor));
        if (tag is null)
            return line;
        var tone = failed ? Tone.Negative : Tone.Muted;
        if (gap < 0)
            return new Rows(line, Ink(tag, tone, bold: failed));
        return line.Append("  " + tag, new Style(Theme.Current.ColorOf(tone), decoration: failed ? Decoration.Bold : Decoration.None));
    }

    internal static IRenderable Inset(IRenderable body, int cells) =>
        cells == 0 ? body : new Padder(body, new Padding(cells, 0, 0, 0)) { Expand = false };

    internal static int Gutter(int width) => width >= 28 ? 2 : 0;

    /// <summary>The one command that moves the setup forward. A <c>Next</c> field is a command a
    /// reader can paste, so prose belongs in <c>Advice</c> instead; a value that is not an
    /// <c>rl</c> invocation is drawn as plain text rather than promoted to an accent command.</summary>
    internal static IRenderable Next(string value, int width)
    {
        if (!value.StartsWith("rl ", StringComparison.Ordinal))
            return Ink(value);

        var label = Ink("Next", Tone.Muted, bold: true);
        var action = Ink(value, Tone.Accent, bold: true);
        // Give a copyable command its own line rather than breaking it to fit a label.
        return value.GetCellWidth() + 6 > width
            ? new Rows(label, action)
            : Columns(4, 2).AddRow(label, action);
    }

    internal static Grid Columns(int firstWidth, int gap, int? totalWidth = null) => new Grid()
        .AddColumn(new GridColumn { Width = firstWidth, NoWrap = totalWidth.HasValue, Padding = new Padding(0, 0, gap, 0) })
        .AddColumn(new GridColumn { Width = totalWidth - firstWidth - gap, Padding = new Padding(0, 0, 0, 0) });
}
