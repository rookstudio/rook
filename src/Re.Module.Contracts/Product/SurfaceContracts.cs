using Re.Vocab.Core;

namespace Re.Product;

/// <summary>One module-supplied surface. The host owns layout, focus, safety and navigation;
/// the module supplies only data. <see cref="Id"/> is a qualified, globally unique identifier
/// such as <c>library.catalog</c>. Version 1 is the only surface contract the host understands;
/// a surface declaring another version is skipped rather than guessed at.</summary>
public sealed record ModuleSurface(string Id, string Title, IReadOnlyList<SurfaceSection> Sections)
{
    /// <summary>The surface contract version. Version 1 is the only supported shape.</summary>
    public int Version { get; init; } = 1;

    /// <summary>The optional catalog role. Null means the surface has no catalog; a non-null
    /// empty catalog is present and authoritative.</summary>
    public SurfaceCatalog? Catalog { get; init; }

    /// <summary>Ordered host placements for this screen. Null supplies a sidebar link; an
    /// empty list has no direct link. The shared catalog uses its dedicated presentation.</summary>
    public IReadOnlyList<SurfaceMount>? Mounts { get; init; }
}

/// <summary>Host-owned destinations for data-only screen contributions.</summary>
public static class SurfaceSlots
{
    /// <summary>A navigation link in the sidebar.</summary>
    public const string Sidebar = "sidebar";
    /// <summary>A compact action in the window toolbar.</summary>
    public const string AppBar = "app-bar";
    /// <summary>A collapsible sidebar group populated by the named section.</summary>
    public const string Group = "group";
    /// <summary>A workspace link for games referenced by the named section.</summary>
    public const string Game = "game";
    /// <summary>Embeds the named section's matching game items in the game workspace.</summary>
    public const string GameTab = "game-tab";
    /// <summary>Offers the module in Library and Play, opening its matching game tab or section.</summary>
    public const string GameMenu = "game-menu";
}

/// <summary>One stable placement owned by its surface. Navigation stays inside the host.</summary>
public sealed record SurfaceMount(string Id, string Slot)
{
    /// <summary>Optional label instead of the screen or group title.</summary>
    public string? Title { get; init; }
    /// <summary>Target section. Required for group and game placements; game-tab and game-menu
    /// also require the section to contain an item with a matching game id.</summary>
    public string? SectionId { get; init; }
    /// <summary>Named or custom animated symbol.</summary>
    public SurfaceGlyph? Glyph { get; init; }
    /// <summary>Default order from 0 to 1000, before the user's local customization.</summary>
    public int Order { get; init; } = 300;
    /// <summary>Offer in customization without initially occupying space.</summary>
    public bool HiddenByDefault { get; init; }
}

/// <summary>Built-in symbol name and optional two-stroke vector on a 24-unit square.
/// The host interpolates the transforms on engagement; the name doubles as fallback.</summary>
public sealed record SurfaceGlyph(string Name)
{
    /// <summary>Absolute path using M, L, H, V, Q, C and Z only.</summary>
    public string? Outline { get; init; }
    /// <summary>Optional second path, in the same coordinate space.</summary>
    public string? Detail { get; init; }
    /// <summary>Rotation of the whole glyph in degrees.</summary>
    public int Rotation { get; init; }
    /// <summary>Upward travel in glyph units.</summary>
    public int Lift { get; init; }
    /// <summary>Additional rotation of the detail in degrees.</summary>
    public int DetailRotation { get; init; }
}

/// <summary>One ordered group of items on a surface.</summary>
public sealed record SurfaceSection(string Id, string Title, IReadOnlyList<SurfaceItem> Items);

