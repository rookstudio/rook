using System.Globalization;
using System.Text;
using Re.Cli.UiKit;
using Re.Product;
using Re.Vocab.Core;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli;

/// <summary>Draws a <see cref="FetchView"/> in the fetch-tool idiom: a block-letter emblem or icon
/// beside a stack of boxed key/value sections, one glyph-and-colour language for every fact, and a
/// "next command" line under the boxes. This is the one place a game's status page is laid out;
/// an ecosystem supplies facts and meaning only, so every game's status reads the same and adding
/// one never means writing a renderer.</summary>
internal static class FetchRenderer
{
    /// <summary>The widest a fact box grows before its values wrap; a page stays a card even on a
    /// very wide terminal instead of stretching a long path across the screen.</summary>
    private const int MaxBoxWidth = 92;

    /// <summary>How much room a page's body needs before the emblem is dropped: below this the
    /// boxes would wrap more than they inform, so the page gives up the emblem rather than squeeze a
    /// next command across two lines.</summary>
    private const int MinBodyWidth = 60;

    /// <summary>The gap between the emblem and the boxes.</summary>
    private const int LogoGap = 3;

    /// <summary>The fetch palette the emblem and sign-off strip draw from, in the order a surface
    /// hands them out. Fixed colours, so the page keeps its look on any terminal theme.</summary>
    private static readonly string[] Palette =
    [
        "#8bc34a", "#4fc3f7", "#ffb74d", "#ba68c8",
        "#4dd0e1", "#e57373", "#ffd54f", "#64b5f6",
    ];

    /// <summary>Renders the whole page: emblem beside heading, boxes, next command and palette.</summary>
    internal static void Render(IAnsiConsole console, FetchView view)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(view);

        var consoleWidth = Math.Max(24, console.Profile.Width);
        var accent = AccentOf(view);
        var emblem = EmblemOf(console, view, accent);
        var showEmblem = emblem is not null
            && console.Profile.Capabilities.Unicode
            && emblem.Width + LogoGap + MinBodyWidth <= consoleWidth;
        var bodyWidth = consoleWidth - (showEmblem ? emblem!.Width + LogoGap : 0) - 2;
        var body = Body(console, view, accent, Math.Max(20, Math.Min(MaxBoxWidth, bodyWidth)));

        IRenderable page = body;
        if (showEmblem)
        {
            var row = new Table().Border(TableBorder.None).HideHeaders();
            row.AddColumn(new TableColumn(string.Empty).PadRight(LogoGap));
            row.AddColumn(new TableColumn(string.Empty));
            row.AddRow(emblem!.Graphic, body);
            page = row;
        }

