using Re.Cli.UiKit;
using Respect.CommandLine;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli;

/// <summary>The launcher's front page. All advertised routes come from the admitted catalog.</summary>
internal static class LauncherGuide
{

    internal static HelpRenderer CreateRenderer(IReadOnlySet<string> games, int? loadedModules = null)
        => context => context.IsRoot
            ? RenderRoot(context, games, loadedModules)
            : CommandManual.Render(context);

    internal static bool RenderRoot(
        HelpRenderContext context, IReadOnlySet<string> games, int? loadedModules = null)
    {
        // The router owns admission errors and qualified routes after a collision; collision
        // warnings leave this page in place, since it already shows the admitted roots.
        if (context.Catalog.HasErrors || context.Output.IsMachineReadable)
            return false;

        using var writer = new StringWriter();
        var console = PageChrome.ConsoleFor(writer, context.Output.Width, CommandManual.HelpColor(context));
        var roots = context.Catalog.Roots
            .Where(root => root.Descriptor.Visibility != CommandVisibility.Hidden)
            .ToArray();
        if (!context.IsExplicitHelp)
        {
            var terminal = context.Options.Terminal ?? TerminalCapabilities.Detect();
            Home(console, terminal.IsInteractive, context.Options.Version, loadedModules, roots, games);
        }
        else
        {
            Directory(console, roots, games);
        }
        context.Output.Write(writer.ToString());
        return true;
    }

    private static void Directory(IAnsiConsole console, CatalogCommand[] roots, IReadOnlySet<string> games)
    {
        var page = new List<IRenderable> { GuideMasthead.Directory(console, roots.Length) };
        var sections = new List<(string Title, DirectoryLayout.Entry[] Entries)>();
        foreach (var group in roots.GroupBy(root => GroupOf(root.Name, games)).OrderBy(group => group.Key))
        {
            var heading = group.Key switch
            {
                PlatformSurfaceMetadata.GroupKind.Launcher => "Launcher commands",
                PlatformSurfaceMetadata.GroupKind.Games => "Installed games",
                PlatformSurfaceMetadata.GroupKind.Setup => "Accounts & modules",
                PlatformSurfaceMetadata.GroupKind.Maintenance => "Launcher settings & maintenance",
                PlatformSurfaceMetadata.GroupKind.Operations => "Background operations",
                PlatformSurfaceMetadata.GroupKind.GameTools => "Game tools",
                PlatformSurfaceMetadata.GroupKind.Tools => "Command tools",
                PlatformSurfaceMetadata.GroupKind.Extensions => "Extensions",
                _ => "Inspection & diagnostics",
            };
            sections.Add((heading, Ordered(group).Select(command => Entry(command, showInput: true)).ToArray()));
        }

        sections.Add(("Usage", [
            new("rl <command> --help", "Arguments, options and examples"),
            new("rl --json <command>", "Machine-readable output"),
            new("rl --no-color <command>", "Disable colors"),
            new("rl --version", "Show launcher and contract versions"),
        ]));
        sections.Add(("Exit codes", [
            new("exit 0", "The requested state is in place"),
            new("exit 1", "The operation failed"),
            new("exit 2", "Check the command and its arguments"),
        ]));

        // All descriptions start on the same tab stop. An unusually long module name goes on
        // its own line instead of moving every other command or clipping its route.
        var gutter = PageChrome.Gutter(console.Profile.Width);
        var width = console.Profile.Width - gutter;
        var tab = DirectoryLayout.Tab(width, sections.SelectMany(section => section.Entries));
        foreach (var (title, entries) in sections)
        {
            var body = PageChrome.Inset(DirectoryLayout.Rows(width, entries, tab, "rl"), gutter);
            page.Add(title.Length == 0 ? body : new Rows(PageChrome.Heading(console, title), body));
        }
        ResultLayout.Write(console, ResultLayout.Blocks(page));
    }

