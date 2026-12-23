using System.Text.Json;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Preferences;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.Navigation;

/// <summary>Owns the semantic shell route, back/forward history and last-valid-route persistence.
/// Catalog changes revalidate game routes; a vanished game returns to Overview with an explicit
/// diagnostic instead of leaving a stale route active.</summary>
public sealed class NavigationCoordinator : ObservableObject, IDisposable
{
    private readonly IDesktopPreferencesStore? _preferences;
    private readonly ApplicationStateCoordinator? _state;
    private readonly Func<string, CancellationToken, Task<bool>>? _gameExists;
    private readonly ShellRoute _initialRoute;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _persistGate = new(1, 1);
    private readonly List<ShellRoute> _back = [];
    private readonly List<ShellRoute> _forward = [];
    private ShellRoute _current;
    private PresentedError? _lastError;
    private Task _lastPersistence = Task.CompletedTask;
    private Task _lastValidation = Task.CompletedTask;
    private bool _disposed;

    /// <summary>Creates a navigation coordinator. <paramref name="gameExists"/> resolves whether a
    /// game route is still valid for the current catalog (for example by querying the API and
    /// treating <c>game.not-found</c> as false). <paramref name="initialRoute"/> selects the route
    /// used before restore and when no route was saved; it defaults to Overview. Explicitly saved
    /// routes, including Overview, are still restored as saved.</summary>
    public NavigationCoordinator(
        IDesktopPreferencesStore? preferences = null,
        ApplicationStateCoordinator? state = null,
        Func<string, CancellationToken, Task<bool>>? gameExists = null,
        ShellRoute? initialRoute = null)
    {
        _preferences = preferences;
        _state = state;
        _gameExists = gameExists;
        _initialRoute = initialRoute ?? new OverviewRoute();
        ValidateRoute(_initialRoute);
        _current = _initialRoute;
        if (state is not null)
            state.CatalogChanged += OnCatalogChanged;
    }

    /// <summary>Raised when the current route, stacks or persisted-route task change.</summary>
    public event Action? Changed;

    /// <summary>Raised when navigation produces a diagnostic (invalid token, vanished game).</summary>
    public event Action<PresentedError>? DiagnosticRaised;

    /// <summary>Current semantic route.</summary>
    public ShellRoute CurrentRoute
    {
        get { lock (_gate) return _current; }
    }

    /// <summary>Whether a back entry exists.</summary>
    public bool CanGoBack
    {
        get { lock (_gate) return _back.Count > 0; }
    }

    /// <summary>Whether a forward entry exists.</summary>
    public bool CanGoForward
    {
        get { lock (_gate) return _forward.Count > 0; }
    }

    /// <summary>Most recent navigation diagnostic, or null.</summary>
    public PresentedError? LastError
    {
        get { lock (_gate) return _lastError; }
    }

    /// <summary>The latest background preference save started by navigation/restore.</summary>
    public Task LastPersistence
    {
        get { lock (_gate) return _lastPersistence; }
    }

    /// <summary>The latest catalog-triggered route validation task.</summary>
    public Task LastValidation
    {
        get { lock (_gate) return _lastValidation; }
    }

