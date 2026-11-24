using FluentAssertions;

namespace Re.Acceptance.Tests;

/// <summary>A ModLauncher loader, end to end: a person pins NeoForge, installs it, and launches. The
/// loader jar, ForgeWrapper and the installer toolchain are ordinary declared libraries fetched as
/// kernel steps under their publishers' digests; the launch is assembled by ReLib's ModLauncher
/// tier, so this proves the tier the report treated as unproven actually installs and starts through
/// the shipping code — with the installer jar named to ForgeWrapper at a path inside the instance.</summary>
public sealed class NeoForgeJourneyTests
{
    private const string Instance = "neoforged";
    private const string Identity = "Modded_Player";

    private static readonly string Root = $"eco.minecraft/instance/{Instance}";

    [Fact]
    public async Task ANeoForgeInstanceInstallsAndLaunchesThroughForgeWrapper()
    {
        await using var rl = await Launcher.StartAsync(
            Vanilla.Transport()
                .Serve(NeoForge.LoaderUrl, NeoForge.LoaderJar)
                .Serve(NeoForge.WrapperUrl, NeoForge.WrapperJar)
                .Serve(NeoForge.InstallerUrl, NeoForge.InstallerJar),
            [Vanilla.Component(), NeoForge.Component()]);

        var loggedIn = await rl.RunAsync("minecraft", "account", "login", "offline", "--name", Identity);
        (await rl.RunAsync("minecraft", "account", "use", AccountId(loggedIn))).Exit.Should().Be(0);

        var created = await rl.RunAsync(
            "minecraft", "instance", "create", Instance,
            "--game-version", Vanilla.Version,
            "--loader", "neoforge",
            "--loader-version", NeoForge.LoaderVersion);
        created.Exit.Should().Be(0, created.Output + created.Error);
        created.Output.Should().Contain("NeoForge " + NeoForge.LoaderVersion);

        var installed = await rl.RunAsync(
            "minecraft", "instance", "install", Instance, "--allow-sources", "all");
        installed.Exit.Should().Be(0, installed.Output + installed.Error);

        // The installer toolchain is auxiliary — off the classpath but on disk, because ForgeWrapper
        // runs it at launch time. The loader jar is an ordinary classpath library.
        File.Exists(rl.WorldPath(NeoForge.LoaderTarget(Root))).Should().BeTrue(
            "the pinned loader is a declared library, installed like any other");
        File.Exists(rl.WorldPath(NeoForge.InstallerTarget(Root))).Should().BeTrue(
            "ForgeWrapper's installer toolchain is planned onto disk though it never joins -cp");

        var launched = await rl.RunAsync("minecraft", "instance", "launch", Instance, "--allow-launch");

        launched.Exit.Should().Be(0, launched.Output + launched.Error);
        rl.Java.Ran.Should().BeTrue();
        rl.Java.Arguments.Should().Contain(NeoForge.MainClass);
        rl.Java.Arguments.Should().Contain("--add-opens=java.base/java.lang=ALL-UNNAMED");

        // ForgeWrapper is handed the installer jar as a machine path resolved from the instance's
        // libraries area at the process boundary — never a bare token, never a shared location.
        var installerArg = rl.Java.Arguments.Single(argument =>
            argument.StartsWith("-Dforgewrapper.installer=", StringComparison.Ordinal));
        var installerPath = installerArg["-Dforgewrapper.installer=".Length..];
        installerPath.Should().Be(rl.WorldPath(NeoForge.InstallerTarget(Root)),
            "the launch names exactly the installer jar it planned onto disk");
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
