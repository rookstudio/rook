using System.ComponentModel;
using Re.Abi;
using Re.Cli.Commands;
using Re.Host;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Re.Cli;

/// <summary>The command-line surface of the platform. Owns a built-in "cli" plugin that registers
/// the first commands exactly like a game plugin would (so they dispatch through the same
/// <see cref="PluginHost.DispatchAsync{TIn,TOut}"/> machinery), parses argv with
/// Spectre.Console.Cli, and renders each command's TOut either as Spectre output or as JSON.</summary>
public sealed class CliApp
{
    /// <summary>Id of the built-in plugin that hosts the CLI commands; also the
    /// <see cref="IExecutionContext.Caller"/> of every dispatched CLI command.</summary>
    public static readonly PluginId CliPluginId = new("re.cli");

    private readonly CliCommandContext _context;
    private readonly bool _registered;

    /// <summary>Creates a CLI app over <paramref name="host"/>. Registers the built-in CLI plugin
    /// into the host so its commands are dispatchable; callers then build the host</summary>
    /// <param name="host">The broker to dispatch commands through.</param>
    /// <param name="configDir">Optional config dir for the persistent game context (test seam);
    /// defaults to <c>~/.config/relauncher</c> or <c>RELAUNCHER_CONFIG_DIR</c>.</param>
    public CliApp(PluginHost host, string? configDir = null)
    {
        var resolver = new GameContextResolver(configDir ?? DefaultConfigDir());
        _context = new CliCommandContext(host, resolver);
        host.AddPlugin(CliPluginId, new CliCommandPlugin(_context), TrustLevel.Trusted);
        _registered = true;
    }

    /// <summary>Parses <paramref name="args"/> and runs the matched command, returning the process
    /// exit code (0 success, non-zero failure). A <c>--json</c> global flag switches output to JSON
    /// (see <see cref="JsonOutput"/>); a <c>--game</c> flag overrides the active game context. The
    /// host is built before dispatch, so all registered plugins (including the built-in CLI one)
    /// are live.</summary>
    public async Task<int> RunAsync(string[] args, CancellationToken ct = default)
    {
        if (_registered)
            await _context.Host.BuildAsync(ct);

        var (positional, flags) = GlobalFlags.Extract(args);
        var globals = new CliGlobals(flags.Json, flags.Game);

        var registrar = new CliTypeRegistrar();
        registrar.RegisterInstance(typeof(CliCommandContext), _context);
        registrar.RegisterInstance(typeof(CliGlobals), globals);

        var app = new CommandApp(registrar);
        app.Configure(config =>
        {
            config.Settings.ApplicationName = "rl";
            config.AddCommand<HelloCli>("hello");
            config.AddBranch("game", branch =>
            {
                branch.SetDescription("Show or select the active game context");
                branch.SetDefaultCommand<GameShowCli>();
                branch.AddCommand<GameSelectCli>("select");
            });
            config.AddBranch("plugin", branch =>
            {
                branch.SetDescription("Inspect installed plugins");
                branch.AddCommand<PluginListCli>("list");
            });
        });

        try
        {
            return await app.RunAsync(positional);
        }
        catch (Exception ex)
        {
            RenderError(globals.Json, ex);
            return 1;
        }
    }

