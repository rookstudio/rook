using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;

namespace Rook.Desktop.App.Headless.Tests.Support;

/// <summary>Shared builders for module-supplied surface fixtures and the scripted API's
/// <see cref="ISurfaceApi"/> seam. Tests can either hand a surface to a scripted API directly or
/// wrap it in <see cref="MutableSurfaceCatalog"/> to exercise realistic edit semantics.</summary>
internal static class SurfaceTestData
{
    /// <summary>Creates an ordinary version-1 surface with the supplied sections.</summary>
    public static ModuleSurface Surface(
        string id,
        string title,
        IReadOnlyList<SurfaceSection>? sections = null,
        SurfaceCatalog? catalog = null,
        int version = 1) =>
        new(id, title, sections ?? [])
        {
            Version = version,
            Catalog = catalog,
        };

    /// <summary>Creates a catalog-bearing surface. Sections are optional because a catalog surface
    /// may also present informational sections.</summary>
    public static ModuleSurface Catalog(
        string id,
        string title,
        IReadOnlyList<SurfaceGame> games,
        IReadOnlyList<SurfaceCollection>? collections = null,
        IReadOnlyList<SurfaceSection>? sections = null,
        int version = 1) =>
        Surface(id, title, sections, new SurfaceCatalog(games, collections ?? []), version);

    /// <summary>Creates one surface section.</summary>
    public static SurfaceSection Section(string id, string title, params SurfaceItem[] items) =>
        new(id, title, items);

    /// <summary>Creates one informational or game-opening item.</summary>
    public static SurfaceItem Item(
        string id,
        string title,
        string? subtitle = null,
        string? gameId = null) =>
        new(id, title, subtitle, gameId);

    /// <summary>Creates a stable 128-character lowercase hex revision token for offer fixtures.</summary>
    public static string Revision(char fill = 'a') => new(fill, 128);

    /// <summary>Creates display metadata for one pinned package offer.</summary>
    public static SurfacePackage Package(
        string? revision = null,
        bool installed = false,
        bool compatible = true,
        string version = "1.0",
        string provider = "proton-ge",
        string channel = "stable",
        string architecture = "x86_64",
        long bytes = 1048576) =>
        new(version, provider, channel, architecture, bytes,
            revision ?? Revision(), compatible, installed);

    /// <summary>Creates a package-bearing offer item.</summary>
    public static SurfaceItem Offer(
        string id,
        string title,
        SurfacePackage package,
        string? subtitle = null) =>
        new(id, title, subtitle) { Package = package };

    /// <summary>Creates one catalog entry. <paramref name="id"/> is canonical; <paramref name="gameId"/>
    /// keys the existing library card.</summary>
    public static SurfaceGame Game(
        string id,
        string gameId,
        string title,
        bool favorite = false,
        bool hidden = false,
        IReadOnlyList<string>? aliases = null,
        ImageRef? image = null,
        GameBranding? branding = null) =>
        new(id, gameId, title, favorite, hidden)
        {
            Aliases = aliases ?? [],
            Image = image,
            Branding = branding,
        };

    /// <summary>Creates a named collection whose members are canonical surface-game ids.</summary>
    public static SurfaceCollection Collection(string name, params string[] members) =>
        new(name, members);

    /// <summary>Creates a set-favorite edit.</summary>
    public static SurfaceEdit SetFavorite(string surfaceId, string itemId, bool value = true) =>
        new(surfaceId, SurfaceEditKinds.SetFavorite)
        {
            ItemId = itemId,
            Value = value,
        };

    /// <summary>Creates a collection-creation edit. The host carries the new name in
    /// <see cref="SurfaceEdit.Collection"/>.</summary>
    public static SurfaceEdit CreateCollection(string surfaceId, string name) =>
        new(surfaceId, SurfaceEditKinds.CreateCollection)
        {
            Collection = name,
        };

    /// <summary>Creates a collection-rename edit.</summary>
    public static SurfaceEdit RenameCollection(string surfaceId, string collection, string newName) =>
        new(surfaceId, SurfaceEditKinds.RenameCollection)
        {
            Collection = collection,
            NewName = newName,
        };

