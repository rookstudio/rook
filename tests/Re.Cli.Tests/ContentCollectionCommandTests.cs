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
            var operations = new ContentCollectionOperations();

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
