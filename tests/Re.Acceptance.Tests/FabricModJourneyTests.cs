using FluentAssertions;

namespace Re.Acceptance.Tests;

/// <summary>The claim §6 of the product plan makes, executed: a person pins a loader, adds a mod,
/// and the game they then start reads exactly the mods they asked for.
///
/// <para>Everything between the two command lines is the shipping code. The mods are fetched as
/// ordinary kernel steps from a declared host under the digest the publisher promised, they land in
/// a content-addressed generation rather than in <c>mods/</c>, and the launch has to name that
/// generation to the loader - so this is also the only place the loader is proven to be given a
/// directory that really holds the file, at a path inside the instance it belongs to.</para></summary>
public sealed class FabricModJourneyTests
{
    private const string Instance = "fabric-mods";
    private const string Identity = "Modded_Player";

    private static readonly string Root = $"eco.minecraft/instance/{Instance}";

    [Fact]
    public async Task AnAddedModIsFetchedIntoAGenerationTheLaunchNamesToTheLoader()
    {
        await using var rl = await Launcher.StartAsync(
            Vanilla.Transport()
                .Serve(Fabric.LoaderUrl, Fabric.LoaderJar)
                .Serve(Sodium.VersionsUrl, Sodium.Versions)
                .Serve(Sodium.Url, Sodium.Jar),
            [Vanilla.Component(), Fabric.Component()]);

        var loggedIn = await rl.RunAsync("minecraft", "account", "login", "offline", "--name", Identity);
        (await rl.RunAsync("minecraft", "account", "use", AccountId(loggedIn))).Exit.Should().Be(0);

        var created = await rl.RunAsync(
            "minecraft", "instance", "create", Instance,
            "--game-version", Vanilla.Version,
            "--loader", "fabric",
            "--loader-version", Fabric.LoaderVersion);
        created.Exit.Should().Be(0, created.Output + created.Error);

        var installed = await rl.RunAsync(
            "minecraft", "instance", "install", Instance, "--allow-sources", "all");
        installed.Exit.Should().Be(0, installed.Output + installed.Error);
        File.Exists(rl.WorldPath(Fabric.LoaderTarget(Root))).Should().BeTrue(
            "the pinned loader is an ordinary declared library, installed like any other");

        // A loader with nothing added names no mods at all: the flag is about a generation that
        // exists, never about a directory that merely might.
        var plain = await rl.RunAsync("minecraft", "instance", "launch", Instance, "--allow-launch");
        plain.Exit.Should().Be(0, plain.Output + plain.Error);
        rl.Java.Arguments.Should().Contain(Fabric.MainClass);
        rl.Java.Arguments.Should().NotContain(argument =>
            argument.StartsWith("-Dfabric.addMods", StringComparison.Ordinal));

        var added = await rl.RunAsync("minecraft", "mod", "add", Instance, "sodium");

        added.Exit.Should().Be(0, added.Output + added.Error);
        var listed = await rl.RunAsync("minecraft", "mod", "list", Instance);
        listed.Exit.Should().Be(0, listed.Output + listed.Error);
        listed.Output.Should().Contain("modrinth:sodium").And.Contain("enabled");

        var launched = await rl.RunAsync("minecraft", "instance", "launch", Instance, "--allow-launch");

        launched.Exit.Should().Be(0, launched.Output + launched.Error);
        rl.Java.Ran.Should().BeTrue();
        rl.Java.Arguments.Should().Contain(Fabric.MainClass);

        // The loader reads its mods directory from the game directory, so a generation anywhere else
        // has to be named to it. The name is resolved from a realm target to a machine path at the
        // process boundary, which is why this asserts on a real directory rather than on a string the
        // plan chose.
        var argument = rl.Java.Arguments.Single(candidate =>
            candidate.StartsWith("-Dfabric.addMods=", StringComparison.Ordinal));
        var generation = argument["-Dfabric.addMods=".Length..];

        generation.Should().StartWith(
            rl.WorldPath(Root),
            "a launch is pointed inside the instance it converges, never at a shared or absolute place");
        Directory.Exists(generation).Should().BeTrue(
            "the loader is pointed at a directory that exists, not at a promise of one");
        Directory.GetFiles(generation).Select(Path.GetFileName).Should().Equal(
            [Sodium.FileName],
            "a generation is complete: it holds the mods that were asked for and nothing else");
        File.ReadAllBytes(Path.Combine(generation, Sodium.FileName)).Should().Equal(
            Sodium.Jar,
            "the bytes are the ones the publisher promised, materialized from the content store");

        // Removing a mod cannot delete the jar: nothing in an apply removes a file, which is exactly
        // why a generation is a whole directory rather than a folder that grows and shrinks. The
        // honest version of removal is a new generation that never contained it, and the launch has
        // to follow that generation rather than the one it used a moment ago.
        var removed = await rl.RunAsync("minecraft", "mod", "remove", Instance, "sodium");
        removed.Exit.Should().Be(0, removed.Output + removed.Error);
        (await rl.RunAsync("minecraft", "mod", "list", Instance)).Output.Should().NotContain("modrinth:sodium");

        var afterRemoval = await rl.RunAsync("minecraft", "instance", "launch", Instance, "--allow-launch");

        afterRemoval.Exit.Should().Be(0, afterRemoval.Output + afterRemoval.Error);
        rl.Java.Arguments.Should().NotContain(candidate =>
            candidate.StartsWith("-Dfabric.addMods", StringComparison.Ordinal));
        Directory.GetFiles(generation).Select(Path.GetFileName).Should().Equal(
            [Sodium.FileName],
            "the generation the previous launch used is immutable: removing a mod leaves it alone");
    }