    /// <summary>Creates a collection-deletion edit.</summary>
    public static SurfaceEdit DeleteCollection(string surfaceId, string collection) =>
        new(surfaceId, SurfaceEditKinds.DeleteCollection)
        {
            Collection = collection,
        };

    /// <summary>Creates a collection-membership edit.</summary>
    public static SurfaceEdit SetMember(
        string surfaceId,
        string collection,
        string itemId,
        bool value = true) =>
        new(surfaceId, SurfaceEditKinds.SetMember)
        {
            Collection = collection,
            ItemId = itemId,
            Value = value,
        };

    /// <summary>Creates an additive, idempotent import edit.</summary>
    public static SurfaceEdit Import(
        string surfaceId,
        IReadOnlyList<string>? favorites = null,
        IReadOnlyList<SurfaceCollection>? collections = null) =>
        new(surfaceId, SurfaceEditKinds.Import)
        {
            Favorites = favorites,
            Collections = collections,
        };
}

/// <summary>In-memory catalog surface backing the scripted API. It implements the same edit
/// semantics the host expects from a real provider: favorite/member booleans, collection lifecycle,
/// and additive idempotent imports that retain existing and unknown members. Applied edits are
/// exposed for assertions; <see cref="Intercept"/> can inject a timeout, typed failure or stale
/// snapshot return.</summary>
internal sealed class MutableSurfaceCatalog
{
    private readonly object _gate = new();
    private readonly List<SurfaceEdit> _edits = [];
    private ModuleSurface _surface;

    /// <summary>Wraps one catalog-bearing surface.</summary>
    public MutableSurfaceCatalog(ModuleSurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        _surface = surface;
    }

    /// <summary>Latest authoritative surface after the last successful edit.</summary>
    public ModuleSurface Current
    {
        get
        {
            lock (_gate)
                return _surface;
        }
    }

    /// <summary>Edits that were successfully applied, in application order.</summary>
    public IReadOnlyList<SurfaceEdit> Edits
    {
        get
        {
            lock (_gate)
                return _edits.ToArray();
        }
    }

    /// <summary>Optional failure hook invoked before applying an edit. Returning an exception makes
    /// the edit fail without changing the current surface; returning a surface short-circuits the
    /// normal edit (useful for stale-snapshot scenarios); returning null applies the edit.</summary>
    public Func<SurfaceEdit, ModuleSurface, object?>? Intercept { get; set; }

