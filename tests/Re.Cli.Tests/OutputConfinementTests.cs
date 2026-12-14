using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Doctor;
using Re.Application.Operations;
using Re.Application.Play;
using Re.Cli.App;
using Re.Module.Sdk;
using Re.Module.Sharing;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Sharing;
using Re.Sharing;
using Re.Testing;

namespace Re.Cli.Tests;

/// <summary>Every user-directed output file is staged through the confined file set: the named
/// directory is the trusted root, a symbolic link there is refused, and a link at the final name is
/// replaced instead of followed. Stdout stays a supported destination.</summary>
public sealed class OutputConfinementTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"re-output-confinement-{Guid.NewGuid():N}");

    public OutputConfinementTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            TestDirectory.Delete(_root);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task ShareCodeWritesTheRequestedFile()
    {
        var harness = await ShareHarnessAsync("share-write");
        await CreateProfileAsync(harness);
        var output = Path.Combine(_root, "share-write", "nested", "code.txt");

        var run = await harness.RunAsync("share", "code", "Coop", "--out", output);

        run.Exit.Should().Be(0, run.Written);
        File.Exists(output).Should().BeTrue();
        var text = await File.ReadAllTextAsync(output);
        text.Should().StartWith(ShareCodec.Prefix).And.EndWith(Environment.NewLine);
    }

    [Fact]
    public async Task ShareCodeRefusesASymbolicLinkInTheOutputDirectory()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var harness = await ShareHarnessAsync("share-link");
        await CreateProfileAsync(harness);
        var directory = Path.Combine(_root, "share-link-out");
        Directory.CreateDirectory(directory);
        var outside = Path.Combine(_root, "share-link-outside");
        Directory.CreateDirectory(outside);
        var linked = Path.Combine(directory, "linked");
        Directory.CreateSymbolicLink(linked, outside);

        var run = await harness.RunAsync(
            "share", "code", "Coop", "--out", Path.Combine(linked, "code.txt"));

        run.Exit.Should().Be(1);
        (run.Written + run.Error).Should().Contain("symbolic link");
        Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty();
        File.Exists(Path.Combine(outside, "code.txt")).Should().BeFalse();
    }

    [Fact]
    public async Task ShareCodeReplacesASymbolicLinkAtTheFinalName()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var harness = await ShareHarnessAsync("share-target");
        await CreateProfileAsync(harness);
        var directory = Path.Combine(_root, "share-target-out");
        Directory.CreateDirectory(directory);
        var outside = Path.Combine(_root, "share-target-outside");
        Directory.CreateDirectory(outside);
        var outsideFile = Path.Combine(outside, "code.txt");
        await File.WriteAllTextAsync(outsideFile, "sentinel");
        var target = Path.Combine(directory, "code.txt");
        File.CreateSymbolicLink(target, outsideFile);

        var run = await harness.RunAsync("share", "code", "Coop", "--out", target);

        run.Exit.Should().Be(0, run.Written);
        (await File.ReadAllTextAsync(outsideFile)).Should().Be("sentinel");
        new FileInfo(target).LinkTarget.Should().BeNull();
        (await File.ReadAllTextAsync(target)).Should().StartWith(ShareCodec.Prefix);
    }

    [Fact]
    public async Task ShareCodeDashStillWritesTheCodeToStdout()
    {
        var harness = await ShareHarnessAsync("share-dash");
        await CreateProfileAsync(harness);
        var previousOut = Console.Out;
        var previousError = Console.Error;
        var capture = new StringWriter();
        var errors = new StringWriter();
        SurfaceFixture.Captured? run = null;
        try
        {
            Console.SetOut(capture);
            Console.SetError(errors);
            run = await harness.RunAsync("share", "code", "Coop", "--out", "-");
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousError);
        }

        run!.Exit.Should().Be(0);
        capture.ToString().Should().StartWith(ShareCodec.Prefix).And.EndWith(Environment.NewLine);
        Directory.EnumerateFiles(_root, "code.txt", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact]
    public async Task StatsExportWritesTheRequestedJsonFile()
    {
        var harness = await StatsHarnessAsync();
        var output = Path.Combine(_root, "stats-write", "exports", "play.json");
        var run = await harness.RunAsync("stats", "export", "--out", output);

        run.Exit.Should().Be(0, run.Written);
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(output));
        document.RootElement.GetProperty("schemaVersion").GetInt32().Should().Be(1);
        document.RootElement.GetProperty("sessions").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task StatsExportRefusesASymbolicLinkInTheOutputDirectory()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var harness = await StatsHarnessAsync();
        var directory = Path.Combine(_root, "stats-link-out");
        Directory.CreateDirectory(directory);
        var outside = Path.Combine(_root, "stats-link-outside");
        Directory.CreateDirectory(outside);
        var linked = Path.Combine(directory, "linked");
        Directory.CreateSymbolicLink(linked, outside);

        var run = await harness.RunAsync(
            "stats", "export", "--out", Path.Combine(linked, "play.json"));

        run.Exit.Should().Be(1);
        Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty();
        File.Exists(Path.Combine(outside, "play.json")).Should().BeFalse();
    }

    [Fact]
    public async Task TrustRotateReplacesASymbolicLinkAtTheFinalName()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var (current, next) = Keys("trust");
        var directory = Path.Combine(_root, "trust-out");
        Directory.CreateDirectory(directory);
        var outside = Path.Combine(_root, "trust-outside");
        Directory.CreateDirectory(outside);
        var outsideFile = Path.Combine(outside, "current-public.pem");
        await File.WriteAllTextAsync(outsideFile, "sentinel");
        var target = Path.Combine(directory, "current-public.pem");
        File.CreateSymbolicLink(target, outsideFile);
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (TrustProductPlugin.Id, new TrustProductPlugin(), TrustLevel.Trusted));

        var run = await harness.RunAsync(
            "trust", "rotate", current, next, "--role", "update", "--out", directory, "--yes");

        run.Exit.Should().Be(0, run.Written);
        (await File.ReadAllTextAsync(outsideFile)).Should().Be("sentinel");
        new FileInfo(target).LinkTarget.Should().BeNull();
        (await File.ReadAllTextAsync(target)).Should().Contain("BEGIN PUBLIC KEY");
    }

    [Fact]
    public async Task TrustRotateRefusesASymbolicOutputDirectory()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var (current, next) = Keys("trust-link");
        var outside = Path.Combine(_root, "trust-link-outside");
        Directory.CreateDirectory(outside);
        var linked = Path.Combine(_root, "trust-link-out");
        Directory.CreateSymbolicLink(linked, outside);
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (TrustProductPlugin.Id, new TrustProductPlugin(), TrustLevel.Trusted));

        var run = await harness.RunAsync(
            "--json", "trust", "rotate", current, next, "--role", "update", "--out", linked,
            "--yes");

        run.Exit.Should().Be(1);
        using var document = JsonDocument.Parse(run.Written.Trim());
        var fields = document.RootElement.GetProperty("data").GetProperty("fields")
            .EnumerateArray()
            .Select(field => (
                field.GetProperty("label").GetString(),
                field.GetProperty("value").GetString()))
            .ToArray();
        fields.Should().Contain(("Error code", "trust.output"));
        run.Error.Should().Contain("symbolic link");
        Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty();
        foreach (var name in new[] { "current-public.pem", "next-public.pem", "rotation.env" })
            File.Exists(Path.Combine(outside, name)).Should().BeFalse();
    }

    private static async Task CreateProfileAsync(SurfaceFixture.CliHarness harness)
    {
        var created = await harness.RunAsync(
            "--json", "share", "create", "demo", "--game", "eco:fake", "--name", "Coop");
        created.Exit.Should().Be(0, created.Written);
    }

    private async Task<SurfaceFixture.CliHarness> ShareHarnessAsync(string name)
    {
        var registry = new ShareGameRegistry();
        registry.Add(new FakeShareGame());
        var services = new ModuleServices();
        services.Provide(registry);
        services.Provide<IStore>(new InMemoryStore());
        var data = Path.Combine(_root, name, "data");
        services.Provide(new ProductPaths(
            data,
            Path.Combine(_root, name, "config"),
            Path.Combine(_root, name, "cache")));
        services.Provide(new HttpClient(new NoNetworkHandler()));
        services.Provide(new ModuleOptions(
            false,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal)));
        var builder = new CapturingModuleBuilder(services);
        new SharingModule().Register(builder);
        var (id, plugin) = builder.Plugins.Single();
        return await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(), (id, plugin, TrustLevel.Trusted));
    }

    private async Task<SurfaceFixture.CliHarness> StatsHarnessAsync()
    {
        var stats = new PlayStatsService(new InMemoryStore());
        await stats.BeginAsync(new PlaySessionStart(
            "eco:forest", "Forest", SessionId: "forest-1",
            InstanceId: "main", InstanceName: "Main"));
        await stats.FinishAsync("forest-1", new PlaySessionFinish(
            PlaySessionStates.Exited,
            Duration: TimeSpan.FromMinutes(90),
            Started: true,
            Successful: true));
        return await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (PlayStatsProductPlugin.Id, new PlayStatsProductPlugin(stats, stats), TrustLevel.Trusted));
    }

    private (string Current, string Next) Keys(string name)
    {
        using var current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var next = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var directory = Path.Combine(_root, name);
        Directory.CreateDirectory(directory);
        var currentPath = Path.Combine(directory, "current.pem");
        var nextPath = Path.Combine(directory, "next.pem");
        File.WriteAllText(currentPath, current.ExportSubjectPublicKeyInfoPem());
        File.WriteAllText(nextPath, next.ExportSubjectPublicKeyInfoPem());
        return (currentPath, nextPath);
    }

    /// <summary>Captures the module's plugin so the fixture host can register it without loading
    /// the module files from disk.</summary>
    private sealed class CapturingModuleBuilder(ModuleServices services) : IModuleBuilder
    {
        public ModuleServices Services { get; } = services;

        public List<(PluginId Id, IPlugin Plugin)> Plugins { get; } = [];

        public void AddPlugin(PluginId id, IPlugin plugin) => Plugins.Add((id, plugin));

        public void AddGame(IGameStatus game) => throw new NotSupportedException();

        public void AddAccountProvider(IAccountProvider provider) =>
            throw new NotSupportedException();

        public void AddShareGame(IShareGame game) => throw new NotSupportedException();

        public void AddContentSortProvider(IContentSortProvider provider) =>
            throw new NotSupportedException();

        public void AddDoctorProbe(IDoctorProbe probe) => throw new NotSupportedException();

        public void AddDaemonHandler(
            string kind,
            Func<DaemonRequest, CancellationToken, Task<SubmitResolution>> handler) =>
            throw new NotSupportedException();
    }

    /// <summary>A single capture target, enough for <c>share create</c> and <c>share code</c>.</summary>
    private sealed class FakeShareGame : IShareGame, IShareGamePayloadContract
    {
        public SharePayloadContract PayloadContract => SharePayloadContract.Normalized;

        public string GameId => "eco:fake";

        public string DisplayName => "Fake Game";

        public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ShareLocalTarget>>(
            [
                new ShareLocalTarget(
                    GameId, DisplayName, "demo", "Demo Target", "1.0", "one fake instance", 3),
            ]);

        public Task<ShareCapture> CaptureAsync(
            ShareCaptureRequest request, CancellationToken ct = default)
        {
            var bytes = Encoding.UTF8.GetBytes("config contents " + request.Target.Id);
            var attachment = new ShareAttachment(
                "fake/config.txt",
                Convert.ToHexStringLower(SHA256.HashData(bytes)),
                bytes.LongLength,
                Convert.ToBase64String(bytes));
            var payload = JsonSerializer.Serialize(
                new { version = "1.0", target = request.Target.Id },
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
            return Task.FromResult(new ShareCapture(
                new ShareGamePayload("fake/v1", payload),
                [attachment],
                [new ShareSource("net", "https://example.invalid/", "fake downloads")],
                ApproximateBytes: 4096));
        }

        public Task<SharePreview> PreviewAsync(
            SharePreviewRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ShareApplyResult> ApplyAsync(
            ShareApplyRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<string?> FingerprintAsync(
            string localTargetId, CancellationToken ct = default) =>
            Task.FromResult<string?>("initial");
    }

    private sealed class NoNetworkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
    }
}
