using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Application.Saving;
using Re.Cli.App;
using Re.Kernel;
using Re.Product;
using Re.Testing;

namespace Re.Cli.Tests;

/// <summary>The platform save surface discovers a game's ISaveGame capability from its existing
/// IGameStatus contribution, so adding save support to a game needs no second registration.</summary>
public sealed class SaveCommandTests
{
    [Fact]
    public async Task CreateListRestoreAndDeleteAcrossTheCapabilitySeam()
    {
        using var temp = new TempWorkspace();
        temp.Write("saves/World/level.dat", "v1");
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame(temp));
        var adapter = new SaveOperationsAdapter(
            registry, new SaveSnapshotWorkflow(new InMemoryStore(), temp.Workspace));
        var context = new NoContext();

        var created = await adapter.ExecuteAsync(
            "saves.create", new SaveCreateInput(Instance: "main", Label: "before"), context,
            CancellationToken.None);
        created.Succeeded.Should().BeTrue();
        var snapshot = created.Payload.Should().BeOfType<SaveSnapshot>().Subject;
        snapshot.GameId.Should().Be("eco:test");
        snapshot.InstanceId.Should().Be("main");

        var listed = await adapter.ExecuteAsync(
            "saves.list", new SaveListInput(), context, CancellationToken.None);
        listed.Succeeded.Should().BeTrue();
        var sets = listed.Payload.Should().BeOfType<LauncherSaveSetList>().Subject;
        sets.Sets.Should().ContainSingle(row =>
            row.InstanceId == "main" && row.Snapshots == 1);

        temp.Write("saves/World/level.dat", "v2");
        var refused = await adapter.ExecuteAsync(
            "saves.restore",
            new SaveRestoreInput(snapshot.SnapshotId, Instance: "main"),
            context, CancellationToken.None);
        refused.Succeeded.Should().BeFalse();
        refused.Error!.Code.Should().Be(SaveErrorCodes.ConfirmationRequired);
        temp.Read("saves/World/level.dat").Should().Be("v2");

        var restored = await adapter.ExecuteAsync(
            "saves.restore",
            new SaveRestoreInput(snapshot.SnapshotId, Instance: "main", Confirmed: true),
            context, CancellationToken.None);
        restored.Succeeded.Should().BeTrue();
        restored.Payload.Should().BeOfType<SaveRestore>()
            .Which.Files.Should().Be(1);
        temp.Read("saves/World/level.dat").Should().Be("v1");

        var deleted = await adapter.ExecuteAsync(
            "saves.delete",
            new SaveDeleteInput(snapshot.SnapshotId, Instance: "main", Confirmed: true),
            context, CancellationToken.None);
        deleted.Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task AmbiguousInstanceRequiresTheGameSelector()
    {
        using var temp = new TempWorkspace();
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame(temp));
        registry.Add(new FakeGame(temp, gameId: "eco:other"));
        var adapter = new SaveOperationsAdapter(
            registry, new SaveSnapshotWorkflow(new InMemoryStore(), temp.Workspace));

        var result = await adapter.ExecuteAsync(
            "saves.create", new SaveCreateInput(Instance: "main"), new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Should().Be(SaveErrorCodes.InvalidSaveSet);
        result.Error.Message.Should().Contain("--game");
    }

    [Fact]
    public async Task ANullSaveSetListIsAnEmptyListNotACrash()
    {
        using var temp = new TempWorkspace();
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame(temp) { NullList = true });
        var adapter = new SaveOperationsAdapter(
            registry, new SaveSnapshotWorkflow(new InMemoryStore(), temp.Workspace));

        var result = await adapter.ExecuteAsync(
            "saves.list", new SaveListInput(), new NoContext(), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Payload.Should().BeOfType<LauncherSaveSetList>()
            .Which.Sets.Should().BeEmpty();
    }

    [Fact]
    public async Task ANullSaveRootListIsAnInvalidSaveSet()
    {
        using var temp = new TempWorkspace();
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame(temp) { NullRoots = true });
        var adapter = new SaveOperationsAdapter(
            registry, new SaveSnapshotWorkflow(new InMemoryStore(), temp.Workspace));

        var result = await adapter.ExecuteAsync(
            "saves.create", new SaveCreateInput(Instance: "main"),
            new NoContext(), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Should().Be(SaveErrorCodes.InvalidSaveSet);
    }

    private sealed class FakeGame(TempWorkspace temp, string gameId = "eco:test")
        : IGameStatus, ISaveGame
    {
        public string Id => gameId;

        public string DisplayName => "Test game";

        public string GameId => gameId;

        public bool NullList { get; init; }

        public bool NullRoots { get; init; }

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));

        public Task<IReadOnlyList<SaveSet>> ListAsync(CancellationToken ct = default) =>
            NullList
                ? Task.FromResult<IReadOnlyList<SaveSet>>(null!)
                : Task.FromResult<IReadOnlyList<SaveSet>>([Set()]);

        public Task<SaveSet?> GetAsync(string instanceId, CancellationToken ct = default) =>
            Task.FromResult<SaveSet?>(instanceId == "main" ? Set() : null);

        private SaveSet Set() => new(
            GameId,
            "main",
            "Test instance",
            "1.0",
            NullRoots ? null! : [new SaveRoot("saves", Path.Combine(temp.Root, "saves"))]);
    }

    private sealed class TempWorkspace : IDisposable
    {
        public TempWorkspace()
        {
            Root = Path.Combine(
                Path.GetTempPath(), "re-save-cli-tests", Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(Root);
            Workspace = new KernelWorkspace(Path.Combine(Root, "kernel"));
            Directory.CreateDirectory(Workspace.World);
            Directory.CreateDirectory(Workspace.Stage);
            Directory.CreateDirectory(Workspace.Store);
        }

        public string Root { get; }

        public KernelWorkspace Workspace { get; }

        public void Write(string relative, string content)
        {
            var path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        public string Read(string relative) => File.ReadAllText(Path.Combine(
            Root, relative.Replace('/', Path.DirectorySeparatorChar)));

        public void Dispose()
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
    }

    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.cli.tests");
        public ILogger Log => NullLogger.Instance;
        public IJobs Jobs { get; } = new InMemoryJobs();
        public IPrompt Prompt => throw new NotSupportedException();
        public IServiceProvider Services { get; } = new NoServices();

        private sealed class NoServices : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }
}
