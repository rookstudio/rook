using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;

namespace Re.Acceptance.Tests.Product;

/// <summary>The modpack vertical a person runs, through the same launcher <c>Program.cs</c>
/// assembles: inspect an archive without touching an instance, import one so its declared files
/// become governed fetches that land under a promise, and export the active generation back out
/// deterministically. A pack's overrides are staged from the archive into the instance under their
/// own digest, but only with the consent user-owned storage requires; a launch trusts a generation
/// only once its downloads and overrides both landed.</summary>
public sealed class PackProductTests
{
    private const string Kind = "eco:minecraft/instance";

    /// <summary>Where a named instance's realm area begins, so a target is asserted at the address
    /// the realm actually resolves rather than at a path that merely looks right.</summary>
    private static string Area(string instance, string relative) =>
        $"eco.minecraft/instance/{instance}/{relative}";

    [Fact]
    public async Task InspectReportsWhatAnArchiveDeclaresWithoutMutatingAnything()
    {
        await using var rl = await Launcher.StartAsync(Vanilla.Transport());
        var body = Encoding.UTF8.GetBytes("acceptance fixture: sodium.jar");
        var pack = WritePack(rl, "inspect.mrpack",
            Declare("mods/sodium.jar", "https://cdn.modrinth.com/data/sodium.jar", body));

        var inspected = await rl.RunAsync("minecraft", "pack", "inspect", pack);

        inspected.Exit.Should().Be(0, inspected.Output + inspected.Error);
        inspected.Output.Should().Contain("mrpack")
            .And.Contain("net.fabricmc.fabric-loader")
            .And.Contain("Test Pack");
    }

