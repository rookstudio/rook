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
    public void CommandRootsSelectTheModuleAndItsDependencyClosure()
    {
        var manifests = new[]
        {
            new ModuleManifest
            {
                Id = "recipe",
                SchemaVersion = 3,
                Contributes = new ModuleContributions(CommandRoots: ["recipe"]),
                After = ["loaders"],
            },
            new ModuleManifest { Id = "loaders" },
            new ModuleManifest { Id = "other" },
        };

        LauncherModuleLoader.ActiveModuleIds(manifests, "recipe")
            .Should().BeEquivalentTo("recipe", "loaders");
        LauncherModuleLoader.ActiveModuleIds(manifests, "other").Should().BeNull();
        LauncherModuleLoader.ActiveModuleIds(manifests, "unknown").Should().BeNull();
    }

    [Fact]
    public void CommandRootsRequireSchemaThreeAndRejectDuplicates()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("old");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "module.json"), """
            {
              "schemaVersion": 1,
              "id": "old",
              "assembly": "Old.dll",
              "entry": "Old.Module",
              "contributes": { "commandRoots": ["old"] }
            }
            """);
        ModuleManifestReader.TryRead(directory, out _, out var schemaError).Should().BeFalse();
        schemaError.Should().Contain("contributes requires schema 3");

        var duplicate = tree.PathFor("due");
        Directory.CreateDirectory(duplicate);
        File.WriteAllText(Path.Combine(duplicate, "module.json"), """
            {
              "schemaVersion": 3,
              "id": "due",
              "assembly": "Due.dll",
              "entry": "Due.Module",
              "contributes": { "commandRoots": ["recipe", "recipe"] }
            }
            """);
        ModuleManifestReader.TryRead(duplicate, out _, out var rootError).Should().BeFalse();
        rootError.Should().Contain("declares command root 'recipe' twice");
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

public sealed class ModuleManifestHardeningTests
{
    private static string ReadError(string json)
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("m");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "module.json"), json);
        ModuleManifestReader.TryRead(directory, out _, out var error).Should().BeFalse();
        return error;
    }

    [Fact]
    public void NullDependencyIsRefusedBeforeOrdering()
    {
        ReadError("""
            {"schemaVersion":3,"id":"m","assembly":"M.dll","entry":"M","after":[null]}
            """).Should().Contain("invalid after id");
    }

    [Fact]
    public void SchemaThreeGameNeedsACatalog()
    {
        ReadError("""
            {"schemaVersion":3,"kind":"game","id":"m","assembly":"M.dll","entry":"M"}
            """).Should().Contain("without contributes.games");
    }

    [Fact]
    public void SignedContributesRequiresSignatureVersionThree()
    {
        ReadError("""
            {"schemaVersion":3,"id":"m","assembly":"M.dll","entry":"M",
             "signature":"abc","signatureVersion":2,"files":[{"path":"M.dll","sha256":"0000000000000000000000000000000000000000000000000000000000000000"}],
             "contributes":{"games":[{"id":"eco:m","name":"M"}]}}
            """).Should().Contain("catalog requires signature version 3");
    }

    [Fact]
    public void CanonicalDelimitersAreRefusedInCatalogValues()
    {
        ReadError("""
            {"schemaVersion":3,"id":"m","assembly":"M.dll","entry":"M",
             "contributes":{"games":[{"id":"eco:m","name":"M","storeIds":{"steam":"a,b"}}]}}
            """).Should().Contain("invalid store id entry");
    }

    [Fact]
    public void ControlCharactersAreRefusedInSettings()
    {
        ReadError("""
            {"schemaVersion":3,"id":"m","assembly":"M.dll","entry":"M","settings":["bad\u001bkey"]}
            """).Should().Contain("invalid settings entry");
    }
}