    internal static void Home(IAnsiConsole console, bool interactive, string version, int? loadedModules,
        CatalogCommand[] roots, IReadOnlySet<string> gameNames)
    {
        var groups = Ordered(roots).ToLookup(root => GroupOf(root.Name, gameNames));
        var games = groups[PlatformSurfaceMetadata.GroupKind.Games].Select(root =>
        {
            var target = LandingCommand(root, PlatformSurfaceMetadata.GroupKind.Games);
            // The typed status route already says what it does. Keep descriptions for less
            // obvious fallbacks, including a module which exposes a menu instead of a status.
            var entry = Entry(target);
            return target != root && target.Children.All(c => c.Descriptor.Visibility == CommandVisibility.Hidden)
                ? entry with { Description = null } : entry;
        }).ToArray();
        var module = groups[PlatformSurfaceMetadata.GroupKind.Setup].FirstOrDefault(root => root.Name == "module" && root.Descriptor.Visibility == CommandVisibility.Normal);
        (string Command, string Cue)? next = null;
        if (games.Length == 0 && module is not null)
        {
            if (VisibleChild(VisibleChild(module, "registry"), "list") is { } browse)
                next = (Entry(browse).Term, "Browse the registry to choose your first game.");
            else if (VisibleChild(module, "install") is not null)
                next = ("rl module install <package>", "Add your first game from a local package.");
        }
        if (next is null && groups[PlatformSurfaceMetadata.GroupKind.Launcher].Any(root => root.Name == "status" && root.Descriptor.Visibility == CommandVisibility.Normal))
            next = ("rl status", "Check setup before launching.");
        var launcher = groups[PlatformSurfaceMetadata.GroupKind.Launcher].Select(root =>
        {
            if (root.Name == "library" && root.Descriptor.Visibility == CommandVisibility.Normal
                && VisibleChild(root, "list") is { } list)
                return Entry(list);
            var entry = Entry(root);
            // Short captions belong to these two platform actions, never to an extension which
            // happens to use the same verb. The full directory keeps the registered summary.
            return root.Descriptor.Visibility != CommandVisibility.Normal ? entry : root.Descriptor.Id.Value switch
            {
                "re.platform.status" => entry with { Description = "Check game setup" },
                "re.platform.overview" => entry with { Description = "View games and accounts" },
                _ => entry,
            };
        }).Where(e => e.Term != next?.Command).ToArray();
        var setup = groups[PlatformSurfaceMetadata.GroupKind.Setup].Select(root => Entry(LandingCommand(root, PlatformSurfaceMetadata.GroupKind.Setup))).ToArray();
        ResultLayout.Write(console, GuideMasthead.Home(console, interactive, version, loadedModules,
            next, games, launcher, setup));
    }

    private static IOrderedEnumerable<CatalogCommand> Ordered(IEnumerable<CatalogCommand> commands) =>
        commands.OrderBy(root => root.Name == "status" ? 0 : 1).ThenBy(root => root.Name, StringComparer.Ordinal);

    private static DirectoryLayout.Entry Entry(CatalogCommand command, bool showInput = false)
    {
        var path = "rl " + string.Join(' ', command.Path);
        var children = command.Children.Select(c => c.Descriptor)
            .Where(c => c.Visibility != CommandVisibility.Hidden).ToArray();
        var summary = command.Descriptor.Summary;
        if (children.Length > 0)
        {
            path += " --help";
            summary = CommandManual.MenuSummary(command.Name, summary, children);
        }
        else if (showInput)
            path = CommandManual.ActionForm(["rl", .. command.Path], command.Descriptor);
        return new(path, summary,
            command.Descriptor.Visibility == CommandVisibility.Deprecated ? "deprecated" : null);
    }

    private static CatalogCommand LandingCommand(
        CatalogCommand root, PlatformSurfaceMetadata.GroupKind group)
    {
        var child = group == PlatformSurfaceMetadata.GroupKind.Games ? "status" : "list";
        return group is PlatformSurfaceMetadata.GroupKind.Games or PlatformSurfaceMetadata.GroupKind.Setup && root.TryGetChild(child, out var target)
            && target!.Descriptor.Visibility == CommandVisibility.Normal ? target : root;
    }

    private static CatalogCommand? VisibleChild(CatalogCommand? parent, string name) =>
        parent is not null && parent.TryGetChild(name, out var child) && child!.Descriptor.Visibility == CommandVisibility.Normal
            ? child : null;

    private static PlatformSurfaceMetadata.GroupKind GroupOf(string name, IReadOnlySet<string> games) =>
        PlatformSurfaceMetadata.GroupOf(name, games);
}
