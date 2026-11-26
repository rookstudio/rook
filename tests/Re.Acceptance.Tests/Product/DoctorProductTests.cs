
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Application.Doctor;
using Re.Cli;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Product;
using Re.Testing;
using Respect.CommandLine;
using Spectre.Console;
using DoctorProductPlugin = Re.Cli.App.DoctorProductPlugin;

namespace Re.Acceptance.Tests.Product;

public sealed class DoctorProductTests
{
    [Fact]
    public async Task HealthyDependencies_RegisterTopLevelDoctorAndExitZero()
    {
        await using var fixture = await Fixture.CreateAsync(new Journal(), new Realm(1));

        var catalog = await fixture.App.Registry.GetCatalogAsync();
        var run = await fixture.RunAsync("doctor");

        catalog.TryGetRoot("doctor", out _).Should().BeTrue();
        fixture.Host.CommandIds(DoctorProductPlugin.Id).Select(id => id.Value)
            .Should().Equal("re.product/doctor");
        run.Exit.Should().Be(0);
        run.Output.Should().Contain("healthy")
            .And.Contain(DoctorCodes.EffectJournalOk)
            .And.Contain(DoctorCodes.StorageCapacityOk);
    }

    [Fact]
    public async Task UnclosedJournalAndExhaustedCapacity_HaveStableOrderedJsonAndFailureExit()
    {
        await using var fixture = await Fixture.CreateAsync(
            new Journal(UnclosedEntry()), new Realm(0));

        var run = await fixture.RunAsync("--json", "doctor");

        run.Exit.Should().Be(1);
        using var document = JsonDocument.Parse(run.Output.Trim());
        var root = document.RootElement;
        root.GetProperty("status").GetString().Should().Be("Failure");
        var data = root.GetProperty("data");
        data.GetProperty("healthy").GetBoolean().Should().BeFalse();
        data.GetProperty("truncated").GetBoolean().Should().BeFalse();
        data.GetProperty("schemaVersion").GetInt32().Should().Be(LauncherContract.Version);
        data.GetProperty("diagnostics").EnumerateArray()
            .Select(item => item.GetProperty("code").GetString()).Should().Equal(
                DoctorCodes.EffectJournalUnclosedIntent,
                DoctorCodes.StorageCapacityExhausted);
        var payload = data.GetProperty("payload");
        payload.GetProperty("healthy").GetBoolean().Should().BeFalse();
        payload.GetProperty("truncated").GetBoolean().Should().BeFalse();
        var first = payload.GetProperty("diagnostics")[0];
        first.GetProperty("area").GetString().Should().Be("effect-journal");
        first.GetProperty("severity").GetString().Should().Be("error");
        first.GetProperty("repairDisposition").GetString().Should().Be("explicit-recovery");
    }

    [Fact]
    public async Task ThrowingProbe_SuppressesExceptionMessageInBothOutputModes()
    {
        const string sentinel = "credential-refresh-token-sentinel";
        await using var fixture = await Fixture.CreateAsync(
            new ProductDoctor([new ThrowingProbe(sentinel)]));

        var human = await fixture.RunAsync("doctor");
        var json = await fixture.RunAsync("--json", "doctor");

        human.Exit.Should().Be(1);
        json.Exit.Should().Be(1);
        human.Output.Should().Contain(DoctorCodes.ProbeFailed).And.NotContain(sentinel);
        json.Output.Should().Contain(DoctorCodes.ProbeFailed).And.NotContain(sentinel);
    }