    /// <summary>Restores the last valid route from local preferences. When no route was saved the
    /// configured initial route is used; invalid tokens and game routes that no longer exist fall
    /// back to Overview with an explicit diagnostic.</summary>
    public async Task RestoreAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string? token = null;
        if (_preferences is not null)
        {
            var preferences = await _preferences.LoadAsync(ct).ConfigureAwait(false);
            token = preferences.LastRoute;
        }
        if (string.IsNullOrWhiteSpace(token))
        {
            SetInitial(_initialRoute);
            return;
        }
        if (string.Equals(token, "play", StringComparison.Ordinal))
        {
            // Legacy "play" was a top-level route. Play is now independent presentation state;
            // migrate to the real Library route plus persisted Play presentation without a
            // route-invalid diagnostic or history entry.
            SetInitial(new LibraryRoute());
            if (_preferences is not null)
            {
                var migration = MigrateLegacyPlayAsync();
                lock (_gate)
                    _lastPersistence = migration;
                await migration.ConfigureAwait(false);
            }
            return;
        }
        if (!ShellRouteCodec.TryParse(token, out var route))
        {
            SetInitial(new OverviewRoute());
            RaiseDiagnostic(new PresentedError(
                DesktopErrorCodes.RouteInvalid,
                "The saved route could not be understood; opened Overview instead.",
                null,
                new Dictionary<string, string>(StringComparer.Ordinal),
                [],
                [],
                ApiSeverity.Warning));
            StartPersist(ShellRouteCodec.ToToken(CurrentRoute));
            return;
        }
        if (TryGetGameId(route, out var gameId) && await GameExistsAsync(gameId, ct).ConfigureAwait(false) == false)
        {
            SetInitial(new OverviewRoute());
            RaiseDiagnostic(MissingGameError(gameId));
            StartPersist(ShellRouteCodec.ToToken(CurrentRoute));
            return;
        }
        SetInitial(route);
    }

    /// <summary>Navigates to a route, pushing the current route on the back stack and clearing the
    /// forward stack.</summary>
    public void Navigate(ShellRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);
        ValidateRoute(route);
        string token;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_current == route)
                return;
            _back.Add(_current);
            _forward.Clear();
            _current = route;
            token = ShellRouteCodec.ToToken(route);
        }
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
        StartPersist(token);
    }

    /// <summary>Navigates back one history entry if available.</summary>
    public void Back()
    {
        string token;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_back.Count == 0)
                return;
            _forward.Add(_current);
            _current = _back[^1];
            _back.RemoveAt(_back.Count - 1);
            token = ShellRouteCodec.ToToken(_current);
        }
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
        StartPersist(token);
    }

    /// <summary>Navigates forward one history entry if available.</summary>
    public void Forward()
    {
        string token;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_forward.Count == 0)
                return;
            _back.Add(_current);
            _current = _forward[^1];
            _forward.RemoveAt(_forward.Count - 1);
            token = ShellRouteCodec.ToToken(_current);
        }
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
        StartPersist(token);
    }

    /// <summary>Resets the current route to Overview with a diagnostic when it references the
    /// supplied game, for example after a workspace card or overview read proved the game is gone.
    /// Returns false when another route is active. The fallback Overview route is persisted.</summary>
    public bool ReportGameUnavailable(string gameId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        string token;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!RouteReferencesGame(_current, gameId))
                return false;
            _current = new OverviewRoute();
            _back.Clear();
            _forward.Clear();
            token = ShellRouteCodec.ToToken(_current);
        }
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
        RaiseDiagnostic(MissingGameError(gameId));
        StartPersist(token);
        return true;
    }

    /// <summary>Resets the current route to Overview with a diagnostic when it references the
    /// supplied module surface, for example after a refreshed catalog no longer publishes that
    /// version 1 screen. Returns false when another route is active. The fallback Overview route
    /// is persisted.</summary>
    /// <param name="surfaceId">Surface id referenced by a stale route.</param>
    /// <param name="unsupported">True when a surface with this id exists but is not a supported
    /// standalone version 1 screen; false when it is absent.</param>
    public bool ReportSurfaceUnavailable(string surfaceId, bool unsupported = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(surfaceId);
        string token;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_current is not SurfaceRoute surface
                || !string.Equals(surface.SurfaceId, surfaceId, StringComparison.Ordinal))
            {
                return false;
            }
            _current = new OverviewRoute();
            _back.Clear();
            _forward.Clear();
            token = ShellRouteCodec.ToToken(_current);
        }
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
        RaiseDiagnostic(SurfaceUnavailableError(surfaceId, unsupported));
        StartPersist(token);
        return true;
    }

    /// <summary>Revalidates the current game route against the current catalog. Returns false when
    /// the game vanished and the route was reset to Overview with a diagnostic.</summary>
    public async Task<bool> ValidateAsync(CancellationToken ct = default)
    {
        ShellRoute route;
        lock (_gate) route = _current;
        if (!TryGetGameId(route, out var gameId))
            return true;
        if (!await GameExistsAsync(gameId, ct).ConfigureAwait(false))
        {
            bool changed;
            string token;
            lock (_gate)
            {
                if (_current != route)
                    return false;
                _current = new OverviewRoute();
                _back.Clear();
                _forward.Clear();
                token = ShellRouteCodec.ToToken(_current);
                changed = true;
            }
            if (changed)
            {
                OnPropertyChanged(string.Empty);
                Changed?.Invoke();
            }
            RaiseDiagnostic(MissingGameError(gameId));
            StartPersist(token);
            return false;
        }
        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }
        if (_state is not null)
            _state.CatalogChanged -= OnCatalogChanged;
    }

    private void SetInitial(ShellRoute route)
    {
        lock (_gate)
        {
            _current = route;
            _back.Clear();
            _forward.Clear();
        }
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
    }

    private void OnCatalogChanged(CatalogChangedEvent change)
    {
        lock (_gate)
        {
            if (_disposed)
                return;
        }
        var task = ValidateAfterCatalogAsync();
        lock (_gate)
            _lastValidation = task;
        _ = task;
    }

    private async Task ValidateAfterCatalogAsync()
    {
        try
        {
            await ValidateAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            RaiseDiagnostic(ErrorPresenter.Present(exception));
        }
    }

    private async Task<bool> GameExistsAsync(string gameId, CancellationToken ct)
    {
        if (_gameExists is null)
            return true;
        try
        {
            return await _gameExists(gameId, ct).ConfigureAwait(false);
        }
        catch (ApiException exception) when (
            exception.Error.Code is ApiErrorCodes.GameNotFound or ApiErrorCodes.NotFound)
        {
            return false;
        }
    }

    private void StartPersist(string token)
    {
        if (_preferences is null)
            return;
        Task task;
        lock (_gate)
        {
            if (_disposed)
                return;
            if (!string.Equals(ShellRouteCodec.ToToken(_current), token, StringComparison.Ordinal))
                return;
            task = PersistRouteAsync(token);
            _lastPersistence = task;
        }
        _ = task;
    }

    private async Task MigrateLegacyPlayAsync()
    {
        if (_preferences is null)
            return;
        await _persistGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await _preferences.UpdateAsync(
                current => string.Equals(current.LastRoute, "play", StringComparison.Ordinal)
                    ? current with
                    {
                        LastRoute = ShellRouteCodec.ToToken(new LibraryRoute()),
                        PresentationMode = ShellPresentationModes.Play,
                    }
                    : current,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or JsonException
                or NotSupportedException)
        {
            RaiseDiagnostic(ErrorPresenter.Present(exception));
        }
        finally
        {
            _persistGate.Release();
        }
    }

    private async Task PersistRouteAsync(string token)
    {
        if (_preferences is null)
            return;
        await _persistGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await _preferences.UpdateAsync(
                current => string.Equals(current.LastRoute, token, StringComparison.Ordinal)
                    ? current
                    : current with { LastRoute = token },
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or JsonException
                or NotSupportedException)
        {
            RaiseDiagnostic(ErrorPresenter.Present(exception));
        }
        finally
        {
            _persistGate.Release();
        }
    }

    private static bool TryGetGameId(ShellRoute route, out string gameId)
    {
        switch (route)
        {
            case GameRoute game:
                gameId = game.GameId;
                return true;
            case GameContentRoute content:
                gameId = content.GameId;
                return true;
            default:
                gameId = string.Empty;
                return false;
        }
    }

    private static bool RouteReferencesGame(ShellRoute route, string gameId) =>
        TryGetGameId(route, out var current)
        && string.Equals(current, gameId, StringComparison.Ordinal);

    private static void ValidateRoute(ShellRoute route)
    {
        switch (route)
        {
            case SurfaceRoute surface when string.IsNullOrWhiteSpace(surface.SurfaceId):
                throw new ArgumentException("A surface route requires a non-empty surface id.", nameof(route));
            case GameRoute game when string.IsNullOrWhiteSpace(game.GameId):
                throw new ArgumentException("A game route requires a non-empty game id.", nameof(route));
            case GameContentRoute content when string.IsNullOrWhiteSpace(content.GameId)
                || string.IsNullOrWhiteSpace(content.InstanceId):
                throw new ArgumentException("A game content route requires game and instance ids.", nameof(route));
        }
    }

    private static PresentedError MissingGameError(string gameId) => new(
        DesktopErrorCodes.RouteGameMissing,
        "The game is no longer available; returned to Overview.",
        null,
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["gameId"] = gameId,
        },
        [],
        [new PresentedAction(PresentedActionKinds.RefreshState)],
        ApiSeverity.Warning);

    private static PresentedError SurfaceUnavailableError(string surfaceId, bool unsupported) => new(
        unsupported ? DesktopErrorCodes.RouteSurfaceUnsupported : DesktopErrorCodes.RouteSurfaceMissing,
        unsupported
            ? "The module surface is not supported by this desktop; returned to Overview."
            : "The module surface is no longer available; returned to Overview.",
        null,
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["surfaceId"] = surfaceId,
        },
        [],
        [new PresentedAction(PresentedActionKinds.RefreshState)],
        ApiSeverity.Warning);

    private void RaiseDiagnostic(PresentedError error)
    {
        lock (_gate)
            _lastError = error;
        DiagnosticRaised?.Invoke(error);
    }
}
