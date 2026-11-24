using System.Text;
using FluentAssertions;
using Re.Kernel;

namespace Re.Acceptance.Tests.Product;

/// <summary>The content-store maintenance vertical a person runs, through the same launcher
/// <c>Program.cs</c> assembles: collect reclaims the blobs nothing installed still names, and only
/// those. A blob a live instance's plan reaches — the game files an import placed — must survive a
/// collection; a stray blob nothing references must not. Collection is a dry run until <c>--yes</c>,
/// so a person sees what it would reclaim before a byte is deleted.</summary>
public sealed class StoreProductTests
{
    private const string Kind = "eco:minecraft/instance";

    private static string Area(string instance, string relative) =>
        $"eco.minecraft/instance/{instance}/{relative}";

    [Fact]
    public async Task CollectReclaimsAnUnreachableBlobAndSparesEveryReachableOne()
    {
        await using var rl = await Launcher.StartAsync(Vanilla.Transport());
        var instance = "collected";
        (await rl.RunAsync(
            "minecraft", "instance", "create", instance, "--game-version", Vanilla.Version))
            .Exit.Should().Be(0);

        var body = Encoding.UTF8.GetBytes("acceptance fixture: the bytes of sodium.jar");
        var url = "https://cdn.modrinth.com/data/sodium/sodium.jar";
        rl.Transport.Serve(url, body);
        var pack = WritePack(rl, "collect.mrpack", Declare("mods/sodium.jar", url, body));
        (await rl.RunAsync(
            "minecraft", "pack", "import", pack, "--instance", instance, "--allow-sources", "all"))
            .Exit.Should().Be(0);

        var modJar = rl.WorldPath(Area(instance, "mods/sodium.jar"));
        System.IO.File.Exists(modJar).Should().BeTrue("the import materialized the pack's download");

        // A stray blob nothing names: admit bytes into the store directly, exactly as an interrupted
        // operation or a superseded generation would leave behind. It has an address but no reference.
        var store = new ContentStore(rl.Workspace.Store);
        var strayPath = Path.Combine(rl.Workspace.Root, "stray-candidate.bin");
        await System.IO.File.WriteAllBytesAsync(
            strayPath, Encoding.UTF8.GetBytes("orphaned bytes no instance ever asked for"));
        var stray = await store.AdmitAsync(strayPath, "sha256", CancellationToken.None);
        store.Has(stray).Should().BeTrue("the stray blob is now held under its own address");
        var reachableBefore = store.Enumerate().Count();

        // A dry run first: it must name the one stray as collectable and delete nothing.
        var dryRun = await rl.RunAsync("minecraft", "store", "collect");
        dryRun.Exit.Should().Be(0, dryRun.Output + dryRun.Error);
        dryRun.Output.Should().Contain("Collectable").And.Contain("1");
        store.Has(stray).Should().BeTrue("a dry run reclaims nothing");
        store.Enumerate().Should().HaveCount(reachableBefore, "a dry run leaves every blob in place");

        // Now with consent: the stray goes, and every blob the instance's plan reaches stays.
        var collected = await rl.RunAsync("minecraft", "store", "collect", "--yes");
        collected.Exit.Should().Be(0, collected.Output + collected.Error);
        store.Has(stray).Should().BeFalse("collect reclaims the blob nothing names");
        System.IO.File.ReadAllBytes(modJar).Should().Equal(
            body, "a reachable game file is never collected, so the instance stays launchable");

        // A second collection is a clean no-op: the store is now exactly its reachable set.
        var again = await rl.RunAsync("minecraft", "store", "collect", "--yes");
        again.Exit.Should().Be(0, again.Output + again.Error);
        again.Output.Should().Contain("nothing to collect");
    }

    // ── mrpack fixture helpers (mirrors PackProductTests) ───────────────────────

    private static string WritePack(Launcher rl, string name, string file)
    {
        var dir = Path.Combine(Path.GetTempPath(), "re-acceptance-store",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        using (var stream = System.IO.File.Create(path))
        using (var archive = new System.IO.Compression.ZipArchive(
                   stream, System.IO.Compression.ZipArchiveMode.Create))
        {
            using var entry = archive.CreateEntry("modrinth.index.json").Open();
            entry.Write(Encoding.UTF8.GetBytes(Index([file])));
        }

        return path;
    }

    private static string Index(string[] files) =>
        $$"""
        {
          "formatVersion": 1,
          "game": "minecraft",
          "versionId": "1.2.3",
          "name": "Test Pack",
          "files": [{{string.Join(",", files)}}],
          "dependencies": {
            "minecraft": "1.20.1",
            "fabric-loader": "0.15.11"
          }
        }
        """;

    private static string Declare(string path, string url, byte[] body)
    {
        var sha512 = Convert.ToHexStringLower(
            System.Security.Cryptography.SHA512.HashData(body));
        return $$"""
        {
          "path": "{{path}}",
          "hashes": { "sha512": "{{sha512}}" },
          "downloads": ["{{url}}"],
          "fileSize": {{body.Length}}
        }
        """;
    }
}
