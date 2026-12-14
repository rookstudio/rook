using System.Runtime.ExceptionServices;

namespace Re.GameKit;

/// <summary>One ordered differential patch in a chain from <paramref name="From"/> to
/// <paramref name="To"/>. The URL and optional signature URL follow the same transport policy as a
/// full artifact build.</summary>
/// <param name="From">The baseline version this step applies to.</param>
/// <param name="To">The version produced by applying this step.</param>
/// <param name="Url">The patch archive address.</param>
/// <param name="ProviderDigest">Optional SHA-256 hex digest of the patch archive.</param>
/// <param name="Headers">Optional request headers.</param>
/// <param name="SignatureUrl">Optional detached signature address.</param>
/// <param name="SignatureDigest">Optional SHA-256 hex digest of the signature bytes.</param>
public sealed record ArtifactPatchStep(
    string From,
    string To,
    Uri Url,
    string? ProviderDigest = null,
    IReadOnlyList<string>? Headers = null,
    Uri? SignatureUrl = null,
    string? SignatureDigest = null);

/// <summary>A contiguous patch chain from <paramref name="BaselineVersion"/> to
/// <paramref name="TargetVersion"/> and the provider's optional identity for the final bytes.</summary>
/// <param name="BaselineVersion">The version the first step starts from.</param>
/// <param name="Steps">Ordered patch steps; empty is allowed only for metadata-only planning.</param>
/// <param name="TargetVersion">The version the last step produces.</param>
/// <param name="TargetDigest">Optional SHA-256 hex digest of the final target archive.</param>
/// <param name="Headers">Optional request headers shared by the patch requests.</param>
public sealed record ArtifactPatchPlan(
    string BaselineVersion,
    IReadOnlyList<ArtifactPatchStep> Steps,
    string TargetVersion,
    string? TargetDigest = null,
    IReadOnlyDictionary<string, string>? Headers = null);

/// <summary>One source of differential artifact patch plans. The implementation owns its provider
/// protocol; the shared resolver owns ranking, enablement and transport policy.</summary>
public interface IArtifactPatchSource
{
    /// <summary>The stable source id used in diagnostics and deterministic tie-breaking.</summary>
    string Id { get; }

    /// <summary>Higher values are preferred. Equal priorities order by <see cref="Id"/>.</summary>
    int Priority { get; }

    /// <summary>Disabled sources are skipped without contacting the provider.</summary>
    bool Enabled { get; }

    /// <summary>Resolves the ordered patch chain from <paramref name="baselineVersion"/> to
    /// <paramref name="targetVersion"/>, or the source's preferred target when it is null.</summary>
    Task<ArtifactPatchPlan> ResolvePatchPlanAsync(
        string baselineVersion,
        string? targetVersion = null,
        CancellationToken ct = default);
}

/// <summary>Orders patch sources by priority, skips disabled ones, resolves the first valid plan
/// and applies the shared patch plan policy.</summary>
public sealed class ArtifactPatchResolver
{
    private readonly IReadOnlyList<IArtifactPatchSource> _sources;

    /// <summary>Creates a resolver over a stable snapshot of <paramref name="sources"/>.</summary>
    public ArtifactPatchResolver(IEnumerable<IArtifactPatchSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        _sources = sources
            .Where(source => source is not null)
            .OrderByDescending(source => source.Priority)
            .ThenBy(source => source.Id, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Resolves the first patch plan a higher-priority enabled source can provide. A
    /// source that fails is skipped while another enabled source remains; when only one source was
    /// tried its original exception is rethrown.</summary>
    /// <param name="baselineVersion">The version the patch chain starts from.</param>
    /// <param name="targetVersion">The desired target version, or null for the source's default.</param>
    /// <param name="ct">Cancellation token for the provider call.</param>
    /// <exception cref="ArtifactSourceException">No enabled source produced a valid plan.</exception>
    public async Task<ArtifactPatchPlan> ResolveAsync(
        string baselineVersion,
        string? targetVersion = null,
        CancellationToken ct = default)
    {
        var enabled = _sources.Where(source => source.Enabled).ToArray();
        if (enabled.Length == 0)
            throw new ArtifactSourceException("No enabled artifact patch source is available.");

        var failures = new List<Exception>(enabled.Length);
        foreach (var source in enabled)
        {
            try
            {
                var plan = await source
                    .ResolvePatchPlanAsync(baselineVersion, targetVersion, ct)
                    .ConfigureAwait(false);
                ArtifactPolicy.ValidatePatchPlan(plan);
                if (!string.Equals(plan.BaselineVersion, baselineVersion, StringComparison.Ordinal))
                {
                    throw new ArtifactSourceException(
                        $"Patch source '{source.Id}' resolved a plan for baseline "
                        + $"'{plan.BaselineVersion}' instead of '{baselineVersion}'.");
                }
                if (targetVersion is not null
                    && !string.Equals(plan.TargetVersion, targetVersion, StringComparison.Ordinal))
                {
                    throw new ArtifactSourceException(
                        $"Patch source '{source.Id}' resolved target '{plan.TargetVersion}' "
                        + $"instead of '{targetVersion}'.");
                }
                return plan;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                failures.Add(exception);
            }
        }

        if (failures.Count == 1)
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        throw new ArtifactSourceException(
            "No artifact patch source resolved a plan: "
            + string.Join("; ", failures.Select(failure => failure.Message)));
    }
}
