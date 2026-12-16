using System.Globalization;
using Re.Modules;
using Re.Platform.Local;
using Respect.CommandLine;

namespace Re.Cli.App;

/// <summary>Owns the Rook completion snapshot: where it lives, what makes it stale, and how a
/// live completion republishes it without composing the catalog twice.</summary>
internal sealed class CompletionCache
{
    private const string FrontendName = "rl-complete";
    private const string ApplicationName = "rl";

    private readonly ProductPaths _paths;
    private readonly string _moduleRoot;
    private readonly string _bundledModuleRoot;
    private readonly ModuleTrustPolicy _trust;
    private readonly string _revocationCache;
    private CommandLineApplication? _application;

    internal CompletionCache(
        ProductPaths paths,
        string moduleRoot,
        string bundledModuleRoot,
        ModuleTrustPolicy trust,
        string revocationCache)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _moduleRoot = moduleRoot ?? throw new ArgumentNullException(nameof(moduleRoot));
        _bundledModuleRoot = bundledModuleRoot ?? throw new ArgumentNullException(nameof(bundledModuleRoot));
        _trust = trust ?? throw new ArgumentNullException(nameof(trust));
        _revocationCache = revocationCache ?? throw new ArgumentNullException(nameof(revocationCache));
        SnapshotPath = CompletionProfilePaths.ForProductPaths(paths);
    }

    internal string SnapshotPath { get; }

    internal string RevisionPath => ProductCatalogRevision.PathFor(_paths);

    internal static bool IsCompletionComplete(IReadOnlyList<string> arguments)
    {
        var seen = 0;
        foreach (var token in CliArguments.Scan(arguments).Remaining)
        {
            var argument = token.Text;
            if (argument == "--")
                break;
            if (argument is "--no-color" or "--json")
                continue;
            if (seen == 0 ? argument != "completion" : argument != "complete")
                return false;
            if (++seen == 2)
                return true;
        }
        return false;
    }

    internal void Attach(CommandLineApplication application)
        => _application = application ?? throw new ArgumentNullException(nameof(application));

    /// <summary>Reports the snapshot without building a catalog or touching the store.</summary>
    internal CompletionCacheStatus Inspect()
    {
        var file = new FileInfo(SnapshotPath);
        var exists = file.Exists;
        var fresh = exists
            && CompletionSnapshot.TryComplete(
                SnapshotPath, ApplicationName, ApplicationName + " ", out _);
        var revision = ReadRevision();
        return new CompletionCacheStatus(
            SnapshotPath,
            exists,
            exists ? file.Length : 0,
            exists ? file.LastWriteTimeUtc : null,
            fresh,
            revision,
            CompletionScripts.IsExecutableOnPath(FrontendName));
    }

    /// <summary>Writes the snapshot from the live catalog when the current file is a miss.</summary>
    internal async ValueTask<bool> RefreshIfStaleAsync(CancellationToken cancellationToken = default)
    {
        if (Inspect().Fresh)
        {
            return false;
        }

        return await RefreshAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Republishes the snapshot from a catalog the running application already resolved.</summary>
    internal async ValueTask<bool> RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_application is not { } application)
        {
            return false;
        }

        try
        {
            var directory = Path.GetDirectoryName(SnapshotPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var catalog = await application.Registry
                .GetCatalogAsync(cancellationToken)
                .ConfigureAwait(false);
            return await CompletionSnapshot.TryWriteCatalogAsync(
                    application, catalog, SnapshotPath, Inputs(), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            // The live answer is already on stdout. A cache that cannot be written stays a miss.
            return false;
        }
    }

    /// <summary>The files, directories and environment variables that can change the command
    /// surface. The revision marker covers catalog mutations that leave no stable file timestamp
    /// (trust mode in product.db, dynamic command sources).</summary>
    internal CompletionSnapshotInputs Inputs()
    {
        var files = new HashSet<string>(StringComparer.Ordinal);
        var directories = new HashSet<string>(StringComparer.Ordinal);

        void AddFile(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                files.Add(Path.GetFullPath(path));
            }
        }

        void AddDirectory(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                directories.Add(Path.GetFullPath(path));
            }
        }

        var catalog = ModuleCatalogStore.ForPaths(_paths);
        if (catalog.TryOpen(out _, out _))
        {
            AddFile(catalog.CurrentPath);
        }
        else
        {
            AddDirectory(_moduleRoot);
            AddDirectory(_bundledModuleRoot);
            AddDirectory(_paths.Config);
            AddDirectory(Path.Combine(_moduleRoot, ".trust"));

            foreach (var root in new[] { _moduleRoot, _bundledModuleRoot })
            {
                if (!Directory.Exists(root))
                {
                    continue;
                }

                foreach (var directory in Directory.EnumerateDirectories(root))
                {
                    AddDirectory(directory);
                }
            }
        }

        AddFile(RevisionPath);

        foreach (var key in _trust.EffectiveKeys())
        {
            AddFile(key.Path);
        }

        foreach (var key in _trust.EffectiveRevocationKeys())
        {
            AddFile(key.Path);
        }

        AddFile(_trust.RevocationPath);
        AddFile(_revocationCache);
        if (_paths.PortableRoot is { } portable)
        {
            AddFile(Path.Combine(portable, ProductPaths.PortableMarker));
        }

        return new CompletionSnapshotInputs
        {
            Files = [.. files],
            Directories = [.. directories.Select(path => new CompletionSnapshotDirectory(path))],
            EnvironmentVariables =
            [
                ProductPaths.PortableRootVariable,
                ProductPaths.ProfileRootVariable,
                CompletionProfilePaths.ExplicitVariable,
                "RL_MODULES",
                "RL_MODULE_TRUST_MODE",
                "RL_MODULE_TRUST_KEY",
                "RL_MODULE_TRUST_KEYS",
                "RL_REVOCATION_TRUST_KEY",
                "RL_REVOCATION_PREVIOUS_TRUST_KEY",
                "RL_MODULE_REVOCATIONS",
                "RL_MODULE_REVOCATIONS_URL",
                "RL_MODULE_REVOCATION_GRACE_DAYS",
                "XDG_DATA_HOME",
                "XDG_CONFIG_HOME",
                "XDG_CACHE_HOME",
                "HOME",
            ],
        };
    }

    private string? ReadRevision()
    {
        try
        {
            return File.Exists(RevisionPath) ? File.ReadAllText(RevisionPath).Trim() : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>What the completion cache looks like right now, without composing the CLI.</summary>
internal sealed record CompletionCacheStatus(
    string SnapshotPath,
    bool Exists,
    long Bytes,
    DateTimeOffset? ModifiedUtc,
    bool Fresh,
    string? Revision,
    bool FrontendOnPath)
{
    internal string State => Fresh ? "fresh" : Exists ? "stale" : "missing";

    internal string ModifiedText => ModifiedUtc?.ToString("u", CultureInfo.InvariantCulture) ?? "never";
}
