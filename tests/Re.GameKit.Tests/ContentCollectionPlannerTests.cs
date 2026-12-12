using FluentAssertions;
using Re.Product;

namespace Re.GameKit.Tests;

public sealed class ContentCollectionPlannerTests
{
    private const string Document = """
        {
          "schemaVersion": 3,
          "id": "example",
          "gameId": "eco:test",
          "name": "Example",
          "phases": ["before", "install", "after"],
          "entries": [
            { "id": "core", "source": "modrinth:core", "phase": "install" },
            { "id": "patch", "source": "modrinth:patch", "phase": "after",
              "dependsOn": ["core"],
              "patches": [{ "target": "config/core.json", "source": "patches/core.json" }] },
            { "id": "optional", "source": "modrinth:optional", "phase": "install",
              "optional": true }
          ]
        }
        """;

    [Fact]
    public void SchemaThreePlansOrderedPhasesAndOptionalChoices()
    {
        var collection = ContentCollectionPlanner.Parse(Document);
        var plan = ContentCollectionPlanner.Plan(collection);

        plan.CanApply.Should().BeTrue();
        plan.Phases.Select(phase => phase.Phase).Should().Equal("before", "install", "after");
        plan.Phases.Single(phase => phase.Phase == "install").EntryIds
            .Should().Equal("core");
        plan.Conflicts.Should().BeEmpty();

        var selected = ContentCollectionPlanner.Plan(
            collection,
            new ContentCollectionChoices(new Dictionary<string, string> { ["optional"] = "yes" }));
        selected.Phases.Single(phase => phase.Phase == "install").EntryIds
            .Should().Equal("core", "optional");
        selected.Choices["optional"].Should().Be("yes");
    }

    [Fact]
    public void MissingDependencyAndUnconfinedPatchAreConflicts()
    {
        var collection = ContentCollectionPlanner.Parse(Document.Replace(
            "\"dependsOn\": [\"core\"]",
            "\"dependsOn\": [\"missing\"]").Replace(
            "\"target\": \"config/core.json\"",
            "\"target\": \"../outside.json\""));

        var plan = ContentCollectionPlanner.Plan(collection);

        plan.CanApply.Should().BeFalse();
        plan.Conflicts.Select(conflict => conflict.Kind).Should().BeEquivalentTo(
            [ContentCollectionErrorCodes.MissingDependency, ContentCollectionErrorCodes.PatchEscape]);
    }

    [Fact]
    public void UnsupportedSchemaAndDuplicatePhaseAreRefused()
    {
        var unsupported = () => ContentCollectionPlanner.Parse(
            Document.Replace("\"schemaVersion\": 3", "\"schemaVersion\": 2"));
        unsupported.Should().Throw<ContentCapabilityException>()
            .Which.Code.Should().Be(ContentCollectionErrorCodes.UnsupportedSchema);

        var collection = ContentCollectionPlanner.Parse(
            Document.Replace("[\"before\", \"install\", \"after\"]",
                "[\"before\", \"install\", \"install\"]"));
        ContentCollectionPlanner.Plan(collection).Conflicts.Should()
            .Contain(conflict => conflict.Kind == ContentCollectionErrorCodes.InvalidPhase);
    }
}
