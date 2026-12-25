using Rook.Desktop.Sdk;

namespace Re.Module.Sharing.Desktop;

/// <summary>Embedded profile exchange for the Netplay party flow. Owns preview + explicit
/// consent through the shared review view and host presenter, then performs the import over
/// the same live surface exchange; export only returns a code for a selected owned profile.</summary>
internal sealed class SharingProfileExchange : IDesktopProfileExchange
{
    private readonly DesktopSurfaceContext _context;
    private readonly SharingExchangeGateway _gateway;
    private readonly object _cacheGate = new();
    private IReadOnlyList<ShareProfileData>? _cachedProfiles;
    private int _refreshing;

    internal SharingProfileExchange(DesktopSurfaceContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _gateway = new SharingExchangeGateway(context);
    }

    /// <summary>Owned profiles for this game, matched with optional <c>eco:</c> prefix
    /// equivalence only. Reads the live provider list synchronously; returns empty on failure.</summary>
    public IReadOnlyList<DesktopProfileOption> Profiles(string gameId)
    {
        var target = SharingViewModel.NormalizeGameId(gameId);
        if (target.Length == 0)
            return [];
        IReadOnlyList<ShareProfileData>? cached;
        lock (_cacheGate)
            cached = _cachedProfiles;
        if (cached is null)
        {
            var loaded = TryLoadSynchronously();
            if (loaded is null)
                return [];
            lock (_cacheGate)
                _cachedProfiles = loaded;
            cached = loaded;
        }
        else
        {
            // Serve the cached roster immediately and refresh it on a worker without blocking
            // the caller; the read-only list exchange never marshals to the UI thread.
            _ = RefreshCacheAsync();
        }
        var options = new List<DesktopProfileOption>();
        foreach (var profile in cached)
        {
            if (!profile.IsOwned)
                continue;
            if (!GameMatches(profile.GameId, gameId))
                continue;
            options.Add(new DesktopProfileOption(
                profile.Id,
                SharingFormatting.CleanName(profile.Name, "Shared profile")));
        }
        return options;
    }

