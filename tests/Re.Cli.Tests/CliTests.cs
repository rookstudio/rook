using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Cli.Commands;
using Re.Contracts.Games;
using Re.Host;
using Spectre.Console;

namespace Re.Cli.Tests;

public class DispatcherTests
{
    [Fact]
    public async Task PluginRegisteredCommand_Dispatches_EndToEnd()
    {
        var host = await CliFixture.BuildHostAsync((CommandPlugin.Id, new CommandPlugin(), TrustLevel.Trusted));

        var output = await host.DispatchAsync<TestEchoInput, TestEchoOutput>(
            CommandPlugin.Id, new CommandId("test.echo"), new TestEchoInput("hello"), CancellationToken.None);

        output.Message.Should().Be("hello");
    }

    [Fact]
    public async Task UnknownCommand_Throws_WithKnownCommands()
    {
        var host = await CliFixture.BuildHostAsync((CommandPlugin.Id, new CommandPlugin(), TrustLevel.Trusted));

        var act = async () => await host.DispatchAsync<TestEchoInput, TestEchoOutput>(
            CommandPlugin.Id, new CommandId("test.missing"), new TestEchoInput("x"), CancellationToken.None);

        var ex = await act.Should().ThrowAsync<CommandResolutionException>();
        ex.Which.CommandId.Value.Should().Be("test.missing");
        ex.Which.KnownCommands.Select(c => c.Value).Should().Contain("test.echo");
    }
}

public class ContextTests
{
    [Fact]
    public async Task FlagOverridesPersistent()
    {
        var dir = ConfigDir();
        var host = CliFixture.NewHost(
            (new PluginId("game.minecraft"), new CliFixture.GamePlugin(new GameId("minecraft"), "Minecraft"), TrustLevel.Trusted));
        var cli = new CliApp(host, dir);
        await host.BuildAsync(); // after adding the CLI plugin

        // persistent says minecraft; flag says terraria => flag wins.
        new GameContextResolver(dir).Select(new GameId("minecraft"));

        var output = await host.DispatchAsync<GameShowInput, GameShowOutput>(
            CliApp.CliPluginId, new CommandId("re.cli/game.show"),
            new GameShowInput("terraria"), CancellationToken.None);
        output.Game.Should().Be("terraria");
    }

    [Fact]
    public async Task NoFlag_NoPersistent_None()
    {
        var host = CliFixture.NewHost();
        var cli = new CliApp(host, ConfigDir());
        await host.BuildAsync();

        var output = await host.DispatchAsync<GameShowInput, GameShowOutput>(
            CliApp.CliPluginId, new CommandId("re.cli/game.show"), new GameShowInput(null), CancellationToken.None);
        output.Game.Should().BeNull();
    }

    [Fact]
    public async Task Select_WritesPersistent_AgainstDefinitions()
    {
        var dir = ConfigDir();
        var host = CliFixture.NewHost(
            (new PluginId("game.minecraft"), new CliFixture.GamePlugin(new GameId("minecraft"), "Minecraft"), TrustLevel.Trusted));
        var cli = new CliApp(host, dir);

        var exit = await cli.RunAsync(["game", "select", "minecraft"]);

        exit.Should().Be(0);
        new GameContextResolver(dir).Current.Should().Be(new GameId("minecraft"));
    }

    [Fact]
    public async Task Select_UnknownGame_Refused_NoPersist()
    {
        var dir = ConfigDir();
        var host = CliFixture.NewHost(
            (new PluginId("game.minecraft"), new CliFixture.GamePlugin(new GameId("minecraft"), "Minecraft"), TrustLevel.Trusted));
        var cli = new CliApp(host, dir);

        var exit = await cli.RunAsync(["game", "select", "terraria"]);

        exit.Should().NotBe(0);
        new GameContextResolver(dir).Current.Should().BeNull();
    }

    private static string ConfigDir()
        => Path.Combine(Path.GetTempPath(), "relauncher-cli-tests", Guid.NewGuid().ToString("N"));
}

public class CliE2ETests
{
    [Fact]
    public async Task Hello_HumanStream_ContainsGreeting()
    {
        var host = CliFixture.NewHost();
        var cli = new CliApp(host, TempDir());
        var captured = await CaptureAsync(() => cli.RunAsync(["hello", "мир"], CancellationToken.None));

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("Привет, мир!");
    }

    [Fact]
    public async Task Hello_Json_EmitsSerializedTOut()
    {
        var host = CliFixture.NewHost();
        var cli = new CliApp(host, TempDir());
        var captured = await CaptureAsync(() => cli.RunAsync(["--json", "hello", "мир"], CancellationToken.None));

        captured.Exit.Should().Be(0);
        using var doc = JsonDocument.Parse(captured.Written);
        doc.RootElement.GetProperty("message").GetString().Should().Be("Привет, мир!");
    }

    [Fact]
    public async Task GameShow_Json_GameNullWhenNoContext()
    {
        var host = CliFixture.NewHost();
        var cli = new CliApp(host, TempDir());
        var captured = await CaptureAsync(() => cli.RunAsync(["--json", "game"], CancellationToken.None));

        captured.Exit.Should().Be(0);
        using var doc = JsonDocument.Parse(captured.Written);
        doc.RootElement.GetProperty("game").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task PluginList_TwoPlugins_Json_AllThree()
    {
        var host = CliFixture.NewHost(
            (CommandPlugin.Id, new CommandPlugin(), TrustLevel.Trusted),
            (new PluginId("game.minecraft"), new CliFixture.GamePlugin(new GameId("minecraft"), "Minecraft"), TrustLevel.Signed));
        var cli = new CliApp(host, TempDir());
        var captured = await CaptureAsync(() => cli.RunAsync(["--json", "plugin", "list"], CancellationToken.None));

        captured.Exit.Should().Be(0);
        using var doc = JsonDocument.Parse(captured.Written);
        var ids = doc.RootElement.GetProperty("plugins").EnumerateArray()
            .Select(p => p.GetProperty("id").GetString()).ToList();
        // two fixtures + the built-in re.cli plugin.
        ids.Should().HaveCount(3);
        ids.Should().Contain("test.command").And.Contain("game.minecraft");
    }

    [Fact]
    public async Task UnknownCommand_Json_ErrorShape_ExitNonZero()
    {
        var host = CliFixture.NewHost();
        var cli = new CliApp(host, TempDir());
        var captured = await CaptureAsync(() => cli.RunAsync(["--json", "nope"], CancellationToken.None));

        captured.Exit.Should().Be(1);
        using var doc = JsonDocument.Parse(captured.Error);
        doc.RootElement.GetProperty("error").GetProperty("code").GetString().Should().Be("COMMAND_FAILED");
    }

    private static string TempDir()
        => Path.Combine(Path.GetTempPath(), "relauncher-cli-tests", Guid.NewGuid().ToString("N"));

    private static async Task<Captured> CaptureAsync(Func<Task<int>> run)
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

    private sealed record Captured(string Written, int Exit, string Error);
}