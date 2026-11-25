using System.Reflection;
using Re.Abi;
using Re.Cli.UiKit;
using Re.Contracts.Commands;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;
using Re.Accounts;
using ReLib.Meta.Abstractions;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli.App;

/// <summary>The <c>status</c> overview command: no input, and its result is the whole overview.</summary>
[Command("re.product/minecraft.status", Summary = "Show an at-a-glance overview of your setup",
    Description =
        "Reads only local durable state: the selected account, the selected instance, how many "
        + "instances exist and whether the selected one is installed. It also names the next "
        + "command that moves the setup forward. Nothing here reaches the network.",
    Examples = new[] { "rl minecraft status" })]
internal sealed class StatusCommand(IStatusSource source) : ICommand<StatusInput, StatusView>
{
    /// <inheritdoc />
    public Task<StatusView> HandleAsync(StatusInput input, IExecutionContext context, CancellationToken ct) =>
        source.GatherAsync(ct);
}

/// <summary>Input for the status overview: it takes none.</summary>
public sealed record StatusInput();

/// <summary>Registers the status command on a plugin.</summary>
internal static class StatusCommandRegistration
{
    public static void AddStatusCommand(this IPluginBuilder builder) =>
        builder.AddCommand<StatusCommand, StatusInput, StatusView>();
}

/// <summary>The at-a-glance overview command, in the spirit of a system fetch tool: a grass-block
/// logo beside two panels that answer "what am I set up to do right now" — the launcher and library
/// on top, the selected instance a launch would run below. Every field is read from local durable
/// state; nothing here reaches the network.</summary>
internal sealed class StatusProductPlugin(IAccountDirectory accounts, string dataDir) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.status");
    private IStore? _store;

    public void Configure(IPluginBuilder builder)
    {
        RendererRegistry.Default.Register<StatusView>((view, _) => StatusRenderer.Render(view));
        builder.Export<IStatusSource>(_ =>
        {
            var store = _store ?? throw new InvalidOperationException(
                "The product status store is not active.");
            return new MinecraftStatusSource(
                accounts, new MinecraftInstanceRegistry(store), store, dataDir);
        });
        builder.AddStatusCommand();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        _store = context.Store;
        return Task.CompletedTask;
    }

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Gathers the status overview from local durable state.</summary>
internal interface IStatusSource
{
    Task<StatusView> GatherAsync(CancellationToken ct);
}

/// <summary>The selected instance a launch would run, as person-facing strings.</summary>
public sealed record StatusInstance(
    string Name,
    string MinecraftVersion,
    string? Loader,
    string Java,
    int Mods);

/// <summary>The overview as data, so the same facts serialize under <c>--json</c> and render as a
/// panel otherwise. A null means "none yet"; <see cref="Installed"/> is true only when the selected
/// instance carries an active install seal, and <see cref="Next"/> is always a runnable command.</summary>
public sealed record StatusView(
    string Version,
    string DataDir,
    string? Account,
    StatusInstance? Instance,
    int InstanceCount,
    int AccountCount,
    bool Installed,
    string Next);

