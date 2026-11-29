using System.Collections.Immutable;
using Re.Cli.UiKit;
using Respect.CommandLine;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli;

/// <summary>Draws a route from Respect's help model. A bare group and its full manual share
/// exactly the same directory; leaf examples stay near the invocation, not below global flags.</summary>
internal static class CommandManual
{
    // Help-only descriptions of the four switches the production app enables. Never installed
    // in the execution parser: a command-local option must keep its real owner.
    private static readonly ImmutableArray<OptionDescriptor> StandardSwitches = [
        new() { Name = "help", Short = 'h', Summary = "Show this command's help." },
        new() { Name = "version", Summary = "Show the launcher version." },
        new() { Name = "json", Summary = "Write a machine-readable result." },
        new() { Name = "no-color", Summary = "Disable terminal styling." },
    ];

    internal static async Task<int> RunAsync(CommandLineApplication app, string[] args)
    {
        // The guide only handles a clean request to browse a known path. The router still owns
        // option values, --, diagnostics, completion protocols and every executable invocation.
        if (!args.Any(arg => arg is "-h" or "--help") || args.Contains("--") || args.Contains("--json")
            || !app.Options.InjectStandardOptions || !app.Options.Parser.GlobalOptions.IsEmpty
            || !app.Options.InitialDiagnostics.IsEmpty)
            return await app.RunAsync(args);

        var catalog = await app.Registry.GetCatalogAsync();
        var parser = app.Options.Parser with { GlobalOptions = StandardSwitches };
        var route = CommandRouter.Route(catalog, args, parser);
        if (!catalog.Diagnostics.IsEmpty || !route.Diagnostics.IsEmpty || !route.IsResolved
            || route.Remaining.Any(token => token.Text is not ("-h" or "--help" or "--no-color")))
            return await app.RunAsync(args);

        var syntax = CommandSyntax.Create(route.Command.ToDescriptor(), parser);
        bool OwnsSwitch(string spelling)
        {
            var owner = spelling == "-h" ? syntax.ResolveShort('h') : syntax.ResolveLong(spelling[2..], false).Option;
            return StandardSwitches.Any(option => ReferenceEquals(option, owner));
        }
        if (!syntax.Diagnostics.IsEmpty || route.Remaining.Any(token => !OwnsSwitch(token.Text)))
            return await app.RunAsync(args);

        var terminal = app.Options.Terminal ?? TerminalCapabilities.Detect();
        var console = PageChrome.ConsoleFor(app.Options.StandardOutput ?? Console.Out, terminal.Width,
            terminal.SupportsColor && !args.Contains("--no-color") && app.Options.Help.ColorMode != HelpColorMode.Never);
        var request = new HelpRequest
        {
            Syntax = syntax, InvocationPath = [app.Options.Name, .. route.Path], Shadowed = ShadowedCommand.Within(route.Command),
        };
        Draw(console, request, app.Options.Help);
        return ExitCodes.Success;
    }

