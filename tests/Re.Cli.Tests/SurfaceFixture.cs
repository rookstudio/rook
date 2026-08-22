using System.Collections.Immutable;
using Re.Abi;
using Re.Cli;
using Re.Cli.Commands;
using Re.Contracts.Commands;
using Re.Contracts.Games;
using Re.Host;
using Re.Testing;
using Respect.CommandLine;
using ContractsCompletionRequest = Re.Contracts.Commands.CompletionRequest;
using Spectre.Console;

namespace Re.Cli.Tests;

/// <summary>Fixture plugins, commands, completion sources and capture helpers for CLI tests.</summary>
public static class SurfaceFixture
{
    /// <summary>A game plugin that declares <c>re.games/definitions</c> and contributes a
    /// <see cref="GameDefinition"/> for <see cref="GameId"/>.</summary>
    public sealed class GamePlugin(GameId id, string displayName) : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            builder.DefineExtensionPoint<GameDefinition>(GameExtensionPoints.Definitions, new ExtensionPointPolicy());
            builder.Contribute<GameDefinition>(GameExtensionPoints.Definitions, new GameDefinition(id, displayName));
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>A third-party plugin: an echo command and a mod-enable command with a completing
    /// argument — the "builtin commands behave exactly like plugin commands" counterpart.</summary>
    public sealed class TestPlugin : IPlugin
    {
        public static readonly PluginId Id = new("test.plugin");

        public void Configure(IPluginBuilder builder)
        {
            builder.AddCommand<EchoCommand, EchoInput, EchoOutput>();
            builder.AddCommand<ModEnableCommand, ModEnableInput, ModEnableOutput>();
            builder.AddCommand<BoomCommand, BoomInput, BoomOutput>();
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

        public Task<IReadOnlyList<string>> CompleteAsync(ContractsCompletionRequest request, CancellationToken ct)
        {
            Captured = (request.SiblingValues, request.Config);
            return Task.FromResult<IReadOnlyList<string>>(new[] { "stonecutter" });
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

    /// <summary>A command that throws synchronously — regression coverage for the object-dispatch
    /// path unwrapping reflection wrappers so the real message reaches the renderer.</summary>
    [Command("test.boom", Summary = "throws")]
    public sealed class BoomCommand : ICommand<BoomInput, BoomOutput>
    {
        public Task<BoomOutput> HandleAsync(BoomInput input, IExecutionContext context, CancellationToken ct)
            => throw new InvalidOperationException($"boom '{input.Value}'");
    }

    public sealed record BoomInput([property: Argument("value")] string Value);

    public sealed record BoomOutput(string Value);

    /// <summary>How a mod is picked in <see cref="BindCommand"/>.</summary>
    public enum BindMode
    {
        Fast,
        Careful,
    }

    /// <summary>Every binding rule the surface has, in one command: an argument whose wire name is
    /// nothing like its CLR name, a required option carrying a short alias, an enum, and a flag.
    /// Nothing else in the surface declares a required option or a short alias, so without this
    /// command those two rules are unprovable either way.</summary>
    [Command("test.bind", Summary = "Report what was bound")]
    public sealed class BindCommand : ICommand<BindInput, BindOutput>
    {
        /// <summary>What the last run bound. Asserting on the input rather than on rendered text
        /// keeps these tests about binding; the renderer has its own.</summary>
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

    /// <summary>A three-word command. Nothing declares <c>tool</c> or <c>tool cache</c>, so it only
    /// routes if the whole ancestor chain is synthesized — not just the word above the leaf.</summary>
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

    /// <summary>Builds the standard CLI fixture: the built-in ReCli plugin plus optional game/test
    /// plugins, a live host and a Respect CommandLineApplication.</summary>
    public static async Task<CliHarness> BuildCliAsync(
        string configDir, params (PluginId Id, IPlugin Plugin, TrustLevel Trust)[] extraPlugins)
    {
        var context = new GameContextResolver(configDir);
        var host = NewHost();
        host.AddPlugin(ReCliPlugin.PluginId, new ReCliPlugin(host, context), TrustLevel.Trusted);
        foreach (var (id, plugin, trust) in extraPlugins)
            host.AddPlugin(id, plugin, trust);

        await host.BuildAsync();

        var output = new StringWriter();
        var error = new StringWriter();
        var app = ReCliApplication.Create(host, new ApplicationOptions
        {
            Name = "rl-test",
            StandardOutput = output,
            StandardError = error,

            // Stated rather than detected: detection asks the real standard output, which under a
            // test runner is a redirected handle of no particular width and on a developer's
            // machine is whatever their terminal happens to be. Plain is the 80-column pipe every
            // assertion here is written against, on every machine.
            Terminal = TerminalCapabilities.Plain,
        });

        return new CliHarness(app, host, context, output, error);
    }

    /// <summary>A built application over a live host, together with the two writers it prints
    /// through.</summary>
    public sealed record CliHarness(
        CommandLineApplication App,
        PluginHost Host,
        GameContextResolver Context,
        StringWriter Output,
        StringWriter Error)
    {
        /// <summary>Runs the application once and returns what each lane received.</summary>
        /// <remarks>The writers belong to the application, handed over when it was built: the
        /// framework's output takes its two streams once, at construction, so redirecting
        /// <see cref="Console"/> around the run would catch only whatever the run wrote through a
        /// stream it looked up later — which is to say, by coincidence. Spectre is still swapped
        /// globally, because a UiKit renderer callback is given no console to write to, and into
        /// the same buffer as standard output, which is where a terminal would have put both.
        /// Buffers are cleared per run so one harness can serve several.</remarks>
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
        => Path.Combine(Path.GetTempPath(), "relauncher-cli-tests", Guid.NewGuid().ToString("N"));
}

/// <summary>An id-type for builder tests: a record struct with a single public string ctor.</summary>
public readonly record struct ModRef(string Value)
{
    public override string ToString() => Value;
}
