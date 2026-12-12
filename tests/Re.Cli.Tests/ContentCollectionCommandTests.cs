using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Cli.App;
using Re.Product;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

public sealed class ContentCollectionCommandTests
{
    [Fact]
    public async Task PlansASchemaThreeCollectionWithChoices()
    {
        var directory = Directory.CreateTempSubdirectory("rl-collection-");
        try
        {
            var file = Path.Combine(directory.FullName, "collection.json");
            await File.WriteAllTextAsync(file, """
                {
                  "schemaVersion": 3,
                  "id": "example",
                  "gameId": "eco:test",
                  "name": "Example",
                  "phases": ["install"],
                  "entries": [
                    {"id": "core", "source": "modrinth:core"},
                    {"id": "optional", "source": "modrinth:optional", "optional": true}
                  ]
                }
                """);
            var operations = new ContentCollectionOperations(new GameStatusRegistry());

            var result = await operations.ExecuteAsync(
                "content.collection.plan",
                new ContentCollectionPlanInput(file, Choice: "optional=yes"),
                new NoContext(),
                CancellationToken.None);

            result.Succeeded.Should().BeTrue(result.Error?.Message);
            var plan = result.Payload.Should().BeOfType<ContentCollectionPlan>().Subject;
            plan.CanApply.Should().BeTrue();
            plan.Phases.Single().EntryIds.Should().Equal("core", "optional");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ApplyRunsEachPhaseAndCarriesCumulativeSelections()
    {
        var directory = Directory.CreateTempSubdirectory("rl-collection-apply-");
        try
        {
            var file = Path.Combine(directory.FullName, "collection.json");
            await File.WriteAllTextAsync(file, """
                {
                  "schemaVersion": 3,
                  "id": "example",
                  "gameId": "eco:test",
                  "name": "Example",
                  "phases": ["install", "after"],
                  "entries": [
                    {"id": "core", "source": "modrinth:core", "phase": "install"},
                    {"id": "patch", "source": "modrinth:patch", "phase": "after",
                      "dependsOn": ["core"]}
                  ]
                }
                """);
            var game = new FakeGame();
            var registry = new GameStatusRegistry();
            registry.Add(game);
            var operations = new ContentCollectionOperations(registry);

            var result = await operations.ExecuteAsync(
                "content.collection.apply",
                new ContentCollectionApplyInput(file, "eco:test", "main", Yes: true),
                new NoContext(),
                CancellationToken.None);

            result.Succeeded.Should().BeTrue(result.Error?.Message);
            result.Payload.Should().BeOfType<ContentApplyResult>()
                .Which.Applied.Should().BeTrue();
            game.Applies.Should().HaveCount(2);
            game.Applies[0].Select(selection => selection.PackageId)
                .Should().Equal("modrinth:core");
            game.Applies[1].Select(selection => selection.PackageId)
                .Should().Equal("modrinth:core", "modrinth:patch");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task NullAdapterResultsAreRefusalsNotCrashes()
    {
        var directory = Directory.CreateTempSubdirectory("rl-collection-null-");
        try
        {
            var file = Path.Combine(directory.FullName, "collection.json");
            await File.WriteAllTextAsync(file, """
                {
                  "schemaVersion": 3,
                  "id": "example",
                  "gameId": "eco:test",
                  "name": "Example",
                  "phases": ["install"],
                  "entries": [{"id": "core", "source": "modrinth:core"}]
                }
                """);

            var nullPlan = new GameStatusRegistry();
            nullPlan.Add(new FakeGame { NullResolve = true });
            var plan = await new ContentCollectionOperations(nullPlan).ExecuteAsync(
                "content.collection.apply",
                new ContentCollectionApplyInput(file, "eco:test", "main", Yes: true),
                new NoContext(), CancellationToken.None);
            plan.Succeeded.Should().BeFalse();
            plan.Error!.Code.Should().Be(ContentErrorCodes.Unresolvable);

            var nullApply = new GameStatusRegistry();
            nullApply.Add(new FakeGame { NullApply = true });
            var apply = await new ContentCollectionOperations(nullApply).ExecuteAsync(
                "content.collection.apply",
                new ContentCollectionApplyInput(file, "eco:test", "main", Yes: true),
                new NoContext(), CancellationToken.None);
            apply.Succeeded.Should().BeFalse();
            apply.Error!.Code.Should().Be(ContentErrorCodes.NoApply);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class FakeGame : IGameStatus, IContentGame, IContentApply
    {
        public string Id => "eco:test";

        public string DisplayName => "Test";

        public string GameId => Id;

        public List<IReadOnlyList<ContentSelection>> Applies { get; } = [];

        public bool NullResolve { get; init; }

        public bool NullApply { get; init; }

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));

        public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentProfile>>([]);

        public Task<IReadOnlyList<ContentPackage>> SearchAsync(
            ContentQuery query, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentPackage>>([]);

        public Task<ContentResolution> ResolveAsync(
            ContentPlanRequest request, CancellationToken ct = default) =>
            NullResolve
                ? Task.FromResult<ContentResolution>(null!)
                : Task.FromResult(new ContentResolution(
                true,
                request.Selections.Select(selection => new ContentPackage(
                    selection.PackageId, selection.PackageId, ContentKinds.Mod,
                    selection.Version)).ToArray()));

        public Task<ContentApplyResult> ApplyAsync(
            ContentApplyRequest request,
            IProgress<ContentApplyProgress>? progress,
            CancellationToken ct = default)
        {
            Applies.Add(request.Selections);
            if (NullApply)
                return Task.FromResult<ContentApplyResult>(null!);
            return Task.FromResult(new ContentApplyResult(
                true,
                request.Selections.Select(selection => new ContentPackage(
                    selection.PackageId, selection.PackageId, ContentKinds.Mod,
                    selection.Version)).ToArray(),
                []));
        }
    }

    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.cli.tests");

        public ILogger Log => NullLogger.Instance;

        public IJobs Jobs { get; } = new InMemoryJobs();

        public IPrompt Prompt => throw new NotSupportedException();

        public IServiceProvider Services { get; } = new Empty();

        private sealed class Empty : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }
}