    [Fact]
    public async Task AnUpdateFollowsThePublisherToANewGenerationAndTheOldOneIsLeftAlone()
    {
        await using var rl = await Launcher.StartAsync(
            Vanilla.Transport()
                .Serve(Fabric.LoaderUrl, Fabric.LoaderJar)
                .Serve(Sodium.VersionsUrl, Sodium.Versions)
                .Serve(Sodium.Url, Sodium.Jar)
                .Serve(Sodium.NewerUrl, Sodium.NewerJar),
            [Vanilla.Component(), Fabric.Component()]);

        var loggedIn = await rl.RunAsync("minecraft", "account", "login", "offline", "--name", Identity);
        (await rl.RunAsync("minecraft", "account", "use", AccountId(loggedIn))).Exit.Should().Be(0);
        (await rl.RunAsync(
            "minecraft", "instance", "create", Instance,
            "--game-version", Vanilla.Version,
            "--loader", "fabric",
            "--loader-version", Fabric.LoaderVersion)).Exit.Should().Be(0);
        (await rl.RunAsync("minecraft", "instance", "install", Instance, "--allow-sources", "all"))
            .Exit.Should().Be(0);
        (await rl.RunAsync("minecraft", "mod", "add", Instance, "sodium")).Exit.Should().Be(0);

        // The generation the add resolved holds exactly the version published at that moment.
        var beforeLaunch = await rl.RunAsync("minecraft", "instance", "launch", Instance, "--allow-launch");
        beforeLaunch.Exit.Should().Be(0, beforeLaunch.Output + beforeLaunch.Error);
        var beforeGeneration = ModGeneration(rl);
        Directory.GetFiles(beforeGeneration).Select(Path.GetFileName).Should().Equal(
            [Sodium.FileName]);

        // The publisher ships a newer release. Nothing changes until an update is asked for: a
        // resolved lock is a decision, never a background drift.
        rl.Transport.Replace(Sodium.VersionsUrl, Sodium.VersionsWithUpdate);

        var updated = await rl.RunAsync("minecraft", "mod", "update", Instance, "--mod", "sodium");

        updated.Exit.Should().Be(0, updated.Output + updated.Error);
        var afterLaunch = await rl.RunAsync("minecraft", "instance", "launch", Instance, "--allow-launch");
        afterLaunch.Exit.Should().Be(0, afterLaunch.Output + afterLaunch.Error);
        var afterGeneration = ModGeneration(rl);

        afterGeneration.Should().NotBe(beforeGeneration,
            "an update that changed the resolved file changed the immutable generation it lands in");
        Directory.GetFiles(afterGeneration).Select(Path.GetFileName).Should().Equal(
            [Sodium.NewerFileName],
            "the launch now names the generation holding the version the publisher promised");
        File.ReadAllBytes(Path.Combine(afterGeneration, Sodium.NewerFileName)).Should().Equal(
            Sodium.NewerJar);
        Directory.GetFiles(beforeGeneration).Select(Path.GetFileName).Should().Equal(
            [Sodium.FileName],
            "the generation the first launch used is immutable: an update leaves it whole");
    }