/// <summary>Reads the overview from the account repository, the instance registry, and — for the
/// selected instance's mod count — its durable mod desired-state. No network.</summary>
internal sealed class MinecraftStatusSource(
    IAccountDirectory accounts,
    MinecraftInstanceRegistry instances,
    IStore store,
    string dataDir) : IStatusSource
{
    public async Task<StatusView> GatherAsync(CancellationToken ct)
    {
        var setup = await MinecraftSetupReader.ReadAsync(accounts, instances, ct)
            .ConfigureAwait(false);
        var allAccounts = await accounts.ListAsync(ct).ConfigureAwait(false);

        return new StatusView(
            Version(),
            dataDir,
            setup.Account is null
                ? null
                : $"{setup.Account.Username} ({setup.Account.Provider})",
            setup.Selected is null
                ? null
                : await InstanceAsync(setup.Selected, ct).ConfigureAwait(false),
            setup.Instances.Count,
            allAccounts.Count,
            setup.Installed,
            setup.NextCommand);
    }

    private async Task<StatusInstance> InstanceAsync(MinecraftInstance instance, CancellationToken ct)
    {
        var mods = await store
            .GetAsync<MinecraftModDesiredState>(
                new EntityRef(MinecraftModDesiredState.ComponentId, instance.Id), ct)
            .ConfigureAwait(false);
        return new StatusInstance(
            instance.DisplayName,
            instance.GameVersion,
            instance.Loader is { } loader ? $"{LoaderName(loader.Uid)} {loader.Version}" : null,
            Java(instance.Java),
            mods?.Requested.Count ?? 0);
    }

    // The human loader name for a pinned loader uid, so the overview names Forge as Forge rather
    // than mislabelling every loader "Fabric"; an unknown pin shows its raw uid honestly.
    private static string LoaderName(string uid) => uid switch
    {
        WellKnownUids.Fabric => "Fabric",
        WellKnownUids.Quilt => "Quilt",
        WellKnownUids.Forge => "Forge",
        WellKnownUids.NeoForge => "NeoForge",
        WellKnownUids.LiteLoader => "LiteLoader",
        _ => uid,
    };

    private static string Java(MinecraftJavaPolicy java) => java.Mode switch
    {
        MinecraftJavaMode.Managed => java.RequiredMajor is { } major
            ? $"Managed (Java {major})"
            : "Managed",
        MinecraftJavaMode.Explicit => "Explicit",
        MinecraftJavaMode.Discovered => "Discovered",
        _ => "Automatic",
    };

    private static string Version()
    {
        var version = typeof(StatusProductPlugin).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(StatusProductPlugin).Assembly.GetName().Version?.ToString()
            ?? "preview";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus > 0 ? version[..plus] : version;
    }
}

/// <summary>Draws the status overview fetch-tool style: a grass-block logo, a header line, two
/// panels of icon-and-colour-labelled facts, and a palette strip.</summary>
internal static class StatusRenderer
{
    // A Minecraft grass block, pixel-art style: a light grass crown, the signature ragged grass line
    // dripping into the dirt (grass tips drawn as an upper-half block over dirt), then dirt with a
    // few lighter specks. Each "pixel" is two cells wide so it reads square. Hex colours so the block
    // looks the same on any theme.
    private static readonly string[] Logo =
    [
        "[#9ccc65]██████████████████[/]",
        "[#7cb342]██████████████████[/]",
        "[#7cb342]██[/][#689f38]██[/][#7cb342]██████[/][#689f38]██[/][#7cb342]██████[/]",
        "[#7cb342]████[/][#7cb342 on #795548]▀▀[/][#7cb342]██[/][#7cb342 on #795548]▀▀▀▀[/][#7cb342]██[/][#7cb342 on #795548]▀▀[/][#7cb342]██[/]",
        "[#795548]██████████████████[/]",
        "[#6d4c41]████[/][#8d6e63]██[/][#6d4c41]██████[/][#8d6e63]██[/][#6d4c41]████[/]",
        "[#6d4c41]██████████████████[/]",
        "[#6d4c41]██[/][#8d6e63]██[/][#6d4c41]██████[/][#8d6e63]██[/][#6d4c41]██████[/]",
        "[#5d4037]██████████████████[/]",
    ];

    // FontAwesome nerd-font glyphs; a person without a nerd font sees a box and the coloured label
    // still reads.
    private const string Rocket = "";
    private const string User = "";
    private const string Cube = "";
    private const string Cubes = "";
    private const string Users = "";
    private const string Coffee = "";
    private const string Puzzle = "";
    private const string Folder = "";
    private const string Tag = "";
    private const string Wrench = "";
    private const string Person = "";

    private const int LogoWidth = 18;