    internal static void Draw(IAnsiConsole console, HelpRequest request, HelpOptions policy, bool menuOnly = false)
    {
        var model = HelpModel.For(request);
        var command = request.Syntax.Command;
        var width = console.Profile.Width - PageChrome.Gutter(console.Profile.Width);
        var sections = model.Sections.Where(s => !policy.HiddenSections.Contains(s.Id)).ToDictionary(s => s.Id);
        var page = new List<IRenderable>();
        var lead = new List<IRenderable> { PageChrome.Route(console, model.InvocationName, menuOnly ? "Menu" : "Help") };
        if (!string.IsNullOrWhiteSpace(model.Summary) && model.Summary != ReCliApplication.GroupSummary(command.Name))
            lead.Add(new Text(model.Summary));
        page.Add(new Rows(lead));
        void Block(string title, IRenderable body) => page.Add(ResultLayout.Section(console, title, body));

        if (sections.TryGetValue(HelpSectionId.Commands, out var commands))
        {
            var actions = new List<DirectoryLayout.Entry>();
            var menus = new List<DirectoryLayout.Entry>();
            foreach (var entry in commands.Entries)
            {
                var child = command.Subcommands.FirstOrDefault(c => c.Name == entry.Term);
                var children = child?.Subcommands.Where(c => c.Visibility != CommandVisibility.Hidden).ToArray() ?? [];
                var submenu = children.Length > 0;
                var summary = entry.Summary;
                if (submenu && (string.IsNullOrWhiteSpace(summary) || summary == ReCliApplication.GroupSummary(child!.Name)))
                    summary = string.Join(", ", children.Take(4).Select(c => c.Name))
                        + (children.Length > 4 ? $", +{children.Length - 4} more" : "");
                var path = model.Path.Add(entry.Term);
                var term = submenu ? string.Join(' ', path) + " --help" : ActionForm(path, child);
                (submenu ? menus : actions).Add(new(term, summary, Notes(entry)));
            }
            var tab = DirectoryLayout.Tab(width, actions.Concat(menus));
            if (actions.Count > 0)
                Block("Commands", DirectoryLayout.Rows(width, actions, tab, model.InvocationName));
            if (menus.Count > 0)
                Block("Explore", DirectoryLayout.Rows(width, menus, tab, model.InvocationName));
        }

        if (menuOnly)
            page.Add(PageChrome.Next(model.InvocationName + " --help", console.Profile.Width));
        else
        {
            if (sections.TryGetValue(HelpSectionId.Usage, out var usage))
                Block("Usage", new Rows(usage.Paragraphs.Select(line => PageChrome.Ink(line, Tone.Accent, bold: true))));
            foreach (var id in new[] { HelpSectionId.Examples, HelpSectionId.Arguments, HelpSectionId.Options,
                         HelpSectionId.Description, HelpSectionId.GlobalOptions, HelpSectionId.Environment,
                         HelpSectionId.ExitStatus, HelpSectionId.SeeAlso })
            {
                if (!sections.TryGetValue(id, out var section))
                    continue;
                var title = char.ToUpperInvariant(section.Heading[0]) + section.Heading[1..].ToLowerInvariant();
                if (section.Kind == HelpSectionKind.Definitions)
                {
                    var entries = section.Entries.Select(entry => new DirectoryLayout.Entry(
                        entry.ShortForm is null ? entry.Term : entry.ShortForm + ", " + entry.Term,
                        entry.Summary, Notes(entry))).ToArray();
                    // A wrapped example needs a visible beginning: otherwise its final operand
                    // looks like a separate command. Never insert a shell-specific continuation.
                    if (id == HelpSectionId.Examples && width >= 12)
                    {
                        var mark = PageChrome.HasInk(console) && console.Profile.Capabilities.Unicode ? "›" : ">";
                        var examples = entries.Select(entry => PageChrome.Columns(1, 1).AddRow(
                            PageChrome.Ink(mark, Tone.Muted), DirectoryLayout.Rows(width - 2, [entry], 0)));
                        Block(title, new Rows(examples));
                    }
                    else
                        Block(title, DirectoryLayout.Rows(width, entries));
                }
                else
                {
                    var paragraphs = section.Paragraphs.Where(p => id != HelpSectionId.Description || p != model.Summary).ToArray();
                    if (paragraphs.Length > 0)
                        Block(title, ResultLayout.Blocks(paragraphs.Select(p => new Text(p))));
                }
            }
        }
        ResultLayout.Write(console, ResultLayout.Blocks(page));
    }

    private static string ActionForm(ImmutableArray<string> path, CommandDescriptor? command)
    {
        if (command is null || !command.Arguments.Any(arg => arg.IsRequired) && !command.Options.Any(opt => opt.Required))
            return string.Join(' ', path);
        // Only the required input belongs in a menu. Respect still owns how a metavar,
        // repeated argument or required option is spelled, just as in the full synopsis.
        var required = command with
        {
            Arguments = [.. command.Arguments.Where(arg => arg.IsRequired)],
            Options = [.. command.Options.Where(opt => opt.Required)],
        };
        return HelpModel.For(new HelpRequest { Syntax = CommandSyntax.Create(required), InvocationPath = path })
            .Sections.First(section => section.Id == HelpSectionId.Usage).Paragraphs[0];
    }

    private static string? Notes(HelpEntry entry) => entry.Annotations.IsEmpty ? null : string.Join("; ", entry.Annotations);
}
