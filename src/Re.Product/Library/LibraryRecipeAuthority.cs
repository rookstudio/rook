namespace Re.Product;

/// <summary>The recipe authority owned by <c>library.local</c>. Optional providers may read
/// recipes, propose a new entry, fill missing catalogue fields or change one profile's DLL
/// overrides; they never receive the raw store, so id rules, profile rules, duplicate handling and
/// metadata precedence stay in one module. A provider that needs this service declares
/// <c>after: ["library.local"]</c> in its manifest and requires it from the module services.</summary>
public interface ILibraryRecipeAuthority
{
    /// <summary>Every local recipe, ordered by display name and then id.</summary>
    Task<IReadOnlyList<LocalGame>> ListAsync(CancellationToken ct = default);

    /// <summary>One recipe by id, or null when it does not exist.</summary>
    Task<LocalGame?> GetAsync(string id, CancellationToken ct = default);

    /// <summary>Validates and adds a recipe only when its id is free. The returned normalized
    /// recipe carries the resolved runner kind and exactly one default profile.</summary>
    Task<LibraryAddResult> AddAsync(LocalGame game, CancellationToken ct = default);

    /// <summary>Fills only missing catalogue fields and artwork roles. A value already present on
    /// the recipe always wins, so an explicit <c>rl library set</c> is never overwritten by an
    /// importer or an online refresh. Returns null when the recipe disappeared.</summary>
    Task<LocalGame?> UpdateMetadataAsync(
        string id,
        LibraryMetadataPatch patch,
        CancellationToken ct = default);

    /// <summary>Replaces the named artwork roles. This is the explicit cache/import path; unlike
    /// <see cref="UpdateMetadataAsync"/> it may overwrite a role the person set, because moving a
    /// local image into the managed cache must update the stored path.</summary>
    Task<LocalGame?> UpdateArtworkAsync(
        string id,
        LibraryArtworkPatch artwork,
        CancellationToken ct = default);

    /// <summary>Rewrites one profile's DLL overrides atomically. The callback sees the current
    /// overrides and returns the replacement; a missing recipe or profile returns null.</summary>
    Task<LocalGame?> UpdateProfileOverridesAsync(
        string id,
        string profileId,
        Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>> update,
        CancellationToken ct = default);
}

/// <summary>Optional runner selection on the same recipe authority instance. A provider that
/// wants to point a profile at an installed managed runner casts the existing
/// <see cref="ILibraryRecipeAuthority"/> to this interface; no additional service is registered.
/// The caller supplies only a managed runner id, never an executable, arguments or path.</summary>
public interface ILibraryProfileRunnerAuthority
{
    /// <summary>Selects or clears one profile's managed runner under the store's atomic update
    /// rules. <paramref name="expectedRunnerId"/> must match the profile's current
    /// <see cref="LocalLaunchProfile.RunnerId"/> after trimming (blank means none) or the update
    /// is considered stale and refused. Blank <paramref name="runnerId"/> clears the runner id
    /// exactly like <c>library.profile.set --clear runner-id</c>; a nonblank value must name an
    /// installed managed runner resolved through the compatibility point. Unrelated profile
    /// fields and the default flag are preserved. Returns null when the game or profile does not
    /// exist; returns the current recipe without writing when the target already matches.</summary>
    /// <exception cref="InvalidOperationException">The current runner differs from
    /// <paramref name="expectedRunnerId"/> (stale update).</exception>
    /// <exception cref="ArgumentException">An id is blank, or <paramref name="runnerId"/> is not
    /// an installed managed runner or the compatibility provider refuses it.</exception>
    Task<LocalGame?> SetProfileRunnerAsync(
        string id,
        string profileId,
        string? expectedRunnerId,
        string runnerId,
        CancellationToken ct = default);
}

/// <summary>The outcome of one authority add. A refusal carries the stable local-game error code
/// and a message the command surface can print unchanged.</summary>
public sealed record LibraryAddResult(
    bool Added,
    LocalGame? Game,
    string? Code,
    string? Message)
{
    public static LibraryAddResult Success(LocalGame game) => new(true, game, null, null);

    public static LibraryAddResult Refused(string code, string message) =>
        new(false, null, code, message);
}

/// <summary>Optional catalogue fields an importer or metadata provider may fill. Null means
/// "leave the current value"; the authority never clears a field through this patch.</summary>
public sealed record LibraryMetadataPatch(
    int? Year = null,
    string? Developer = null,
    string? Publisher = null,
    string? Platform = null,
    string? Description = null,
    IReadOnlyList<string>? Genres = null,
    LibraryArtworkPatch? Artwork = null);

/// <summary>One artwork role to set. Null roles stay untouched; metadata and artwork never clear a
/// value the person set explicitly.</summary>
public sealed record LibraryArtworkPatch(
    string? Logo = null,
    string? Cover = null,
    string? Banner = null,
    string? Hero = null,
    string? Icon = null);
