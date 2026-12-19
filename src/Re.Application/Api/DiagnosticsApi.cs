using Re.Product;
using Re.Product.Api;

namespace Re.Application.Api;

public sealed partial class ApplicationApi
{
    private const int MaximumDiagnosticsTailLines = 5000;
    private const int MaximumDiagnosticIdentifierLength = 128;
    private const int MaximumDiagnosticContainsLength = 128;

    private static readonly HashSet<string> ClosedMinimumLevels = new(
        StringComparer.OrdinalIgnoreCase)
    {
        "trace", "debug", "info", "warn", "error", "fatal",
    };

    /// <inheritdoc />
    public Task<InstanceDiagnosticsReport> QueryInstanceDiagnosticsAsync(
        InstanceDiagnosticsQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var gameId = RequireDiagnosticId(query.GameId, nameof(query.GameId));
        var instanceId = RequireDiagnosticId(query.InstanceId, nameof(query.InstanceId));
        var sourceId = ValidateDiagnosticSourceId(query.SourceId);
        ValidateDiagnosticTail(query.TailLines);
        return GuardAsync(async token =>
        {
            var service = Require(_deps.Diagnostics, "diagnostics");
            await EnsureModulePlacementAsync("diagnostics.query", gameId, token)
                .ConfigureAwait(false);
            var report = await service
                .QueryAsync(gameId, instanceId, sourceId, query.TailLines, token)
                .ConfigureAwait(false);
            return Stamp(report);
        }, ct);
    }

    /// <inheritdoc />
    public Task<InstanceDiagnosticsReport?> GetLastInstanceDiagnosticsAsync(
        string gameId,
        string instanceId,
        CancellationToken ct = default)
    {
        var game = RequireDiagnosticId(gameId, nameof(gameId));
        var instance = RequireDiagnosticId(instanceId, nameof(instanceId));
        return GuardAsync(token =>
        {
            var service = Require(_deps.Diagnostics, "diagnostics");
            var report = service.GetLast(game, instance, token);
            return Task.FromResult(report is null ? null : Stamp(report));
        }, ct);
    }

    /// <inheritdoc />
    public Task<InstanceLogTail> ReadInstanceLogAsync(
        InstanceLogQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var gameId = RequireDiagnosticId(query.GameId, nameof(query.GameId));
        var instanceId = RequireDiagnosticId(query.InstanceId, nameof(query.InstanceId));
        var sourceId = ValidateDiagnosticSourceId(query.SourceId);
        ValidateDiagnosticTail(query.TailLines);
        var minimumLevel = ValidateMinimumLevel(query.MinimumLevel);
        var contains = ValidateContains(query.Contains);
        return GuardAsync(async token =>
        {
            var service = Require(_deps.Diagnostics, "diagnostics");
            await EnsureModulePlacementAsync("diagnostics.log", gameId, token)
                .ConfigureAwait(false);
            return await service
                .ReadLogAsync(
                    gameId,
                    instanceId,
                    sourceId,
                    query.TailLines,
                    minimumLevel,
                    contains,
                    token)
                .ConfigureAwait(false);
        }, ct);
    }

    private InstanceDiagnosticsReport Stamp(InstanceDiagnosticsReport report)
    {
        var state = Snapshot();
        return report with
        {
            CatalogGeneration = state.CatalogGeneration,
            StateRevision = state.Revision,
            DaemonEpoch = state.DaemonEpoch,
        };
    }

    private static string RequireDiagnosticId(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw Invalid($"'{name}' is required.");
        var trimmed = value.Trim();
        if (trimmed.Length > MaximumDiagnosticIdentifierLength
            || trimmed.Any(char.IsControl))
        {
            throw Invalid($"'{name}' is not a valid bounded identifier.");
        }
        return trimmed;
    }

    private static string? ValidateDiagnosticSourceId(string? sourceId)
    {
        if (sourceId is null)
            return null;
        if (string.IsNullOrWhiteSpace(sourceId)
            || sourceId.Length > MaximumDiagnosticIdentifierLength
            || sourceId.Any(char.IsControl))
        {
            throw DiagnosticInvalid("A diagnostic source id must be a bounded non-empty token.");
        }
        return sourceId.Trim();
    }

    private static void ValidateDiagnosticTail(int tailLines)
    {
        if (tailLines is < 1 or > MaximumDiagnosticsTailLines)
        {
            throw DiagnosticInvalid(
                $"A tail must be between 1 and {MaximumDiagnosticsTailLines} lines.");
        }
    }

    private static string? ValidateMinimumLevel(string? minimumLevel)
    {
        if (string.IsNullOrWhiteSpace(minimumLevel))
            return null;
        var token = minimumLevel.Trim();
        if (!ClosedMinimumLevels.Contains(token))
        {
            throw DiagnosticInvalid(
                "MinimumLevel must be one of trace, debug, info, warn, error or fatal.");
        }
        return token.ToLowerInvariant();
    }

    private static string? ValidateContains(string? contains)
    {
        if (contains is null)
            return null;
        if (contains.Length == 0)
            return null;
        if (contains.Length > MaximumDiagnosticContainsLength
            || contains.Any(char.IsControl))
        {
            throw DiagnosticInvalid(
                $"Contains must be a literal of at most {MaximumDiagnosticContainsLength} characters.");
        }
        return contains;
    }

    private static ApiException DiagnosticInvalid(string message) =>
        new(new ApiError(DiagnosticErrorCodes.InvalidRequest, message));
}