    public static void Render(StatusView view)
    {
        var launcher = new List<Fact>
        {
            new("#e57373", Rocket, "Launcher", view.Version, false),
            new("#ba68c8", Person, "Account", view.Account ?? "none", view.Account is null),
            new("#ffd54f", Cubes, "Instances", view.InstanceCount.ToString(), false),
            new("#ffd54f", Users, "Accounts", view.AccountCount.ToString(), false),
            new("#90a4ae", Folder, "Data", view.DataDir, false),
        };

        var selected = new List<Fact>();
        string selectedTitle;
        if (view.Instance is { } instance)
        {
            selected.Add(new("#81c784", Tag, "Minecraft", instance.MinecraftVersion, false));
            if (instance.Loader is { } loader)
                selected.Add(new("#64b5f6", Wrench, "Loader", loader, false));
            selected.Add(new("#ffb74d", Coffee, "Java", instance.Java, false));
            selected.Add(new("#4dd0e1", Puzzle, "Mods",
                instance.Mods == 0 ? "none" : instance.Mods.ToString(), instance.Mods == 0));
            selected.Add(new("#81c784", Wrench, "Installed",
                view.Installed ? "yes" : "no", !view.Installed));
            selectedTitle = $"{Cube}  {instance.Name}";
        }
        else
        {
            selected.Add(new("#4fc3f7", Cube, "Instance", "none", true));
            selected.Add(new("#81c784", Wrench, "Installed", "no", true));
            selectedTitle = $"{Cube}  Instance";
        }

        // One width for both panels so they read as an aligned pair, sized to the widest fact and
        // capped so a long path wraps rather than stretching the whole card off-screen.
        var all = launcher.Concat(selected).ToList();
        var labelCol = 3 + all.Max(f => f.Label.Length);      // glyph + two spaces + label
        var valueCol = all.Max(f => f.Value.Length);
        var width = Math.Min(labelCol + 2 + valueCol + 4, 60); // + gap + padding + borders

        var panels = new List<IRenderable>
        {
            Panel(Facts(launcher, labelCol), "ReLauncherEx", "#8bc34a", width),
            Panel(Facts(selected, labelCol), selectedTitle, "#4fc3f7", width),
        };

        var header = view.Account is { } account && view.Instance is { } current
            ? new Markup($"[bold #ba68c8]{Markup.Escape(account.Split(' ')[0])}[/] [dim]@[/] "
                + $"[bold #4fc3f7]{Markup.Escape(current.Name)}[/]")
            : new Markup("[bold #8bc34a]ReLauncherEx[/]");

        var stacked = new List<IRenderable> { header, new Text(string.Empty) };
        for (var i = 0; i < panels.Count; i++)
        {
            if (i > 0) stacked.Add(new Text(string.Empty));
            stacked.Add(panels[i]);
        }
        stacked.Add(new Text(string.Empty));
        stacked.Add(new Markup(
            $"[dim]Next[/]  [bold #81c784]{Markup.Escape(view.Next)}[/]"));
        var right = new Rows(stacked.ToArray());

        var logo = new Rows(Logo.Select(line => (IRenderable)new Markup(line)).ToArray());
        var body = new Table().Border(TableBorder.None).HideHeaders();
        body.AddColumn(new TableColumn(string.Empty).PadRight(3).PadLeft(1));
        body.AddColumn(new TableColumn(string.Empty));
        // The logo is shorter than the two stacked panels; centre it vertically against them, width
        // pinned to the block so the info column sits right beside it — the fetch-tool look.
        body.AddRow(
            new Align(logo, HorizontalAlignment.Left, VerticalAlignment.Middle) { Width = LogoWidth },
            right);

        AnsiConsole.WriteLine();
        AnsiConsole.Write(body);
        AnsiConsole.Write(new Markup("   " + Palette() + "\n"));
        AnsiConsole.WriteLine();
    }

    /// <summary>One icon-and-colour-labelled fact row. <paramref name="Dimmed"/> greys a "none"-style
    /// value.</summary>
    private readonly record struct Fact(
        string Color, string Icon, string Label, string Value, bool Dimmed);

    private static Grid Facts(IReadOnlyList<Fact> facts, int labelCol)
    {
        var grid = new Grid();
        grid.AddColumn(new GridColumn().Width(labelCol).PadRight(2).NoWrap());
        grid.AddColumn(new GridColumn());
        foreach (var f in facts)
        {
            var value = f.Dimmed ? Dim(f.Value) : Markup.Escape(f.Value);
            grid.AddRow($"[{f.Color}]{f.Icon}[/]  [{f.Color}]{f.Label}[/]", value);
        }
        return grid;
    }

    private static Panel Panel(IRenderable content, string title, string color, int width)
    {
        var panel = new Panel(content) { Width = width };
        panel.RoundedBorder().BorderColor(Color.Grey35);
        panel.Header($" [bold {color}]{title}[/] ");
        return panel;
    }

    private static string Dim(string text) => $"[dim]{Markup.Escape(text)}[/]";

    /// <summary>The palette strip a fetch tool signs off with, in the accent colours the panels use.</summary>
    private static string Palette() => string.Concat(
        new[] { "#e57373", "#ffb74d", "#ffd54f", "#81c784", "#4dd0e1", "#4fc3f7", "#64b5f6", "#ba68c8" }
            .Select(color => $"[{color}]███[/]"));
}