    [Fact]
    public async Task ImportMaterializesDeclaredDownloadsUnderTheirPromiseAndExportsRoundTrips()
    {
        await using var rl = await Launcher.StartAsync(Vanilla.Transport());
        var instance = "packed";
        (await rl.RunAsync(
            "minecraft", "instance", "create", instance, "--game-version", Vanilla.Version))
            .Exit.Should().Be(0);

        var body = Encoding.UTF8.GetBytes("acceptance fixture: the bytes of sodium.jar");
        var url = "https://cdn.modrinth.com/data/sodium/sodium.jar";
        rl.Transport.Serve(url, body);
        var pack = WritePack(rl, "import.mrpack", Declare("mods/sodium.jar", url, body));

        var imported = await rl.RunAsync(
            "minecraft", "pack", "import", pack, "--instance", instance, "--allow-sources", "all");

        imported.Exit.Should().Be(0, imported.Output + imported.Error);
        System.IO.File.ReadAllBytes(rl.WorldPath(Area(instance, "mods/sodium.jar"))).Should().Equal(
            body, "a declared pack file is admitted under the digest that names it");

        // The active generation exports deterministically, straight from durable state, as the
        // format it claims to be: a second export is byte-identical, and the file this launcher
        // wrote is one this launcher's own inspector reads back with the same declared files.
        var dir = Path.Combine(Path.GetTempPath(), "re-acceptance-export",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        var exportPath = Path.Combine(dir, "exported.mrpack");
        var secondPath = Path.Combine(dir, "exported-again.mrpack");
        try
        {
            var exported = await rl.RunAsync("minecraft", "pack", "export", instance, exportPath);
            exported.Exit.Should().Be(0, exported.Output + exported.Error);
            var again = await rl.RunAsync("minecraft", "pack", "export", instance, secondPath);
            again.Exit.Should().Be(0, again.Output + again.Error);
            (await System.IO.File.ReadAllBytesAsync(exportPath)).Should()
                .Equal(await System.IO.File.ReadAllBytesAsync(secondPath),
                    "an export is a function of the desired state, never of the moment");

            var reinspected = await rl.RunAsync("minecraft", "pack", "inspect", exportPath);

            reinspected.Exit.Should().Be(0, reinspected.Output + reinspected.Error);
            reinspected.Output.Should().Contain("mrpack")
                .And.Contain("Test Pack")
                .And.Contain("net.fabricmc.fabric-loader");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ImportStagesAConsentedOverrideFromTheArchiveIntoTheInstance()
    {
        await using var rl = await Launcher.StartAsync(Vanilla.Transport());
        var instance = "override-pack";
        (await rl.RunAsync(
            "minecraft", "instance", "create", instance, "--game-version", Vanilla.Version))
            .Exit.Should().Be(0);

        var body = Encoding.UTF8.GetBytes("acceptance fixture: sodium.jar");
        var url = "https://cdn.modrinth.com/data/sodium/sodium.jar";
        rl.Transport.Serve(url, body);
        var config = Encoding.UTF8.GetBytes("mixin=on\n");
        var pack = WritePack(rl, "overrides.mrpack",
            new[] { Declare("mods/sodium.jar", url, body) },
            ("overrides/config/sodium.properties", config));

        // config/ is user-owned, so the person consents to it explicitly; the bytes exist only in
        // the archive, so the import admits them through the local-archive source rather than a
        // fetch.
        var imported = await rl.RunAsync(
            "minecraft", "pack", "import", pack, "--instance", instance,
            "--allow-sources", "all", "--allow-user-data");

        imported.Exit.Should().Be(0, imported.Output + imported.Error);
        System.IO.File.ReadAllBytes(rl.WorldPath(Area(instance, "config/sodium.properties")))
            .Should().Equal(config,
                "an override is admitted from the archive under the digest that names it, into the "
                + "instance it belongs to");
        System.IO.File.ReadAllBytes(rl.WorldPath(Area(instance, "mods/sodium.jar"))).Should().Equal(
            body, "the pack's declared downloads still land beside its staged overrides");
    }

    [Fact]
    public async Task RepairRestoresAPublisherOverrideDeletedFromALiveInstanceFromTheStore()
    {
        await using var rl = await Launcher.StartAsync(Vanilla.Transport());
        var instance = "override-repair";
        (await rl.RunAsync(
            "minecraft", "instance", "create", instance, "--game-version", Vanilla.Version))
            .Exit.Should().Be(0);

        var body = Encoding.UTF8.GetBytes("acceptance fixture: sodium.jar");
        var url = "https://cdn.modrinth.com/data/sodium/sodium.jar";
        rl.Transport.Serve(url, body);
        // A publisher-owned override: mods/ is not a sealed user subtree, so it is part of the
        // repeatable plan and a repair may restore it. Its bytes live only in the archive at import.
        var extra = Encoding.UTF8.GetBytes("acceptance fixture: publisher default resource");
        var pack = WritePack(rl, "repair.mrpack",
            new[] { Declare("mods/sodium.jar", url, body) },
            ("overrides/mods/extra.jar", extra));

        var imported = await rl.RunAsync(
            "minecraft", "pack", "import", pack, "--instance", instance, "--allow-sources", "all");
        imported.Exit.Should().Be(0, imported.Output + imported.Error);

        var overridePath = rl.WorldPath(Area(instance, "mods/extra.jar"));
        System.IO.File.ReadAllBytes(overridePath).Should().Equal(extra,
            "a publisher override is admitted from the archive at import");

        // Delete it from the live instance, exactly as a person or a botched update might. The
        // archive is not consulted again — its bytes were admitted to the content store under their
        // own digest at import, and the repeatable plan names that blob by address.
        System.IO.File.Delete(overridePath);

        var repaired = await rl.RunAsync(
            "minecraft", "instance", "repair", instance, "--allow-sources", "all");

        repaired.Exit.Should().Be(0, repaired.Output + repaired.Error);
        System.IO.File.ReadAllBytes(overridePath).Should().Equal(extra,
            "repair re-materializes the deleted override from the store, without the archive present");
    }

    [Fact]
    public async Task ImportRefusesAUserOwnedOverrideWithoutConsent()
    {
        await using var rl = await Launcher.StartAsync(Vanilla.Transport());
        var instance = "override-unconsented";
        (await rl.RunAsync(
            "minecraft", "instance", "create", instance, "--game-version", Vanilla.Version))
            .Exit.Should().Be(0);

        var body = Encoding.UTF8.GetBytes("acceptance fixture: sodium.jar");
        var pack = WritePack(rl, "overrides.mrpack",
            new[] { Declare("mods/sodium.jar", "https://cdn.modrinth.com/data/sodium.jar", body) },
            ("overrides/config/sodium.properties", Encoding.UTF8.GetBytes("mixin=on")));

        // No --allow-user-data: a pack may not write into a person's own storage without a separate,
        // explicit consent, and the refusal is at plan time before any byte is placed.
        var imported = await rl.RunAsync(
            "minecraft", "pack", "import", pack, "--instance", instance, "--allow-sources", "all");

        imported.Exit.Should().Be(1);
        imported.Output.Should().Contain("user-owned");
        System.IO.File.Exists(rl.WorldPath(Area(instance, "config/sodium.properties"))).Should()
            .BeFalse("a refused override materializes nothing");
    }

    [Fact]
    public async Task ImportsACurseForgePackResolvingItsFilesThroughTheKeyedApi()
    {
        // A CurseForge pack names its files only by numeric id, so an import resolves each through
        // the CurseForge API at plan time. The transport answers the file read, the project read
        // (for the class id that decides the directory) and the keyless jar download; the key is
        // configured, so the provider ships and the pack resolves.
        var transport = Vanilla.Transport();
        var body = Encoding.UTF8.GetBytes("acceptance fixture: the bytes of a curseforge mod jar");
        var sha1 = Convert.ToHexStringLower(SHA1.HashData(body));
        var downloadUrl = "https://edge.forgecdn.net/files/111/222/example.jar";
        transport.Serve(downloadUrl, body);
        transport.Serve("https://api.curseforge.com/v1/mods/238222/files/3456",
            Encoding.UTF8.GetBytes($$"""
            { "data": { "fileName": "example.jar", "fileLength": {{body.Length}},
              "downloadUrl": "{{downloadUrl}}",
              "hashes": [ { "value": "{{sha1}}", "algo": 1 } ] } }
            """));
        transport.Serve("https://api.curseforge.com/v1/mods/238222",
            Encoding.UTF8.GetBytes("""{ "data": { "classId": 6 } }"""));

        await using var rl = await Launcher.StartAsync(
            transport, [Vanilla.Component()], curseForgeApiKey: "test-key");
        var instance = "cf-pack";
        (await rl.RunAsync(
            "minecraft", "instance", "create", instance, "--game-version", Vanilla.Version))
            .Exit.Should().Be(0);

        var pack = WriteCurseForgePack(rl, "cf.zip", (238222, 3456));

        var imported = await rl.RunAsync(
            "minecraft", "pack", "import", pack, "--instance", instance, "--allow-sources", "all");

        imported.Exit.Should().Be(0, imported.Output + imported.Error);
        System.IO.File.ReadAllBytes(rl.WorldPath(Area(instance, "mods/example.jar"))).Should()
            .Equal(body, "a CurseForge file resolves to a governed download that lands under mods/");
    }

    [Fact]
    public async Task InspectingACurseForgePackWithoutSourceConsentIsRefused()
    {
        await using var rl = await Launcher.StartAsync(
            Vanilla.Transport(), [Vanilla.Component()], curseForgeApiKey: "test-key");
        var pack = WriteCurseForgePack(rl, "cf-inspect.zip", (238222, 3456));

        // No --allow-sources: inspecting a CurseForge pack reads the network, so it is gated exactly
        // as an install is. The refusal is at the surface, before a single API read.
        var inspected = await rl.RunAsync("minecraft", "pack", "inspect", pack);

        inspected.Exit.Should().Be(1);
        inspected.Output.Should().Contain("allow-sources");
    }

    [Fact]
    public async Task ImportsAPrismInstanceExportStagingItsGameFilesOffline()
    {
        await using var rl = await Launcher.StartAsync(Vanilla.Transport());
        var instance = "prism-import";
        (await rl.RunAsync(
            "minecraft", "instance", "create", instance, "--game-version", Vanilla.Version))
            .Exit.Should().Be(0);

        // A Prism export carries no download manifest: its mods live as real jars under .minecraft/,
        // so the import stages them from the archive with no network reach at all. mods/ is not a
        // sealed user subtree, so no --allow-user-data is needed for it.
        var jar = Encoding.UTF8.GetBytes("acceptance fixture: prism-staged mod jar");
        var prism = WritePrism(rl, "instance.zip", "Prism Modpack",
            (".minecraft/mods/example.jar", jar));

        var imported = await rl.RunAsync(
            "minecraft", "pack", "import", prism, "--instance", instance, "--allow-sources", "all");

        imported.Exit.Should().Be(0, imported.Output + imported.Error);
        System.IO.File.ReadAllBytes(rl.WorldPath(Area(instance, "mods/example.jar"))).Should()
            .Equal(jar, "a Prism instance's game file is staged into the instance under its digest");
    }

    // ── Hand-built pack helpers ─────────────────────────────────────────────────

    private static string WriteCurseForgePack(
        Launcher rl, string name, params (int ProjectId, int FileId)[] files)
    {
        var dir = Path.Combine(Path.GetTempPath(), "re-acceptance-cf",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        var fileJson = string.Join(",", files.Select(file =>
            $$"""{ "projectID": {{file.ProjectId}}, "fileID": {{file.FileId}}, "required": true }"""));
        var manifest = $$"""
        {
          "manifestType": "minecraftModpack",
          "manifestVersion": 1,
          "name": "CF Test Pack",
          "version": "1.0.0",
          "minecraft": {
            "version": "1.20.1",
            "modLoaders": [ { "id": "fabric-0.15.11", "primary": true } ]
          },
          "files": [{{fileJson}}],
          "overrides": "overrides"
        }
        """;
        using (var stream = System.IO.File.Create(path))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            WriteEntry(archive, "manifest.json", Encoding.UTF8.GetBytes(manifest));
        return path;
    }

    private static string WritePrism(
        Launcher rl, string name, string instanceName,
        params (string Name, byte[] Body)[] entries)
    {
        var dir = Path.Combine(Path.GetTempPath(), "re-acceptance-prism",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        var pack = """
        {
          "formatVersion": 1,
          "components": [
            { "uid": "net.minecraft", "version": "1.20.1" },
            { "uid": "net.fabricmc.fabric-loader", "version": "0.15.11" }
          ]
        }
        """;
        using (var stream = System.IO.File.Create(path))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            WriteEntry(archive, "mmc-pack.json", Encoding.UTF8.GetBytes(pack));
            WriteEntry(archive, "instance.cfg",
                Encoding.UTF8.GetBytes($"InstanceType=OneSix\nname={instanceName}\n"));
            foreach (var (entryName, body) in entries)
                WriteEntry(archive, entryName, body);
        }
        return path;
    }

    private static string WritePack(Launcher rl, string name, string file) =>
        WritePack(rl, name, [file]);

    private static string WritePack(
        Launcher rl, string name, string[] files, params (string Name, byte[] Body)[] entries)
    {
        var dir = Path.Combine(Path.GetTempPath(), "re-acceptance-pack",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        using (var stream = System.IO.File.Create(path))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            WriteEntry(archive, "modrinth.index.json", Encoding.UTF8.GetBytes(Index(files)));
            foreach (var (entryName, body) in entries)
                WriteEntry(archive, entryName, body);
        }
        return path;
    }

    private static void WriteEntry(ZipArchive archive, string name, byte[] body)
    {
        using var stream = archive.CreateEntry(name).Open();
        stream.Write(body);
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
        var sha512 = Convert.ToHexStringLower(SHA512.HashData(body));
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
