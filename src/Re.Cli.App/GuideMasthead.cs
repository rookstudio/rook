using Re.Cli.UiKit;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli.App;

/// <summary>The front page pairs a foreground-only monogram with live catalog facts. The directory
/// stays a compact index and never repeats the artwork.</summary>
internal static class GuideMasthead
{
    private const int Gap = 3;
    private const int MarkWidth = 14;

    internal static IRenderable Home(IAnsiConsole console, bool interactive, string version, int? modules,
        (string Command, string Cue)? next, IReadOnlyList<DirectoryLayout.Entry> games,
        IReadOnlyList<DirectoryLayout.Entry> launcher, IReadOnlyList<DirectoryLayout.Entry> setup)
    {
        var width = console.Profile.Width;
        var available = width - MarkWidth - Gap;
        var longest = games.Select(e => e.Term.GetCellWidth()).DefaultIfEmpty(0).Max();
        var illustrate = interactive && PageChrome.HasInk(console) && console.Profile.Capabilities.Unicode
            && available >= Math.Max(36, Math.Max(longest + 2, next?.Command.GetCellWidth() ?? 0));
        var bodyWidth = illustrate ? available : width;
        var title = Title(console, version, bodyWidth);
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
        var intro = new List<IRenderable> { new Rows(title, ResultLayout.Pairs(bodyWidth, facts)) };
        if (next is { } action)
            intro.Add(new Rows(PageChrome.Ink(action.Cue, Tone.Muted), PageChrome.Next(action.Command, bodyWidth)));
        var header = ResultLayout.Blocks(intro);
        var parts = new List<IRenderable> { illustrate ? PageChrome.Columns(MarkWidth, Gap, width)
            .AddRow(Artwork(), header) : header };
        if (games.Count > 0)
            parts.Add(illustrate ? GameShelf(console, width, games) : Section(console, width, "Installed games", games));
        var tab = DirectoryLayout.Tab(width - PageChrome.Gutter(width), launcher.Concat(setup));
        if (launcher.Count > 0)
            parts.Add(Section(console, width, "Launcher commands", launcher, tab));
        if (setup.Count > 0)
            parts.Add(Section(console, width, "Accounts & modules", setup, tab));
        parts.Add(DirectoryLayout.Rows(width, [new("rl --help", "Browse the command directory")], parent: "rl"));
        return ResultLayout.Blocks(parts);
    }

    // The desktop icon's rounded tile is deliberately absent. Full and half blocks use
    // only the terminal foreground, including on light themes and 16-colour terminals.
    private static IRenderable Artwork()
    {
        var orange = new Style(new Color(255, 106, 0));
        return new Rows(
            new Text("  ██  ██  ██▄"),
            new Text("  ████████████"),
            new Text("  ▀▀▀▀▀▀▀▀  ██"),
            new Paragraph().Append("   ▄", orange).Append("  ▀█████▀"),
            new Paragraph().Append("  ███▄", orange).Append("  ▀██▄"),
            new Paragraph().Append(" ▀▀▀", orange).Append("      ▀██▄"));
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

    private static IRenderable Section(IAnsiConsole console, int width, string heading,
        IReadOnlyList<DirectoryLayout.Entry> entries, int? tab = null)
    {
        // Indentation must not be what breaks a route that fits on the page.
        var gutter = entries.Any(e => e.Term.GetCellWidth() > width - 2) ? 0 : PageChrome.Gutter(width);
        return new Rows(PageChrome.Heading(console, heading),
            PageChrome.Inset(DirectoryLayout.Rows(width - gutter, entries, tab, "rl"), gutter));
    }

    private static IRenderable Title(IAnsiConsole console, string version, int width)
    {
        const string name = "Rook Launcher";
        // Preserve the release identity in plain output when it fits. The compact
        // interactive header leaves the contract versions to --version.
        var stamp = version.IndexOf(" (module contract ", StringComparison.Ordinal);
        if (stamp >= 0 && (PageChrome.HasInk(console) || name.GetCellWidth() + 2 + version.GetCellWidth() > width))
            version = version[..stamp];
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

    internal static IRenderable Directory(IAnsiConsole console, int roots) => new Rows(
        PageChrome.Route(console, "rl --help", "Command directory"),
        new Text($"Rook Launcher: {roots} root {(roots == 1 ? "command" : "commands")}."));
}
