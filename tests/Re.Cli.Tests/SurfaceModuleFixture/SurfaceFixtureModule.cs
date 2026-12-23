using Re.Module.Sdk;
using Re.Product;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Cli.Tests.SurfaceModuleFixture;

/// <summary>Real module assembly loaded through the production launcher module loader. The
/// fixture module declares the library command root and both library capabilities its manifests
/// must declare to own the catalog-role surface; both module entries are tested one at a time so
/// the root stays exclusive.</summary>
public sealed class SurfaceFixtureModule : ILauncherModule
{
    public string Id => "surface-fixture";

    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("library", "Fixture library surface", 35),
    ];

    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        FixtureSurfaceRegistration.Register(
            builder,
            new FixtureSurfaceProvider("surface-fixture.catalog", "Fixture Surface"));
    }
}

/// <summary>Second entry in the same fixture assembly, used after a reload to prove the replaced
/// module owns its own surface namespace and the previous provider instance is gone.</summary>
public sealed class SurfaceReloadedFixtureModule : ILauncherModule
{
    public string Id => "surface-fixture-reloaded";

    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("library", "Reloaded fixture library surface", 35),
    ];

    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        FixtureSurfaceRegistration.Register(
            builder,
            new FixtureSurfaceProvider("surface-fixture-reloaded.catalog", "Reloaded Fixture Surface"));
    }
}

internal static class FixtureSurfaceRegistration
{
    internal static void Register(IModuleConfiguration builder, IModuleSurfaceProvider provider)
    {
        var registry = builder.Services.Find<IModuleSurfaceRegistry>()
            ?? throw new InvalidOperationException(
                "The host composition did not provide a module surface registry.");
        registry.Register(provider);
    }
}

internal sealed class FixtureSurfaceProvider : IModuleSurfaceProvider
{
    private readonly Lock _gate = new();
    private ModuleSurface _surface;

    internal FixtureSurfaceProvider(string surfaceId, string title)
    {
        _surface = new ModuleSurface(surfaceId, title,
        [
            new SurfaceSection("main", "Main",
            [
                new SurfaceItem("item-one", "First item", "Opens the first game", "eco:one"),
            ]),
        ])
        {
            Version = 1,
            Catalog = new SurfaceCatalog(
                [
                    new SurfaceGame("canonical-one", "eco:one", "Game One", Favorite: false, Hidden: false)
                    {
                        Aliases = ["eco:legacy"],
                    },
                    new SurfaceGame("canonical-two", "eco:two", "Game Two", Favorite: false, Hidden: true),
                ],
                [new SurfaceCollection("Starter", ["canonical-one"])]),
        };
    }

    public Task<ModuleSurface> ReadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
            return Task.FromResult(_surface);
    }

    public Task<ModuleSurface> EditAsync(SurfaceEdit edit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _surface = Apply(_surface, edit);
            return Task.FromResult(_surface);
        }
    }

    private static ModuleSurface Apply(ModuleSurface surface, SurfaceEdit edit)
    {
        var catalog = surface.Catalog
            ?? throw Reject(SurfaceErrorCodes.SurfaceNotEditable, "The fixture surface has no catalog.");
        switch (edit.Kind)
        {
            case SurfaceEditKinds.SetFavorite:
            {
                var itemId = Require(edit.ItemId, nameof(edit.ItemId));
                var value = edit.Value
                    ?? throw Reject(SurfaceErrorCodes.SurfaceInvalid, "set-favorite needs a value.");
                var games = catalog.Games.ToArray();
                var index = FindCanonical(games, itemId);
                if (index < 0)
                    throw Reject(SurfaceErrorCodes.SurfaceNotFound, $"No catalog entry '{itemId}'.");
                games[index] = games[index] with { Favorite = value };
                return surface with { Catalog = catalog with { Games = games } };
            }
            case SurfaceEditKinds.CreateCollection:
            {
                var name = Require(edit.Collection, nameof(edit.Collection));
                if (catalog.Collections.Any(collection =>
                        string.Equals(collection.Name, name, StringComparison.Ordinal)))
                {
                    throw Reject(
                        SurfaceErrorCodes.SurfaceEditRejected,
                        $"Collection '{name}' already exists.");
                }
                return surface with
                {
                    Catalog = catalog with
                    {
                        Collections = [.. catalog.Collections, new SurfaceCollection(name, [])],
                    },
                };
            }
            case SurfaceEditKinds.SetMember:
            {
                var collectionName = Require(edit.Collection, nameof(edit.Collection));
                var itemId = Require(edit.ItemId, nameof(edit.ItemId));
                var value = edit.Value
                    ?? throw Reject(SurfaceErrorCodes.SurfaceInvalid, "set-member needs a value.");
                if (FindCanonical(catalog.Games, itemId) < 0)
                    throw Reject(SurfaceErrorCodes.SurfaceNotFound, $"No catalog entry '{itemId}'.");
                var collections = catalog.Collections.ToArray();
                var index = Array.FindIndex(collections, collection =>
                    string.Equals(collection.Name, collectionName, StringComparison.Ordinal));
                if (index < 0)
                    throw Reject(SurfaceErrorCodes.SurfaceNotFound, $"No collection '{collectionName}'.");
                var members = collections[index].Members.ToList();
                var present = members.Contains(itemId, StringComparer.Ordinal);
                if (value && !present)
                    members.Add(itemId);
                else if (!value && present)
                    members.RemoveAll(member => string.Equals(member, itemId, StringComparison.Ordinal));
                collections[index] = collections[index] with { Members = members.ToArray() };
                return surface with { Catalog = catalog with { Collections = collections } };
            }
            default:
                throw Reject(
                    SurfaceErrorCodes.SurfaceEditRejected,
                    $"Unsupported fixture edit kind '{edit.Kind}'.");
        }
    }

    private static int FindCanonical(IReadOnlyList<SurfaceGame> games, string id)
    {
        for (var index = 0; index < games.Count; index++)
        {
            if (string.Equals(games[index].Id, id, StringComparison.Ordinal))
                return index;
        }
        return -1;
    }

    private static string Require(string? value, string name) =>
        string.IsNullOrWhiteSpace(value)
            ? throw Reject(SurfaceErrorCodes.SurfaceInvalid, $"'{name}' is required.")
            : value;

    private static SurfaceEditException Reject(string code, string message) => new(code, message);
}