/// <summary>One display item. A game opens its workspace; a package may be installed
/// through the owning provider. Items with neither are informational.</summary>
public sealed record SurfaceItem(
    string Id,
    string Title,
    string? Subtitle = null,
    string? GameId = null)
{
    /// <summary>Optional provider-owned package offer, never an executable command.</summary>
    public SurfacePackage? Package { get; init; }

    /// <summary>Optional provider-owned item id this row relates to, such as the installed
    /// tool row shown beside a game row. The host only correlates records; it never navigates
    /// or mutates through this id.</summary>
    public string? RelatedItemId { get; init; }

    /// <summary>Optional exact per-game target id this row addresses within
    /// <see cref="GameId"/>, carried unchanged by the host. Null addresses the game as a whole;
    /// a non-null id requires <see cref="GameId"/>.</summary>
    public string? TargetId { get; init; }

    /// <summary>Optional provider-owned typed form. Never combined with <see cref="Package"/>;
    /// may accompany <see cref="GameId"/>.</summary>
    public SurfaceForm? Form { get; init; }
}

/// <summary>A provider-owned typed form displayed for one surface item. Fields are declared,
/// never drawn; an editable form carries a human submit verb, a provider-owned revision token
/// and a closed set of effects. A null submit verb means the whole form is read-only and declares
/// no revision or effects.</summary>
public sealed record SurfaceForm(
    IReadOnlyList<Re.Vocab.Core.SettingField> Fields,
    string? Submit = null,
    string? Revision = null,
    IReadOnlyList<string>? Effects = null);

/// <summary>The closed set of lower-case effect tokens a surface form may declare.</summary>
public static class SurfaceFormEffects
{
    /// <summary>Writes provider-owned state.</summary>
    public const string Write = "write";
    /// <summary>Deletes provider-owned state.</summary>
    public const string Delete = "delete";
    /// <summary>Uses the network.</summary>
    public const string Network = "network";
    /// <summary>Starts or observes a process.</summary>
    public const string Process = "process";

    /// <summary>True when the token names one of the supported effect tokens.</summary>
    public static bool IsKnown(string? effect) =>
        effect is Write or Delete or Network or Process;
}

/// <summary>A reviewed form submission routed to the owning surface item. Values carry exact
/// editable field names and their canonical text; read-only fields and extra keys are rejected.</summary>
public sealed record SurfaceFormRequest(
    string SurfaceId,
    string ItemId,
    string Revision,
    IReadOnlyDictionary<string, string> Values);

/// <summary>Optional form submission capability on the provider of a surface. The host calls
/// <see cref="SubmitAsync"/> only after schema validation, a reviewed plan and a fresh
/// re-resolution; the provider rechecks semantics, revision and existing permissions before
/// writing. A refusal throws <see cref="SurfaceEditException"/>.</summary>
public interface ISurfaceFormProvider : IModuleSurfaceProvider
{
    /// <summary>Applies one validated form submission after rechecking semantics, revision and
    /// permissions.</summary>
    Task SubmitAsync(SurfaceFormRequest request, CancellationToken ct);
}

/// <summary>One private surface exchange request. <see cref="Action"/> must be declared in the
/// owning provider's <see cref="ISurfaceExchangeProvider.Exchanges"/>; <see cref="ItemId"/> when
/// supplied names an item in the current surface snapshot; <see cref="Input"/>, the sorted
/// <see cref="Options"/> map and the optional provider-owned <see cref="Revision"/> are bound
/// exactly into any reviewed plan and are never persisted or echoed in errors.</summary>
public sealed record SurfaceExchangeRequest(
    string SurfaceId,
    string Action,
    string? ItemId = null,
    string? Input = null,
    IReadOnlyDictionary<string, string>? Options = null,
    string? Revision = null);

/// <summary>Short-lived private result returned directly to the requesting caller. The output and
/// sections are sensitive direct data: they are never shown in overview, history, events, logs or
/// operation persistence.</summary>
public sealed record SurfaceExchangeResult(
    string? Output = null,
    IReadOnlyList<SurfaceSection>? Sections = null,
    string? Revision = null);

/// <summary>Optional private exchange capability on the provider of a surface. The provider
/// declares every supported action and its effect tokens statically so the host never trusts a
/// client effect list and never invokes an undeclared action. Effect tokens are the closed
/// <see cref="SurfaceFormEffects"/> set; an empty list declares a read-only action. A provider
/// refusal throws <see cref="SurfaceEditException"/> and may use any safe stable code.</summary>
public interface ISurfaceExchangeProvider : IModuleSurfaceProvider
{
    /// <summary>Every supported action mapped to its declared effect tokens. An unknown action is
    /// refused; an empty list is read-only; tokens come from <see cref="SurfaceFormEffects"/>.</summary>
    IReadOnlyDictionary<string, IReadOnlyList<string>> Exchanges { get; }

