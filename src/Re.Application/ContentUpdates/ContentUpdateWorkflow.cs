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
        CancellationToken ct = default)
    {
        var candidates = await CandidatesAsync(gameId, ct).ConfigureAwait(false);
        var policies = await ReadPoliciesAsync(ct).ConfigureAwait(false);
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
                    update = await candidate.Update.CheckAsync(instanceId, ct).ConfigureAwait(false);
                    ValidateCheck(candidate.Update.GameId, update);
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
            var check = await candidate.Update.CheckAsync(instanceId, ct).ConfigureAwait(false);
            ValidateCheck(candidate.Update.GameId, check);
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

    private sealed record Candidate(IContentUpdate Update, IGameStatus? Status);
}
