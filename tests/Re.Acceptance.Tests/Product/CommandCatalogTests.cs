using System.Text.Json;
using FluentAssertions;
using Re.Product;

namespace Re.Acceptance.Tests.Product;

/// <summary>A GUI discovers the command surface instead of hardcoding it: <c>rl --json commands</c>
/// enumerates every installed plugin's declarations with the argv path and parameter shape.</summary>
public sealed class CommandCatalogTests
{
    [Fact]
    public async Task JsonCommandsEnumeratesInstalledModuleCommands()
    {
        await using var rl = await Launcher.StartAsync();

        var run = await rl.RunAsync("--json", "commands");
        run.Exit.Should().Be(0, run.Output + run.Error);

        using var document = JsonDocument.Parse(run.Output.Trim());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("schemaVersion").GetInt32().Should().Be(LauncherContract.Version);

        var commands = data.GetProperty("payload").GetProperty("commands").EnumerateArray().ToArray();
        commands.Should().NotBeEmpty();

        var create = Find(commands, "minecraft", "instance", "create");
        create.GetProperty("summary").GetString().Should().Contain("instance");
        var createParams = create.GetProperty("params").EnumerateArray().ToArray();
        var name = createParams.Single(param =>
            param.GetProperty("name").GetString() == "name");
        name.GetProperty("kind").GetString().Should().Be("Argument");
        name.GetProperty("required").GetBoolean().Should().BeTrue();
        var gameVersion = createParams.Single(param =>
            param.GetProperty("name").GetString() == "game-version");
        gameVersion.GetProperty("kind").GetString().Should().Be("Option");
        gameVersion.GetProperty("wireType").GetString().Should().Be("String");
        gameVersion.GetProperty("longName").GetString().Should().Be("--game-version");
        gameVersion.GetProperty("required").GetBoolean().Should().BeTrue();

        Find(commands, "account", "login");
        Find(commands, "commands");

        run.Output.Should().NotMatchRegex("[\u0400-\u04FF]");
    }

    private static JsonElement Find(JsonElement[] commands, params string[] path)
    {
        foreach (var command in commands)
        {
            var actual = command.GetProperty("path").EnumerateArray()
                .Select(segment => segment.GetString()).ToArray();
            if (actual.SequenceEqual(path))
                return command;
        }

        commands.Select(command => string.Join(' ',
                command.GetProperty("path").EnumerateArray().Select(segment => segment.GetString())))
            .Should().Contain(string.Join(' ', path));
        return default;
    }
}