    [Fact]
    public async Task ConfiguredWorkspaceConstructor_InspectsExistingJournalWithoutEffectSession()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"re-doctor-production-{Guid.NewGuid():N}");
        var workspace = new KernelWorkspace(root);
        Directory.CreateDirectory(root);
        try
        {
            await using (var journal = new SqliteJournal(workspace.Journal))
            {
                await journal.WriteIntentsAsync(
                    new OperationId("operation"),
                    [(UnclosedStep(), new Dictionary<string, string>())],
                    CancellationToken.None);
            }

            await using var fixture = await Fixture.CreateAsync(workspace);
            var run = await fixture.RunAsync("--json", "doctor");

            run.Exit.Should().Be(1);
            run.Output.Should().Contain(DoctorCodes.EffectJournalUnclosedIntent);
            Directory.Exists(workspace.World).Should().BeFalse();
            Directory.Exists(workspace.Stage).Should().BeFalse();
            Directory.Exists(workspace.Store).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ProductionFactory_RegistersFivePlatformProbesAndCreatesNothing()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-doctor-factory-{Guid.NewGuid():N}");
        var workspace = new KernelWorkspace(root);
        var storePath = Path.Combine(root, "product.db");
        try
        {
            await using var fixture = await Fixture.CreateAsync(
                DoctorProductPlugin.CreateProduction(workspace, storePath));

            var run = await fixture.RunAsync("--json", "doctor");

            using var document = JsonDocument.Parse(run.Output.Trim());
            var codes = document.RootElement.GetProperty("data").GetProperty("diagnostics")
                .EnumerateArray()
                .Select(item => item.GetProperty("code").GetString())
                .ToArray();

            codes.Should().Contain(DoctorCodes.EffectJournalOk)
                .And.Contain(DoctorCodes.ProductStateAbsent)
                .And.Contain(DoctorCodes.ModuleLoadOk)
                .And.HaveCount(5);
            // Read-only inspection must not have materialized the store or the workspace.
            File.Exists(storePath).Should().BeFalse();
            Directory.Exists(workspace.Store).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ProductionFactoryWithEcosystemProbes_CoversAllNineAreasAndStaysHealthy()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-doctor-eco-{Guid.NewGuid():N}");
        var workspace = new KernelWorkspace(root);
        var storePath = Path.Combine(root, "product.db");
        var cachePath = Path.Combine(root, "meta");
        var store = new InMemoryStore();
        try
        {
            var inspection = new Re.Cli.App.MinecraftInstanceInventoryInspection(store);
            await using var fixture = await Fixture.CreateAsync(
                DoctorProductPlugin.CreateProduction(
                    workspace, storePath,
                    [
                        new MetadataCacheDoctorProbe(
                            new Re.Cli.App.MinecraftMetadataCacheInspection(cachePath)),
                        new InstanceStorageDoctorProbe(inspection),
                        new JavaRuntimeDoctorProbe(inspection),
                        new ContentGenerationDoctorProbe(inspection),
                    ]));

            var run = await fixture.RunAsync("--json", "doctor");

            run.Exit.Should().Be(0);
            using var document = JsonDocument.Parse(run.Output.Trim());
            var data = document.RootElement.GetProperty("data");
            data.GetProperty("healthy").GetBoolean().Should().BeTrue();
            var areas = data.GetProperty("diagnostics").EnumerateArray()
                .Select(item => item.GetProperty("area").GetString())
                .Distinct()
                .ToArray();
            areas.Should().HaveCount(9);
            data.GetProperty("diagnostics").EnumerateArray()
                .Select(item => item.GetProperty("code").GetString())
                .Should().Contain(DoctorCodes.InstanceStorageOk)
                .And.Contain(DoctorCodes.JavaRuntimeOk)
                .And.Contain(DoctorCodes.ContentGenerationOk);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private static StepEnvelope UnclosedStep() => new(
        new StepId("step"),
        [new Effect("fs", "target", Write: true)],
        Reversibility.Compensable,
        Interruptible: true,
        new Payload("test/step@1", ReadOnlyMemory<byte>.Empty));

    private static JournalEntry UnclosedEntry() => new(
        1,
        new OperationId("operation"),
        new StepId("step"),
        JournalKind.Intent,
        [],
        new Dictionary<string, string>());

    private sealed class ThrowingProbe(string message) : IDoctorProbe
    {
        public string Id => "throwing";
        public DoctorArea Area => DoctorArea.ProductState;

        public Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default) =>
            throw new InvalidOperationException(message);
    }

    private sealed class Journal(params JournalEntry[] unclosed) : IJournal
    {
        public Task WriteIntentsAsync(
            OperationId operation,
            IReadOnlyList<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)> steps,
            CancellationToken ct) => throw new InvalidOperationException("write forbidden");

        public Task WriteOutcomesAsync(
            OperationId operation,
            IReadOnlyList<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)> steps,
            CancellationToken ct) => throw new InvalidOperationException("write forbidden");

        public Task<IReadOnlyList<JournalEntry>> UnclosedAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<JournalEntry>>(unclosed);
        }

        public Task<IReadOnlyList<JournalEntry>> ReadAllAsync(CancellationToken ct) =>
            throw new InvalidOperationException("broad read forbidden");

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Realm(long? capacity) : IRealm
    {
        public RealmFeatures Features => default;

        public Task<long?> CapacityAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(capacity);
        }

        public Task<Fingerprint?> FingerprintAsync(
            string target, string? algorithm, CancellationToken ct) =>
            throw new InvalidOperationException("content read forbidden");

        public Task StageAsync(
            StepId step, ReadOnlyMemory<byte> content, CancellationToken ct) =>
            throw new InvalidOperationException("write forbidden");

        public Task<Materialization> CommitAsync(
            StepId step, string target, Fingerprint? promised, CancellationToken ct) =>
            throw new InvalidOperationException("write forbidden");

        public Task<bool> HasStagedAsync(StepId step, CancellationToken ct) =>
            throw new InvalidOperationException("staging read forbidden");

        public Task DiscardAsync(StepId step, CancellationToken ct) =>
            throw new InvalidOperationException("write forbidden");
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly StringWriter _output = new();
        private readonly StringWriter _error = new();

        private Fixture(PluginHost host)
        {
            Host = host;
            App = ReCliApplication.Create(host, new ApplicationOptions
            {
                Name = "rl-test",
                StandardOutput = _output,
                StandardError = _error,
                Terminal = TerminalCapabilities.Plain,
            });
        }

        public PluginHost Host { get; }
        public CommandLineApplication App { get; }

        public static Task<Fixture> CreateAsync(IJournal journal, IRealm realm) =>
            CreateAsync(new DoctorProductPlugin(journal, realm));

        public static Task<Fixture> CreateAsync(IProductDoctor doctor) =>
            CreateAsync(new DoctorProductPlugin(doctor));

        public static Task<Fixture> CreateAsync(KernelWorkspace workspace) =>
            CreateAsync(new DoctorProductPlugin(workspace));

        public static Task<Fixture> CreateAsync(DoctorProductPlugin plugin) =>
            CreatePluginAsync(plugin);

        private static async Task<Fixture> CreatePluginAsync(DoctorProductPlugin plugin)
        {
            var host = new PluginHost(
                new InMemoryStore(),
                new InMemoryEvents(),
                new InMemoryJobs(),
                new InMemorySecretVault());
            host.AddPlugin(DoctorProductPlugin.Id, plugin, TrustLevel.Signed);
            await host.BuildAsync();
            return new Fixture(host);
        }

        public async Task<Run> RunAsync(params string[] args)
        {
            _output.GetStringBuilder().Clear();
            _error.GetStringBuilder().Clear();
            var previous = AnsiConsole.Console;
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Out = new AnsiConsoleOutput(_output),
            });
            try
            {
                var exit = await App.RunAsync(args);
                return new Run(_output.ToString(), _error.ToString(), exit);
            }
            finally
            {
                AnsiConsole.Console = previous;
            }
        }

        public async ValueTask DisposeAsync() => await Host.DeactivateAsync();
    }

    private sealed record Run(string Output, string Error, int Exit);
}
