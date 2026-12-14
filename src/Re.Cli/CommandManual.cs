using System.Collections.Immutable;
using Re.Cli.UiKit;
using Re.Product;
using Respect.CommandLine;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli;

/// <summary>Draws a route from Respect's help model. A bare group and its full manual share
/// exactly the same directory; leaf examples stay near the invocation, not below global flags.</summary>
internal static class CommandManual
{
    internal static bool Render(HelpRenderContext context)
    {
        if (context.IsRoot || context.Catalog.HasErrors || !context.Request.Syntax.Diagnostics.IsEmpty)
            return false;

        var output = context.Output;
        if (output.IsMachineReadable)
            return false;

        using var writer = new StringWriter();
        var console = PageChrome.ConsoleFor(writer, output.Width, HelpColor(context));
        Draw(console, context.Model, context.Request.Syntax.Command, context.Options.Help);
        output.Write(writer.ToString());
        return true;
    }

    internal static bool HelpColor(HelpRenderContext context) => context.Options.Help.ColorMode switch
    {
        HelpColorMode.Always => true,
        HelpColorMode.Never => false,
        _ => context.Output.SupportsColor,
    };

    internal static void Draw(
        IAnsiConsole console,
        HelpModel model,
        CommandDescriptor command,
        HelpOptions policy,
        bool menuOnly = false)
    {
        var width = console.Profile.Width - PageChrome.Gutter(console.Profile.Width);
        var sections = model.Sections.Where(s => !policy.HiddenSections.Contains(s.Id)).ToDictionary(s => s.Id);
        var page = new List<IRenderable>();
        var lead = new List<IRenderable> { PageChrome.Route(console, model.InvocationName, menuOnly ? "Menu" : "Help") };
        if (!string.IsNullOrWhiteSpace(model.Summary) && model.Summary != ReCliApplication.GroupSummary(command.Name))
            lead.Add(new Text(model.Summary));
        page.Add(new Rows(lead));
        void Block(string title, IRenderable body) => page.Add(ResultLayout.Section(console, title, body));

        if (!menuOnly && sections.TryGetValue(HelpSectionId.Usage, out var usage))
            Block("Usage", new Rows(usage.Paragraphs.Select(line => PageChrome.Ink(line, Tone.Accent, bold: true))));

        if (sections.TryGetValue(HelpSectionId.Commands, out var commands))
        {
            var actions = new List<DirectoryLayout.Entry>();
            var menus = new List<DirectoryLayout.Entry>();
            foreach (var entry in commands.Entries)
            {
                var child = command.Subcommands.FirstOrDefault(c => c.Name == entry.Term);
                var children = child?.Subcommands.Where(c => c.Visibility != CommandVisibility.Hidden).ToArray() ?? [];
                var submenu = children.Length > 0;
                var summary = submenu ? MenuSummary(child!.Name, entry.Summary, children) : entry.Summary;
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
            foreach (var id in new[] { HelpSectionId.Examples, HelpSectionId.Arguments, HelpSectionId.Options,
                         HelpSectionId.Description, HelpSectionId.GlobalOptions, HelpSectionId.Environment,
                         HelpSectionId.ExitStatus, HelpSectionId.SeeAlso })
            {
                if (!sections.TryGetValue(id, out var section))
                    continue;
                var title = char.ToUpperInvariant(section.Heading[0]) + section.Heading[1..].ToLowerInvariant();
                if (section.Kind == HelpSectionKind.Definitions)
                {
                    var definitions = section.Entries;
                    if (id == HelpSectionId.Options && definitions.Any(IsRequired))
                    {
                        var required = definitions.Where(IsRequired).Select(entry =>
                            Definition(entry with { Annotations = entry.Annotations.Remove("required") })).ToArray();
                        Block("Required options", DirectoryLayout.Rows(width, required));
                        definitions = [.. definitions.Where(entry => !IsRequired(entry))];
                        if (definitions.IsEmpty)
                            continue;
                        title = "Other options";
                    }
                    var entries = definitions.Select(Definition).ToArray();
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

    internal static void Catalog(IAnsiConsole console, LauncherCommandCatalog catalog, string name)
    {
        var groups = catalog.Commands.GroupBy(command => command.Path[0]).Select(group => (
            Root: group.Key,
            Entries: group.Select(command => new DirectoryLayout.Entry(
                name + " " + string.Join(' ', command.Path), command.Summary)).ToArray())).ToArray();
        var width = console.Profile.Width - PageChrome.Gutter(console.Profile.Width);
        var tab = DirectoryLayout.Tab(width, groups.SelectMany(group => group.Entries));
        var blocks = new List<IRenderable>
        {
            PageChrome.Ink($"{catalog.Commands.Count} commands in {groups.Length} groups", Tone.Info, bold: true),
        };
        foreach (var group in groups)
            blocks.Add(ResultLayout.Section(console, group.Root,
                DirectoryLayout.Rows(width, group.Entries, tab, name + " " + group.Root)));
        ResultLayout.Write(console, ResultLayout.Blocks(blocks));
    }

    internal static string MenuSummary(string name, string? summary, IReadOnlyList<CommandDescriptor> children) =>
        !string.IsNullOrWhiteSpace(summary) && summary != ReCliApplication.GroupSummary(name)
            ? summary : string.Join(", ", children.Take(4).Select(c => c.Name))
                + (children.Count > 4 ? $", +{children.Count - 4} more" : "");

    private static bool IsRequired(HelpEntry entry) => entry.Annotations.Contains("required");

    private static DirectoryLayout.Entry Definition(HelpEntry entry) => new(
        entry.ShortForm is null ? entry.Term : entry.ShortForm + ", " + entry.Term,
        entry.Summary, Notes(entry));

    internal static string ActionForm(ImmutableArray<string> path, CommandDescriptor? command)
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