    /// <summary>Runs one declared action after the host has validated the request, ownership and
    /// required consent. The provider rechecks semantics, revision and permissions.</summary>
    Task<SurfaceExchangeResult> ExchangeAsync(
        SurfaceExchangeRequest request,
        CancellationToken ct = default);
}

/// <summary>Display metadata for a pinned build. Revision is an opaque SHA-512 identity
/// covering the exact install inputs; the provider retains the source and destination.</summary>
public sealed record SurfacePackage(
    string Version,
    string Provider,
    string Channel,
    string Architecture,
    long Bytes,
    string Revision,
    bool Compatible,
    bool Installed)
{
    /// <summary>Human-visible destination of the package, such as Steam or Rook.</summary>
    public string? Target { get; init; }

    /// <summary>Exact upstream safe release tag for display, never a URL or command.</summary>
    public string? ReleaseTag { get; init; }

    /// <summary>Earlier installed version shown when this offer installs alongside it instead
    /// of replacing it.</summary>
    public string? UpdateFrom { get; init; }

    /// <summary>Whether the owning provider supports removing this installed package.</summary>
    public bool CanRemove { get; init; }
}

/// <summary>Optional installation capability on the provider of a surface.</summary>
public interface ISurfacePackageInstaller : IModuleSurfaceProvider
{
    /// <summary>Install the reviewed offer, reporting progress. Recheck its revision and
    /// compatibility and refuse replacement of an existing installation.</summary>
    Task InstallAsync(string itemId, string revision, Action<string> report, CancellationToken ct);
}

/// <summary>Optional explicit removal capability on the provider of a surface. Removal is
/// never inferred from installation; the host plans a distinct delete review and calls this
/// method only after the reviewed plan is applied.</summary>
public interface ISurfacePackageRemover : ISurfacePackageInstaller
{
    /// <summary>Remove the reviewed installed package, reporting progress. Recheck its revision,
    /// ownership and usage and refuse while the package is still in use.</summary>
    Task RemoveAsync(string itemId, string revision, Action<string> report, CancellationToken ct);
}

/// <summary>The catalog role of a surface: canonical game entries and named collections. Entry
/// and member ids are canonical entry ids, while <see cref="SurfaceGame.GameId"/> names the
/// existing game card key.</summary>
public sealed record SurfaceCatalog(
    IReadOnlyList<SurfaceGame> Games,
    IReadOnlyList<SurfaceCollection> Collections);

/// <summary>One canonical catalog entry. <see cref="Id"/> is the canonical entry id and
/// <see cref="GameId"/> is the key to an existing game card. <see cref="Aliases"/> carries merged
/// game ids so lookups stay stable across migrations.</summary>
public sealed record SurfaceGame(
    string Id,
    string GameId,
    string Title,
    bool Favorite,
    bool Hidden)
{
    /// <summary>Merged game ids that resolve to this canonical entry.</summary>
    public IReadOnlyList<string> Aliases { get; init; } = [];

    /// <summary>The entry's own image, when the catalog has one.</summary>
    public ImageRef? Image { get; init; }

    /// <summary>Optional title and scene artwork for the entry.</summary>
    public GameBranding? Branding { get; init; }
}

/// <summary>A named collection of canonical entry ids. Membership order is preserved.</summary>
public sealed record SurfaceCollection(string Name, IReadOnlyList<string> Members);

/// <summary>A requested catalog edit routed to the owning surface. Only data is carried: the
/// host never executes a command from a provider or an edit.</summary>
public sealed record SurfaceEdit(string SurfaceId, string Kind)
{
    /// <summary>The item or canonical entry the edit addresses, when the kind needs one.</summary>
    public string? ItemId { get; init; }

