using Re.Abi;
using Re.Cli.Commands;
using Re.Host;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Re.Cli;

/// <summary>Spectre command adapter for <c>rl hello &lt;name&gt;</c>. Maps CLI settings to a
/// <see cref="HelloInput"/>, dispatches through the host, and renders the TOut.</summary>
internal sealed class HelloCli(CliCommandContext context, CliApp.CliGlobals globals) : Command<HelloCli.Settings>
{
    public sealed class Settings : CliApp.CliSettings
    {
        [CommandArgument(0, "<NAME>")]
        public string Name { get; set; } = "";
    }

    protected override int Execute(CommandContext commandContext, Settings settings, CancellationToken ct)
    {
        var output = context.Host.DispatchAsync<HelloInput, HelloOutput>(
            CliApp.CliPluginId, new CommandId("re.cli/hello"), new HelloInput(settings.Name), ct).GetAwaiter().GetResult();
        if (globals.Json)
            Console.WriteLine(JsonOutput.Serialize(output));
        else
            AnsiConsole.MarkupLine(output.Message);
        return 0;
    }
}

/// <summary>Spectre command adapter for <c>rl game</c> (default under the game branch).
/// Dispatches game.show with the resolved <c>--game</c> flag and renders the context.</summary>
internal sealed class GameShowCli(CliCommandContext context, CliApp.CliGlobals globals) : Command<GameShowCli.Settings>
{
    public sealed class Settings : CliApp.CliSettings
    {
    }

    protected override int Execute(CommandContext commandContext, Settings settings, CancellationToken ct)
    {
        var output = context.Host.DispatchAsync<GameShowInput, GameShowOutput>(
            CliApp.CliPluginId, new CommandId("re.cli/game.show"), new GameShowInput(globals.Game), ct).GetAwaiter().GetResult();
        if (globals.Json)
            Console.WriteLine(JsonOutput.Serialize(output));
        else
            AnsiConsole.MarkupLine(output.Game is null ? "не выбран" : output.Game);
        return 0;
    }
}

/// <summary>Spectre command adapter for <c>rl game select &lt;id&gt;</c>.</summary>
internal sealed class GameSelectCli(CliCommandContext context, CliApp.CliGlobals globals) : Command<GameSelectCli.Settings>
{
    public sealed class Settings : CliApp.CliSettings
    {
        [CommandArgument(0, "<ID>")]
        public string Id { get; set; } = "";
    }

    protected override int Execute(CommandContext commandContext, Settings settings, CancellationToken ct)
    {
        var output = context.Host.DispatchAsync<GameSelectInput, GameSelectOutput>(
            CliApp.CliPluginId, new CommandId("re.cli/game.select"),
            new GameSelectInput(settings.Id), ct).GetAwaiter().GetResult();
        if (globals.Json)
            Console.WriteLine(JsonOutput.Serialize(output));
        else
            AnsiConsole.MarkupLine($"Контекст: {output.Game}");
        return 0;
    }
}

/// <summary>Spectre command adapter for <c>rl plugin list</c>.</summary>
internal sealed class PluginListCli(CliCommandContext context, CliApp.CliGlobals globals) : Command<PluginListCli.Settings>
{
    public sealed class Settings : CliApp.CliSettings
    {
    }

    protected override int Execute(CommandContext commandContext, Settings settings, CancellationToken ct)
    {
        var output = context.Host.DispatchAsync<PluginListInput, PluginListOutput>(
            CliApp.CliPluginId, new CommandId("re.cli/plugin.list"), new PluginListInput(), ct).GetAwaiter().GetResult();
        if (globals.Json)
        {
            Console.WriteLine(JsonOutput.Serialize(output));
            return 0;
        }

        var table = new Table();
        table.AddColumn("Id");
        table.AddColumn("State");
        table.AddColumn("Trust");
        foreach (var row in output.Plugins)
            table.AddRow(row.Id, row.State, row.Trust);
        AnsiConsole.Write(table);
        return 0;
    }
}