    /// <summary>Applies one edit and returns the updated authoritative snapshot.</summary>
    public Task<ModuleSurface> EditAsync(SurfaceEdit edit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        try
        {
            ct.ThrowIfCancellationRequested();
            ValidateEdit(edit);
            lock (_gate)
            {
                var intercepted = Intercept?.Invoke(edit, _surface);
                if (intercepted is Exception exception)
                    return Task.FromException<ModuleSurface>(exception);
                if (intercepted is ModuleSurface overrideSurface)
                    return Task.FromResult(overrideSurface);
                var updated = Apply(_surface, edit);
                _surface = updated;
                _edits.Add(edit);
                return Task.FromResult(updated);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Task.FromException<ModuleSurface>(exception);
        }
    }

    private static ModuleSurface Apply(ModuleSurface surface, SurfaceEdit edit)
    {
        if (!string.Equals(surface.Id, edit.SurfaceId, StringComparison.Ordinal))
            throw Error(SurfaceErrorCodes.SurfaceNotFound, $"Surface '{edit.SurfaceId}' was not found.");
        if (surface.Catalog is not { } catalog)
            throw Error(SurfaceErrorCodes.SurfaceNotEditable, $"Surface '{surface.Id}' has no catalog.");
        return edit.Kind switch
        {
            SurfaceEditKinds.SetFavorite => SetFavorite(surface, catalog, edit),
            SurfaceEditKinds.CreateCollection => CreateCollection(surface, catalog, edit),
            SurfaceEditKinds.RenameCollection => RenameCollection(surface, catalog, edit),
            SurfaceEditKinds.DeleteCollection => DeleteCollection(surface, catalog, edit),
            SurfaceEditKinds.SetMember => SetMember(surface, catalog, edit),
            SurfaceEditKinds.Import => Import(surface, catalog, edit),
            _ => throw Error(SurfaceErrorCodes.SurfaceEditRejected, $"Unsupported surface edit kind '{edit.Kind}'."),
        };
    }

    private static ModuleSurface SetFavorite(ModuleSurface surface, SurfaceCatalog catalog, SurfaceEdit edit)
    {
        var itemId = Require(edit.ItemId, nameof(edit.ItemId));
        var favorite = edit.Value ?? throw Invalid("SetFavorite requires a value.");
        RequireGame(catalog, itemId);
        return surface with
        {
            Catalog = catalog with
            {
                Games = catalog.Games
                    .Select(game => string.Equals(game.Id, itemId, StringComparison.Ordinal)
                        ? game with { Favorite = favorite }
                        : game)
                    .ToArray(),
            },
        };
    }

    private static ModuleSurface CreateCollection(ModuleSurface surface, SurfaceCatalog catalog, SurfaceEdit edit)
    {
        var name = Require(edit.Collection, nameof(edit.Collection));
        if (FindCollection(catalog, name) >= 0)
            throw Invalid($"Collection '{name}' already exists.");
        var collections = catalog.Collections.ToList();
        collections.Add(new SurfaceCollection(name, []));
        return surface with { Catalog = catalog with { Collections = collections.ToArray() } };
    }

    private static ModuleSurface RenameCollection(ModuleSurface surface, SurfaceCatalog catalog, SurfaceEdit edit)
    {
        var oldName = Require(edit.Collection, nameof(edit.Collection));
        var newName = Require(edit.NewName, nameof(edit.NewName)).Trim();
        var index = FindCollection(catalog, oldName);
        if (index < 0)
            throw Error(SurfaceErrorCodes.SurfaceEditRejected, $"Collection '{oldName}' was not found.");
        var duplicate = FindCollection(catalog, newName);
        if (duplicate >= 0 && duplicate != index)
            throw Invalid($"Collection '{newName}' already exists.");
        var collections = catalog.Collections.ToArray();
        collections[index] = collections[index] with { Name = newName };
        return surface with { Catalog = catalog with { Collections = collections } };
    }

    private static ModuleSurface DeleteCollection(ModuleSurface surface, SurfaceCatalog catalog, SurfaceEdit edit)
    {
        var name = Require(edit.Collection, nameof(edit.Collection));
        var index = FindCollection(catalog, name);
        if (index < 0)
            throw Error(SurfaceErrorCodes.SurfaceEditRejected, $"Collection '{name}' was not found.");
        var collections = catalog.Collections.ToArray();
        return surface with
        {
            Catalog = catalog with
            {
                Collections = collections.Where((_, position) => position != index).ToArray(),
            },
        };
    }

    private static ModuleSurface SetMember(ModuleSurface surface, SurfaceCatalog catalog, SurfaceEdit edit)
    {
        var name = Require(edit.Collection, nameof(edit.Collection));
        var itemId = Require(edit.ItemId, nameof(edit.ItemId));
        var include = edit.Value ?? throw Invalid("SetMember requires a value.");
        var index = FindCollection(catalog, name);
        if (index < 0)
            throw Error(SurfaceErrorCodes.SurfaceEditRejected, $"Collection '{name}' was not found.");
        RequireGame(catalog, itemId);
        var collections = catalog.Collections.ToArray();
        var members = collections[index].Members.ToList();
        if (include)
        {
            if (!members.Contains(itemId, StringComparer.Ordinal))
                members.Add(itemId);
        }
        else
        {
            members.RemoveAll(member => string.Equals(member, itemId, StringComparison.Ordinal));
        }
        collections[index] = collections[index] with { Members = members.ToArray() };
        return surface with { Catalog = catalog with { Collections = collections } };
    }

    private static ModuleSurface Import(ModuleSurface surface, SurfaceCatalog catalog, SurfaceEdit edit)
    {
        var games = catalog.Games.ToArray();
        if (edit.Favorites is { } favorites)
        {
            var wanted = favorites.ToHashSet(StringComparer.Ordinal);
            for (var index = 0; index < games.Length; index++)
            {
                if (wanted.Contains(games[index].Id))
                    games[index] = games[index] with { Favorite = true };
            }
        }

        var collections = catalog.Collections.ToList();
        if (edit.Collections is { } incoming)
        {
            foreach (var collection in incoming)
            {
                var name = Require(collection.Name, nameof(collection.Name)).Trim();
                var index = FindCollection(catalog with { Collections = collections.ToArray() }, name);
                if (index < 0)
                {
                    collections.Add(new SurfaceCollection(
                        name,
                        collection.Members.Distinct(StringComparer.Ordinal).ToArray()));
                    continue;
                }
                var existing = collections[index];
                var members = existing.Members.ToList();
                foreach (var member in collection.Members)
                {
                    if (!members.Contains(member, StringComparer.Ordinal))
                        members.Add(member);
                }
                collections[index] = existing with { Members = members.ToArray() };
            }
        }

        return surface with
        {
            Catalog = catalog with
            {
                Games = games,
                Collections = collections.ToArray(),
            },
        };
    }

    private static int FindCollection(SurfaceCatalog catalog, string name)
    {
        for (var index = 0; index < catalog.Collections.Count; index++)
        {
            if (string.Equals(catalog.Collections[index].Name, name, StringComparison.OrdinalIgnoreCase))
                return index;
        }
        return -1;
    }

    private static void RequireGame(SurfaceCatalog catalog, string itemId)
    {
        if (!catalog.Games.Any(game => string.Equals(game.Id, itemId, StringComparison.Ordinal)))
            throw Error(SurfaceErrorCodes.SurfaceEditRejected, $"Catalog entry '{itemId}' was not found.");
    }

    private static string Require(string? value, string name) =>
        string.IsNullOrWhiteSpace(value)
            ? throw Invalid($"{name} is required.")
            : value;

    private static void ValidateEdit(SurfaceEdit edit)
    {
        switch (edit.Kind)
        {
            case SurfaceEditKinds.SetFavorite:
                RequireCanonical(edit.ItemId, nameof(edit.ItemId));
                if (edit.Value is null)
                    throw InvalidArgument("'Value' is required for set-favorite.");
                Reject(edit.Collection, nameof(edit.Collection));
                Reject(edit.NewName, nameof(edit.NewName));
                Reject(edit.Favorites, nameof(edit.Favorites));
                Reject(edit.Collections, nameof(edit.Collections));
                break;
            case SurfaceEditKinds.CreateCollection:
                RequireCollectionName(edit.Collection, nameof(edit.Collection));
                Reject(edit.ItemId, nameof(edit.ItemId));
                Reject(edit.NewName, nameof(edit.NewName));
                if (edit.Value is not null)
                    throw InvalidArgument("'Value' is not valid for create-collection.");
                Reject(edit.Favorites, nameof(edit.Favorites));
                Reject(edit.Collections, nameof(edit.Collections));
                break;
            case SurfaceEditKinds.RenameCollection:
                RequireCollectionName(edit.Collection, nameof(edit.Collection));
                RequireCollectionName(edit.NewName, nameof(edit.NewName));
                Reject(edit.ItemId, nameof(edit.ItemId));
                if (edit.Value is not null)
                    throw InvalidArgument("'Value' is not valid for rename-collection.");
                Reject(edit.Favorites, nameof(edit.Favorites));
                Reject(edit.Collections, nameof(edit.Collections));
                break;
            case SurfaceEditKinds.DeleteCollection:
                RequireCollectionName(edit.Collection, nameof(edit.Collection));
                Reject(edit.ItemId, nameof(edit.ItemId));
                Reject(edit.NewName, nameof(edit.NewName));
                if (edit.Value is not null)
                    throw InvalidArgument("'Value' is not valid for delete-collection.");
                Reject(edit.Favorites, nameof(edit.Favorites));
                Reject(edit.Collections, nameof(edit.Collections));
                break;
            case SurfaceEditKinds.SetMember:
                RequireCollectionName(edit.Collection, nameof(edit.Collection));
                RequireCanonical(edit.ItemId, nameof(edit.ItemId));
                if (edit.Value is null)
                    throw InvalidArgument("'Value' is required for set-member.");
                Reject(edit.NewName, nameof(edit.NewName));
                Reject(edit.Favorites, nameof(edit.Favorites));
                Reject(edit.Collections, nameof(edit.Collections));
                break;
            case SurfaceEditKinds.Import:
                if (edit.Favorites is null && edit.Collections is null)
                    throw InvalidArgument("An import must supply 'Favorites' and/or 'Collections'.");
                Reject(edit.ItemId, nameof(edit.ItemId));
                Reject(edit.Collection, nameof(edit.Collection));
                Reject(edit.NewName, nameof(edit.NewName));
                if (edit.Value is not null)
                    throw InvalidArgument("'Value' is not valid for import.");
                ValidateFavorites(edit.Favorites);
                ValidateCollections(edit.Collections);
                break;
            default:
                throw InvalidArgument($"Unsupported surface edit kind '{edit.Kind}'.");
        }
    }

    private static void ValidateFavorites(IReadOnlyList<string>? favorites)
    {
        if (favorites is null)
            return;
        foreach (var favorite in favorites)
            RequireCanonical(favorite, nameof(favorites));
    }

    private static void ValidateCollections(IReadOnlyList<SurfaceCollection>? collections)
    {
        if (collections is null)
            return;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var collection in collections)
        {
            if (collection is null)
                throw InvalidArgument("A collection must not be null.");
            RequireCollectionName(collection.Name, nameof(collection.Name));
            if (!names.Add(collection.Name))
                throw InvalidArgument($"Collection '{collection.Name}' is duplicated.");
            if (collection.Members is null)
                throw InvalidArgument("A collection must carry a member list.");
            foreach (var member in collection.Members)
                RequireCanonical(member, nameof(collection.Members));
        }
    }

