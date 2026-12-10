namespace Re.GameKit.Installs;

/// <summary>Discovers game trees an external launcher already installed. A provider owns one
/// launcher family and returns neutral install evidence; a game module turns that evidence into
/// its own instance records. Providers are read-only and never repair, update or launch a tree.</summary>
public interface IExternalInstallProvider
{
    /// <summary>Stable provider id, unique within one game's provider set.</summary>
    string Id { get; }

    /// <summary>Human name shown beside a discovered install.</summary>
    string DisplayName { get; }

    /// <summary>Reads the provider's roots. A missing root is a normal machine, not a failure;
    /// an unreadable provider is isolated by <see cref="ExternalInstallDiscovery"/>.</summary>
    ExternalInstallProviderResult Discover(
        ExternalInstallContext context,
        CancellationToken ct = default);
}

/// <summary>The roots and explicit overrides one discovery pass may inspect. Every path is
/// supplied by the caller so tests and portable profiles never read the real machine by accident.</summary>
public sealed record ExternalInstallContext(
    string GameId,
    string Home,
    string DataHome,
    string? LocalAppData = null,
    string? Root = null,
    string? GameDirectory = null,
    string? UserDataDirectory = null,
    string? RuntimeExecutable = null);

/// <summary>One game tree found by a provider. Paths are absolute and the candidate is evidence,
/// not a registration.</summary>
public sealed record ExternalInstallCandidate(
    string ProviderId,
    string ProviderName,
    string GameId,
    string InstallId,
    string DisplayName,
    string RootDirectory,
    string GameDirectory,
    string? UserDataDirectory = null,
    string? RuntimeExecutable = null,
    string? Branch = null,
    string? Build = null,
    string? VersionName = null,
    string? Source = null,
    IReadOnlyDictionary<string, string>? Facts = null);

/// <summary>Provider output: candidates plus the roots it actually inspected, so a status page
/// can explain a miss without guessing.</summary>
public sealed record ExternalInstallProviderResult(
    IReadOnlyList<ExternalInstallCandidate> Candidates,
    IReadOnlyList<string> Searched);

/// <summary>A provider that could not complete. One broken launcher must not hide the others.</summary>
public sealed record ExternalInstallFailure(
    string ProviderId,
    string ProviderName,
    string Message);

/// <summary>Aggregated discovery evidence in provider order, with duplicate game trees removed.</summary>
public sealed record ExternalInstallReport(
    IReadOnlyList<ExternalInstallCandidate> Candidates,
    IReadOnlyList<string> Searched,
    IReadOnlyList<ExternalInstallFailure> Failures);

/// <summary>Composes install providers and isolates a provider failure to that provider.</summary>
public static class ExternalInstallDiscovery
{
    /// <summary>Runs every provider once. Cancellation propagates; any other provider exception
    /// becomes an <see cref="ExternalInstallFailure"/> so the remaining launchers still report.</summary>
    public static ExternalInstallReport Discover(
        IEnumerable<IExternalInstallProvider> providers,
        ExternalInstallContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(context);

        var candidates = new List<ExternalInstallCandidate>();
        var searched = new List<string>();
        var failures = new List<ExternalInstallFailure>();
        var seen = new HashSet<string>(PathComparer);

        foreach (var provider in providers)
        {
            ct.ThrowIfCancellationRequested();
            ExternalInstallProviderResult result;
            try
            {
                result = provider.Discover(context, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                failures.Add(new ExternalInstallFailure(
                    provider.Id, provider.DisplayName, exception.Message));
                continue;
            }

            foreach (var root in result.Searched)
            {
                if (!string.IsNullOrWhiteSpace(root))
                    searched.Add(root);
            }

            foreach (var candidate in result.Candidates)
            {
                if (candidate is null)
                    continue;
                if (seen.Add(Normalize(candidate.GameDirectory)))
                    candidates.Add(candidate);
            }
        }

        return new ExternalInstallReport(
            candidates,
            searched.Distinct(StringComparer.Ordinal).ToArray(),
            failures);
    }

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    private static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}

/// <summary>Reads profiles or instances another launcher owns. The source is read-only; the host
/// registers what it chooses and never writes the source launcher's tree.</summary>
public interface ILauncherImportSource
{
    /// <summary>Stable source id, unique within one game's import set.</summary>
    string Id { get; }

    /// <summary>Human name shown beside imported profiles.</summary>
    string DisplayName { get; }

    /// <summary>Enumerates importable records. The caller owns deduplication and registration.</summary>
    LauncherImportResult Read(
        LauncherImportContext context,
        CancellationToken ct = default);
}

/// <summary>Roots one import pass may read.</summary>
public sealed record LauncherImportContext(
    string GameId,
    string Home,
    string DataHome,
    string? LocalAppData = null,
    string? Root = null);

/// <summary>One profile or instance another launcher owns. It is evidence for registration, not a
/// copy: game files, tokens and account records stay with the source launcher.</summary>
public sealed record LauncherImportCandidate(
    string SourceId,
    string SourceName,
    string GameId,
    string ProfileId,
    string DisplayName,
    string? InstallId = null,
    string? GameDirectory = null,
    string? UserDataDirectory = null,
    bool IsOfficial = false,
    IReadOnlyDictionary<string, string>? Facts = null);

/// <summary>Import source output: candidates plus the roots it inspected.</summary>
public sealed record LauncherImportResult(
    IReadOnlyList<LauncherImportCandidate> Profiles,
    IReadOnlyList<string> Searched);
