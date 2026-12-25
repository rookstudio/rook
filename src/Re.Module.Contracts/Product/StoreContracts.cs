namespace Re.Product;

/// <summary>One app as a store provider reports it. The model names no store: <see cref="Kind"/>,
/// <see cref="Id"/> and the facts are provider-owned, and a generic consumer never parses the id
/// or infers the store from it.</summary>
/// <param name="Kind">The store kind token, equal to the owning integration's <see cref="IStoreIntegration.Kind"/>.</param>
/// <param name="Id">The provider-owned app id. Stores may use non-numeric ids.</param>
/// <param name="Name">The display name, or a neutral fallback when the store has none.</param>
/// <param name="Installed">True only when the store reports complete installed content.</param>
/// <param name="InstallDirectory">The absolute install directory, when known.</param>
/// <param name="LibraryRoot">The library root that owns the install, when known.</param>
/// <param name="Running">Whether the provider reports the app process running.</param>
/// <param name="BuildId">The store's build id, when it records one.</param>
/// <param name="UpdatedAt">When the store last updated the install, when known.</param>
public sealed record StoreApp(
    string Kind,
    string Id,
    string Name,
    bool Installed,
    string? InstallDirectory = null,
    string? LibraryRoot = null,
    bool Running = false,
    string? BuildId = null,
    DateTimeOffset? UpdatedAt = null)
{
    /// <summary>A stable install state token, defaulting from <see cref="Installed"/>.</summary>
    public string InstallState { get; init; } = Installed
        ? LauncherGameInstallState.Installed
        : LauncherGameInstallState.NotInstalled;

    /// <summary>Short provider-owned install detail, when the provider wants to show one.</summary>
    public string? InstallDetail { get; init; }

    /// <summary>Opaque provider facts a surface may display; never a launch decision input.</summary>
    public IReadOnlyDictionary<string, string> Facts { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>One request to hand a launch to a store client.</summary>
/// <param name="AppId">The provider-owned app id.</param>
/// <param name="Arguments">Optional game arguments passed through the store.</param>
public sealed record StoreLaunchRequest(
    string AppId,
    IReadOnlyList<string>? Arguments = null);

/// <summary>The exact command line a store client would receive for a handoff, kept as data so a
/// preview can render it without starting the client.</summary>
/// <param name="Program">The executable the launcher would start.</param>
/// <param name="Arguments">The arguments in order.</param>
public sealed record StoreLaunchCommand(
    string Program,
    IReadOnlyList<string> Arguments)
{
    /// <summary>The command line as a person reads it.</summary>
    public string CommandLine =>
        string.Join(' ', new[] { Program }.Concat(Arguments).Select(Quote));

    private static string Quote(string value) =>
        value.Contains(' ', StringComparison.Ordinal) ? $"\"{value}\"" : value;
}

/// <summary>The outcome of asking a store client to launch an app. The store owns the game
/// process, so <see cref="Started"/> means the client accepted the request.</summary>
/// <param name="Started">True when the store client accepted the request.</param>
/// <param name="ErrorCode">A stable refusal code, or null when accepted.</param>
/// <param name="Error">A human-readable failure message, or null when accepted.</param>
/// <param name="Output">Bounded client output, when any was captured.</param>
/// <param name="ExitCode">The client front process exit code, when it exited.</param>
public sealed record StoreLaunchResult(
    bool Started,
    string? ErrorCode = null,
    string? Error = null,
    string? Output = null,
    int? ExitCode = null);

/// <summary>A store provider's generic integration. One module contributes one integration per
/// store kind; generic surfaces discover apps, build launch environment, hand launches to the
/// store, locate capture roots and publish an external identity without naming a store type.</summary>
public interface IStoreIntegration
{
    /// <summary>The lowercase store kind token packs name, such as <c>example-store</c>.</summary>
    string Kind { get; }

    /// <summary>The human-readable store name used in status and next-command text.</summary>
    string DisplayName { get; }

    /// <summary>The stable evidence source token for <see cref="LauncherGameInstallEvidence"/>.</summary>
    string InstallEvidenceKind { get; }

    /// <summary>True when the store client or root is present on this machine.</summary>
    bool IsAvailable { get; }

    /// <summary>The discovered store root, or null when the store is absent.</summary>
    string? Root { get; }

    /// <summary>Content directories a dependent guest can request under a read-only
    /// library grant. Primary library first; exclude client settings and credentials.</summary>
    IReadOnlyList<string> LibraryContentRoots => [];

    /// <summary>Discovers the requested app ids in one provider-level read. A missing manifest is
    /// simply absent from the result; ids the provider does not recognize are ignored. The provider
    /// owns its short-lived cache so a status batch does not scan once per pack.</summary>
    IReadOnlyList<StoreApp> Discover(IReadOnlyCollection<string> appIds);

    /// <summary>Finds one app by id, or null when the store has no manifest for it.</summary>
    StoreApp? FindApp(string appId);

    /// <summary>Builds the handoff command line without starting the store client. Throws
    /// <see cref="InvalidOperationException"/> when the store client is unavailable.</summary>
    StoreLaunchCommand BuildLaunchCommand(StoreLaunchRequest request);

    /// <summary>Asks the store client to launch an app. The caller owns consent and gate checks.</summary>
    Task<StoreLaunchResult> LaunchAsync(StoreLaunchRequest request, CancellationToken ct = default);

    /// <summary>The environment variables a direct launch must set for this app.</summary>
    IReadOnlyDictionary<string, string> LaunchEnvironment(StoreApp app);

    /// <summary>The compatibility prefix a direct launch may need, or null when the store has no
    /// compatibility prefix or the app has none.</summary>
    string? CompatibilityPrefix(StoreApp app);

    /// <summary>Capture roots for one app, bound to <paramref name="instanceId"/>.</summary>
    IReadOnlyList<CaptureRoot> CaptureRoots(string appId, string? instanceId = null);

    /// <summary>The provider-owned external identity for an app id.</summary>
    GameExternalIdentity ExternalIdentity(string appId);

    /// <summary>Short install evidence text for a status card.</summary>
    string DescribeInstall(StoreApp? app);
}

/// <summary>The installed store integrations, seeded by every composition and scanned by store
/// kind. Registration is mutable during module loading and safe to read while a daemon swaps
/// generations.</summary>
public sealed class StoreIntegrationRegistry
{
    private readonly ProviderRegistry<string, IStoreIntegration> _integrations =
        new(StringComparer.Ordinal, ProviderConflictPolicy.Reject);

    /// <summary>Adds one integration; a null, blank or duplicate kind is rejected.</summary>
    public void Add(IStoreIntegration integration) => AddWithOwner(integration);

    /// <summary>Adds one integration and returns its lifecycle handle, so a module generation can
    /// withdraw exactly the registration it owns.</summary>
    public ProviderRegistration<string, IStoreIntegration> AddWithOwner(
        IStoreIntegration integration,
        string? owner = null)
    {
        ArgumentNullException.ThrowIfNull(integration);
        ArgumentException.ThrowIfNullOrWhiteSpace(integration.Kind);
        return _integrations.Register(integration.Kind, integration, owner: owner);
    }

    /// <summary>Removes one integration by store kind. Returns false when none owns it.</summary>
    public bool Remove(string? kind)
    {
        if (string.IsNullOrWhiteSpace(kind))
            return false;
        return _integrations.Remove(kind);
    }

    /// <summary>Removes one integration only when the kind still names
    /// <paramref name="integration"/>, so a stale generation cannot withdraw its replacement.</summary>
    public bool Remove(string? kind, IStoreIntegration integration)
    {
        ArgumentNullException.ThrowIfNull(integration);
        if (string.IsNullOrWhiteSpace(kind)
            || !_integrations.TryGet(kind, out var current)
            || !ReferenceEquals(current, integration))
        {
            return false;
        }

        return _integrations.Remove(kind);
    }

    /// <summary>Removes every integration registered under one owner.</summary>
    public int RemoveOwner(string owner) => _integrations.RemoveOwner(owner);

    /// <summary>Finds one integration by store kind, or null.</summary>
    public IStoreIntegration? Find(string? kind) =>
        string.IsNullOrWhiteSpace(kind) ? null : _integrations.Find(kind);

    /// <summary>Lists integrations in deterministic store-kind order.</summary>
    public IReadOnlyList<IStoreIntegration> List() =>
        [.. _integrations.Entries()
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => entry.Provider)];

    /// <summary>An immutable snapshot of the registered integrations in deterministic order.</summary>
    public IReadOnlyList<IStoreIntegration> Snapshot() => List();

    /// <summary>Duplicate decisions recorded by the underlying registry.</summary>
    public IReadOnlyList<ProviderConflict<string>> Conflicts => _integrations.Conflicts;
}