    private IReadOnlyList<ShareProfileData>? TryLoadSynchronously()
    {
        try
        {
            // Only the read-only list action is called synchronously; it is safe from a worker
            // thread and never opens a host dialog.
            return Task.Run(() => _gateway.ListAsync(CancellationToken.None))
                .GetAwaiter()
                .GetResult()
                .Profiles;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    private async Task RefreshCacheAsync()
    {
        if (Interlocked.Exchange(ref _refreshing, 1) != 0)
            return;
        try
        {
            var list = await _gateway.ListAsync(CancellationToken.None).ConfigureAwait(false);
            lock (_cacheGate)
                _cachedProfiles = list.Profiles;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
        }
    }

    private void InvalidateCache()
    {
        lock (_cacheGate)
            _cachedProfiles = null;
    }

    /// <summary>Previews the portable code, checks the game match and requires explicit consent
    /// in the shared review view. Returns true only after the import succeeded; false on
    /// cancel, host dismissal, mismatch, blocked preview or refusal.</summary>
    public async Task<bool> ReceiveAsync(string code, string gameId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(gameId))
            return false;
        ct.ThrowIfCancellationRequested();
        var reviewHost = _context.ReviewHost;
        if (reviewHost is null)
            return false;
        var reference = code.Trim();

        SharePreviewData preview;
        try
        {
            preview = await _gateway.PreviewAsync(reference, fromFile: false, feed: false, ct)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ShareExchangeException exception)
        {
            var manage = exception.ManageModules
                || ShareExchangeException.IsMissingModule(exception.Code);
            return await ShowErrorReviewAsync(
                reviewHost,
                exception.GameName ?? FindGameName(gameId),
                SharingErrors.Friendly(exception, "This shared profile could not be read."),
                manage,
                ct).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return await ShowErrorReviewAsync(
                reviewHost,
                FindGameName(gameId),
                SharingErrors.Friendly(exception, "This shared profile could not be read."),
                manageModules: false,
                ct).ConfigureAwait(true);
        }

        if (!GameMatches(preview.GameId, gameId))
        {
            var offered = string.IsNullOrWhiteSpace(preview.GameName)
                ? "another game"
                : SharingFormatting.CleanName(preview.GameName, "another game");
            var message = $"This shared profile is for {offered}, not the game in this invitation.";
            return await ShowErrorReviewAsync(
                reviewHost,
                FindGameName(gameId),
                message,
                manageModules: false,
                ct).ConfigureAwait(true);
        }

        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbacks = new ShareReviewCallbacks(
            ImportAsync: async (review, token) =>
            {
                var request = new ShareImportRequest(
                    Reference: reference,
                    FromFile: false,
                    PlanId: review.PlanId,
                    RevisionId: review.RevisionId,
                    Follow: review.Follow && review.CanFollow,
                    AutoApply: review.AutoApply && review.Follow && review.CanFollow,
                    IncludeUserData: review.CanIncludeUserData && review.IncludeUserData,
                    PreserveLocalAdditions: null,
                    SourcePrefixes: review.SourcePrefixes);
                await _gateway.ImportAsync(request, token).ConfigureAwait(true);
                decision.TrySetResult(true);
            },
            Dismissed: () => decision.TrySetResult(false),
            OpenModules: () =>
            {
                decision.TrySetResult(false);
                _context.OpenModules?.Invoke();
            });
        var review = ShareReviewViewModel.FromPreview(preview, callbacks);
        var view = new ShareReviewView { DataContext = review };
        try
        {
            var result = await reviewHost.ShowReviewAsync(view, decision.Task, ct)
                .ConfigureAwait(true);
            if (!result)
                review.CancelForHost();
            else
                InvalidateCache();
            return result;
        }
        catch (OperationCanceledException)
        {
            review.CancelForHost();
            throw;
        }
        finally
        {
            view.DataContext = null;
            review.CancelForHost();
            review.Dispose();
        }
    }

    /// <summary>Exports one selected owned profile as a self-contained portable code. The
    /// caller chooses the profile explicitly; nothing implicit is exported.</summary>
    public async Task<string> ExportAsync(string profileId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        ct.ThrowIfCancellationRequested();
        var list = await _gateway.ListAsync(ct).ConfigureAwait(true);
        ShareProfileData? match = null;
        foreach (var profile in list.Profiles)
        {
            if (!profile.IsOwned)
                continue;
            if (string.Equals(profile.Id, profileId, StringComparison.Ordinal))
            {
                match = profile;
                break;
            }
        }
        if (match is null)
        {
            throw new InvalidOperationException(
                "That shared profile is no longer owned here. Refresh Sharing and choose a profile again.");
        }
        return await _gateway.CodeAsync(match.ItemId, match.Id, ct).ConfigureAwait(true);
    }

    private async Task<bool> ShowErrorReviewAsync(
        IDesktopReviewHost reviewHost,
        string? gameName,
        string message,
        bool manageModules,
        CancellationToken ct)
    {
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbacks = new ShareReviewCallbacks(
            ImportAsync: (_, _) => Task.CompletedTask,
            Dismissed: () => decision.TrySetResult(false),
            OpenModules: () =>
            {
                decision.TrySetResult(false);
                _context.OpenModules?.Invoke();
            });
        var review = ShareReviewViewModel.CreateError(gameName, message, manageModules, callbacks);
        var view = new ShareReviewView { DataContext = review };
        try
        {
            await reviewHost.ShowReviewAsync(view, decision.Task, ct).ConfigureAwait(true);
            return false;
        }
        finally
        {
            view.DataContext = null;
            review.Dispose();
        }
    }

    private string? FindGameName(string gameId)
    {
        foreach (var section in _context.Surface.Sections)
        {
            foreach (var item in section.Items)
            {
                if (!string.IsNullOrWhiteSpace(item.GameId) && GameMatches(item.GameId, gameId))
                    return SharingFormatting.CleanName(item.Title, "Game");
            }
        }
        return null;
    }

    internal static bool GameMatches(string? profileGameId, string? gameId)
    {
        var left = (profileGameId ?? string.Empty).Trim();
        var right = (gameId ?? string.Empty).Trim();
        if (left.Length == 0 || right.Length == 0)
            return false;
        if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase))
            return true;
        return string.Equals(
            SharingViewModel.NormalizeGameId(left),
            SharingViewModel.NormalizeGameId(right),
            StringComparison.OrdinalIgnoreCase);
    }
}
