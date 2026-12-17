using System.Globalization;
using Re.Modules;
using Re.Platform.Local;
using Respect.CommandLine;

namespace Re.LauncherHost;

/// <summary>Owns the Rook completion read model: where its snapshot lives, what makes it stale, the
/// direct shell-protocol fast path and how a live completion republishes it without composing the
/// catalog twice. Freshness follows the published catalog generation and its mutation revision.</summary>
internal sealed class CompletionReadModel
{
    private const string FrontendName = "rl-complete";
    private const string ApplicationName = "rl";

    private static readonly HashSet<string> NeutralGlobalFlags = new(StringComparer.Ordinal)
    {
        "--json",
        "--no-color",
    };

    private readonly ProductPaths _paths;
    private readonly string _moduleRoot;
    private readonly string _bundledModuleRoot;
    private readonly ModuleTrustPolicy _trust;
    private readonly string _revocationCache;
    private CommandLineApplication? _application;

    internal CompletionReadModel(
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

    /// <summary>Extracts the line from a direct <c>rl completion complete -- &lt;line&gt;</c>
    /// request. Bootstrap options are consumed by the same scanner the launcher uses; shell
    /// scripts, help, version, other commands and malformed forms do not match.</summary>
    internal static bool TryParseQuery(IReadOnlyList<string> args, out string line)
    {
        ArgumentNullException.ThrowIfNull(args);
        line = string.Empty;

        var scan = CliArguments.Scan(args);
        if (scan.HasErrors)
            return false;

        var profile = CliArguments.BootstrapValue(scan, "profile", out var profileError);
        var root = CliArguments.BootstrapValue(scan, "root", out var rootError);
        if (profileError is not null || rootError is not null)
            return false;
        if (profile is not null && root is not null)
            return false;

        var positionals = new List<string>(3);
        var terminated = false;
        foreach (var token in scan.Remaining)
        {
            var text = token.Text;
            if (!terminated && string.Equals(text, "--", StringComparison.Ordinal))
            {
                terminated = true;
                continue;
            }
            if (!terminated)
            {
                if (NeutralGlobalFlags.Contains(text))
                    continue;
                if (text.Length > 0 && text[0] == '-')
                    return false;
            }
            positionals.Add(text);
            if (positionals.Count > 3)
                return false;
        }

        if (positionals.Count != 3
            || !string.Equals(positionals[0], "completion", StringComparison.Ordinal)
            || !string.Equals(positionals[1], "complete", StringComparison.Ordinal))
        {
            return false;
        }

        line = positionals[2];
        return true;
    }

    /// <summary>Reads the snapshot for this profile and answers the query. A missing, corrupt,
    /// stale or unreadable snapshot is a miss so the caller can run the active path.</summary>
    internal static bool TryCompleteQuery(
        IReadOnlyList<string> args,
        ProductPaths paths,
        out string response)
    {
        ArgumentNullException.ThrowIfNull(paths);
        response = string.Empty;
        if (!TryParseQuery(args, out var line))
            return false;

        string snapshotPath;
        try
        {
            snapshotPath = CompletionProfilePaths.ForProductPaths(paths);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return false;
        }

        if (!File.Exists(snapshotPath))
            return false;

        string? completed;
        try
        {
            if (!CompletionSnapshot.TryComplete(
                    snapshotPath, ApplicationName, line, out completed))
            {
                return false;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return false;
        }

        if (string.IsNullOrEmpty(completed))
            return false;

        response = completed;
        return true;
    }

    /// <summary>Writes the exact protocol response on a snapshot hit and reports whether the
    /// query was answered. A false return leaves the writer untouched for the active path.</summary>
    internal static bool TryWriteQuery(
        IReadOnlyList<string> args,
        ProductPaths paths,
        TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!TryCompleteQuery(args, paths, out var response))
            return false;
        output.Write(response);
        return true;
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
