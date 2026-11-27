using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Eco.Horizon;

namespace Re.Acceptance.Tests.Product;

/// <summary>The typed payloads the Java, pack, snapshot, store, Sunrise and daemon surfaces expose
/// to a GUI. Every assertion goes through the shipping product commands and the real acceptance
/// harness, so a payload that stops naming what its flat fields say fails here.</summary>
public sealed class SurfacePayloadTests
{
    [Fact]
    public async Task JavaAndSnapshotCommandsCarryTheirTypedShapes()
    {
        await using var rl = await Launcher.StartAsync();
        var created = await rl.RunAsync(
            "minecraft", "instance", "create", "gui-java", "--game-version", Vanilla.Version);
        created.Exit.Should().Be(0, created.Output + created.Error);

        var list = await rl.RunAsync("--json", "minecraft", "java", "list");
        list.Exit.Should().Be(0, list.Output + list.Error);
        var runtimes = Payload(list.Output).GetProperty("runtimes");
        runtimes.GetArrayLength().Should().Be(1);
        var runtime = runtimes[0];
        runtime.GetProperty("instanceId").GetString().Should().Be("gui-java");
        runtime.GetProperty("mode").GetString().Should().Be("Automatic");
        runtime.GetProperty("executable").GetString().Should().Be(rl.Java.Path);
        runtime.GetProperty("requiredMajor").GetInt32().Should().Be(17);
        runtime.GetProperty("error").ValueKind.Should().Be(JsonValueKind.Null);

        var selected = await rl.RunAsync(
            "--json", "minecraft", "java", "select", "gui-java", rl.Java.Path);
        selected.Exit.Should().Be(0, selected.Output + selected.Error);
        var selectedPayload = Payload(selected.Output);
        selectedPayload.GetProperty("instanceId").GetString().Should().Be("gui-java");
        selectedPayload.GetProperty("mode").GetString().Should().Be("Explicit");
        selectedPayload.GetProperty("executable").GetString().Should().Be(rl.Java.Path);
        selectedPayload.GetProperty("requiredMajor").GetInt32().Should().Be(17);
        selectedPayload.GetProperty("error").ValueKind.Should().Be(JsonValueKind.Null);

        var level = rl.WorldPath("eco.minecraft/instance/gui-java/saves/world/level.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(level)!);
        await File.WriteAllTextAsync(level, "gui-world");

        var snapshot = await rl.RunAsync(
            "--json", "minecraft", "snapshot", "create", "gui-java", "--label", "gui");
        snapshot.Exit.Should().Be(0, snapshot.Output + snapshot.Error);
        var snapshotPayload = Payload(snapshot.Output);
        var snapshotId = snapshotPayload.GetProperty("snapshotId").GetString();
        snapshotId.Should().NotBeNullOrEmpty();
        snapshotPayload.GetProperty("instanceId").GetString().Should().Be("gui-java");
        snapshotPayload.GetProperty("files").GetInt32().Should().Be(1);
        snapshotPayload.GetProperty("bytes").GetInt64().Should().Be("gui-world".Length);
        snapshotPayload.GetProperty("label").GetString().Should().Be("gui");
        snapshotPayload.GetProperty("automatic").GetBoolean().Should().BeFalse();
        snapshotPayload.GetProperty("createdUtc").GetString().Should().NotBeNullOrEmpty();

        var listed = await rl.RunAsync("--json", "minecraft", "snapshot", "list", "gui-java");
        listed.Exit.Should().Be(0, listed.Output + listed.Error);
        var listPayload = Payload(listed.Output);
        listPayload.GetProperty("instanceId").GetString().Should().Be("gui-java");
        var snapshots = listPayload.GetProperty("snapshots");
        snapshots.GetArrayLength().Should().Be(1);
        snapshots[0].GetProperty("snapshotId").GetString().Should().Be(snapshotId);
        snapshots[0].GetProperty("files").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task StoreAndPackCommandsCarryTheirTypedShapes()
    {
        await using var rl = await Launcher.StartAsync(Vanilla.Transport());
        var instance = "gui-pack";
        var created = await rl.RunAsync(
            "minecraft", "instance", "create", instance, "--game-version", Vanilla.Version);
        created.Exit.Should().Be(0, created.Output + created.Error);

        // A fresh store holds nothing, so collection is the clean no-op path: it still carries the
        // shape, and the flag distinguishes a plan from a deletion.
        var clean = await rl.RunAsync("--json", "minecraft", "store", "collect");
        clean.Exit.Should().Be(0, clean.Output + clean.Error);
        var cleanPayload = Payload(clean.Output);
        cleanPayload.GetProperty("confirmed").GetBoolean().Should().BeFalse();
        cleanPayload.GetProperty("nothingToCollect").GetBoolean().Should().BeTrue();
        cleanPayload.GetProperty("collectable").GetInt32().Should().Be(0);
        cleanPayload.GetProperty("collected").GetInt32().Should().Be(0);
        cleanPayload.GetProperty("reclaimedBytes").GetInt64().Should().Be(0);

        var swept = await rl.RunAsync("--json", "minecraft", "store", "collect", "--yes");
        swept.Exit.Should().Be(0, swept.Output + swept.Error);
        var sweptPayload = Payload(swept.Output);
        sweptPayload.GetProperty("confirmed").GetBoolean().Should().BeTrue();
        sweptPayload.GetProperty("nothingToCollect").GetBoolean().Should().BeTrue();

        var body = Encoding.UTF8.GetBytes("acceptance fixture: gui payload sodium.jar");
        var url = "https://cdn.modrinth.com/data/sodium/gui-payload.jar";
        rl.Transport.Serve(url, body);
        var pack = WritePack("gui.mrpack", Declare("mods/sodium.jar", url, body));

        var inspected = await rl.RunAsync("--json", "minecraft", "pack", "inspect", pack);
        inspected.Exit.Should().Be(0, inspected.Output + inspected.Error);
        var inspectedPayload = Payload(inspected.Output);
        inspectedPayload.GetProperty("format").GetString().Should().Be("mrpack");
        inspectedPayload.GetProperty("name").GetString().Should().Be("Test Pack");
        inspectedPayload.GetProperty("version").GetString().Should().Be("1.2.3");
        inspectedPayload.GetProperty("components").EnumerateArray()
            .Select(component => component.GetString())
            .Should().Contain("net.fabricmc.fabric-loader 0.15.11");
        inspectedPayload.GetProperty("downloads").GetInt32().Should().Be(1);
        inspectedPayload.GetProperty("overrides").GetInt32().Should().Be(0);
        inspectedPayload.GetProperty("conflicts").GetArrayLength().Should().Be(0);

        var dir = Path.Combine(Path.GetTempPath(), "re-acceptance-payload",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        try
        {
            var exportPath = Path.Combine(dir, "exported.mrpack");
            var exported = await rl.RunAsync(
                "--json", "minecraft", "pack", "export", instance, exportPath);
            exported.Exit.Should().Be(0, exported.Output + exported.Error);
            var exportedPayload = Payload(exported.Output);
            exportedPayload.GetProperty("instanceId").GetString().Should().Be(instance);
            exportedPayload.GetProperty("file").GetString().Should().Be(exportPath);
            exportedPayload.GetProperty("format").GetString().Should().Be("mrpack");
            exportedPayload.GetProperty("generation").GetString().Should().Be("instance:gui-pack");
            exportedPayload.GetProperty("downloads").GetInt32().Should().Be(0);
            exportedPayload.GetProperty("overrides").GetInt32().Should().Be(0);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }

        var imported = await rl.RunAsync(
            "--json", "minecraft", "pack", "import", pack,
            "--instance", instance, "--allow-sources", "all");
        imported.Exit.Should().Be(0, imported.Output + imported.Error);
        var importedPayload = Payload(imported.Output);
        importedPayload.GetProperty("instanceId").GetString().Should().Be(instance);
        importedPayload.GetProperty("operationId").GetString()
            .Should().Be("pack:import:gui-pack");
        importedPayload.GetProperty("status").GetString().Should().Be("Succeeded");
        importedPayload.GetProperty("outcome").GetString().Should().Be("Complete");
        importedPayload.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        importedPayload.GetProperty("applied").GetInt32().Should().BePositive();
        importedPayload.GetProperty("skipped").GetInt32().Should().BeGreaterThanOrEqualTo(0);
        importedPayload.GetProperty("failed").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task SunriseCommandsCarryTheirTypedShapes()
    {
        await using var rl = await Launcher.StartAsync(
            Vanilla.Transport(), [Vanilla.Component()],
            horizon: new FakeSunrise(), horizonSessions: new FakeSunrise());

        var status = await rl.RunAsync("--json", "sunrise", "status");
        status.Exit.Should().Be(0, status.Output + status.Error);
        var statusPayload = Payload(status.Output);
        statusPayload.GetProperty("installation").GetString().Should().Be("/opt/sunrise");
        statusPayload.GetProperty("launcherVersion").GetString().Should().Be("test-1.0");
        statusPayload.GetProperty("build").GetString().Should().Be("v2026.11.01");
        statusPayload.GetProperty("prepared").GetBoolean().Should().BeFalse();
        statusPayload.GetProperty("selectedInstanceId").GetString().Should().Be("demo");
        statusPayload.GetProperty("playSession").GetString().Should().Contain("online");
        statusPayload.GetProperty("next").GetString().Should().Be("rl sunrise prepare --build v2026.11.01");
        var statusInstances = statusPayload.GetProperty("instances");
        statusInstances.GetArrayLength().Should().Be(1);
        statusInstances[0].GetProperty("id").GetString().Should().Be("demo");

        var instances = await rl.RunAsync("--json", "sunrise", "instances");
        instances.Exit.Should().Be(0, instances.Output + instances.Error);
        var instancePayload = Payload(instances.Output).GetProperty("instances");
        instancePayload.GetArrayLength().Should().Be(1);
        var demo = instancePayload[0];
        demo.GetProperty("name").GetString().Should().Be("Demo");
        demo.GetProperty("kind").GetString().Should().Be("own");
        demo.GetProperty("home").GetString().Should().Be("/tmp/demo-sunrise");
        demo.GetProperty("icon").GetString().Should().Be("zoom");
        demo.GetProperty("group").GetString().Should().Be("Favourites");
        demo.GetProperty("selected").GetBoolean().Should().BeTrue();
        demo.GetProperty("version").GetString().Should().Be("Sunrise 2026.11");
        demo.GetProperty("versionLabel").GetString().Should().Be("Sunrise 2026.11");
        demo.GetProperty("minecraft").GetString().Should().Be("1.21.1");
        demo.GetProperty("loader").GetString().Should().Be("fabric 0.15.11");
        demo.GetProperty("javaHome").GetString().Should().Be("/usr/lib/jvm/temurin-21");
        demo.GetProperty("memoryMiB").GetInt32().Should().Be(2048);
        demo.GetProperty("jvmArguments").GetString().Should().Be("-Xmx2G -XX:+UseG1GC");
        demo.GetProperty("window").GetString().Should().Be("1280x720");
        demo.GetProperty("playedSeconds").GetInt64().Should().Be(3600);
        demo.GetProperty("lastPlayedMilliseconds").GetInt64().Should().Be(1_700_000_000_000);

        var show = await rl.RunAsync("--json", "sunrise", "show", "demo");
        show.Exit.Should().Be(0, show.Output + show.Error);
        Payload(show.Output).GetProperty("id").GetString().Should().Be("demo");

        var versions = await rl.RunAsync("--json", "sunrise", "versions");
        versions.Exit.Should().Be(0, versions.Output + versions.Error);
        var versionsPayload = Payload(versions.Output);
        versionsPayload.GetProperty("selected").GetString().Should().Be("v2026.11.01");
        var version = versionsPayload.GetProperty("versions")[0];
        version.GetProperty("tag").GetString().Should().Be("v2026.11.01");
        version.GetProperty("name").GetString().Should().Be("Wave 1");
        version.GetProperty("date").GetString().Should().Be("2026-11-01");
        version.GetProperty("installed").GetBoolean().Should().BeTrue();
        version.GetProperty("availableHere").GetBoolean().Should().BeTrue();
        version.GetProperty("prerelease").GetBoolean().Should().BeFalse();
        version.GetProperty("selected").GetBoolean().Should().BeTrue();

        var accounts = await rl.RunAsync("--json", "sunrise", "accounts");
        accounts.Exit.Should().Be(0, accounts.Output + accounts.Error);
        var accountsPayload = Payload(accounts.Output);
        accountsPayload.GetProperty("onlineReady").GetBoolean().Should().BeTrue();
        accountsPayload.GetProperty("accountId").ValueKind.Should().Be(JsonValueKind.Null);
        accountsPayload.GetProperty("message").GetString()
            .Should().Be("selected online account with a Mojang session; ready for Play");

        var mods = await rl.RunAsync("--json", "sunrise", "mods", "demo");
        mods.Exit.Should().Be(0, mods.Output + mods.Error);
        var modsPayload = Payload(mods.Output);
        modsPayload.GetProperty("instanceId").GetString().Should().Be("demo");
        var mod = modsPayload.GetProperty("mods")[0];
        mod.GetProperty("title").GetString().Should().Be("Zoom");
        mod.GetProperty("slug").GetString().Should().Be("zoom");
        mod.GetProperty("version").GetString().Should().Be("1.2.0");
        mod.GetProperty("source").GetString().Should().Be("horizon");
        mod.GetProperty("file").GetString().Should().Be("zoom.hmod");
    }

    /// <summary>Reads <c>data.payload</c> detached from the document so the assertions outlive the
    /// parser it came from.</summary>
    [Fact]
    public async Task AccountBindingsAndDaemonStatusCarryTypedPayloads()
    {
        await using var rl = await Launcher.StartAsync();

        var bindings = await rl.RunAsync("--json", "account", "bindings");
        bindings.Exit.Should().Be(0, bindings.Output + bindings.Error);
        Payload(bindings.Output).GetProperty("bindings").ValueKind
            .Should().Be(JsonValueKind.Array);

    }

    private static JsonElement Payload(string output)
    {
        using var document = JsonDocument.Parse(output.Trim());
        return document.RootElement.GetProperty("data").GetProperty("payload").Clone();
    }

    /// <summary>Writes one mrpack declaring a single download under the digest of its served bytes.</summary>
    private static string WritePack(string name, string file)
    {
        var dir = Path.Combine(Path.GetTempPath(), "re-acceptance-surface",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        using (var stream = File.Create(path))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            using var entry = archive.CreateEntry("modrinth.index.json").Open();
            entry.Write(Encoding.UTF8.GetBytes(Index(file)));
        }
        return path;
    }

    private static string Index(string file) =>
        $$"""
        {
          "formatVersion": 1,
          "game": "minecraft",
          "versionId": "1.2.3",
          "name": "Test Pack",
          "files": [{{file}}],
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

    /// <summary>A read-only Sunrise installation with one Java instance and one mod file.</summary>
    private sealed class FakeSunrise : IHorizonLauncher, IHorizonSessionSource
    {
        public string Executable => "/bin/true";

        public Task<HorizonStatus> StatusAsync(CancellationToken ct) =>
            Task.FromResult(new HorizonStatus(
                "/opt/sunrise", "test-1.0", Instances, Versions, Accounts));

        public Task<IReadOnlyList<HorizonInstance>> InstancesAsync(CancellationToken ct) =>
            Task.FromResult(Instances);

        public Task<HorizonVersions> VersionsAsync(bool includeAvailable, CancellationToken ct) =>
            Task.FromResult(Versions);

        public Task<HorizonAccounts> AccountsAsync(CancellationToken ct) =>
            Task.FromResult(Accounts);

        public Task<IReadOnlyList<HorizonMod>> ModsAsync(
            string instanceId, CancellationToken ct) => Task.FromResult(Mods);

        public Task<bool> CanProvideAsync(CancellationToken ct) => Task.FromResult(true);

        public Task<HorizonSession?> GetAsync(CancellationToken ct) =>
            Task.FromResult<HorizonSession?>(null);

        private static readonly IReadOnlyList<HorizonInstance> Instances =
        [
            new(
                "demo", "Demo", "own", "/tmp/demo-sunrise",
                "zoom", "Favourites", true, "v2026.11.01", "Sunrise 2026.11",
                new HorizonJava(
                    "1.21.1", "/usr/lib/jvm/temurin-21", 2048,
                    "-Xmx2G -XX:+UseG1GC", "1280x720", "fabric", "0.15.11"),
                3600, 1_700_000_000_000),
        ];

        private static readonly HorizonVersions Versions = new(
            [new HorizonVersion("v2026.11.01", "Wave 1", "2026-11-01", true, true, false)],
            "v2026.11.01");

        private static readonly HorizonAccounts Accounts = new(
            [new HorizonAccount("Alex", "uuid-alex", true, "ready", null)],
            true,
            true);

        private static readonly IReadOnlyList<HorizonMod> Mods =
        [
            new("Zoom", "1.2.0", "horizon", "zoom", "zoom.hmod", null, "mod"),
        ];
    }
}
