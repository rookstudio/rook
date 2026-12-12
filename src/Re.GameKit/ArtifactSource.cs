using System.Runtime.ExceptionServices;

namespace Re.GameKit;

/// <summary>One executable artifact a game can install. <see cref="Version"/> is the provider's
/// label; <see cref="Build"/> is the optional numeric order when the provider publishes one.
/// <see cref="Download"/> may be absent for a metadata-only source such as a version feed.</summary>
public sealed record ArtifactBuild(
    string Version,
    int? Build,
    string? DisplayName,
    Uri? Download,
    string? ProviderDigest = null,
    IReadOnlyDictionary<string, string>? Headers = null);

/// <summary>One source of game artifacts. The implementation owns its provider protocol and
/// platform mapping; the shared resolver owns ranking, enablement and transport policy.</summary>
public interface IArtifactSource
{
    /// <summary>The stable source id used in diagnostics and deterministic tie-breaking.</summary>
    string Id { get; }

    /// <summary>Higher values are preferred. Equal priorities order by <see cref="Id"/>.</summary>
    int Priority { get; }

    /// <summary>Disabled sources are skipped without contacting the provider.</summary>
    bool Enabled { get; }

    /// <summary>Every build the source currently advertises.</summary>
    Task<IReadOnlyList<ArtifactBuild>> ListAsync(CancellationToken ct = default);

    /// <summary>Resolves one build, or the source's preferred build when
    /// <paramref name="version"/> is null.</summary>
    Task<ArtifactBuild> ResolveAsync(string? version = null, CancellationToken ct = default);
}

/// <summary>A source list could not produce a usable build. When exactly one enabled source was
/// tried its original exception is rethrown instead, so provider-specific error codes survive.</summary>
public sealed class ArtifactSourceException : Exception
{
    /// <summary>Creates a failure with a human-readable message.</summary>
    public ArtifactSourceException(string message)
        : base(message)
    {
    }

    /// <summary>Creates a failure with a human-readable message and its cause.</summary>
    public ArtifactSourceException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Orders artifact sources by priority, skips disabled ones, resolves the first usable
/// build and applies the shared transport policy. A metadata-only build is valid; callers that
/// need bytes pass <c>requireDownload: true</c> to <see cref="ArtifactPolicy.Validate"/>.</summary>
public sealed class ArtifactSourceResolver
{
    private readonly IReadOnlyList<IArtifactSource> _sources;

