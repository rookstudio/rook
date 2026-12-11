using FluentAssertions;
using Re.Module.Sdk;

namespace Re.Modules.Tests;

public sealed class ModuleContributesTests
{
    [Fact]
    public void SchemaThreeManifestExposesGamesWithoutAnAssemblyLoad()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("catalog");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "Module.dll"), "not an assembly");
        File.WriteAllText(Path.Combine(directory, "module.json"), """
            {
              "schemaVersion": 3,
              "kind": "game",
              "id": "catalog",
              "assembly": "Module.dll",
              "entry": "Catalog.Module",
              "minHostApi": 3,
              "contributes": {
                "games": [
                  { "id": "eco:catalog", "name": "Catalog Game", "storeIds": { "steam": "123" } }
                ]
              }
            }
            """);

        var audit = ModuleTrustAudit.Inspect(tree.Root, ModuleTrustPolicy.Permissive);

        audit.Errors.Should().BeEmpty();
        var game = audit.Modules.Should().ContainSingle().Which.Games.Should().ContainSingle().Subject;
        game.Id.Should().Be("eco:catalog");
        game.Name.Should().Be("Catalog Game");
        game.StoreIds.Should().ContainKey("steam").WhoseValue.Should().Be("123");
    }

    [Fact]
    public void ContributesRequiresSchemaThree()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("old");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "module.json"), """
            {
              "schemaVersion": 2,
              "id": "old",
              "assembly": "Old.dll",
              "entry": "Old.Module",
              "contributes": { "games": [{ "id": "eco:old", "name": "Old" }] }
            }
            """);

        ModuleManifestReader.TryRead(directory, out _, out var error).Should().BeFalse();
        error.Should().Contain("contributes requires schema 3");
    }

    [Fact]
    public void DuplicateGameIdsAreRefused()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("dupe");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "module.json"), """
            {
              "schemaVersion": 3,
              "id": "dupe",
              "assembly": "Dupe.dll",
              "entry": "Dupe.Module",
              "contributes": {
                "games": [
                  { "id": "eco:dupe", "name": "One" },
                  { "id": "eco:dupe", "name": "Two" }
                ]
              }
            }
            """);

        ModuleManifestReader.TryRead(directory, out _, out var error).Should().BeFalse();
        error.Should().Contain("declares game 'eco:dupe' twice");
    }
}
