using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Java;
using Re.Vocab.Core;

namespace Re.Acceptance.Tests;

/// <summary>The clean-machine managed-Java story §5 promises, executed: an instance selects managed
/// Java, an install fetches a runtime archive from a declared host, projects it into a confined,
/// content-addressed tree inside the instance, and the launch runs exactly that projected executable.
///
/// <para>Only the network runtime description is substituted - a canned resolver stands in for
/// ReLib's Mojang→Adoptium describe, the one seam that would reach a real vendor. Everything after it
/// is the shipping code: the durable pending/active generation, the reconciliation that fetches under
/// the publisher's digest and projects the tar.gz, the realm that resolves the confined executable
/// target only after the process capability authorized it, and the supervised launch. This is the
/// only place the managed runtime is proven to be materialized and then actually executed, rather
/// than described and trusted.</para></summary>
public sealed class ManagedJavaJourneyTests
{
    private const string Instance = "managed-java";
    private const string Identity = "Managed_Player";
    private const string GenerationId = "0a1b2c3d4e5f60718293a4b5";
    private static readonly string Root = $"eco.minecraft/instance/{Instance}";

    [Fact]
    public async Task AManagedRuntimeIsFetchedProjectedIntoTheInstanceAndLaunched()
    {
        var marker = Path.Combine(
            Path.GetTempPath(), $"re-managed-java-{Guid.NewGuid():n}.txt");
        var runtime = new CannedManagedJava(marker);
        try
        {
            await using var rl = await Launcher.StartAsync(
                Vanilla.Transport().Serve(CannedManagedJava.ArchiveUrl, runtime.Archive),
                [Vanilla.Component()],
                runtime);

            var loggedIn = await rl.RunAsync("minecraft", "account", "login", "offline", "--name", Identity);
            (await rl.RunAsync("minecraft", "account", "use", AccountId(loggedIn))).Exit.Should().Be(0);
            (await rl.RunAsync(
                "minecraft", "instance", "create", Instance, "--game-version", Vanilla.Version))
                .Exit.Should().Be(0);
            (await rl.RunAsync("minecraft", "instance", "use", Instance)).Exit.Should().Be(0);

            // The clean-machine act: no runtime is on disk, so the install has to fetch and project
            // one. It applies the whole instance plan - game and runtime together - and only a full
            // success promotes the pending generation to active.
            var installed = await rl.RunAsync(
                "minecraft", "java", "install", "17", "--allow-sources", "all");

            installed.Exit.Should().Be(0, installed.Output + installed.Error);
            installed.Output.Should().ContainAll("Managed", "17");

            // The runtime is a confined, content-addressed tree inside the instance, holding the
            // executable the launch will name and the manifest beside it - materialized from the
            // archive's bytes, not merely described.
            var executable = rl.WorldPath($"{Root}/runtime/{GenerationId}/bin/java");
            var release = rl.WorldPath($"{Root}/runtime/{GenerationId}/release");
            File.Exists(executable).Should().BeTrue(
                "a managed install projects the fetched archive into a runnable runtime tree");
            File.Exists(release).Should().BeTrue(
                "the runtime manifest is projected beside the executable, not dropped");

            var launched = await rl.RunAsync("minecraft", "instance", "launch", Instance, "--allow-launch");

            launched.Exit.Should().Be(0, launched.Output + launched.Error);
            File.Exists(marker).Should().BeTrue(
                "the launch ran the projected managed runtime, the only java on this machine");
            (await File.ReadAllTextAsync(marker)).Trim().Should().Be(executable,
                "the process the kernel started is the confined target resolved to its real path");
        }
        finally
        {
            if (File.Exists(marker))
                File.Delete(marker);
        }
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

    /// <summary>Stands in for the one seam that reaches a real vendor: it describes a runtime whose
    /// single archive is served by the run's transport under a declared host. The archive is a real
    /// gzip'd tar carrying a runnable <c>bin/java</c> that records the path it was invoked as, so the
    /// launch can be proven to have run the projected executable and no other.</summary>
    private sealed class CannedManagedJava(string markerPath) : IManagedJavaResolver
    {
        public const string ArchiveUrl =
            "https://github.com/adoptium/temurin17-binaries/releases/download/jdk-17.0.10/OpenJDK17.tar.gz";

        public byte[] Archive { get; } = BuildArchive(markerPath);

        public Task<ManagedJavaGeneration> ResolveAsync(
            MinecraftInstance instance,
            CancellationToken ct = default)
        {
            var root = instance.StorageRoot;
            var generationTarget = $"{root}/runtime/{GenerationId}";
            var archiveTarget = $"{root}/runtime-sources/{GenerationId}/0000-runtime.tar.gz";
            var promise = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Archive));
            var generation = new ManagedJavaGeneration(
                "adoptium",
                "temurin-17.0.10+7",
                17,
                GenerationId,
                generationTarget,
                $"{generationTarget}/bin/java",
                0x1ED,
                ManagedJavaRecipeKind.TarGzip,
                1,
                [new SourceDeclaration(
                    "net", "https://github.com/adoptium/", "managed Java runtime")],
                [
                    new ManagedJavaArtifact(
                        ArchiveUrl,
                        "https://github.com/adoptium/",
                        archiveTarget,
                        "OpenJDK17.tar.gz",
                        promise,
                        Archive.Length,
                        Executable: false,
                        UnixMode: null),
                ]);
            return Task.FromResult(generation);
        }

        private static byte[] BuildArchive(string markerPath)
        {
            // A one-leading-component archive so the projection strips "jdk-17/" and lands
            // "bin/java" and "release" at the generation root. The executable records the path it
            // was invoked as - the assertion behind "the launch ran the projected runtime".
            var script = "#!/bin/sh\n"
                + $"printf '%s\\n' \"$0\" > \"{markerPath}\"\n"
                + "exit 0\n";
            using var bytes = new MemoryStream();
            using (var gzip = new GZipStream(bytes, CompressionLevel.SmallestSize, leaveOpen: true))
            using (var tar = new TarWriter(gzip, leaveOpen: true))
            {
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "jdk-17/bin/java")
                {
                    DataStream = new MemoryStream(Encoding.UTF8.GetBytes(script)),
                    Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                        | UnixFileMode.OtherRead | UnixFileMode.OtherExecute,
                });
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "jdk-17/release")
                {
                    DataStream = new MemoryStream(
                        Encoding.UTF8.GetBytes("JAVA_VERSION=\"17.0.10\"\n")),
                });
            }

            return bytes.ToArray();
        }
    }
}