    /// <summary>Creates a resolver over a stable snapshot of <paramref name="sources"/>.</summary>
    public ArtifactSourceResolver(IEnumerable<IArtifactSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        _sources = sources
            .Where(source => source is not null)
            .OrderByDescending(source => source.Priority)
            .ThenBy(source => source.Id, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Resolves the first build a higher-priority enabled source can provide. A source
    /// that fails is skipped while another enabled source remains; when only one source was tried
    /// its original exception is rethrown.</summary>
    /// <exception cref="ArtifactSourceException">No enabled source produced a valid build.</exception>
    public async Task<ArtifactBuild> ResolveAsync(
        string? version = null,
        CancellationToken ct = default)
    {
        var enabled = _sources.Where(source => source.Enabled).ToArray();
        if (enabled.Length == 0)
            throw new ArtifactSourceException("No enabled artifact source is available.");

        var failures = new List<Exception>(enabled.Length);
        foreach (var source in enabled)
        {
            try
            {
                var build = await source.ResolveAsync(version, ct).ConfigureAwait(false);
                ArtifactPolicy.Validate(build);
                return build;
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
            "No artifact source resolved a build: "
            + string.Join("; ", failures.Select(failure => failure.Message)));
    }

    /// <summary>Probes every enabled source that exposes a speed profile. Resolution supplies the
    /// optional sample; a source that cannot resolve a build is still pinged. A failed probe is a
    /// result with its error, not a failure of the whole ranking.</summary>
    public async Task<IReadOnlyList<ArtifactSpeedTestResult>> SpeedTestAsync(
        ArtifactSpeedTester tester,
        bool refresh = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tester);
        var enabled = _sources.Where(source => source.Enabled).ToArray();
        var results = new List<ArtifactSpeedTestResult>();
        foreach (var source in enabled)
        {
            if (source is not IArtifactSpeedTestSource { SpeedTest: { } options })
                continue;
            Uri? sample = null;
            try
            {
                var build = await source.ResolveAsync(ct: ct).ConfigureAwait(false);
                sample = build.Download;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Ping is still useful when a build cannot be resolved; the result carries the
                // probe failure, if any, without hiding the source from the list.
            }

            try
            {
                results.Add(await tester.TestAsync(
                    source.Id, options, sample, refresh, ct).ConfigureAwait(false));
            }
            catch (Exception exception) when (exception is ArtifactSourceException
                or ArgumentException)
            {
                results.Add(new ArtifactSpeedTestResult(
                    source.Id,
                    false,
                    0,
                    null,
                    DateTimeOffset.UtcNow,
                    exception.Message));
            }
        }
        return results;
    }

    /// <summary>Lists every build from every enabled source in priority order. A failing source
    /// fails the listing rather than silently returning an incomplete catalog.</summary>
    public async Task<IReadOnlyList<ArtifactBuild>> ListAsync(CancellationToken ct = default)
    {
        var enabled = _sources.Where(source => source.Enabled).ToArray();
        if (enabled.Length == 0)
            throw new ArtifactSourceException("No enabled artifact source is available.");

        var builds = new List<ArtifactBuild>();
        foreach (var source in enabled)
        {
            IReadOnlyList<ArtifactBuild> fromSource;
            try
            {
                fromSource = await source.ListAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                throw new ArtifactSourceException(
                    $"Artifact source '{source.Id}' could not list builds: {exception.Message}",
                    exception);
            }

            foreach (var build in fromSource)
            {
                ArtifactPolicy.Validate(build);
                builds.Add(build);
            }
        }

        return builds;
    }
}

/// <summary>Transport and identity checks every artifact source must satisfy before a caller sees
/// a build. Provider-specific descriptor parsing stays in the source.</summary>
public static class ArtifactPolicy
{
    /// <summary>Validates a build. HTTPS is required except for loopback HTTP, credentials in a
    /// URL are refused, headers must be single-line, and a provider digest is SHA-256 only.</summary>
    /// <param name="build">The build to validate.</param>
    /// <param name="requireDownload">When true, a metadata-only build is refused.</param>
    /// <exception cref="ArtifactSourceException">The build violates the shared policy.</exception>
    public static void Validate(ArtifactBuild build, bool requireDownload = false)
    {
        ArgumentNullException.ThrowIfNull(build);
        if (string.IsNullOrWhiteSpace(build.Version))
            throw new ArtifactSourceException("An artifact build needs a version.");
        var version = build.Version.Trim();
        if (version.Length > 256 || version.Any(char.IsControl))
            throw new ArtifactSourceException(
                "An artifact version must be 1-256 printable characters.");
        if (build.Build is <= 0)
            throw new ArtifactSourceException("An artifact build number must be positive.");

        if (build.Download is not { } download)
        {
            if (requireDownload)
                throw new ArtifactSourceException(
                    $"Artifact build '{version}' has no download address.");
        }
        else
        {
            if (!download.IsAbsoluteUri)
                throw new ArtifactSourceException(
                    $"Artifact build '{version}' has a relative download address.");
            if (!string.IsNullOrEmpty(download.UserInfo))
                throw new ArtifactSourceException(
                    $"Artifact build '{version}' embeds credentials in its download address.");
            var accepted = download.Scheme == Uri.UriSchemeHttps
                || (download.Scheme == Uri.UriSchemeHttp && download.IsLoopback);
            if (!accepted)
                throw new ArtifactSourceException(
                    $"Artifact build '{version}' download must use HTTPS (loopback HTTP is "
                    + "allowed for local development).");
        }

        if (build.ProviderDigest is { } digest
            && (digest.Length != 64 || !digest.All(char.IsAsciiHexDigit)))
        {
            throw new ArtifactSourceException(
                $"Artifact build '{version}' provider digest must be a SHA-256 hex string.");
        }

        if (build.Headers is null)
            return;
        foreach (var header in build.Headers)
        {
            if (string.IsNullOrWhiteSpace(header.Key)
                || header.Key.Any(character => char.IsControl(character)
                    || character is ':' or '\r' or '\n')
                || string.IsNullOrWhiteSpace(header.Value)
                || header.Value.Any(character => character is '\r' or '\n' or '\0'))
            {
                throw new ArtifactSourceException(
                    $"Artifact build '{version}' has an invalid request header.");
            }
        }
    }
}
