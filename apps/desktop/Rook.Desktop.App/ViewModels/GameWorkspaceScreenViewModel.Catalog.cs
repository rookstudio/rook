using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Errors;

namespace Rook.Desktop.App.ViewModels;

public sealed partial class GameWorkspaceScreenViewModel
{
    private const int CatalogPageSize = 50;
    public CatalogBatch Basket { get; }
    public IReadOnlyList<CatalogChoice> CatalogCards { get; private set; } = [];
    private string _catalogQuery = string.Empty;
    private string _catalogActiveQuery = string.Empty;
    private bool _catalogBusy;
    private string _catalogMessage = string.Empty;
    private IReadOnlyList<ContentPackage> _catalogResults = [];
    private bool _catalogHasMore;
    private string? _catalogNextCursor;
    private string? _catalogKind;
    private string? _catalogSource;
    private string? _catalogGameId;
    private string? _catalogInstanceId;
    private CancellationTokenSource? _catalogCancellation;
    private long _catalogGeneration;

    /// <summary>Search text submitted by the next catalog search.</summary>
    public string CatalogQuery
    {
        get => _catalogQuery;
        set => SetProperty(ref _catalogQuery, value ?? string.Empty);
    }

    /// <summary>Whether a catalog page request is in flight.</summary>
    public bool CatalogBusy
    {
        get => _catalogBusy;
        private set => SetProperty(ref _catalogBusy, value);
    }

    /// <summary>Error or empty-result status for the latest catalog request.</summary>
    public string CatalogMessage
    {
        get => _catalogMessage;
        private set => SetProperty(ref _catalogMessage, value);
    }

    /// <summary>Accumulated packages from the current catalog search pages.</summary>
    public IReadOnlyList<ContentPackage> CatalogResults
    {
        get => _catalogResults;
        private set
        {
            if (!SetProperty(ref _catalogResults, value)) return;
            if (value.Count == 0) CatalogBadge = null;
            FilterCatalog();
        }
    }

    private string? _catalogBadge;
    private IReadOnlyList<ContentPackage> _catalogMatches = [];
    public IReadOnlyList<ContentPackage> CatalogMatches => _catalogMatches;
    public bool HasCatalogBadges => CatalogBadge is not null || CatalogResults.Count > 1
        && CatalogResults.Any(p => p.Badge?.Label != CatalogResults[0].Badge?.Label);
    public string CatalogFilterLabel => CatalogBadge ?? "All types";
    public string? CatalogBadge
    {
        get => _catalogBadge;
        set
        {
            if (!SetProperty(ref _catalogBadge, value)) return;
            OnPropertyChanged(nameof(CatalogFilterLabel));
            FilterCatalog();
        }
    }

    private ContentProfile? _indexedProfile;
    private readonly HashSet<(string Kind, string Id)> _installed = [];

    internal bool AlreadyInstalled(ContentPackage package)
    {
        if (!ReferenceEquals(_indexedProfile, SelectedProfile?.Profile))
        {
            _indexedProfile = SelectedProfile?.Profile;
            _installed.Clear();
            foreach (var entry in _indexedProfile?.Entries ?? [])
            {
                _installed.Add((entry.Kind, entry.Id));
                if (entry.Facts.TryGetValue("catalogId", out var id)) _installed.Add((entry.Kind, id));
            }
        }
        return _installed.Contains((package.Kind, package.Id));
    }
    private void FilterCatalog()
    {
        _catalogMatches = _catalogBadge is null ? _catalogResults :
            _catalogResults.Where(p => p.Badge?.Label == _catalogBadge).ToArray();
        CatalogCards = _catalogMatches.Select(p => new CatalogChoice(p)
        {
            Chosen = Basket.Contains(p), Installed = AlreadyInstalled(p),
        }).ToArray();
        OnPropertyChanged(nameof(CatalogCards));
        OnPropertyChanged(nameof(CatalogMatches));
        OnPropertyChanged(nameof(HasCatalogBadges));
    }

    /// <summary>Whether a next-page cursor is available for the current search.</summary>
    public bool CatalogHasMore
    {
        get => _catalogHasMore;
        private set => SetProperty(ref _catalogHasMore, value);
    }

    /// <summary>Starts a fresh, cancellable catalog search for one game/profile kind and optional
    /// source catalog. Superseded requests are cancelled and their late results are ignored.</summary>
    public void SearchCatalog(string kind, string? source)
    {
        var actions = Actions;
        if (actions is null)
            return;
        actions.PostUi(() => SearchCatalogOnUi(kind, source));
    }

    /// <summary>Requests the next page for the active search when one is available and no request
    /// is already in flight.</summary>
    public void LoadMoreCatalog()
    {
        var actions = Actions;
        if (actions is null)
            return;
        actions.PostUi(LoadMoreCatalogOnUi);
    }