    [Fact]
    public async Task TwoInstancesThatAddTheSameModHoldOneBlobInTheStore()
    {
        await using var rl = await Launcher.StartAsync(
            Vanilla.Transport()
                .Serve(Fabric.LoaderUrl, Fabric.LoaderJar)
                .Serve(Sodium.VersionsUrl, Sodium.Versions)
                .Serve(Sodium.Url, Sodium.Jar),
            [Vanilla.Component(), Fabric.Component()]);

        var loggedIn = await rl.RunAsync("minecraft", "account", "login", "offline", "--name", Identity);
        (await rl.RunAsync("minecraft", "account", "use", AccountId(loggedIn))).Exit.Should().Be(0);

        var first = await AddSodiumInstanceAsync(rl, "cas-one");
        var second = await AddSodiumInstanceAsync(rl, "cas-two");

        // Two instances, two independent generations, two names for the file - each holding the
        // bytes the publisher promised.
        first.Should().NotBe(second, "each instance materializes into its own generation path");
        File.ReadAllBytes(first).Should().Equal(Sodium.Jar);
        File.ReadAllBytes(second).Should().Equal(Sodium.Jar);

        // The store holds those bytes once. Its layout is content-addressed - one file per digest -
        // so a second instance materializing the same mod adds a name, never a blob. This is the
        // shared CAS: the proof is that exactly one object under the store's sha512 tree carries
        // sodium's bytes, no matter how many instances point at it.
        var blobs = Directory.EnumerateFiles(
                Path.Combine(rl.Workspace.Store, "sha512"), "*", SearchOption.AllDirectories)
            .Where(blob => File.ReadAllBytes(blob).AsSpan().SequenceEqual(Sodium.Jar))
            .ToList();
        blobs.Should().ContainSingle(
            "identical mod bytes are one blob in the shared store, however many instances hold them");
    }

    /// <summary>Creates a Fabric instance, adds sodium, launches it once, and returns the absolute
    /// path of the materialized mod file inside that instance's generation.</summary>
    private static async Task<string> AddSodiumInstanceAsync(Launcher rl, string instance)
    {
        (await rl.RunAsync(
            "minecraft", "instance", "create", instance,
            "--game-version", Vanilla.Version,
            "--loader", "fabric",
            "--loader-version", Fabric.LoaderVersion)).Exit.Should().Be(0);
        (await rl.RunAsync("minecraft", "instance", "install", instance, "--allow-sources", "all"))
            .Exit.Should().Be(0);
        (await rl.RunAsync("minecraft", "mod", "add", instance, "sodium")).Exit.Should().Be(0);
        var launched = await rl.RunAsync("minecraft", "instance", "launch", instance, "--allow-launch");
        launched.Exit.Should().Be(0, launched.Output + launched.Error);
        var generation = rl.Java.Arguments.Single(candidate =>
            candidate.StartsWith("-Dfabric.addMods=", StringComparison.Ordinal))
            ["-Dfabric.addMods=".Length..];
        return Path.Combine(generation, Sodium.FileName);
    }

    /// <summary>The mods directory the last launch named to the loader, resolved from its
    /// <c>-Dfabric.addMods</c> argument.</summary>
    private static string ModGeneration(Launcher rl)
    {
        var argument = rl.Java.Arguments.Single(candidate =>
            candidate.StartsWith("-Dfabric.addMods=", StringComparison.Ordinal));
        return argument["-Dfabric.addMods=".Length..];
    }

    private static string AccountId(Launcher.Run run)
    {
        run.Exit.Should().Be(0, run.Output + run.Error);
        return run.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .First(line => line.Contains("offline:", StringComparison.Ordinal))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Last();
    }
}