        console.WriteLine();
        ResultLayout.Write(console, page);
        console.WriteLine();
    }

    /// <summary>The right-hand column: heading, boxes, the next command and the palette strip.</summary>
    private static IRenderable Body(
        IAnsiConsole console, FetchView view, Color accent, int boxWidth)
    {
        var rows = new List<IRenderable> { Heading(accent, view.Heading, boxWidth) };
        foreach (var section in view.Sections.Where(section => section.Facts.Count > 0))
        {
            rows.Add(Box(section, accent, boxWidth));
            rows.Add(new Text(string.Empty));
        }

        if (view.Next is { Length: > 0 } next)
            rows.Add(Next(next, accent, boxWidth));
        rows.Add(PaletteStrip());
        return new Rows(rows);
    }

    /// <summary>The page's title line; a heading too long for the page wraps under its own indent
    /// instead of running past the boxes.</summary>
    private static IRenderable Heading(Color accent, string heading, int boxWidth)
    {
        const int Prefix = 6; // "  ❯ : "
        var lines = WrapText(heading, Math.Max(8, boxWidth - Prefix));
        var text = new StringBuilder()
            .Append("  ").Append(Colored(accent, "\u276f")).Append(' ')
            .Append(Theme.Current.Wrap(Tone.Muted, ":")).Append(' ')
            .Append(Colored(accent, lines[0], bold: true));
        for (var index = 1; index < lines.Count; index++)
        {
            text.Append('\n').Append(' ', Prefix)
                .Append(Colored(accent, lines[index], bold: true));
        }

        return new Markup(text.ToString());
    }

    /// <summary>One titled box: the heading line, then a top border, one row per fact and the bottom
    /// border. The border carries no sides, so the box reads as a fastfetch module rather than a
    /// table, and a value wraps under itself instead of running off the terminal.</summary>
    private static IRenderable Box(FetchSection section, Color accent, int boxWidth)
    {
        var grid = new Table().Border(new SideLessBorder()).HideHeaders();
        grid.AddColumn(new TableColumn(string.Empty).PadLeft(2).NoWrap());
        grid.AddColumn(new TableColumn(":").PadLeft(1).PadRight(0).NoWrap());
        grid.AddColumn(new TableColumn(string.Empty).PadLeft(1));

        foreach (var fact in section.Facts)
        {
            grid.AddRow(
                new Markup($"{Colored(Theme.Current.ColorOf(ToneOf(fact.Icon)), IconOf(fact.Icon))}  "
                    + $"{Theme.Current.Wrap(ToneOf(fact.Icon), fact.Label)}"),
                new Markup(Theme.Current.Wrap(Tone.Muted, ":")),
                new Markup(ValueOf(fact)));
        }

        // A box grows with its longest fact until the cap, then wraps inside it. The estimate is
        // padding (seven cells) plus the widest label and value; it only decides whether to cap, so
        // a one-cell slip never changes what a person reads.
        var labelCells = section.Facts.Max(fact => 3 + fact.Label.GetCellWidth());
        var valueCells = section.Facts.Max(fact =>
            fact.Value is null ? 1 : fact.Value.GetCellWidth());
        if (7 + labelCells + valueCells > boxWidth)
            grid.Width = boxWidth;

        return new Rows(
            new Markup($"  {Colored(accent, "\u25c6")} {Colored(accent, section.Title, bold: true)}"),
            grid);
    }

    /// <summary>The command that moves the setup forward, wrapped under its own indent so a narrow
    /// terminal never splits it onto a line that starts outside the page.</summary>
    private static IRenderable Next(string next, Color accent, int boxWidth)
    {
        const int Prefix = 11; // "  ➜ Next : "
        var lines = WrapText(next, Math.Max(8, boxWidth - Prefix));
        var command = Colored(Theme.Current.ColorOf(Tone.Positive), lines[0], bold: true);
        var text = new StringBuilder()
            .Append("  ").Append(Colored(accent, "\u279c")).Append(' ')
            .Append(Theme.Current.Wrap(Tone.Muted, "Next")).Append(' ')
            .Append(Theme.Current.Wrap(Tone.Muted, ":")).Append(' ')
            .Append(command);
        for (var index = 1; index < lines.Count; index++)
        {
            text.Append('\n').Append(' ', Prefix)
                .Append(Colored(Theme.Current.ColorOf(Tone.Positive), lines[index], bold: true));
        }

        return new Markup(text.ToString());
    }

    /// <summary>Breaks text into lines no wider than <paramref name="width"/> cells, on spaces where
    /// possible and inside a word only when the word cannot fit on a line of its own. Cell-aware, so
    /// a wide character counts as the two columns a terminal gives it.</summary>
    private static IReadOnlyList<string> WrapText(string text, int width)
    {
        var lines = new List<string>();
        var line = new StringBuilder();
        var cells = 0;

        void Flush()
        {
            if (line.Length == 0)
                return;
            lines.Add(line.ToString());
            line.Clear();
            cells = 0;
        }

        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var wordCells = word.GetCellWidth();
            if (cells > 0 && cells + 1 + wordCells > width)
                Flush();

            if (wordCells > width)
            {
                var elements = StringInfo.GetTextElementEnumerator(word);
                while (elements.MoveNext())
                {
                    var element = (string)elements.Current;
                    var elementCells = element.GetCellWidth();
                    if (cells + elementCells > width)
                        Flush();
                    line.Append(element);
                    cells += elementCells;
                }

                continue;
            }

            if (cells > 0)
            {
                line.Append(' ');
                cells++;
            }

            line.Append(word);
            cells += wordCells;
        }

        Flush();
        return lines.Count > 0 ? lines : [text];
    }

    /// <summary>The colour strip a fetch tool signs off with.</summary>
    private static IRenderable PaletteStrip() => new Markup(
        "  " + string.Join(" ", Palette.Select(color => $"[{color}]\u25cf[/]")));

    /// <summary>A fact's value: escaped, coloured by the meaning it carries, a dimmed dash when
    /// there is none.</summary>
    private static string ValueOf(FetchFact fact) => fact.Value is null
        ? Theme.Current.Wrap(Tone.Muted, "\u2014")
        : Theme.Current.Wrap(RichRenderer.ToneOf(fact.Emphasis), fact.Value);

    /// <summary>Wraps dynamic text in one colour, escaping it first so a value carrying brackets can
    /// never be read as markup.</summary>
    private static string Colored(Color color, string text, bool bold = false)
    {
        var style = bold
            ? $"bold #{color.R:X2}{color.G:X2}{color.B:X2}"
            : $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        return $"[{style}]{Markup.Escape(text)}[/]";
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
            var lines = art.Lines.Select(line => ArtLine(console, line)).ToArray();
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
    internal static IRenderable ArtLine(IAnsiConsole console, FetchArtLine line)
    {
        ArgumentNullException.ThrowIfNull(console);

        var text = new StringBuilder();
        foreach (var run in line.Runs)
        {
            if (console.Profile.Capabilities.ColorSystem == ColorSystem.NoColors
                && run.Color is { Length: 7 } ink && IsColor(ink)
                && (run.Text.All(character => character == '\u2588')
                    || (IsColor(run.Background) && run.Text.All(character => character == '\u2580'))))
            {
                var foreground = Color.FromHex(ink);
                var background = run.Background is { } other && IsColor(other)
                    ? Color.FromHex(other) : foreground;
                var brightness = (Luminance(foreground) + Luminance(background)) / 2;
                text.Append("\u2591\u2592\u2593\u2588"[brightness / 64], run.Text.Length);
                continue;
            }

            var escaped = Markup.Escape(run.Text);
            if (IsColor(run.Color) && IsColor(run.Background))
                text.Append($"[{run.Color} on {run.Background}]{escaped}[/]");
            else
                text.Append(IsColor(run.Color) ? $"[{run.Color}]{escaped}[/]" : escaped);
        }

        return new Markup(text.ToString());
    }

    private static int Luminance(Color color) =>
        (299 * color.R + 587 * color.G + 114 * color.B) / 1000;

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
        var options = new RenderOptions(
            console.Profile.Capabilities, new Size(int.MaxValue, int.MaxValue));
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

    /// <summary>The glyph a fact's kind draws; the set is deliberately small and shared, so a game
    /// picks a meaning instead of an icon font codepoint.</summary>
    private static string IconOf(FetchIcon icon) => icon switch
    {
        FetchIcon.Launcher => "\uf135",   // rocket
        FetchIcon.Account => "\uf007",    // user
        FetchIcon.Accounts => "\uf0c0",   // users
        FetchIcon.Instances => "\uf1b3",  // cubes
        FetchIcon.Instance => "\uf1b2",   // cube
        FetchIcon.Data => "\uf07b",       // folder
        FetchIcon.Path => "\uf114",       // folder-open
        FetchIcon.Version => "\uf02b",    // tag
        FetchIcon.Build => "\uf0a1",      // building-o
        FetchIcon.Loader => "\uf0ad",     // wrench
        FetchIcon.Java => "\uf0f4",       // coffee
        FetchIcon.Mods => "\uf12e",       // puzzle
        FetchIcon.Installed => "\uf00c",  // check
        FetchIcon.Session => "\uf084",    // key
        FetchIcon.Key => "\uf084",        // key
        FetchIcon.Steam => "\uf1b6",      // steam
        FetchIcon.Target => "\uf05b",     // crosshairs
        FetchIcon.State => "\uf192",      // dot-circle-o
        FetchIcon.Warning => "\uf071",    // exclamation-triangle
        FetchIcon.Package => "\uf187",    // archive
        FetchIcon.Play => "\uf04b",       // play
        FetchIcon.Info => "\uf129",       // info
        FetchIcon.Shield => "\uf132",     // shield
        FetchIcon.Clock => "\uf017",      // clock-o
        FetchIcon.Download => "\uf019",   // download
        _ => "\uf129",
    };

    /// <summary>The meaning a fact's kind carries, so its glyph and label share one colour across
    /// every page.</summary>
    private static Tone ToneOf(FetchIcon icon) => icon switch
    {
        FetchIcon.Launcher => Tone.Positive,
        FetchIcon.Account or FetchIcon.Accounts => Tone.Accent,
        FetchIcon.Instances or FetchIcon.Instance or FetchIcon.Mods => Tone.Info,
        FetchIcon.Data or FetchIcon.Path or FetchIcon.State or FetchIcon.Info
            or FetchIcon.Clock => Tone.Muted,
        FetchIcon.Version or FetchIcon.Installed or FetchIcon.Package or FetchIcon.Play
            or FetchIcon.Shield => Tone.Positive,
        FetchIcon.Build or FetchIcon.Target or FetchIcon.Steam or FetchIcon.Loader
            or FetchIcon.Download => Tone.Info,
        FetchIcon.Java or FetchIcon.Session or FetchIcon.Key or FetchIcon.Warning => Tone.Warning,
        _ => Tone.Neutral,
    };

    /// <summary>An emblem and the width it occupies beside the page.</summary>
    private sealed record Emblem(IRenderable Graphic, int Width);

    /// <summary>The box border a fastfetch module has: rounded top and bottom, no sides, so rows
    /// read as text rather than as table cells.</summary>
    private sealed class SideLessBorder : TableBorder
    {
        public override string GetPart(TableBorderPart part) => part switch
        {
            TableBorderPart.HeaderTopLeft => "\u256d",
            TableBorderPart.HeaderTop => "\u2500",
            TableBorderPart.HeaderTopRight => "\u256e",
            TableBorderPart.FooterBottomLeft => "\u2570",
            TableBorderPart.FooterBottom => "\u2500",
            TableBorderPart.FooterBottomRight => "\u256f",
            _ => string.Empty,
        };
    }
}