    /// <summary>Install one current result immediately unless compatibility needs a decision.</summary>
    public void InstallPackage(ContentPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        Actions?.PostUi(() => Basket.Pick(package, installNow: true));
    }

    /// <summary>Cancels any in-flight catalog request and clears the query, results and status.</summary>
    public void ResetCatalog()
    {
        Basket.Reset();
        var cancellation = Interlocked.Exchange(ref _catalogCancellation, null);
        cancellation?.Cancel();
        var generation = Interlocked.Increment(ref _catalogGeneration);
        var actions = Actions;
        if (actions is null || actions.IsDisposed)
        {
            if (generation == _catalogGeneration)
                ClearCatalogProjectionOnUi(clearQuery: true);
            return;
        }
        actions.PostUi(() =>
        {
            if (generation == _catalogGeneration)
                ClearCatalogProjectionOnUi(clearQuery: true);
        });
    }

    private void SearchCatalogOnUi(string kind, string? source)
    {
        var actions = Actions;
        if (actions is null || actions.IsDisposed)
            return;
        var previous = Interlocked.Exchange(ref _catalogCancellation, null);
        previous?.Cancel();
        var generation = Interlocked.Increment(ref _catalogGeneration);
        ClearCatalogProjectionOnUi(clearQuery: false);
        if (!actions.TryGetSelectedContentProfile(out var gameId, out var profile))
            return;

        var normalizedKind = string.IsNullOrWhiteSpace(kind) ? null : kind.Trim();
        var normalizedSource = string.IsNullOrWhiteSpace(source) ? null : source.Trim();
        var category = normalizedKind is null
            ? null
            : profile.Categories.FirstOrDefault(item =>
                string.Equals(item.Kind, normalizedKind, StringComparison.Ordinal));
        var catalog = normalizedSource is null
            ? null
            : category?.Catalogs.FirstOrDefault(item =>
                string.Equals(item.Id, normalizedSource, StringComparison.Ordinal));
        if (!string.IsNullOrWhiteSpace(catalog?.UnavailableReason))
        {
            CatalogMessage = catalog.UnavailableReason.Trim();
            return;
        }

        _catalogActiveQuery = _catalogQuery.Trim();
        _catalogKind = normalizedKind;
        _catalogSource = normalizedSource;
        _catalogGameId = gameId;
        _catalogInstanceId = profile.InstanceId;
        var query = new ContentSearchQuery(
            _catalogActiveQuery,
            GameId: gameId,
            InstanceId: profile.InstanceId,
            Kind: normalizedKind,
            Source: normalizedSource,
            Page: new PageRequest(CatalogPageSize, null));
        var cancellation = new CancellationTokenSource();
        _catalogCancellation = cancellation;
        CatalogBusy = true;
        _ = RunCatalogRequestAsync(new CatalogRequest(
            actions,
            generation,
            cancellation,
            query,
            gameId,
            profile.InstanceId,
            LoadMore: false));
    }

    private void LoadMoreCatalogOnUi()
    {
        if (_catalogBusy || !_catalogHasMore || string.IsNullOrWhiteSpace(_catalogNextCursor))
            return;
        var actions = Actions;
        if (actions is null || actions.IsDisposed)
            return;
        if (_catalogGameId is null
            || _catalogInstanceId is null
            || !actions.IsCurrentContentProfile(_catalogGameId, _catalogInstanceId))
        {
            ResetCatalogStateOnUi(clearQuery: false);
            return;
        }

        var query = new ContentSearchQuery(
            _catalogActiveQuery,
            GameId: _catalogGameId,
            InstanceId: _catalogInstanceId,
            Kind: _catalogKind,
            Source: _catalogSource,
            Page: new PageRequest(CatalogPageSize, _catalogNextCursor));
        var cancellation = new CancellationTokenSource();
        _catalogCancellation = cancellation;
        CatalogBusy = true;
        CatalogMessage = string.Empty;
        _ = RunCatalogRequestAsync(new CatalogRequest(
            actions,
            _catalogGeneration,
            cancellation,
            query,
            _catalogGameId,
            _catalogInstanceId,
            LoadMore: true));
    }

    private async Task RunCatalogRequestAsync(CatalogRequest request)
    {
        try
        {
            var page = await request.Actions.Api
                .SearchContentAsync(request.Query, request.Cancellation.Token)
                .ConfigureAwait(false);
            request.Actions.PostUi(() => ApplyCatalogPageOnUi(request, page));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            request.Actions.PostUi(() => ApplyCatalogErrorOnUi(request, exception));
        }
        finally
        {
            if (request.Actions.IsDisposed)
            {
                request.Cancellation.Dispose();
            }
            else
            {
                request.Actions.PostUi(() =>
                {
                    CompleteCatalogRequestOnUi(request);
                    request.Cancellation.Dispose();
                });
            }
        }
    }