    private static void RequireCanonical(string? value, string name)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length > 512
            || string.IsNullOrWhiteSpace(value)
            || !string.Equals(value, value.Trim(), StringComparison.Ordinal)
            || !char.IsAsciiLetterOrDigit(value[0])
            || value.Contains("..", StringComparison.Ordinal)
            || value[^1] is ':' or '.')
        {
            throw InvalidArgument($"'{name}' must be a safe non-empty id.");
        }
        foreach (var character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character)
                && character is not ('_' or '-' or ':' or '.'))
            {
                throw InvalidArgument($"'{name}' must be a safe non-empty id.");
            }
        }
    }

    private static void RequireCollectionName(string? value, string name)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length > 128
            || !string.Equals(value, value.Trim(), StringComparison.Ordinal)
            || value.Any(char.IsControl))
        {
            throw InvalidArgument($"'{name}' must be a safe non-empty collection name.");
        }
    }

    private static void Reject(string? value, string name)
    {
        if (value is not null)
            throw InvalidArgument($"'{name}' is not valid for this edit kind.");
    }

    private static void Reject<T>(IReadOnlyList<T>? value, string name)
        where T : class
    {
        if (value is not null)
            throw InvalidArgument($"'{name}' is not valid for this edit kind.");
    }

    private static ApiException Invalid(string message) =>
        Error(SurfaceErrorCodes.SurfaceEditRejected, message);

    private static ApiException InvalidArgument(string message) =>
        Error(ApiErrorCodes.ArgumentInvalid, message);

    private static ApiException Error(string code, string message) =>
        new(new ApiError(code, message, new Dictionary<string, string>(StringComparer.Ordinal)));
}
