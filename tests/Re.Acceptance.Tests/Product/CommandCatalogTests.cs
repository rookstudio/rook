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
        var launch = Find(commands, "minecraft", "instance", "launch");
        var allowLaunch = launch.GetProperty("params").EnumerateArray().Single(param =>
            param.GetProperty("name").GetString() == "allow-launch");
        allowLaunch.GetProperty("effect").GetString().Should().Be("process");
        launch.GetProperty("execution").GetString().Should().Be("long-running");
        Find(commands, "minecraft", "instance", "install")
            .GetProperty("preflight").GetString()
            .Should().Be("re.product/minecraft.instance.plan");
        Find(commands, "minecraft", "pack", "import")
            .GetProperty("preflight").GetString()
            .Should().Be("re.product/minecraft.pack.inspect");
        Find(commands, "minecraft", "instance", "repair")
            .GetProperty("execution").GetString().Should().Be("long-running");
        Find(commands, "minecraft", "pack", "import")
            .GetProperty("execution").GetString().Should().Be("long-running");
        var play = Find(commands, "minecraft", "play");
        play.GetProperty("execution").GetString().Should().Be("external-handoff");
        Find(commands, "commands").GetProperty("execution").GetString().Should().Be("read-only");
        var yes = play.GetProperty("params").EnumerateArray().Single(param =>
            param.GetProperty("name").GetString() == "yes");
        yes.GetProperty("effect").GetString().Should().Contain("network").And.Contain("process");

        var guiPayloads = new Dictionary<string, string>
        {
            ["re.accounts/account.list"] = "LauncherAccountList",
            ["re.accounts/account.bindings"] = "LauncherAccountBindingsView",
            ["re.product/minecraft.instance.list"] = "LauncherInstanceListView",
            ["re.product/minecraft.java.list"] = "LauncherJavaRuntimeListView",
        };
        foreach (var (id, payloadType) in guiPayloads)
        {
            var matches = commands
                .Where(item => item.GetProperty("id").GetString() == id)
                .ToArray();
            matches.Should().ContainSingle($"catalog must expose '{id}'");
            matches[0].GetProperty("payloadType").GetString().Should().Be(payloadType);
        }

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
