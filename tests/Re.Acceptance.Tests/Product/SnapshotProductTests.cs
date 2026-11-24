using FluentAssertions;

namespace Re.Acceptance.Tests.Product;

/// <summary>The snapshot vertical a person runs through the same launcher <c>Program.cs</c>
/// assembles: capture an instance's user-owned storage into content-addressed blobs, list what was
/// captured, and restore it. A restore overwrites current files and is gated by <c>--yes</c>; it
/// takes a snapshot of the present state first, so it is itself reversible, and it never writes past
/// the instance's own sealed subtrees.</summary>
public sealed class SnapshotProductTests
{
    private static string Area(string instance, string relative) =>
        $"eco.minecraft/instance/{instance}/{relative}";

    private static async Task<Launcher> InstanceWithDataAsync(string instance)
    {
        var rl = await Launcher.StartAsync();
        (await rl.RunAsync("minecraft", "instance", "create", instance, "--game-version", Vanilla.Version))
            .Exit.Should().Be(0);
        Seed(rl.WorldPath(Area(instance, "saves/world/level.dat")), "original-world");
        Seed(rl.WorldPath(Area(instance, "config/mod.cfg")), "original-config");
        return rl;
    }

    private static void Seed(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    [Fact]
    public async Task DescribeReportsTheSealedCoverageThroughTheGenericVerb()
    {
        await using var rl = await InstanceWithDataAsync("described");

        var described = await rl.RunAsync(
            "snapshot", "describe", "described", "--kind", "eco:minecraft/instance");

        described.Exit.Should().Be(0, described.Output + described.Error);
        described.Output.Should()
            .Contain("eco.minecraft/instance/described/saves")
            .And.Contain("eco.minecraft/instance/described/config")
            .And.Contain("mods — publisher-managed content")
            .And.Contain("yes (byte-exact)");
    }

    [Fact]
    public async Task CreateAndListDefaultToTheSelectedInstanceWhenOmitted()
    {
        await using var rl = await InstanceWithDataAsync("selected-default");

        var created = await rl.RunAsync("minecraft", "snapshot", "create", "--label", "defaulted");
        var listed = await rl.RunAsync("minecraft", "snapshot", "list");

        created.Exit.Should().Be(0, created.Output + created.Error);
        created.Output.Should().Contain("selected-default");
        listed.Exit.Should().Be(0, listed.Output + listed.Error);
        listed.Output.Should().Contain("defaulted");
    }

    [Fact]
    public async Task CreateCapturesUserDataAndListShowsIt()
    {
        await using var rl = await InstanceWithDataAsync("backed");

        var created = await rl.RunAsync("minecraft", "snapshot", "create", "backed", "--label", "first");
        var listed = await rl.RunAsync("minecraft", "snapshot", "list", "backed");

        created.Exit.Should().Be(0, created.Output + created.Error);
        created.Output.Should().Contain("Files").And.Contain("2");
        listed.Exit.Should().Be(0, listed.Output + listed.Error);
        listed.Output.Should().Contain("first");
    }

    [Fact]
    public async Task RestoreRefusesWithoutConfirmationAndReachesNothing()
    {
        await using var rl = await InstanceWithDataAsync("guarded");
        var id = await SnapshotIdAsync(rl, "guarded");
        File.WriteAllText(rl.WorldPath(Area("guarded", "saves/world/level.dat")), "changed");

        var refused = await rl.RunAsync("minecraft", "snapshot", "restore", id, "guarded");

        refused.Exit.Should().Be(1);
        refused.Output.Should().Contain("--yes");
        File.ReadAllText(rl.WorldPath(Area("guarded", "saves/world/level.dat")))
            .Should().Be("changed", "a refused restore writes nothing");
    }

    [Fact]
    public async Task RestoreOverwritesChangedFilesRecreatesDeletedOnesAndKeepsNewOnes()
    {
        await using var rl = await InstanceWithDataAsync("rolled");
        var id = await SnapshotIdAsync(rl, "rolled");

        File.WriteAllText(rl.WorldPath(Area("rolled", "saves/world/level.dat")), "corrupted");
        File.Delete(rl.WorldPath(Area("rolled", "config/mod.cfg")));
        Seed(rl.WorldPath(Area("rolled", "saves/world/added.txt")), "added-after");

        var restored = await rl.RunAsync("minecraft", "snapshot", "restore", id, "rolled", "--yes");

        restored.Exit.Should().Be(0, restored.Output + restored.Error);
        File.ReadAllText(rl.WorldPath(Area("rolled", "saves/world/level.dat")))
            .Should().Be("original-world", "a changed file is put back exactly");
        File.ReadAllText(rl.WorldPath(Area("rolled", "config/mod.cfg")))
            .Should().Be("original-config", "a deleted file is recreated from the snapshot");
        File.ReadAllText(rl.WorldPath(Area("rolled", "saves/world/added.txt")))
            .Should().Be("added-after", "a file added since the snapshot is left in place");

        // The restore recorded a reversible safety snapshot of the pre-restore state.
        var listed = await rl.RunAsync("minecraft", "snapshot", "list", "rolled");
        listed.Output.Should().Contain("automatic pre-restore");
    }

    [Fact]
    public async Task DeleteForgetsARestorePointOnlyAfterConfirmation()
    {
        await using var rl = await InstanceWithDataAsync("pruned");
        var id = await SnapshotIdAsync(rl, "pruned");

        var refused = await rl.RunAsync("minecraft", "snapshot", "delete", id, "pruned");
        refused.Exit.Should().Be(1);
        refused.Output.Should().Contain("--yes");
        (await rl.RunAsync("minecraft", "snapshot", "list", "pruned")).Output.Should().Contain(id);

        var deleted = await rl.RunAsync("minecraft", "snapshot", "delete", id, "pruned", "--yes");
        deleted.Exit.Should().Be(0, deleted.Output + deleted.Error);
        (await rl.RunAsync("minecraft", "snapshot", "list", "pruned")).Output.Should().NotContain(id);
    }

    private static async Task<string> SnapshotIdAsync(Launcher rl, string instance)
    {
        var created = await rl.RunAsync("minecraft", "snapshot", "create", instance);
        created.Exit.Should().Be(0, created.Output + created.Error);
        var listed = await rl.RunAsync("minecraft", "snapshot", "list", instance);
        var match = System.Text.RegularExpressions.Regex.Match(
            listed.Output, @"\d{8}-\d{6}-[0-9a-f]{4}");
        match.Success.Should().BeTrue(listed.Output);
        return match.Value;
    }
}