    /// <summary>The collection name the edit addresses, when the kind needs one.</summary>
    public string? Collection { get; init; }

    /// <summary>The replacement collection name for <see cref="SurfaceEditKinds.RenameCollection"/>.</summary>
    public string? NewName { get; init; }

    /// <summary>The boolean value for <see cref="SurfaceEditKinds.SetFavorite"/> and
    /// <see cref="SurfaceEditKinds.SetMember"/>.</summary>
    public bool? Value { get; init; }

    /// <summary>Favorite canonical entry ids for an additive import.</summary>
    public IReadOnlyList<string>? Favorites { get; init; }

    /// <summary>Collections for an additive import.</summary>
    public IReadOnlyList<SurfaceCollection>? Collections { get; init; }
}

/// <summary>The closed set of surface edit kinds. Unknown tokens are rejected.</summary>
public static class SurfaceEditKinds
{
    /// <summary>Sets one entry's favorite flag.</summary>
    public const string SetFavorite = "set-favorite";

    /// <summary>Creates one named collection.</summary>
    public const string CreateCollection = "create-collection";

    /// <summary>Renames one collection.</summary>
    public const string RenameCollection = "rename-collection";

    /// <summary>Deletes one collection.</summary>
    public const string DeleteCollection = "delete-collection";

    /// <summary>Adds or removes one entry from a collection.</summary>
    public const string SetMember = "set-member";

    /// <summary>Merges favorite ids and collections additively and idempotently.</summary>
    public const string Import = "import";

    /// <summary>True when the token names one of the supported edit kinds.</summary>
    public static bool IsKnown(string? kind) =>
        kind is SetFavorite or CreateCollection or RenameCollection or DeleteCollection
            or SetMember or Import;
}

/// <summary>Stable host error codes for surface reads and edits.</summary>
public static class SurfaceErrorCodes
{
    /// <summary>No registered provider owns the requested surface id.</summary>
    public const string SurfaceNotFound = "surface.not-found";

    /// <summary>More than one provider claims the same surface id.</summary>
    public const string SurfaceAmbiguous = "surface.ambiguous";

    /// <summary>The provider returned a malformed or dangerous surface.</summary>
    public const string SurfaceInvalid = "surface.invalid";

    /// <summary>The surface declares a version this host does not understand.</summary>
    public const string SurfaceVersionUnsupported = "surface.version-unsupported";

    /// <summary>The surface has no catalog role and cannot accept a catalog edit.</summary>
    public const string SurfaceNotEditable = "surface.not-editable";

    /// <summary>The owning provider rejected the edit without a more specific code.</summary>
    public const string SurfaceEditRejected = "surface.edit-rejected";

    /// <summary>The owning provider is read-only and declined edits.</summary>
    public const string SurfaceEditUnsupported = "surface.edit-unsupported";

    /// <summary>The owning provider could not be read.</summary>
    public const string SurfaceUnavailable = "surface.unavailable";

    /// <summary>The provider's surface id does not match the admitted module owner.</summary>
    public const string SurfaceOwnerMismatch = "surface.owner-mismatch";
}

/// <summary>A typed refusal from a surface provider. The host maps <see cref="Code"/> to
/// <c>ApiError.Code</c> and redacts the exception message before returning it to a surface.</summary>
public sealed class SurfaceEditException(string code, string message) : Exception(message)
{
    /// <summary>The stable machine error token.</summary>
    public string Code { get; } = code;
}

/// <summary>A module-contributed surface provider. The host calls <see cref="ReadAsync"/> for
/// overview reads and routes an edit only to the provider that owns the target surface with a
/// catalog role. A read-only provider throws <see cref="NotSupportedException"/> from
/// <see cref="EditAsync"/>.</summary>
public interface IModuleSurfaceProvider
{
    /// <summary>Returns the current authoritative surface snapshot.</summary>
    Task<ModuleSurface> ReadAsync(CancellationToken ct);

    /// <summary>Applies one validated edit and returns the authoritative updated surface.</summary>
    Task<ModuleSurface> EditAsync(SurfaceEdit edit, CancellationToken ct);
}

