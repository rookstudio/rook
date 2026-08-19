using Re.Abi;
using Re.Contracts.Commands;
using Re.Contracts.Games;
using Re.Host;
using Re.Surface;
using Re.Surface.Spectre;
using Re.Testing;
using Spectre.Console;

namespace Re.Surface.Tests;

/// <summary>Fixture plugins, commands, completion sources and capture helpers for surface tests.</summary>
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

        public Task<IReadOnlyList<string>> CompleteAsync(CompletionRequest request, CancellationToken ct)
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

    /// <summary>Builds the standard CLI fixture: surface plugin + optional game/test plugins,
    /// live host, parser, renderers, registry and a CliApp over a temp config dir.</summary>
    public static async Task<CliHarness> BuildCliAsync(
        string configDir, params (PluginId Id, IPlugin Plugin, TrustLevel Trust)[] extraPlugins)
    {
        var context = new GameContextResolver(configDir);
        var host = NewHost();
        host.AddPlugin(ReSurfacePlugin.PluginId, new ReSurfacePlugin(host, context), TrustLevel.Trusted);
        foreach (var (id, plugin, trust) in extraPlugins)
            host.AddPlugin(id, plugin, trust);

        var registry = new RendererRegistry();
        var renderer = new SpectreRenderer(registry);
        var parser = new SpectreCommandLineParser();
        var json = new JsonRenderer();
        var app = new CliApp(host, parser, renderer, json, registry, context);
        await host.BuildAsync();
        return new CliHarness(app, host, context, registry);
    }

    /// <summary>Captures stdout/stderr (and Spectre's console) while running the app.</summary>
    public static async Task<Captured> CaptureAsync(Func<Task<int>> run)
    {
        var stdout = Console.Out;
        var stderr = Console.Error;
        var outWriter = new StringWriter();
        var errWriter = new StringWriter();
        var prevAnsi = AnsiConsole.Console;
        Console.SetOut(outWriter);
        Console.SetError(errWriter);
        AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(outWriter),
        });
        try
        {
            var exit = await run();
            return new Captured(outWriter.ToString(), exit, errWriter.ToString());
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            AnsiConsole.Console = prevAnsi;
        }
    }

    public sealed record CliHarness(CliApp App, PluginHost Host, GameContextResolver Context, IRendererRegistry Registry);

    public sealed record Captured(string Written, int Exit, string Error);

    public static string ConfigDir()
        => Path.Combine(Path.GetTempPath(), "relauncher-surface-tests", Guid.NewGuid().ToString("N"));
}

/// <summary>An id-type for builder tests: a record struct with a single public string ctor.</summary>
public readonly record struct ModRef(string Value)
{
    public override string ToString() => Value;
}