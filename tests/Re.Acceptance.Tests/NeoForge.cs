using System.Text;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Components;
using ReLib.Meta.Abstractions.Libraries;

namespace Re.Acceptance.Tests;

/// <summary>NeoForge, published the way PrismLauncher's meta publishes a ModLauncher loader: the
/// loader jar and ForgeWrapper on the launch classpath, the installer toolchain in mavenFiles kept
/// off the classpath, and ForgeWrapper itself as the main class. The mapper would inject the
/// ModLauncher JVM flags at merge time; this fixture bypasses the mapper (a FixedSource feeds
/// pre-mapped components straight to the engine) so it names those flags itself — the same
/// <c>-Dforgewrapper.installer=${forge_installer_path}</c> the mapper contributes, which the
/// launcher must resolve to the planned installer jar.</summary>
internal static class NeoForge
{
    public const string LoaderVersion = "20.4.251";

    /// <summary>ForgeWrapper's main class: the seam that proves the ModLauncher fragment merged and
    /// the launcher assembled a ForgeWrapper command rather than the game's own.</summary>
    public const string MainClass = "io.github.zekerzhayard.forgewrapper.installer.Main";

    public static readonly byte[] LoaderJar = Encoding.UTF8.GetBytes(
        "ReLauncherEx acceptance fixture: net.neoforged:neoforge:" + LoaderVersion);

    public static readonly byte[] WrapperJar = Encoding.UTF8.GetBytes(
        "ReLauncherEx acceptance fixture: ForgeWrapper");

    public static readonly byte[] InstallerJar = Encoding.UTF8.GetBytes(
        "ReLauncherEx acceptance fixture: net.neoforged:neoforge:" + LoaderVersion + ":installer");

    private const string LoaderCoordinate = "net.neoforged:neoforge:" + LoaderVersion;
    private const string WrapperCoordinate =
        "io.github.zekerzhayard:ForgeWrapper:prism-2026-08-01";
    private const string InstallerCoordinate =
        "net.neoforged:neoforge:" + LoaderVersion + ":installer";

    public static readonly string LoaderUrl =
        "https://maven.neoforged.net/net/neoforged/neoforge/" + LoaderVersion
        + "/neoforge-" + LoaderVersion + ".jar";

    public static readonly string WrapperUrl =
        "https://files.prismlauncher.org/maven/io/github/zekerzhayard/ForgeWrapper/"
        + "prism-2026-08-01/ForgeWrapper-prism-2026-08-01.jar";

    public static readonly string InstallerUrl =
        "https://maven.neoforged.net/net/neoforged/neoforge/" + LoaderVersion
        + "/neoforge-" + LoaderVersion + "-installer.jar";

    /// <summary>Where the installer jar lands under an instance root — the file ForgeWrapper is
    /// pointed at, and therefore the one the launch must both plan onto disk and name.</summary>
    public static string InstallerTarget(string root) =>
        $"{root}/libraries/net/neoforged/neoforge/{LoaderVersion}"
        + $"/neoforge-{LoaderVersion}-installer.jar";

    public static string LoaderTarget(string root) =>
        $"{root}/libraries/net/neoforged/neoforge/{LoaderVersion}"
        + $"/neoforge-{LoaderVersion}.jar";

    private static LibraryEntry Library(string name, string url, byte[] bytes) => new()
    {
        Name = name,
        Url = url,
        Sha1 = Vanilla.Sha1(bytes),
        Size = bytes.Length,
    };

    /// <summary>This loader as the metadata engine merges it: a ModLauncher-tier fragment carrying
    /// the same JVM flags the meta-launcher mapper injects for Forge and NeoForge.</summary>
    public static MetaComponent Component() => new()
    {
        Uid = WellKnownUids.NeoForge,
        Version = LoaderVersion,
        Kind = ComponentKind.Loader,
        Name = "NeoForge",
        Order = 5,
        Fragment = new LaunchFragment
        {
            MainClass = MainClass,
            Tier = LaunchTier.ModLauncher,
            Libraries =
            [
                Library(LoaderCoordinate, LoaderUrl, LoaderJar),
                Library(WrapperCoordinate, WrapperUrl, WrapperJar),
            ],
            InstallerLibraries =
            [
                Library(InstallerCoordinate, InstallerUrl, InstallerJar),
            ],
            JvmArguments =
            [
                RuledArgument.FromValues("--add-opens=java.base/java.lang=ALL-UNNAMED"),
                RuledArgument.FromValues(
                    "-Dforgewrapper.installer=${forge_installer_path}"),
                RuledArgument.FromValues("-Dforgewrapper.minecraft=${client_jar_path}"),
                RuledArgument.FromValues("-Dforgewrapper.librariesDir=${library_directory}"),
            ],
        },
    };
}
