using Re.Cli.UiKit;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli.App;

/// <summary>The front page pairs the launcher's own sprite with live catalog facts. The directory
/// stays a compact index and never repeats the artwork.</summary>
internal static class GuideMasthead
{
    private const int Gap = 3;

    internal static IRenderable Home(IAnsiConsole console, bool interactive, string version, int? modules,
        (string Command, string Cue)? next, IReadOnlyList<DirectoryLayout.Entry> games,
        IReadOnlyList<DirectoryLayout.Entry> launcher)
    {
        var width = console.Profile.Width;
        var longest = games.Concat(launcher).Select(e => e.Term.GetCellWidth()).DefaultIfEmpty(0).Max();
        var required = Math.Max(36, Math.Max(longest + 2, next?.Command.GetCellWidth() ?? 0));
        var mark = !interactive || !PageChrome.HasInk(console) || !console.Profile.Capabilities.Unicode ? 0
            : width - 32 - Gap >= required ? 32 : width - 16 - Gap >= required ? 16 : 0;
        var bodyWidth = mark == 0 ? width : width - mark - Gap;
        var facts = new List<(string Label, IRenderable Value)>
        {
            ("Library", new Text(games.Count switch
            {
                0 => "No game shortcuts",
                1 => "1 game shortcut",
                _ => $"{games.Count} game shortcuts",
            })),
        };
        if (modules is { } count)
            facts.Add(("Modules", new Text($"{count} loaded")));
        var parts = new List<IRenderable> { new Rows(Title(console, version, bodyWidth),
            ResultLayout.Pairs(bodyWidth, facts)) };
        if (next is { } action)
            parts.Add(new Rows(PageChrome.Ink(action.Cue, Tone.Muted), PageChrome.Next(action.Command, bodyWidth)));
        if (games.Count > 0)
            parts.Add(mark == 0 ? Section(console, bodyWidth, "Installed games", games) : GameShelf(console, bodyWidth, games));
        if (launcher.Count > 0)
            parts.Add(Section(console, bodyWidth, "Launcher commands", launcher));
        var body = ResultLayout.Blocks(parts);
        return mark == 0 ? body : PageChrome.Columns(mark, Gap, width).AddRow(Artwork(console, mark), body);
    }

    private static IRenderable GameShelf(IAnsiConsole console, int width, IReadOnlyList<DirectoryLayout.Entry> games)
    {
        const string heading = "Installed games";
        var gutter = PageChrome.Gutter(width);
        if (games.Count >= 3 && games.All(game => game.Description is null))
        {
            var names = games.Select(game => game.Term).ToArray();
            var first = names.Where((_, i) => i % 2 == 0).Max(name => name.GetCellWidth());
            var second = names.Where((_, i) => i % 2 != 0).Max(name => name.GetCellWidth());
            if (first + Gap + second <= width - gutter)
            {
                var grid = PageChrome.Columns(first, Gap, width - gutter);
                for (var i = 0; i < names.Length; i += 2)
                    grid.AddRow(DirectoryLayout.Term(names[i], "rl"),
                        i + 1 < names.Length ? DirectoryLayout.Term(names[i + 1], "rl") : Text.Empty);
                return new Rows(PageChrome.Heading(console, heading), PageChrome.Inset(grid, gutter));
            }
        }
        return Section(console, width, heading, games);
    }

    internal static IRenderable Section(IAnsiConsole console, int width, string heading,
        IReadOnlyList<DirectoryLayout.Entry> entries)
    {
        // Indentation must not be what breaks a route that fits on the page.
        var gutter = entries.Any(e => e.Term.GetCellWidth() > width - 2) ? 0 : PageChrome.Gutter(width);
        return new Rows(PageChrome.Heading(console, heading),
            PageChrome.Inset(DirectoryLayout.Rows(width - gutter, entries, parent: "rl"), gutter));
    }

    private static IRenderable Title(IAnsiConsole console, string version, int width)
    {
        const string name = "Rook Launcher";
        var gap = width - name.GetCellWidth() - version.GetCellWidth();
        if (gap < 2)
            return new Rows(PageChrome.Ink(name, bold: true), PageChrome.Ink(version, Tone.Muted));
        var title = new Paragraph().Append(name, new Style(decoration: Decoration.Bold));
        if (PageChrome.HasInk(console) && console.Profile.Capabilities.Unicode && gap >= 12)
            title.Append("  " + new string('─', gap - 4) + "  ", new Style(Theme.Current.BorderColor));
        else
            title.Append("  ");
        return title.Append(version, new Style(Theme.Current.MutedColor));
    }

    private static IRenderable Artwork(IAnsiConsole console, int width)
    {
        // Embedded rather than adjacent to the binary: moving a published rl must not lose its mark.
        using var reader = new StreamReader(typeof(GuideMasthead).Assembly.GetManifestResourceStream("rl.sprite")!);
        var palette = reader.ReadLine()!.Split(' ');
        var pixels = new List<string>();
        while (reader.ReadLine() is { } row)
            pixels.Add(row);
        var art = FetchArt.FromPixels(palette, [.. pixels], halfSize: width == 16);
        return new Rows(art.Lines.Select(line => FetchRenderer.ArtLine(console, line)));
    }

    internal static IRenderable Directory(IAnsiConsole console, int roots) => new Rows(
        PageChrome.Route(console, "rl --help", "Command directory"),
        new Text($"Rook Launcher: {roots} root {(roots == 1 ? "command" : "commands")}."));
}
