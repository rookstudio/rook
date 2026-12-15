using System.Collections.Immutable;
using Re.Abi;
using Re.Cli;
using Re.Cli.Commands;
using Re.Contracts.Commands;
using Re.Contracts.Games;
using Re.Host;
using Re.Kernel;
using Re.Testing;
using Respect.CommandLine;
using ContractsCompletionRequest = Re.Contracts.Commands.CompletionRequest;
using Spectre.Console;

namespace Re.Cli.Tests;

/// <summary>Fixture plugins, commands, completion sources and capture helpers for CLI tests.</summary>
public static class SurfaceFixture
{
    /// <summary>A game plugin contributing one <see cref="GameDefinition"/> to the definitions point.</summary>
    public sealed class GamePlugin(GameId id, string displayName) : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            builder.DefineExtensionPoint<GameDefinition>(GameExtensionPoints.Definitions, new ExtensionPointPolicy(Wire: WireMode.InProcessOnly));
            builder.Contribute<GameDefinition>(GameExtensionPoints.Definitions, new GameDefinition(id, displayName));
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>A third-party plugin with an echo and a completing mod-enable command.</summary>
    public sealed class TestPlugin : IPlugin
    {
        public static readonly PluginId Id = new("test.plugin");

        public void Configure(IPluginBuilder builder)
        {
            builder.AddCommand<EchoCommand, EchoInput, EchoOutput>();
            builder.AddCommand<ModEnableCommand, ModEnableInput, ModEnableOutput>();
            builder.AddCommand<BoomCommand, BoomInput, BoomOutput>();
            builder.AddCommand<FailedOutcomeCommand, FailedOutcomeInput, Re.Product.ProductCommandResult>();
            builder.AddCommand<ToolCacheClearCommand, ToolCacheClearInput, ToolCacheClearOutput>();
            builder.AddCommand<BindCommand, BindInput, BindOutput>();
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    [Command("test.echo", Summary = "Echo the message back")]
    public sealed class EchoCommand : ICommand<EchoInput, EchoOutput>
    {
        public Task<EchoOutput> HandleAsync(EchoInput input, IExecutionContext context, CancellationToken ct)
            => Task.FromResult(new EchoOutput(input.Message));
    }

    public sealed record EchoInput([property: Argument("message")] string Message);

    public sealed record EchoOutput(string Message);

    /// <summary>The mod-enable filter handed to the completer via the attribute's Config.</summary>
    public enum EnabledFilter
    {
        Enabled,
        Disabled,
    }

    /// <summary>A completion provider that records what it received and suggests a single mod.</summary>
    public sealed class DisabledModsSource : ICompletionSource
    {
        public static (IReadOnlyDictionary<string, object?> SiblingValues, object? Config)? Captured;

        public Task<IReadOnlyList<Re.Contracts.Commands.CompletionCandidate>> CompleteAsync(
            ContractsCompletionRequest request, CancellationToken ct)
        {
            Captured = (request.SiblingValues, request.Config);
            return Task.FromResult<IReadOnlyList<Re.Contracts.Commands.CompletionCandidate>>(
                new[] { new Re.Contracts.Commands.CompletionCandidate("stonecutter") });
        }
    }

    [Command("test.mod.enable", Summary = "Enable a mod")]
    public sealed class ModEnableCommand : ICommand<ModEnableInput, ModEnableOutput>
    {
        public Task<ModEnableOutput> HandleAsync(ModEnableInput input, IExecutionContext context, CancellationToken ct)
            => Task.FromResult(new ModEnableOutput(input.ModId));
    }

    public sealed record ModEnableInput(
        [property: Argument("mod-id"), Completer(typeof(DisabledModsSource), Config = EnabledFilter.Disabled, Dependencies = new[] { "mods" })]
        string ModId,
        [property: Option("--mods")] string Mods);

    public sealed record ModEnableOutput(string ModId);

    /// <summary>A command that throws synchronously — regression coverage for dispatch unwrapping reflection wrappers.</summary>
    [Command("test.boom", Summary = "throws")]
    public sealed class BoomCommand : ICommand<BoomInput, BoomOutput>
    {
        public Task<BoomOutput> HandleAsync(BoomInput input, IExecutionContext context, CancellationToken ct)
            => throw new InvalidOperationException($"boom '{input.Value}'");
    }

    public sealed record BoomInput([property: Argument("value")] string Value);

    public sealed record BoomOutput(string Value);

    /// <summary>A command that reports a failed outcome instead of throwing, so machine mode has a
    /// result-shaped failure to diagnose.</summary>
    [Command("test.fail", Summary = "report a failed outcome")]
    public sealed class FailedOutcomeCommand
        : ICommand<FailedOutcomeInput, Re.Product.ProductCommandResult>
    {
        public Task<Re.Product.ProductCommandResult> HandleAsync(
            FailedOutcomeInput input,
            IExecutionContext context,
            CancellationToken ct) =>
            Task.FromResult(Re.Product.ProductCommandResult.Failed(
                new Re.Product.ProductError(
                    "test.failed",
                    input.Message,
                    Next: input.Message.StartsWith("malformed", StringComparison.Ordinal)
                        ? "rl echo \"unterminated"
                        : "rl echo next")));
    }

    public sealed record FailedOutcomeInput(
        [property: Argument("message")] string Message);

    /// <summary>How a mod is picked in <see cref="BindCommand"/>.</summary>
    public enum BindMode
    {
        Fast,
        Careful,
    }

    /// <summary>Every binding rule in one command: a wire name unlike the CLR name, a required
    /// option with a short alias, an enum, a flag — the required option and short alias are declared
    /// nowhere else, so those rules are unprovable without this command.</summary>
    [Command("test.bind", Summary = "Report what was bound")]
    public sealed class BindCommand : ICommand<BindInput, BindOutput>
    {
        /// <summary>What the last run bound, so binding tests assert on the input, not the render.</summary>
        public static BindInput? Last;

        public Task<BindOutput> HandleAsync(BindInput input, IExecutionContext context, CancellationToken ct)
        {
            Last = input;
            return Task.FromResult(new BindOutput(input.TargetIdentifier));
        }
    }

    public sealed record BindInput(
        [property: Argument("target")] string TargetIdentifier,
        [property: Option("--level", "-l", required: true)] string Level,
        [property: Option("--mode")] BindMode Mode,
        [property: Flag("--dry-run")] bool DryRun);

    public sealed record BindOutput(string Target);

    /// <summary>A three-word command: routes only if the whole ancestor chain is synthesized.</summary>
    [Command("test.tool.cache.clear", Summary = "Clear the tool cache")]
    public sealed class ToolCacheClearCommand : ICommand<ToolCacheClearInput, ToolCacheClearOutput>
    {
        public Task<ToolCacheClearOutput> HandleAsync(
            ToolCacheClearInput input, IExecutionContext context, CancellationToken ct)
            => Task.FromResult(new ToolCacheClearOutput("cleared"));
    }

    public sealed record ToolCacheClearInput();

    public sealed record ToolCacheClearOutput(string State);

    /// <summary>Builds a live host with the given plugins already registered and activated.</summary>
    public static async Task<PluginHost> BuildHostAsync(params (PluginId Id, IPlugin Plugin, TrustLevel Trust)[] plugins)
    {
        var host = NewHost(plugins);
        await host.BuildAsync();
        return host;
    }

    /// <summary>Creates a host with the given plugins registered but NOT built.</summary>
    public static PluginHost NewHost(params (PluginId Id, IPlugin Plugin, TrustLevel Trust)[] plugins)
    {
        var host = new PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        foreach (var (id, plugin, trust) in plugins)
            host.AddPlugin(id, plugin, trust);
        return host;
    }

    /// <summary>Builds the standard CLI fixture with optional extra plugins.</summary>
    public static Task<CliHarness> BuildCliAsync(
        string configDir, params (PluginId Id, IPlugin Plugin, TrustLevel Trust)[] extraPlugins)
        => BuildCliAsync(configDir, null, null, extraPlugins);

    /// <summary>Builds the CLI fixture over substituted kernel surroundings, which is what a test
    /// of the commands that touch a world needs: the same application, the same dispatcher and the
    /// same adapter, pointed at a throwaway workspace and a transport that reaches no network.
    /// </summary>
    /// <param name="configDir">Where the game context is kept.</param>
    /// <param name="workspace">The journal, world and store; null lets each command find its own.</param>
    /// <param name="fetcher">How bytes come from outside; null lets each command own one.</param>
    /// <param name="extraPlugins">Ecosystems to register beside the built-in commands.</param>
    public static async Task<CliHarness> BuildCliAsync(
        string configDir,
        KernelWorkspace? workspace,
        IFetcher? fetcher,
        params (PluginId Id, IPlugin Plugin, TrustLevel Trust)[] extraPlugins)
    {
        _ = configDir;
        var host = NewHost();
        host.AddPlugin(
            ReCliPlugin.PluginId,
            new ReCliPlugin(host, workspace, fetcher),
            TrustLevel.Trusted);
        foreach (var (id, plugin, trust) in extraPlugins)
            host.AddPlugin(id, plugin, trust);

        await host.BuildAsync();

        var output = new StringWriter();
        var error = new StringWriter();
        var app = ReCliApplication.Create(host, new ApplicationOptions
        {
            Name = "rl-test",
            Summary = PlatformStatusCommand.ApplicationSummary,
            Description = PlatformStatusCommand.ApplicationDescription,
            StandardOutput = output,
            StandardError = error,

            // Stated, not detected: Plain is the 80-column pipe every assertion is written
            // against, on every machine.
            Terminal = TerminalCapabilities.Plain,
        });

        return new CliHarness(app, host, output, error);
    }

    /// <summary>A built application over a live host, together with the two writers it prints
    /// through.</summary>
    public sealed record CliHarness(
        CommandLineApplication App,
        PluginHost Host,
        StringWriter Output,
        StringWriter Error)
    {
        /// <summary>Runs the application once and returns what each lane received.</summary>
        /// <remarks>The writers are handed over at construction, so redirecting <see cref="Console"/>
        /// would catch output only by coincidence; Spectre is swapped globally, into the same buffer
        /// as standard output. Buffers are cleared per run.</remarks>
        /// <summary>Builds the same harness over a fresh application with a host help renderer.</summary>
        public CliHarness WithHelpRenderer(Respect.CommandLine.HelpRenderer renderer)
        {
            var app = ReCliApplication.Create(Host, new ApplicationOptions
            {
                Name = "rl-test",
                Summary = PlatformStatusCommand.ApplicationSummary,
                Description = PlatformStatusCommand.ApplicationDescription,
                StandardOutput = Output,
                StandardError = Error,
                Terminal = TerminalCapabilities.Plain,
                Help = HelpOptions.Compact with { Renderer = renderer },
            });
            return this with { App = app };
        }

        public async Task<Captured> RunAsync(params string[] args)
        {
            Output.GetStringBuilder().Clear();
            Error.GetStringBuilder().Clear();

            var previous = AnsiConsole.Console;
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Out = new AnsiConsoleOutput(Output),
            });
            try
            {
                var exit = await App.RunAsync(args);
                return new Captured(Output.ToString(), exit, Error.ToString());
            }
            finally
            {
                AnsiConsole.Console = previous;
            }
        }
    }

    public sealed record Captured(string Written, int Exit, string Error);

    public static string ConfigDir()
        => Path.Combine(Path.GetTempPath(), "rook-cli-tests", Guid.NewGuid().ToString("N"));
}

/// <summary>An id-type for builder tests: a record struct with a single public string ctor.</summary>
public readonly record struct ModRef(string Value)
{
    public override string ToString() => Value;
}