    private void ApplyCatalogPageOnUi(CatalogRequest request, Page<ContentPackage> page)
    {
        if (!IsCurrentCatalogRequest(request))
            return;
        var items = page.Items;
        if (request.LoadMore && _catalogResults.Count > 0)
        {
            var merged = new List<ContentPackage>(_catalogResults.Count + items.Count);
            merged.AddRange(_catalogResults);
            merged.AddRange(items);
            CatalogResults = merged.ToArray();
        }
        else
        {
            CatalogResults = items.Count == 0 ? [] : items.ToArray();
        }
        _catalogNextCursor = string.IsNullOrWhiteSpace(page.NextCursor) ? null : page.NextCursor;
        CatalogHasMore = _catalogNextCursor is not null;
        CatalogMessage = CatalogResults.Count == 0
            ? _catalogActiveQuery.Length == 0 ? "No content available" : "No matching content"
            : string.Empty;
    }

    private void ApplyCatalogErrorOnUi(CatalogRequest request, Exception exception)
    {
        if (!IsCurrentCatalogRequest(request))
            return;
        var presented = ErrorPresenter.Present(exception);
        CatalogMessage = string.IsNullOrWhiteSpace(presented.Message)
            ? "Catalog search failed."
            : presented.Message;
        if (request.LoadMore
            && exception is ApiException
            {
                Error.Code: ApiErrorCodes.StaleCursor or ApiErrorCodes.InvalidCursor,
            })
        {
            _catalogNextCursor = null;
            CatalogHasMore = false;
        }
        else if (!request.LoadMore)
        {
            CatalogResults = [];
            _catalogNextCursor = null;
            CatalogHasMore = false;
        }
    }

    private bool IsCurrentCatalogRequest(CatalogRequest request) =>
        request.Generation == _catalogGeneration
        && ReferenceEquals(_catalogCancellation, request.Cancellation)
        && !request.Actions.IsDisposed
        && request.Actions.IsCurrentContentProfile(request.GameId, request.InstanceId);

    private void CompleteCatalogRequestOnUi(CatalogRequest request)
    {
        if (request.Generation != _catalogGeneration)
            return;
        if (!ReferenceEquals(_catalogCancellation, request.Cancellation))
            return;
        _catalogCancellation = null;
        if (request.Actions.IsDisposed
            || !request.Actions.IsCurrentContentProfile(request.GameId, request.InstanceId))
        {
            Interlocked.Increment(ref _catalogGeneration);
            ClearCatalogProjectionOnUi(clearQuery: false);
            return;
        }
        CatalogBusy = false;
    }

    internal bool IsCurrentCatalogSelection(string gameId, string instanceId, ContentPackage package)
    {
        if (!string.Equals(_catalogGameId, gameId, StringComparison.Ordinal)
            || !string.Equals(_catalogInstanceId, instanceId, StringComparison.Ordinal))
            return false;
        if (_catalogKind is not null
            && !string.Equals(_catalogKind, package.Kind, StringComparison.Ordinal))
            return false;
        if (_catalogSource is not null
            && package.Source is not null
            && !string.Equals(_catalogSource, package.Source, StringComparison.Ordinal))
            return false;
        return _catalogResults.Any(item => MatchesCatalogSelection(item, package));
    }

    private static bool MatchesCatalogSelection(ContentPackage left, ContentPackage right) =>
        string.Equals(left.Id, right.Id, StringComparison.Ordinal)
        && string.Equals(left.Version, right.Version, StringComparison.Ordinal)
        && string.Equals(left.Source, right.Source, StringComparison.Ordinal)
        && string.Equals(left.Kind, right.Kind, StringComparison.Ordinal);

    private void ResetCatalogStateOnUi(bool clearQuery)
    {
        var cancellation = Interlocked.Exchange(ref _catalogCancellation, null);
        cancellation?.Cancel();
        Interlocked.Increment(ref _catalogGeneration);
        ClearCatalogProjectionOnUi(clearQuery);
    }

    private void ClearCatalogProjectionOnUi(bool clearQuery)
    {
        if (clearQuery && _catalogQuery.Length > 0)
        {
            _catalogQuery = string.Empty;
            OnPropertyChanged(nameof(CatalogQuery));
        }
        CatalogBusy = false;
        CatalogMessage = string.Empty;
        CatalogResults = [];
        CatalogHasMore = false;
        _catalogNextCursor = null;
        _catalogActiveQuery = string.Empty;
        _catalogKind = null;
        _catalogSource = null;
        _catalogGameId = null;
        _catalogInstanceId = null;
    }

    private sealed record CatalogRequest(
        WorkspaceActions Actions,
        long Generation,
        CancellationTokenSource Cancellation,
        ContentSearchQuery Query,
        string GameId,
        string InstanceId,
        bool LoadMore);
}
