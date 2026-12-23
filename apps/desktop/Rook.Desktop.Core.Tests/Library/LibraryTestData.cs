using Re.Module.Sdk;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Library;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Library;

internal static class LibraryTestData
{
    public static readonly StateStamp DefaultStamp = new("gen-1", 0, "epoch-1");

    public static ModuleGameContribution Contribution(
        string id,
        string? name = null,
        IReadOnlyDictionary<string, string>? storeIds = null,
        string? executable = null,
        IReadOnlyList<string>? roots = null,
        IReadOnlyList<string>? tools = null) =>
        new(
            id,
            name ?? "Game " + id,
            storeIds,
            executable,
            roots,
            tools);

    public static ModuleInfo Module(
        string id,
        string version = "0.1.0",
        IReadOnlyList<ModuleGameContribution>? games = null,
        string kind = ModuleKinds.Game) =>
        ModuleTestData.Info(
            id,
            version: version,
            kind: kind,
            games: games ?? [Contribution("eco:" + id)]);

    public static ModuleOffer GameOffer(
        string id,
        string version = "0.2.0",
        bool installed = false,
        string? installedVersion = null,
        bool updateAvailable = false,
        IReadOnlyList<string>? tags = null,
        IReadOnlyList<string>? triggers = null,
        string? displayName = null,
        IReadOnlyList<string>? platforms = null,
        IReadOnlyList<ModuleOfferDependency>? dependencies = null,
        string? summary = null,
        string? group = "games") =>
        ModuleTestData.Offer(
            id,
            version: version,
            installed: installed,
            installedVersion: installedVersion,
            updateAvailable: updateAvailable,
            group: group,
            tags: tags ?? [],
            platforms: platforms ?? ["linux"],
            triggers: triggers ?? [],
            dependencies: dependencies ?? [],
            kind: ModuleKinds.Game,
            displayName: displayName) with
        {
            Summary = summary ?? "A registry offer.",
        };

    public static ModuleOffer ExtensionOffer(
        string id,
        IReadOnlyList<string>? triggers = null) =>
        ModuleTestData.Offer(
            id,
            tags: [],
            platforms: ["linux"],
            triggers: triggers ?? [],
            dependencies: [],
            kind: ModuleKinds.Extension);

    public static GameCard Card(
        string gameId,
        string? displayName = null,
        StateStamp? stamp = null,
        IReadOnlyDictionary<string, string>? facts = null,
        string? summary = "ready")
    {
        var value = stamp ?? DefaultStamp;
        var card = WorkspaceTestData.Card(
            gameId,
            displayName: displayName,
            generation: value.CatalogGeneration,
            revision: value.Revision,
            epoch: value.DaemonEpoch);
        return card with
        {
            Summary = summary,
            Facts = facts ?? new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["source"] = "test",
            },
        };
    }

    public static OverviewSnapshot Overview(
        IReadOnlyList<GameCard> games,
        StateStamp? stamp = null,
        IReadOnlyList<ApiDiagnostic>? diagnostics = null,
        IReadOnlyList<ModuleSurface>? surfaces = null)
    {
        var value = stamp ?? DefaultStamp;
        var snapshot = WorkspaceTestData.Snapshot(
            games.Select(card => card with
            {
                CatalogGeneration = value.CatalogGeneration,
                StateRevision = value.Revision,
                DaemonEpoch = value.DaemonEpoch,
            }).ToArray(),
            value.CatalogGeneration,
            value.Revision,
            value.DaemonEpoch,
            diagnostics: diagnostics);
        return surfaces is null ? snapshot : snapshot with { Surfaces = surfaces };
    }

    public static ModulesPage ModulesPage(
        IReadOnlyList<ModuleInfo> modules,
        string? cursor = null,
        StateStamp? stamp = null) =>
        ModuleTestData.Page(modules, cursor, stamp ?? DefaultStamp);

    public static ModuleRegistryPage RegistryPage(
        IReadOnlyList<ModuleOffer> offers,
        string? cursor = null,
        StateStamp? stamp = null) =>
        ModuleTestData.RegistryPage(offers, cursor, stamp ?? DefaultStamp);
}

internal sealed class MutableTriggerSource : IActiveTriggerSource
{
    public HashSet<string> Triggers { get; } = new(StringComparer.Ordinal);

    public int Reads { get; private set; }

    public bool Throw { get; set; }

    public IReadOnlySet<string> GetActiveTriggers()
    {
        Reads++;
        if (Throw)
            throw new InvalidOperationException("trigger probe failed");
        return Triggers;
    }
}

internal sealed class ScriptedLibraryApi
{
    private readonly ScriptedApplicationApi _api;
    private readonly object _gate = new();
    private int _overviewCalls;
    private int _moduleCalls;
    private int _registryCalls;

    public ScriptedLibraryApi(
        IReadOnlyList<GameCard> cards,
        IReadOnlyList<ModuleInfo> modules,
        IReadOnlyList<ModuleOffer> offers,
        StateStamp? stamp = null,
        IReadOnlyList<ModuleSurface>? surfaces = null)
    {
        _api = new ScriptedApplicationApi();
        var value = stamp ?? LibraryTestData.DefaultStamp;
        _api.GetOverview = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _overviewCalls);
            LastOverviewQuery = query;
            return Task.FromResult(LibraryTestData.Overview(
                cards,
                value,
                surfaces: surfaces));
        };
        _api.QueryModules = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _moduleCalls);
            LastModulesQuery = query;
            return Task.FromResult(LibraryTestData.ModulesPage(modules, stamp: value));
        };
        _api.QueryModuleRegistry = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _registryCalls);
            LastRegistryQuery = query;
            return Task.FromResult(LibraryTestData.RegistryPage(offers, stamp: value));
        };
    }

    public ScriptedApplicationApi Api => _api;

    public OverviewQuery? LastOverviewQuery { get; private set; }

    public ModulesQuery? LastModulesQuery { get; private set; }

    public ModuleRegistryQuery? LastRegistryQuery { get; private set; }

    public int OverviewCalls
    {
        get { lock (_gate) return _overviewCalls; }
    }

    public int ModuleCalls
    {
        get { lock (_gate) return _moduleCalls; }
    }

    public int RegistryCalls
    {
        get { lock (_gate) return _registryCalls; }
    }
}
