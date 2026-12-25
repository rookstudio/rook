using Re.Product;

namespace Rook.Desktop.App.ViewModels;

public sealed record ContentFacet(ContentBadge Badge, int Count);

public sealed partial class GameWorkspaceScreenViewModel
{
    private (string? Game, string? Instance, string? Kind) _catalogContext;
    private string? _chosenSource;
    private bool _browsingCatalog;

    private static readonly ContentCategory[] ModTab = [new(ContentKinds.Mod, "Mods", [])];
    public IReadOnlyList<ContentCategory> Categories => SelectedProfile?.Profile.Categories
        ?? (ProfileMods ? ModTab : []);
    public string ContentTitle => Categories.FirstOrDefault()?.Title ?? "Content";
    public string ContentSummary => Categories.FirstOrDefault() is { } first && SelectedProfile is { } profile
        ? $"{profile.Entries.Count(e => e.Kind == first.Kind && e.Enabled)} enabled" : ContentCountLabel;
    private ContentCategory? Category => Page == "content" ? Categories.FirstOrDefault() : IsContent
        ? Categories.FirstOrDefault(c => Page.AsSpan(8).SequenceEqual(c.Kind)) : null;
    public string CategoryTitle => Category?.Title ?? "Content";
    public string FindLabel => "Find " + CategoryTitle.ToLowerInvariant();
    public string BrowseLabel => "Get " + CategoryTitle.ToLowerInvariant();
    public IReadOnlyList<ContentCatalog> Sources => Category?.Catalogs ?? [];
    public bool CanBrowse => Sources.Count > 0;
    public bool BrowsingCatalog => _browsingCatalog;
    public ContentCatalog? Source => Sources.FirstOrDefault(s => s.Id == _chosenSource)
        ?? Sources.FirstOrDefault(s => s.UnavailableReason is null) ?? Sources.FirstOrDefault();
    public string CatalogHint => "Search " + CategoryTitle.ToLowerInvariant();
    public bool HasSourceChoice => Sources.Count > 1;
    public bool HasSingleSource => Sources.Count == 1;
    public string EmptyHelp => SourceAvailable
        ? $"Browse {string.Join(" or ", Sources.Where(s => s.UnavailableReason is null).Select(s => s.Title))} for {ProfileLabel}."
        : Source?.UnavailableReason ?? "";

    private (ContentProfile? Profile, string? Kind) _facetScope;
    private IReadOnlyList<ContentFacet> _facets = [];
    public IReadOnlyList<ContentFacet> Classifications
    {
        get
        {
            var kind = Category?.Kind;
            if (ReferenceEquals(_facetScope.Profile, SelectedProfile?.Profile) && _facetScope.Kind == kind) return _facets;
            _facetScope = (SelectedProfile?.Profile, kind);
            var entries = SelectedProfile?.Entries ?? [];
            var facets = entries
                .Where(e => e.Badge is not null && (kind is null || e.Kind == kind))
                .GroupBy(e => e.Badge!.Label, StringComparer.Ordinal)
                .Select(g => new ContentFacet(g.First().Badge!, g.Count()))
                .OrderBy(f => f.Badge.Label, StringComparer.CurrentCulture).ToArray();
            // A uniform classification isn't a filter. Keep it in the inspector instead.
            return _facets = facets.Length == 1 && facets[0].Count == entries.Count(e => kind is null || e.Kind == kind)
                ? [] : facets;
        }
    }
    public bool SourceAvailable => Source is { UnavailableReason: null };
    public bool EmptyCategory => CanBrowse && VisibleEntries.Count == 0 && !HasFilters;

    private void SyncCatalogContext()
    {
        var next = (GameId, SelectedInstanceId, Category?.Kind);
        if (_catalogContext == next && (_chosenSource is null || Source?.Id == _chosenSource && SourceAvailable))
        {
            if (CatalogResults.Count > 0 && !ReferenceEquals(_indexedProfile, SelectedProfile?.Profile)) FilterCatalog();
            return;
        }
        _catalogContext = next;
        _chosenSource = null;
        _browsingCatalog = false;
        ResetCatalog();
    }

    internal void Browse(bool open)
    {
        _browsingCatalog = open && CanBrowse;
        if (!_browsingCatalog) ResetCatalog();
        OnAllPropertiesChanged();
    }

    internal void ChooseSource(ContentCatalog source)
    {
        if (source.UnavailableReason is not null || source.Id == Source?.Id) return;
        ResetCatalogStateOnUi(clearQuery: false);
        _chosenSource = source.Id;
        OnAllPropertiesChanged();
        FindPackages();
    }

    internal void FindPackages()
    {
        if (BrowsingCatalog && Category is { } category && Source is { UnavailableReason: null } source)
        {
            _chosenSource = source.Id;
            SearchCatalog(category.Kind, source.Id);
        }
    }
}
