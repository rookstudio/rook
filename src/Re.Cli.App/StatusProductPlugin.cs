using System.Reflection;
using Re.Abi;
using Re.Cli.UiKit;
using Re.Contracts.Commands;
using Re.Eco.Minecraft.Instances;
using Re.Accounts.Minecraft;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli.App;

/// <summary>The <c>status</c> overview command: no input, and its result is the whole overview.</summary>
[Command("re.product/status", Summary = "Show an at-a-glance overview of your setup")]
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

/// <summary>The at-a-glance overview command, in the spirit of a system fetch tool: a logo beside a
/// few panels that answer "what am I set up to do right now" — who is signed in, which instance is
/// selected, how much is in the library, and where it all lives. Every field is read from local
/// durable state; nothing here reaches the network.</summary>
internal sealed class StatusProductPlugin(MinecraftAccountRepository accounts, string dataDir) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.status");
    private IStore? _store;

    public void Configure(IPluginBuilder builder)
    {
        RendererRegistry.Default.Register<StatusView>((view, _) => StatusRenderer.Render(view));
        builder.Export<IStatusSource>(_ => new MinecraftStatusSource(
            accounts,
            new MinecraftInstanceRegistry(_store ?? throw new InvalidOperationException(
                "The product status store is not active.")),
            dataDir));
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

/// <summary>The overview as data, so the same facts serialize under <c>--json</c> and render as a
/// panel otherwise. Values are already person-facing strings; a null means "none yet".</summary>
public sealed record StatusView(
    string Version,
    string DataDir,
    string? Account,
    string? Instance,
    int InstanceCount,
    int AccountCount);

/// <summary>Reads the overview from the account repository and the instance registry.</summary>
internal sealed class MinecraftStatusSource(
    MinecraftAccountRepository accounts,
    MinecraftInstanceRegistry instances,
    string dataDir) : IStatusSource
{
    public async Task<StatusView> GatherAsync(CancellationToken ct)
    {
        var selectedAccount = await accounts.GetSelectedAsync(ct).ConfigureAwait(false);
        var allAccounts = await accounts.ListAsync(ct).ConfigureAwait(false);
        var selectedInstance = await instances.SelectedAsync(ct).ConfigureAwait(false);
        var allInstances = await instances.ListAsync(ct).ConfigureAwait(false);

        return new StatusView(
            Version(),
            dataDir,
            selectedAccount is null
                ? null
                : $"{selectedAccount.Username} ({selectedAccount.Provider})",
            selectedInstance is null ? null : Describe(selectedInstance),
            allInstances.Count,
            allAccounts.Count);
    }

    private static string Describe(MinecraftInstance instance)
    {
        var text = $"{instance.DisplayName} — Minecraft {instance.GameVersion}";
        return instance.Loader is { } loader ? $"{text} + Fabric {loader.Version}" : text;
    }

    private static string Version()
    {
        var version = typeof(StatusProductPlugin).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(StatusProductPlugin).Assembly.GetName().Version?.ToString()
            ?? "preview";

        // MinVer appends "+<commit>" build metadata; a person reading a status wants the version,
        // not the forty-hex commit that wraps the panel.
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus > 0 ? version[..plus] : version;
    }
}

/// <summary>Draws the status overview fetch-tool style: a logo on the left, a titled panel of
/// labelled facts on the right, and a palette strip under it.</summary>
internal static class StatusRenderer
{
    private static readonly string[] Logo =
    [
        "  [green]▄▄▄▄▄▄▄[/]  ",
        " [green]█[/][green3]▀▀▀▀▀[/][green]█[/] ",
        " [green]█[/] [bold green3]rl[/]  [green]█[/] ",
        " [green]█[/][green3]▄▄▄▄▄[/][green]█[/] ",
        "  [green]▀▀▀▀▀▀▀[/]  ",
    ];

    public static void Render(StatusView view)
    {
        var facts = new Grid().AddColumn().AddColumn();
        Fact(facts, "Launcher", view.Version);
        Fact(facts, "Account", view.Account ?? "[dim]none — run account login[/]");
        Fact(facts, "Instance", view.Instance ?? "[dim]none — run instance create[/]");
        Fact(facts, "Instances", view.InstanceCount.ToString());
        Fact(facts, "Accounts", view.AccountCount.ToString());
        Fact(facts, "Data", view.DataDir);

        var panel = new Panel(facts).RoundedBorder().BorderColor(Color.Grey42);
        panel.Header($" [bold green]ReLauncherEx[/] ");

        var logo = new Rows(Logo.Select(line => (IRenderable)new Markup(line)).ToArray());
        var body = new Table().Border(TableBorder.None).HideHeaders();
        body.AddColumn(new TableColumn(string.Empty).PadRight(2));
        body.AddColumn(new TableColumn(string.Empty));
        body.AddRow(logo, panel);

        AnsiConsole.Write(body);
        AnsiConsole.Write(new Markup(Palette() + "\n"));
    }

    private static void Fact(Grid grid, string label, string value) =>
        grid.AddRow($"[green]{label}[/]", value);

    /// <summary>The theme palette strip a fetch tool signs off with.</summary>
    private static string Palette() => string.Concat(
        new[] { "red", "green", "yellow", "blue", "magenta", "cyan", "white" }
            .Select(color => $"[{color}]███[/]"));
}
