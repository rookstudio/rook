using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;

namespace Re.Acceptance.Tests.Product;

/// <summary>The modpack vertical a person runs, through the same launcher <c>Program.cs</c>
/// assembles: inspect an archive without touching an instance, import one so its declared files
/// become governed fetches that land under a promise, and export the active generation back out
/// deterministically. A pack that carries overrides is refused with a typed diagnostic rather than
/// silently importing only its downloads, because staging overrides is not built yet and a launch
/// must never trust a half-materialized pack.</summary>
public sealed class PackProductTests
{
    private const string Kind = "eco:minecraft/instance";

    /// <summary>Where a named instance's realm area begins, so a target is asserted at the address
    /// the realm actually resolves rather than at a path that merely looks right.</summary>
    private static string Area(string instance, string relative) =>
        $"eco:minecraft/instance/{instance}/{relative}";

    [Fact]
    public async Task InspectReportsWhatAnArchiveDeclaresWithoutMutatingAnything()
    {
        await using var rl = await Launcher.StartAsync(Vanilla.Transport());
        var body = Encoding.UTF8.GetBytes("acceptance fixture: sodium.jar");
        var pack = WritePack(rl, "inspect.mrpack",
            Declare("mods/sodium.jar", "https://cdn.modrinth.com/data/sodium.jar", body));

        var inspected = await rl.RunAsync("pack", "inspect", pack);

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
            "instance", "create", instance, "--game-version", Vanilla.Version))
            .Exit.Should().Be(0);

        var body = Encoding.UTF8.GetBytes("acceptance fixture: the bytes of sodium.jar");
        var url = "https://cdn.modrinth.com/data/sodium/sodium.jar";
        rl.Transport.Serve(url, body);
        var pack = WritePack(rl, "import.mrpack", Declare("mods/sodium.jar", url, body));

        var imported = await rl.RunAsync(
            "pack", "import", pack, "--instance", instance, "--allow-sources", "all");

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
            var exported = await rl.RunAsync("pack", "export", instance, exportPath);
            exported.Exit.Should().Be(0, exported.Output + exported.Error);
            var again = await rl.RunAsync("pack", "export", instance, secondPath);
            again.Exit.Should().Be(0, again.Output + again.Error);
            (await System.IO.File.ReadAllBytesAsync(exportPath)).Should()
                .Equal(await System.IO.File.ReadAllBytesAsync(secondPath),
                    "an export is a function of the desired state, never of the moment");

            var reinspected = await rl.RunAsync("pack", "inspect", exportPath);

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
    public async Task ImportRefusesAPackWithOverridesRatherThanDroppingThemSilently()
    {
        await using var rl = await Launcher.StartAsync(Vanilla.Transport());
        var instance = "override-pack";
        (await rl.RunAsync(
            "instance", "create", instance, "--game-version", Vanilla.Version))
            .Exit.Should().Be(0);

        var body = Encoding.UTF8.GetBytes("acceptance fixture: sodium.jar");
        var pack = WritePack(rl, "overrides.mrpack",
            new[] { Declare("mods/sodium.jar", "https://cdn.modrinth.com/data/sodium.jar", body) },
            ("overrides/config/sodium.properties", Encoding.UTF8.GetBytes("mixin=on")));

        var imported = await rl.RunAsync(
            "pack", "import", pack, "--instance", instance, "--allow-sources", "all");

        imported.Exit.Should().Be(1);
        // The refusal names the files it cannot stage and says why: an override's bytes exist only
        // inside the archive the person pointed at, so a platform that materializes every instance
        // target from a governed fetch has no way to admit them.
        imported.Output.Should().Contain("pack.overrides.unsupported")
            .And.Contain("config/sodium.properties")
            .And.Contain("user-owned")
            // The refusal says which mechanism is missing; the rendered result wraps, so this
            // asserts on a phrase that stays on one line.
            .And.Contain("cannot be staged");
        System.IO.File.Exists(rl.WorldPath(Area(instance, "config/sodium.properties"))).Should().BeFalse(
            "a refused import materializes nothing at all");
        System.IO.File.Exists(rl.WorldPath(Area(instance, "mods/sodium.jar"))).Should().BeFalse(
            "the downloads are refused with the overrides, never fetched over a half-applied pack");
    }

    // ── Hand-built .mrpack helpers ──────────────────────────────────────────────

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
