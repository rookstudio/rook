using System.Globalization;
using System.Text.Json;
using Re.Product;

namespace Re.Application.ContentUpdates;

/// <summary>Discovers a game's optional <see cref="IContentUpdate"/> capability from the same
/// registration as its <see cref="IGameStatus"/>, owns the durable per-game policy and runs the
/// policy gate before a Rook-owned launch. The game owns the update mutation; the platform owns
/// ownership checks, the window, the concurrency cap and the stable refusals.</summary>
public sealed class ContentUpdateWorkflow(
    IGameStatusRegistry games,
    IContentUpdatePolicySettings settings,
    TimeProvider? time = null) : IContentUpdateGate
{
    /// <summary>The smallest and largest accepted global concurrency cap.</summary>
    public const int MinimumConcurrency = 1;

    /// <summary>The largest accepted global concurrency cap.</summary>
    public const int MaximumConcurrency = 4;

    /// <summary>How long one adapter check is trusted by an automatic or repeated read. A refresh
    /// or an apply bypasses it; failures are never cached.</summary>
    public static readonly TimeSpan CheckCacheLifetime = TimeSpan.FromMinutes(5);

    private static readonly string[] Modes =
    [
        ContentUpdateModes.Manual,
        ContentUpdateModes.OnLaunch,
        ContentUpdateModes.Always,
        ContentUpdateModes.HighPriority,
    ];

    private readonly IGameStatusRegistry _games =
        games ?? throw new ArgumentNullException(nameof(games));
    private readonly IContentUpdatePolicySettings _settings =
        settings ?? throw new ArgumentNullException(nameof(settings));
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Lists the games whose managed content Rook can update. With <paramref name="check"/> the
    /// game's update source is queried; without it only the durable policy is read.</summary>
    public async Task<IReadOnlyList<ContentUpdateStatus>> ListAsync(
        string? gameId = null,
        string? instanceId = null,
        bool check = false,
        CancellationToken ct = default,
        bool refresh = false)
    {
        var candidates = await CandidatesAsync(gameId, ct).ConfigureAwait(false);
        var policies = await ReadPoliciesAsync(ct).ConfigureAwait(false);
        Dictionary<string, ContentUpdateCacheEntry>? checks = null;
        var checksChanged = false;
        if (check)
            (checks, checksChanged) = await ReadCheckCacheAsync(ct).ConfigureAwait(false);
        var rows = new List<ContentUpdateStatus>(candidates.Count);
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var policy = PolicyFor(policies, candidate.Update.GameId);
            ContentUpdateCheck? update = null;
            string? warning = null;
            if (check)
            {
                try
                {
                    (update, var stored) = await CheckAsync(
                            candidate.Update,
                            instanceId,
                            checks!,
                            refresh,
                            ct)
                        .ConfigureAwait(false);
                    checksChanged |= stored;
                }
                catch (ContentUpdateException exception)
                {
                    warning = exception.Message;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    warning = exception.Message;
                }
            }

            var now = _time.GetLocalNow();
            var due = Due(policy, now);
            rows.Add(new ContentUpdateStatus(
                candidate.Update.GameId,
                update?.InstanceId ?? instanceId,
                policy.Mode,
                update?.CurrentVersion,
                update?.AvailableVersion,
                update?.Available ?? false,
                due,
                update?.Summary ?? DescribePolicy(policy, due),
                warning));
        }

        if (checksChanged && checks is not null)
            await WriteCheckCacheAsync(checks, ct).ConfigureAwait(false);

        return rows;
    }

    /// <summary>Lists managed-content status from durable policy and the cached check results
    /// only. This is strictly read-only: it never calls a provider's <see cref="IContentUpdate.CheckAsync"/>
    /// and never writes the check cache, so a preview/query can use it without consent.</summary>
    public async Task<IReadOnlyList<ContentUpdateStatus>> ListCachedAsync(
        string? gameId = null,
        string? instanceId = null,
        CancellationToken ct = default)
    {
        var candidates = await CandidatesAsync(gameId, ct).ConfigureAwait(false);
        var policies = await ReadPoliciesAsync(ct).ConfigureAwait(false);
        var (checks, _) = await ReadCheckCacheAsync(ct).ConfigureAwait(false);
        var rows = new List<ContentUpdateStatus>(candidates.Count);
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var policy = PolicyFor(policies, candidate.Update.GameId);
            ContentUpdateCheck? update = null;
            if (checks.TryGetValue(
                    CheckKey(candidate.Update.GameId, instanceId),
                    out var cached)
                && cached?.Check is not null)
            {
                update = cached.Check;
            }
            var now = _time.GetLocalNow();
            var due = Due(policy, now);
            rows.Add(new ContentUpdateStatus(
                candidate.Update.GameId,
                update?.InstanceId ?? instanceId,
                policy.Mode,
                update?.CurrentVersion,
                update?.AvailableVersion,
                update?.Available ?? false,
                due,
                update?.Summary ?? DescribePolicy(policy, due),
                null));
        }
        return rows;
    }

    /// <summary>Gets one game's durable policy.</summary>
    public async Task<ContentUpdatePolicy> GetPolicyAsync(
        string gameId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        var policies = await ReadPoliciesAsync(ct).ConfigureAwait(false);
        return PolicyFor(policies, gameId);
    }

    /// <summary>Replaces one game's policy after validating the mode and local-time window.</summary>
    public async Task<ContentUpdatePolicy> SetPolicyAsync(
        string gameId,
        ContentUpdatePolicy policy,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentNullException.ThrowIfNull(policy);
        var normalized = Normalize(policy);
        var policies = await ReadPoliciesAsync(ct).ConfigureAwait(false);
        policies[gameId] = normalized;
        await _settings.WriteAsync(
                ContentUpdateSettingKeys.Policies,
                JsonSerializer.Serialize(policies),
                ct)
            .ConfigureAwait(false);
        return normalized;
    }

    /// <summary>Returns the global maximum number of games one run may update at once. A bad stored
    /// value is clamped rather than turning every update into a failure.</summary>
    public async Task<int> GetMaxConcurrencyAsync(CancellationToken ct = default)
    {
        var setting = await _settings.ReadAsync(
                ContentUpdateSettingKeys.MaxConcurrency, ct)
            .ConfigureAwait(false);
        return int.TryParse(setting, NumberStyles.Integer, CultureInfo.InvariantCulture,
                   out var value)
            ? Math.Clamp(value, MinimumConcurrency, MaximumConcurrency)
            : MinimumConcurrency;
    }

    /// <summary>Checks and applies one game explicitly. The caller has already confirmed the write
    /// through the command's <c>--yes</c>; a manual policy is allowed here by design.</summary>
    public async Task<ContentUpdateResult> ApplyAsync(
        string gameId,
        string? instanceId = null,
        bool confirmed = false,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (!confirmed)
        {
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.ConfirmationRequired,
                "Updating content writes files. Re-run with --yes to confirm.");
        }

        var candidate = await ResolveAsync(gameId, ct).ConfigureAwait(false);
        return await ApplyCoreAsync(candidate, instanceId, progress, ct).ConfigureAwait(false);
    }

    /// <summary>Applies every game whose policy is <c>always</c> or <c>high-priority</c> and whose
    /// window is open. High-priority ignores the window. At most the global concurrency cap run at
    /// once; a failure is returned to the caller as a typed refusal before any later game starts.</summary>
    public async Task<IReadOnlyList<ContentUpdateResult>> RunDueAsync(
        string? gameId = null,
        bool confirmed = false,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (!confirmed)
        {
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.ConfirmationRequired,
                "Updating content writes files. Re-run with --yes to confirm.");
        }

        var candidates = await CandidatesAsync(gameId, ct).ConfigureAwait(false);
        var policies = await ReadPoliciesAsync(ct).ConfigureAwait(false);
        var now = _time.GetLocalNow();
        var due = candidates
            .Where(candidate =>
            {
                var policy = PolicyFor(policies, candidate.Update.GameId);
                return policy.Mode is ContentUpdateModes.Always or ContentUpdateModes.HighPriority
                    && (policy.Mode == ContentUpdateModes.HighPriority || IsWithinWindow(policy, now));
            })
            .ToArray();
        if (due.Length == 0)
            return [];

        var cap = await GetMaxConcurrencyAsync(ct).ConfigureAwait(false);
        using var gate = new SemaphoreSlim(cap, cap);
        var tasks = due.Select(async candidate =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await ApplyCoreAsync(candidate, null, progress, ct).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }).ToArray();
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    /// <summary>The launch gate. It never turns an unavailable update into a failed launch: a policy
    /// refusal or adapter failure travels as a warning, and the game still starts.</summary>
    public async Task<ContentUpdateGate> PrepareLaunchAsync(
        string gameId,
        string? instanceId,
        CancellationToken ct = default)
    {
        Candidate candidate;
        ContentUpdatePolicy policy;
        try
        {
            candidate = await ResolveAsync(gameId, ct).ConfigureAwait(false);
            policy = await GetPolicyAsync(gameId, ct).ConfigureAwait(false);
        }
        catch (ContentUpdateException exception)
        {
            return new ContentUpdateGate(false, false, exception.Message);
        }

        if (policy.Mode == ContentUpdateModes.Manual)
            return new ContentUpdateGate(false, false);

        var now = _time.GetLocalNow();
        if (policy.Mode != ContentUpdateModes.HighPriority && !IsWithinWindow(policy, now))
        {
            return new ContentUpdateGate(
                false, false, $"Update window is closed ({policy.WindowStart}-{policy.WindowEnd}).");
        }

        try
        {
            var (checks, pruned) = await ReadCheckCacheAsync(ct).ConfigureAwait(false);
            var (check, stored) = await CheckAsync(
                    candidate.Update, instanceId, checks, refresh: false, ct)
                .ConfigureAwait(false);
            if (stored || pruned)
                await WriteCheckCacheAsync(checks, ct).ConfigureAwait(false);
            if (!check.Available)
                return new ContentUpdateGate(true, false);

            var result = await ApplyCoreAsync(candidate, instanceId, null, ct).ConfigureAwait(false);
            return new ContentUpdateGate(
                true, result.Updated, null, result.FromVersion, result.ToVersion);
        }
        catch (ContentUpdateException exception)
        {
            return new ContentUpdateGate(true, false, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new ContentUpdateGate(true, false, exception.Message);
        }
    }

    private async Task<ContentUpdateResult> ApplyCoreAsync(
        Candidate candidate,
        string? instanceId,
        IProgress<ContentUpdateProgress>? progress,
        CancellationToken ct)
    {
        try
        {
            var result = await candidate.Update.ApplyAsync(
                    new ContentUpdateApplyRequest(candidate.Update.GameId, instanceId, Confirmed: true),
                    progress,
                    ct)
                .ConfigureAwait(false)
                ?? throw new ContentUpdateException(
                    ContentUpdateErrorCodes.ApplyFailed,
                    $"Game '{candidate.Update.GameId}' returned no update result.");
            if (!string.Equals(result.GameId, candidate.Update.GameId, StringComparison.Ordinal))
            {
                throw new ContentUpdateException(
                    ContentUpdateErrorCodes.ApplyFailed,
                    $"Game '{candidate.Update.GameId}' returned a result for '{result.GameId}'.");
            }

            await InvalidateCheckAsync(candidate.Update.GameId, instanceId, ct)
                .ConfigureAwait(false);
            return result;
        }
        catch (ContentUpdateException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ContentUpdateException(ContentUpdateErrorCodes.ApplyFailed, exception.Message);
        }
    }

    private async Task<IReadOnlyList<Candidate>> CandidatesAsync(
        string? gameId,
        CancellationToken ct)
    {
        var statuses = await _games.ListAsync(ct).ConfigureAwait(false);
        var byId = statuses
            .GroupBy(status => status.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var candidates = new List<Candidate>();
        foreach (var update in byId.Values
                     .OfType<IContentUpdate>()
                     .Where(update => string.IsNullOrWhiteSpace(gameId)
                         || string.Equals(update.GameId, gameId, StringComparison.OrdinalIgnoreCase))
                     .OrderBy(update => update.GameId, StringComparer.Ordinal))
        {
            if (!byId.TryGetValue(update.GameId, out var status))
                continue;
            var inspected = await status.InspectAsync(ct).ConfigureAwait(false);
            if (inspected is null || inspected.Capabilities is null)
                continue;
            // IContentUpdate mutates content, never the install. A store-owned game whose binary the
            // launcher must not touch can still schedule its own mod updates, so the mod surface is
            // the second qualifying capability.
            if (!inspected.Capabilities.ManagesInstall && !inspected.Capabilities.HasMods)
                continue;
            candidates.Add(new Candidate(update, status));
        }

        var candidateRows = candidates.ToArray();
        if (candidateRows.Length == 0)
        {
            var any = statuses.OfType<IContentUpdate>().Any(update =>
                string.IsNullOrWhiteSpace(gameId)
                || string.Equals(update.GameId, gameId, StringComparison.OrdinalIgnoreCase));
            throw new ContentUpdateException(
                any ? ContentUpdateErrorCodes.NotOwned : ContentUpdateErrorCodes.NoCapability,
                string.IsNullOrWhiteSpace(gameId)
                    ? any
                        ? "No installed game exposes Rook-managed content to update."
                        : "No installed game exposes updates."
                    : any
                        ? $"Game '{gameId}' has no Rook-managed content to update."
                        : $"No installed game exposes updates for '{gameId}'.");
        }

        return candidateRows;
    }

    private async Task<Candidate> ResolveAsync(string gameId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        var candidates = await CandidatesAsync(gameId, ct).ConfigureAwait(false);
        return candidates.Count switch
        {
            1 => candidates[0],
            _ => throw new ContentUpdateException(
                ContentUpdateErrorCodes.AmbiguousGame,
                $"Several games expose updates for '{gameId}'."),
        };
    }

    private static void ValidateCheck(string gameId, ContentUpdateCheck check)
    {
        if (check is null || !string.Equals(check.GameId, gameId, StringComparison.Ordinal))
        {
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.CheckFailed,
                $"Game '{gameId}' returned a check for a different game.");
        }
    }

    private static string CheckKey(string gameId, string? instanceId) =>
        gameId + "\0" + (instanceId ?? string.Empty);

    private async Task<(ContentUpdateCheck Check, bool Stored)> CheckAsync(
        IContentUpdate update,
        string? instanceId,
        Dictionary<string, ContentUpdateCacheEntry> cache,
        bool refresh,
        CancellationToken ct)
    {
        var key = CheckKey(update.GameId, instanceId);
        var now = _time.GetUtcNow();
        if (!refresh
            && cache.TryGetValue(key, out var cached)
            && cached is not null
            && cached.Check is not null
            && IsFresh(now, cached))
        {
            return (cached.Check, false);
        }

        var check = await update.CheckAsync(instanceId, ct).ConfigureAwait(false);
        ValidateCheck(update.GameId, check);
        cache[key] = new ContentUpdateCacheEntry(now, check);
        return (check, true);
    }

    private async Task InvalidateCheckAsync(
        string gameId,
        string? instanceId,
        CancellationToken ct)
    {
        var (cache, pruned) = await ReadCheckCacheAsync(ct).ConfigureAwait(false);
        if (!cache.Remove(CheckKey(gameId, instanceId)) && !pruned)
            return;
        await WriteCheckCacheAsync(cache, ct).ConfigureAwait(false);
    }

    private async Task<(Dictionary<string, ContentUpdateCacheEntry> Entries, bool Pruned)>
        ReadCheckCacheAsync(CancellationToken ct)
    {
        var setting = await _settings.ReadAsync(ContentUpdateSettingKeys.CheckCache, ct)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(setting))
            return (new Dictionary<string, ContentUpdateCacheEntry>(StringComparer.Ordinal), false);
        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, ContentUpdateCacheEntry>>(
                setting);
            if (parsed is null)
                return (new Dictionary<string, ContentUpdateCacheEntry>(StringComparer.Ordinal), false);
            var now = _time.GetUtcNow();
            var fresh = new Dictionary<string, ContentUpdateCacheEntry>(
                parsed.Count, StringComparer.Ordinal);
            var pruned = false;
            foreach (var entry in parsed)
            {
                if (entry.Value is { Check: not null } value && IsFresh(now, value))
                    fresh[entry.Key] = value;
                else
                    pruned = true;
            }
            return (fresh, pruned);
        }
        catch (JsonException)
        {
            // A cache is reconstructible evidence. A malformed cache is discarded, never a policy
            // refusal, and the next adapter check repopulates it.
            return (new Dictionary<string, ContentUpdateCacheEntry>(StringComparer.Ordinal), false);
        }
    }

    private Task WriteCheckCacheAsync(
        Dictionary<string, ContentUpdateCacheEntry> cache,
        CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var fresh = new Dictionary<string, ContentUpdateCacheEntry>(
            cache.Count, StringComparer.Ordinal);
        foreach (var entry in cache)
        {
            if (entry.Value is { Check: not null } value && IsFresh(now, value))
                fresh[entry.Key] = value;
        }
        return _settings.WriteAsync(
            ContentUpdateSettingKeys.CheckCache,
            JsonSerializer.Serialize(fresh),
            ct);
    }

    private static bool IsFresh(DateTimeOffset now, ContentUpdateCacheEntry entry) =>
        now - entry.CheckedAtUtc < CheckCacheLifetime;

    private async Task<Dictionary<string, ContentUpdatePolicy>> ReadPoliciesAsync(
        CancellationToken ct)
    {
        var setting = await _settings.ReadAsync(ContentUpdateSettingKeys.Policies, ct)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(setting) || setting == "{}")
            return new Dictionary<string, ContentUpdatePolicy>(StringComparer.Ordinal);
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, ContentUpdatePolicy>>(
                       setting)
                   ?? new Dictionary<string, ContentUpdatePolicy>(StringComparer.Ordinal);
        }
        catch (JsonException exception)
        {
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.InvalidPolicy,
                $"The stored update policy is not valid JSON: {exception.Message}");
        }
    }

    private static ContentUpdatePolicy PolicyFor(
        Dictionary<string, ContentUpdatePolicy> policies,
        string gameId) =>
        policies.TryGetValue(gameId, out var policy) ? policy : ContentUpdatePolicy.Default;

    private static ContentUpdatePolicy Normalize(ContentUpdatePolicy policy)
    {
        var mode = policy.Mode.Trim().ToLowerInvariant();
        if (!Modes.Contains(mode, StringComparer.Ordinal))
        {
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.InvalidPolicy,
                $"Unknown update mode '{policy.Mode}'. Use "
                + string.Join(", ", Modes) + ".");
        }

        var start = NormalizeTime(policy.WindowStart, "window start");
        var end = NormalizeTime(policy.WindowEnd, "window end");
        if ((start is null) != (end is null))
        {
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.InvalidPolicy,
                "An update window needs both a start and an end, or neither.");
        }
        if (start is not null && string.Equals(start, end, StringComparison.Ordinal))
        {
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.InvalidPolicy,
                "An update window must not start and end at the same minute.");
        }

        return new ContentUpdatePolicy(mode, start, end);
    }

    private static string? NormalizeTime(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (!TimeOnly.TryParseExact(
                value.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None,
                out var parsed))
        {
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.InvalidPolicy,
                $"The {label} must be HH:mm in local time.");
        }

        return parsed.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    private static bool Due(ContentUpdatePolicy policy, DateTimeOffset now) => policy.Mode switch
    {
        ContentUpdateModes.Always => IsWithinWindow(policy, now),
        ContentUpdateModes.HighPriority => true,
        _ => false,
    };

    private static bool IsWithinWindow(ContentUpdatePolicy policy, DateTimeOffset now)
    {
        if (policy.WindowStart is null || policy.WindowEnd is null)
            return true;
        var start = TimeOnly.ParseExact(policy.WindowStart, "HH:mm", CultureInfo.InvariantCulture);
        var end = TimeOnly.ParseExact(policy.WindowEnd, "HH:mm", CultureInfo.InvariantCulture);
        var local = TimeOnly.FromDateTime(now.DateTime);
        return start < end
            ? local >= start && local < end
            : local >= start || local < end;
    }

    private static string DescribePolicy(ContentUpdatePolicy policy, bool due) => policy.Mode switch
    {
        ContentUpdateModes.Manual => "manual; run `rl content update apply <game> --yes`",
        ContentUpdateModes.OnLaunch => "checked before launch",
        ContentUpdateModes.Always => due ? "due within the update window" : "waiting for the update window",
        ContentUpdateModes.HighPriority => "high priority; checked before launch",
        _ => policy.Mode,
    };

    private sealed record ContentUpdateCacheEntry(
        DateTimeOffset CheckedAtUtc,
        ContentUpdateCheck Check);

    private sealed record Candidate(IContentUpdate Update, IGameStatus? Status);
}