    private static string DefaultConfigDir()
    {
        var env = Environment.GetEnvironmentVariable("RELAUNCHER_CONFIG_DIR");
        if (!string.IsNullOrEmpty(env))
            return env;
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "relauncher");
    }

    private static void RenderError(bool json, Exception ex)
    {
        if (json)
        {
            var payload = new { error = new { code = "COMMAND_FAILED", message = ex.Message } };
            Console.Error.WriteLine(JsonOutput.Serialize(payload));
        }
        else
        {
            Console.Error.WriteLine(ex.Message);
        }
    }

    /// <summary>Transient per-invocation global flags handed to every Spectre command.</summary>
    internal sealed class CliGlobals(bool Json, string? Game)
    {
        public bool Json { get; } = Json;

        public string? Game { get; } = Game;
    }

    /// <summary>Base settings for every CLI command; declares the global <c>--json</c> flag so it
    /// parses on any command.</summary>
    internal class CliSettings : CommandSettings
    {
        /// <summary>Emit JSON instead of human-readable output.</summary>
        [Description("Emit JSON instead of human-readable output")]
        [CommandOption("--json")]
        public bool Json { get; set; }
    }

    // ---- Global flags -----------------------------------------------------------

    private sealed record ExtractedArgs(string[] Positional, (bool Json, string? Game) Flags);

    private static class GlobalFlags
    {
        public static ExtractedArgs Extract(IReadOnlyList<string> args)
        {
            var rest = new List<string>();
            bool json = false;
            string? game = null;
            for (var i = 0; i < args.Count; i++)
            {
                var arg = args[i];
                if (arg == "--json")
                {
                    json = true;
                    continue;
                }
                if (arg == "--game")
                {
                    if (i + 1 < args.Count)
                        game = args[++i];
                    continue;
                }
                if (arg.StartsWith("--game="))
                {
                    game = arg["--game=".Length..];
                    continue;
                }
                rest.Add(arg);
            }

            return new ExtractedArgs(rest.ToArray(), (json, game));
        }
    }

    // ---- Spectre command adapters: settings -> TIn -> dispatch -> render TOut -------

    private sealed class HelloSettings : CliSettings
    {
        [CommandArgument(0, "<NAME>")]
        public string Name { get; set; } = "";
    }

    private sealed class HelloCli(CliCommandContext context, CliGlobals globals) : Command<HelloSettings>
    {
        protected override int Execute(CommandContext commandContext, HelloSettings settings, CancellationToken ct)
        {
            var output = context.Host.DispatchAsync<HelloInput, HelloOutput>(
                CliPluginId, new CommandId("re.cli/hello"), new HelloInput(settings.Name), CancellationToken.None).GetAwaiter().GetResult();
            if (globals.Json)
                Console.WriteLine(JsonOutput.Serialize(output));
            else
                AnsiConsole.MarkupLine(output.Message);
            return 0;
        }
    }

    private sealed class GameShowSettings : CliSettings
    {
    }

    private sealed class GameShowCli(CliCommandContext context, CliGlobals globals) : Command<GameShowSettings>
    {
        protected override int Execute(CommandContext commandContext, GameShowSettings settings, CancellationToken ct)
        {
            var output = context.Host.DispatchAsync<GameShowInput, GameShowOutput>(
                CliPluginId, new CommandId("re.cli/game.show"), new GameShowInput(globals.Game), CancellationToken.None).GetAwaiter().GetResult();
            if (globals.Json)
                Console.WriteLine(JsonOutput.Serialize(output));
            else
                AnsiConsole.MarkupLine(output.Game is null ? "не выбран" : output.Game);
            return 0;
        }
    }

    private sealed class GameSelectSettings : CliSettings
    {
        [CommandArgument(0, "<ID>")]
        public string Id { get; set; } = "";
    }

    private sealed class GameSelectCli(CliCommandContext context, CliGlobals globals) : Command<GameSelectSettings>
    {
        protected override int Execute(CommandContext commandContext, GameSelectSettings settings, CancellationToken ct)
        {
            var output = context.Host.DispatchAsync<GameSelectInput, GameSelectOutput>(
                CliPluginId, new CommandId("re.cli/game.select"),
                new GameSelectInput(settings.Id), CancellationToken.None).GetAwaiter().GetResult();
            if (globals.Json)
                Console.WriteLine(JsonOutput.Serialize(output));
            else
                AnsiConsole.MarkupLine($"Контекст: {output.Game}");
            return 0;
        }
    }

    private sealed class PluginListSettings : CliSettings
    {
    }

    private sealed class PluginListCli(CliCommandContext context, CliGlobals globals) : Command<PluginListSettings>
    {
        protected override int Execute(CommandContext commandContext, PluginListSettings settings, CancellationToken ct)
        {
            var output = context.Host.DispatchAsync<PluginListInput, PluginListOutput>(
                CliPluginId, new CommandId("re.cli/plugin.list"), new PluginListInput(), CancellationToken.None).GetAwaiter().GetResult();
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
}