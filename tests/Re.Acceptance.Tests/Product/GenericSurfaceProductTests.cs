using FluentAssertions;

namespace Re.Acceptance.Tests.Product;

/// <summary>The generic inspection surface over the production launcher: settings and containment
/// come from the Minecraft ecosystem through the same verbs a GUI or third-party tool would use,
/// and <c>kinds</c> names the opaque subject kind in one place.</summary>
public sealed class GenericSurfaceProductTests
{
    [Fact]
    public async Task PresentContainAndKindsDescribeTheMinecraftInstance()
    {
        await using var rl = await Launcher.StartAsync();
        (await rl.RunAsync("minecraft", "instance", "create", "surface", "--game-version", Vanilla.Version))
            .Exit.Should().Be(0);

        var present = await rl.RunAsync(
            "present", "surface", "--kind", "eco:minecraft/instance");
        var contain = await rl.RunAsync(
            "contain", "surface", "--kind", "eco:minecraft/instance");
        var kinds = await rl.RunAsync("kinds");

        present.Exit.Should().Be(0, present.Output + present.Error);
        present.Output.Should()
            .Contain("Settings: surface")
            .And.Contain("maxMemoryMiB")
            .And.Contain("read-only");
        contain.Exit.Should().Be(0, contain.Output + contain.Error);
        contain.Output.Should()
            .Contain("Writable roots: surface")
            .And.Contain("Sealed subtrees")
            .And.Contain("minecraft-user-saves");
        kinds.Exit.Should().Be(0, kinds.Output + kinds.Error);
        kinds.Output.Should()
            .Contain("eco:minecraft/instance")
            .And.Contain("settings")
            .And.Contain("described");
    }

    [Fact]
    public async Task RenameKeepsTheIdAndTheDisplayNameStillReachesTheInstance()
    {
        await using var rl = await Launcher.StartAsync();
        (await rl.RunAsync("minecraft", "instance", "create", "original", "--game-version", Vanilla.Version))
            .Exit.Should().Be(0);
        var saved = rl.WorldPath("eco.minecraft/instance/original/saves/world/level.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
        File.WriteAllText(saved, "save-data");

        var renamed = await rl.RunAsync("minecraft", "instance", "rename", "original", "Renamed Pack");
        var shown = await rl.RunAsync("minecraft", "instance", "show", "Renamed Pack");
        var deleted = await rl.RunAsync("minecraft", "instance", "delete", "Renamed Pack", "--yes");

        renamed.Exit.Should().Be(0, renamed.Output + renamed.Error);
        renamed.Output.Should().Contain("Renamed Pack").And.Contain("Selected");
        shown.Exit.Should().Be(0, shown.Output + shown.Error);
        shown.Output.Should().Contain("Id:").And.Contain("original");
        deleted.Exit.Should().Be(0, deleted.Output + deleted.Error);
        deleted.Output.Should().Contain("original");
        File.Exists(saved).Should().BeFalse("deletion removes the instance's files");
        Directory.Exists(rl.WorldPath("eco.minecraft/instance/original")).Should().BeFalse();
    }

    [Fact]
    public async Task PresentJsonCarriesTheTypedSettings()
    {
        await using var rl = await Launcher.StartAsync();
        (await rl.RunAsync("minecraft", "instance", "create", "json", "--game-version", Vanilla.Version))
            .Exit.Should().Be(0);

        var present = await rl.RunAsync(
            "present", "json", "--kind", "eco:minecraft/instance", "--json");

        present.Exit.Should().Be(0, present.Output + present.Error);
        present.Output.Should().Contain("\"settings\"").And.Contain("maxMemoryMiB");
    }
}