/// <summary>One registered surface provider and the module owner the loader admitted it under.</summary>
public sealed record ModuleSurfaceRegistration(IModuleSurfaceProvider Provider, string? Owner)
{
    /// <summary>True when the host allows this registration to declare the shared catalog role.
    /// The loader stamps this from validated admission metadata (the library organizer
    /// capabilities and exclusive command root); a host-owned registration with a null owner is
    /// an explicit host composition and is trusted for the role.</summary>
    public bool CanOrganizeCatalog { get; init; }
}

/// <summary>The host-owned set of surface providers for one composition. Registration is mutable
/// during module loading; reads snapshot the active set. Owners are assigned by the loader from
/// module admission, never claimed by the provider itself.</summary>
public interface IModuleSurfaceRegistry
{
    /// <summary>A monotonic counter bumped by every real add or removal.</summary>
    long Revision { get; }

    /// <summary>Raised after a real add or removal, outside the registry lock.</summary>
    event EventHandler? Changed;

    /// <summary>Registers one provider. The owner is null for a host-owned provider and the
    /// admitted module id for a module contribution.</summary>
    IDisposable Register(IModuleSurfaceProvider provider, string? owner = null);

    /// <summary>Removes one provider by reference. Returns false when no entry owns it.</summary>
    bool Unregister(IModuleSurfaceProvider provider);

    /// <summary>Removes every provider registered under one owner.</summary>
    int RemoveOwner(string owner);

    /// <summary>An immutable snapshot of registered providers in registration order.</summary>
    IReadOnlyList<ModuleSurfaceRegistration> Snapshot();
}

/// <summary>The default surface registry over the shared provider registry. Duplicate provider
/// references are rejected; duplicate surface ids are rejected by the host when read.</summary>
public sealed class ModuleSurfaceRegistry : IModuleSurfaceRegistry
{
    private readonly ProviderRegistry<IModuleSurfaceProvider, IModuleSurfaceProvider> _providers =
        new(ReferenceEqualityComparer.Instance, ProviderConflictPolicy.Reject);
    private readonly Lock _organizerGate = new();
    private readonly HashSet<string> _organizerOwners = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public long Revision => _providers.Revision;

    /// <inheritdoc />
    public event EventHandler? Changed
    {
        add => _providers.Changed += value;
        remove => _providers.Changed -= value;
    }

    /// <inheritdoc />
    public IDisposable Register(IModuleSurfaceProvider provider, string? owner = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (owner is not null && string.IsNullOrWhiteSpace(owner))
            throw new ArgumentException("A surface provider owner must not be blank.", nameof(owner));
        return _providers.Register(provider, provider, owner: owner);
    }

    /// <inheritdoc />
    public bool Unregister(IModuleSurfaceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return _providers.Remove(provider);
    }

    /// <inheritdoc />
    public int RemoveOwner(string owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        lock (_organizerGate)
            _organizerOwners.Remove(owner);
        return _providers.RemoveOwner(owner);
    }

    /// <summary>Stamps one admitted module owner as holding the exclusive organizer role after
    /// the loader validated its manifest capabilities and command root. Host-owned registrations
    /// (null owner) do not need this stamp; a module-owned registration without it cannot
    /// declare the catalog role.</summary>
    public void MarkOrganizer(string owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        lock (_organizerGate)
            _organizerOwners.Add(owner);
    }

    /// <inheritdoc />
    public IReadOnlyList<ModuleSurfaceRegistration> Snapshot()
    {
        HashSet<string> organizers;
        lock (_organizerGate)
            organizers = new HashSet<string>(_organizerOwners, StringComparer.Ordinal);
        return
        [
            .. _providers.Entries().Select(entry => new ModuleSurfaceRegistration(
                entry.Provider,
                entry.Owner)
            {
                CanOrganizeCatalog = entry.Owner is null || organizers.Contains(entry.Owner),
            }),
        ];
    }

    /// <summary>Duplicate decisions recorded by the underlying provider registry.</summary>
    public IReadOnlyList<ProviderConflict<IModuleSurfaceProvider>> Conflicts =>
        _providers.Conflicts;
}
