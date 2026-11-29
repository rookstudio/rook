using System.Text;
using Re.Cli.UiKit;
using Re.Product;
using Re.Vocab.Core;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli;

/// <summary>A module supplies the facts and, optionally, its own emblem. Keep the art only
/// when it leaves enough room for the facts and the command to run next.</summary>
internal static class FetchRenderer
{
    private const int MinBodyWidth = 60;

    /// <summary>The gap between the emblem and the boxes.</summary>
    private const int LogoGap = 3;

    /// <summary>The fetch palette for module emblems, in the order a surface
    /// hands them out. Fixed colours, so the page keeps its look on any terminal theme.</summary>
    private static readonly string[] Palette =
    [
        "#8bc34a", "#4fc3f7", "#ffb74d", "#ba68c8",
        "#4dd0e1", "#e57373", "#ffd54f", "#64b5f6",
    ];

    internal static void Render(IAnsiConsole console, FetchView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var width = console.Profile.Width;
        var accent = AccentOf(view);
        var emblem = width >= MinBodyWidth + LogoGap && PageChrome.HasInk(console) && console.Profile.Capabilities.Unicode
            ? EmblemOf(console, view, accent) : null;
        if (emblem is not null && (emblem.Width == 0 || emblem.Width + LogoGap + MinBodyWidth > width))
            emblem = null;

        var bodyWidth = emblem is null ? width : width - emblem.Width - LogoGap;
        var inset = PageChrome.Gutter(bodyWidth);
        var content = new List<IRenderable> { PageChrome.Ink(view.Heading, bold: true) };
        foreach (var section in view.Sections.Where(section => section.Facts.Count > 0))
        {
            var facts = section.Facts.Select(fact => (
                fact.Icon == FetchIcon.Warning ? "! " + fact.Label : fact.Label,
                (IRenderable)PageChrome.Ink(fact.Value ?? "—", fact.Value is null ? Tone.Muted : RichRenderer.ToneOf(fact.Emphasis))
            )).ToArray();
            content.Add(new Rows(PageChrome.Heading(console, section.Title),
                PageChrome.Inset(ResultLayout.Pairs(bodyWidth - inset, facts), inset)));
        }
        if (view.Next is { Length: > 0 } next)
            content.Add(PageChrome.Next(next, bodyWidth));
        var body = ResultLayout.Blocks(content);
        ResultLayout.Write(console, emblem is null ? body : PageChrome.Columns(emblem.Width, LogoGap).AddRow(emblem.Graphic, body));
    }

    /// <summary>The page's accent: a fixed palette colour chosen by the emblem's seed, so the same
    /// game keeps the same colour on every page and every machine.</summary>
    private static Color AccentOf(FetchView view)
    {
        var seed = view.Emblem?.ColorSeed is { Length: > 0 } named ? named : view.Heading;
        var hash = 2166136261u;
        foreach (var character in seed)
        {
            hash ^= character;
            hash *= 16777619u;
        }

        var hex = Palette[hash % (uint)Palette.Length];
        return new Color(
            Convert.ToByte(hex[1..3], 16),
            Convert.ToByte(hex[3..5], 16),
            Convert.ToByte(hex[5..7], 16));
    }

    /// <summary>The emblem beside the page: the game's own art when it supplies one, otherwise the
    /// abbreviated name in block letters. Null only when there is nothing to draw.</summary>
    private static Emblem? EmblemOf(IAnsiConsole console, FetchView view, Color accent)
    {
        if (view.Art is { Lines.Count: > 0 } art)
        {
            var lines = art.Lines.Select(ArtLine).ToArray();
            var width = art.Lines.Max(line => line.Runs.Sum(run => run.Text.GetCellWidth()));
            return new Emblem(new Rows(lines), width);
        }

        var mark = Abbreviate(view.Emblem?.Name ?? view.Heading);
        if (mark.Length == 0)
            return null;
        var figlet = new FigletText(mark).Color(accent);
        return new Emblem(figlet, WidthOf(console, figlet));
    }

    /// <summary>One art line as escaped, coloured markup: art characters can never be read as
    /// markup, and a colour the game got wrong falls back to the default foreground rather than
    /// taking the page down.</summary>
    internal static IRenderable ArtLine(FetchArtLine line)
    {
        var text = new StringBuilder();
        foreach (var run in line.Runs)
        {
            var escaped = Markup.Escape(run.Text);
            if (IsColor(run.Color) && IsColor(run.Background))
                text.Append($"[{run.Color} on {run.Background}]{escaped}[/]");
            else
                text.Append(IsColor(run.Color) ? $"[{run.Color}]{escaped}[/]" : escaped);
        }

        return new Markup(text.ToString());
    }

    /// <summary>A <c>#rgb</c>/<c>#rrggbb</c> literal is a colour; anything else would be read as
    /// markup, so it is refused and the run keeps the default foreground.</summary>
    private static bool IsColor(string? color)
    {
        if (color is not { Length: 4 or 7 } || color[0] != '#')
            return false;
        foreach (var character in color.AsSpan(1))
        {
            if (!char.IsAsciiHexDigit(character))
                return false;
        }

        return true;
    }

    /// <summary>The shortest name that still identifies the page: its first word, three letters,
    /// upper case, so every game gets the same block-letter treatment.</summary>
    private static string Abbreviate(string name)
    {
        var word = name.Split([' ', '\t', '-', '_'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault();
        var letters = new string((word ?? string.Empty).Where(char.IsLetter).Take(3).ToArray());
        return letters.ToUpperInvariant();
    }

    /// <summary>A renderable's true width, measured from its own segments: a <see cref="FigletText"/>
    /// reports the available width when asked, so the graphic itself is the only honest source.</summary>
    private static int WidthOf(IAnsiConsole console, IRenderable renderable)
    {
        var widest = 0;
        var line = 0;
        var options = new RenderOptions(console.Profile.Capabilities, new Size(int.MaxValue, int.MaxValue));
        foreach (var segment in renderable.Render(options, int.MaxValue))
        {
            if (segment.IsLineBreak)
            {
                widest = Math.Max(widest, line);
                line = 0;
            }
            else
            {
                line += segment.Text.GetCellWidth();
            }
        }

        return Math.Max(widest, line);
    }

    /// <summary>An emblem and the width it occupies beside the page.</summary>
    private sealed record Emblem(IRenderable Graphic, int Width);
}
