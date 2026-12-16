using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

[assembly: InternalsVisibleTo("Re.Module.Library")]

namespace Re.Product;

/// <summary>The validation context recorded beside one library read-model observation: which
/// launcher build, module contract and catalog generation produced the rows.</summary>
internal sealed record LibraryReadModelValidationContext(
    string ProductVersion,
    string ModuleContractVersion,
    string? CatalogGeneration = null,
    string? TrustMode = null);

/// <summary>One platform target in a stored library row. It keeps the same field names as the
/// live library projection so passive JSON remains compatible without referencing module code.</summary>
internal sealed record LibraryReadModelTargetView(
    string Id,
    string Name,
    string Kind,
    string Isolation,
    string? Version,
    int ContentCount,
    bool Active,
    bool Installed,
    string? Detail,
    IReadOnlyList<string> Capabilities,
    IReadOnlyDictionary<string, string> Facts)
{
    /// <summary>The projected live play state for this target, when one was observed.</summary>
    public LauncherInstanceActivity? Activity { get; init; }
}

/// <summary>One readiness step in a stored library row.</summary>
internal sealed record LibraryReadModelStepView(string Label, bool Done, string? Command);

/// <summary>A host-owned row in a library read-model snapshot. The fields mirror
/// <c>LibraryEntryView</c> so a passive read serializes the same camelCase payload shape; the
/// store never references module code and the row is never launch/apply authority.</summary>
internal sealed record LibraryReadModelEntryView(
    string Id,
    string GameId,
    string Name,
    string? SortName,
    int? Year,
    string? Developer,
    string? Platform,
    IReadOnlyList<string> Genres,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> Tags,
    string Runner,
    string RunnerKind,
    int ProfileCount,
    int LaunchCount,
    bool Favorite,
    bool Hidden,
    bool Ready,
    string Summary,
    DateTimeOffset? LastLaunchedAt,
    long PlaytimeSeconds,
    string? ArtworkPath,
    string Source,
    string Kind,
    string InstallState,
    string? InstallDetail,
    IReadOnlyList<LibraryReadModelTargetView> Targets,
    string? SelectedTargetId,
    IReadOnlyList<LibraryReadModelStepView> Steps,
    string? Next,
    IReadOnlyList<LauncherInstanceView> Instances,
    string? SelectedInstanceId,
    IReadOnlyList<string> Capabilities,
    IReadOnlyDictionary<string, string> Facts,
    DateTimeOffset? AddedAt = null,
    string? Notes = null,
    bool Stale = false)
{
    /// <summary>The external store that currently owns the install, when one does.</summary>
    public string? OwningStore { get; init; }

    /// <summary>The external-store identity shared with another card for the same install.</summary>
    public GameExternalIdentity? ExternalIdentity { get; init; }
}

/// <summary>One stored observation of the active library projection. It carries origin, scope,
/// generation, observation/expiry times, validation context and bounded rows and is never
/// authority for launch, apply or any other effect.</summary>
internal sealed record LibraryReadModelSnapshot(
    int SchemaVersion,
    string Origin,
    string Scope,
    string Generation,
    DateTimeOffset ObservedAt,
    DateTimeOffset ExpiresAt,
    LibraryReadModelValidationContext ValidationContext,
    IReadOnlyList<LibraryReadModelEntryView> Entries,
    IReadOnlyDictionary<string, string>? Aliases = null);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(LibraryReadModelSnapshot))]
internal sealed partial class LibraryReadModelJsonContext : JsonSerializerContext;

/// <summary>The bounded, atomically written host store for the passive library read model. It
/// lives under the profile's catalog store beside the module catalog, outside product.db and the
/// legacy module/install roots, so a passive library query reads one file and nothing else.</summary>
internal sealed class LibraryReadModelStore
{
    internal const int CurrentSchemaVersion = 1;
    internal const string SnapshotFileName = "library.json";
    internal const int MaximumSnapshotBytes = 8 * 1024 * 1024;
    internal const int MaximumEntries = 4096;
    internal const int MaximumAliases = 4096;
    internal const int MaximumTargetsPerEntry = 256;
    internal const int MaximumStepsPerEntry = 256;
    internal const int MaximumInstancesPerEntry = 1024;
    internal const int MaximumListValues = 512;
    internal const int MaximumFactsPerEntry = 512;
    private const int MaximumCatalogPointerBytes = 16 * 1024;

    private readonly string _root;
    private readonly string? _catalogPointerPath;

    internal LibraryReadModelStore(string root)
        : this(root, catalogPointerPath: null)
    {
    }

    private LibraryReadModelStore(string root, string? catalogPointerPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        _catalogPointerPath = catalogPointerPath;
    }

    internal static LibraryReadModelStore ForDataRoot(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        var fullData = Path.GetFullPath(dataRoot);
        return new LibraryReadModelStore(
            Path.Combine(fullData, "catalog", "v1", "read-models"),
            Path.Combine(fullData, "catalog", "v1", "current.json"));
    }

    /// <summary>The same scope convention as the status read model: a developer profile, a
    /// portable root, or the per-user profile.</summary>
    internal static string ScopeFor(string? profileRoot, string? portableRoot)
    {
        if (!string.IsNullOrWhiteSpace(profileRoot))
            return "profile:" + Path.GetFullPath(profileRoot);
        if (!string.IsNullOrWhiteSpace(portableRoot))
            return "portable:" + Path.GetFullPath(portableRoot);
        return "user";
    }

    internal string Root => _root;
    internal string SnapshotPath => Path.Combine(_root, SnapshotFileName);

    /// <summary>Reads the catalog publication generation at the pointer beside this store, when
    /// one is readable. A missing or malformed pointer yields null without creating anything.</summary>
    internal bool TryReadCatalogGeneration(out string? generation)
    {
        generation = null;
        if (_catalogPointerPath is null || !File.Exists(_catalogPointerPath))
            return false;
        try
        {
            var bytes = ReadBoundedBytes(_catalogPointerPath, MaximumCatalogPointerBytes);
            using var document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("generation", out var value)
                || value.ValueKind != JsonValueKind.String)
            {
                return false;
            }
            var text = value.GetString();
            if (string.IsNullOrWhiteSpace(text))
                return false;
            generation = text;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Reads the current snapshot when it exists, is within the byte bound and validates.
    /// A missing, corrupt or incompatible document is an explicit miss; nothing is created or
    /// modified on this path.</summary>
    internal bool TryRead(out LibraryReadModelSnapshot? snapshot, out string? error)
    {
        snapshot = null;
        error = null;
        if (!File.Exists(SnapshotPath))
        {
            error = "No library snapshot has been published.";
            return false;
        }

        try
        {
            var bytes = ReadBoundedBytes(SnapshotPath, MaximumSnapshotBytes);
            LibraryReadModelSnapshot? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize(
                    bytes, LibraryReadModelJsonContext.Default.LibraryReadModelSnapshot);
            }
            catch (JsonException exception)
            {
                error = $"Library snapshot is corrupt: {exception.Message}";
                return false;
            }
            catch (NotSupportedException exception)
            {
                error = $"Library snapshot is not supported: {exception.Message}";
                return false;
            }

            if (parsed is null)
            {
                error = "Library snapshot is empty.";
                return false;
            }
            if (!Validate(parsed, out var validationError))
            {
                error = validationError;
                return false;
            }
            snapshot = parsed;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or NotSupportedException)
        {
            error = $"Library snapshot could not be read: {exception.Message}";
            return false;
        }
    }

    /// <summary>Atomically replaces the snapshot. The envelope is bounded and validated before
    /// touching the destination; a sibling temporary file is flushed and renamed over it in one
    /// step so a reader never observes a partial document.</summary>
    internal void Write(LibraryReadModelSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!Validate(snapshot, out var validationError))
            throw new ArgumentException(validationError, nameof(snapshot));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            snapshot, LibraryReadModelJsonContext.Default.LibraryReadModelSnapshot);
        if (bytes.Length > MaximumSnapshotBytes)
        {
            throw new InvalidOperationException(
                $"Library snapshot is {bytes.Length} bytes, above the {MaximumSnapshotBytes}-byte limit.");
        }
        var directory = Path.GetDirectoryName(SnapshotPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var temporary = Path.Combine(
            directory ?? Environment.CurrentDirectory,
            "." + SnapshotFileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 64 * 1024, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, SnapshotPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
            }
            throw;
        }
    }

    internal static bool Validate(LibraryReadModelSnapshot snapshot, out string error)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.SchemaVersion != CurrentSchemaVersion)
        {
            error = $"Library snapshot schema {snapshot.SchemaVersion} is unsupported.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(snapshot.Origin))
        {
            error = "Library snapshot has no origin.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(snapshot.Scope))
        {
            error = "Library snapshot has no scope.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(snapshot.Generation))
        {
            error = "Library snapshot has no generation.";
            return false;
        }
        if (snapshot.ObservedAt == default || snapshot.ExpiresAt == default)
        {
            error = "Library snapshot has no observation or expiry time.";
            return false;
        }
        if (snapshot.ExpiresAt <= snapshot.ObservedAt)
        {
            error = "Library snapshot expiry must be after its observation time.";
            return false;
        }
        if (snapshot.ValidationContext is null
            || string.IsNullOrWhiteSpace(snapshot.ValidationContext.ProductVersion)
            || string.IsNullOrWhiteSpace(snapshot.ValidationContext.ModuleContractVersion))
        {
            error = "Library snapshot has no validation context.";
            return false;
        }
        if (snapshot.Entries is null || snapshot.Entries.Count > MaximumEntries)
        {
            error = "Library snapshot entry list is missing or too large.";
            return false;
        }

        var gameIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in snapshot.Entries)
        {
            if (!ValidateEntry(entry, out error))
                return false;
            gameIds.Add(entry.GameId);
        }

        if (snapshot.Aliases is not null)
        {
            if (snapshot.Aliases.Count > MaximumAliases)
            {
                error = "Library snapshot alias map is too large.";
                return false;
            }
            foreach (var pair in snapshot.Aliases)
            {
                if (string.IsNullOrWhiteSpace(pair.Key)
                    || string.IsNullOrWhiteSpace(pair.Value)
                    || !gameIds.Contains(pair.Value))
                {
                    error = "Library snapshot contains an invalid alias.";
                    return false;
                }
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool ValidateEntry(LibraryReadModelEntryView? entry, out string error)
    {
        if (entry is null)
        {
            error = "Library snapshot contains a null entry.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(entry.Id)
            || string.IsNullOrWhiteSpace(entry.GameId)
            || string.IsNullOrWhiteSpace(entry.Name))
        {
            error = "Library snapshot entry has no id, game id or name.";
            return false;
        }
        if (entry.Runner is null
            || entry.RunnerKind is null
            || entry.Summary is null
            || entry.Source is null
            || entry.Kind is null
            || entry.InstallState is null)
        {
            error = $"Library snapshot entry '{entry.Id}' is missing required fields.";
            return false;
        }
        if (!ValidateList(entry.Genres)
            || !ValidateList(entry.Categories)
            || !ValidateList(entry.Tags)
            || !ValidateList(entry.Capabilities)
            || !ValidateFacts(entry.Facts))
        {
            error = $"Library snapshot entry '{entry.Id}' has malformed list or facts.";
            return false;
        }
        if (entry.Targets is null || entry.Targets.Count > MaximumTargetsPerEntry)
        {
            error = $"Library snapshot entry '{entry.Id}' target list is missing or too large.";
            return false;
        }
        foreach (var target in entry.Targets)
        {
            if (target is null
                || string.IsNullOrWhiteSpace(target.Id)
                || string.IsNullOrWhiteSpace(target.Name)
                || string.IsNullOrWhiteSpace(target.Kind)
                || string.IsNullOrWhiteSpace(target.Isolation)
                || !ValidateList(target.Capabilities)
                || !ValidateFacts(target.Facts))
            {
                error = $"Library snapshot entry '{entry.Id}' has an invalid target.";
                return false;
            }
        }
        if (entry.Steps is null || entry.Steps.Count > MaximumStepsPerEntry)
        {
            error = $"Library snapshot entry '{entry.Id}' step list is missing or too large.";
            return false;
        }
        foreach (var step in entry.Steps)
        {
            if (step is null || string.IsNullOrWhiteSpace(step.Label))
            {
                error = $"Library snapshot entry '{entry.Id}' has an invalid step.";
                return false;
            }
        }
        if (entry.Instances is null || entry.Instances.Count > MaximumInstancesPerEntry)
        {
            error = $"Library snapshot entry '{entry.Id}' instance list is missing or too large.";
            return false;
        }
        foreach (var instance in entry.Instances)
        {
            if (instance is null
                || string.IsNullOrWhiteSpace(instance.Id)
                || string.IsNullOrWhiteSpace(instance.Name)
                || string.IsNullOrWhiteSpace(instance.GameId)
                || instance.Facts is null)
            {
                error = $"Library snapshot entry '{entry.Id}' has an invalid instance.";
                return false;
            }
        }
        error = string.Empty;
        return true;
    }

    private static bool ValidateList(IReadOnlyList<string>? values) =>
        values is not null
        && values.Count <= MaximumListValues
        && values.All(value => value is not null);

    private static bool ValidateFacts(IReadOnlyDictionary<string, string>? facts)
    {
        if (facts is null || facts.Count > MaximumFactsPerEntry)
            return false;
        foreach (var pair in facts)
        {
            if (pair.Key is null || pair.Value is null)
                return false;
        }
        return true;
    }

    /// <summary>The age of an observation at a reference time, never negative for clock skew.</summary>
    internal static TimeSpan Age(LibraryReadModelSnapshot snapshot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var age = now.ToUniversalTime() - snapshot.ObservedAt.ToUniversalTime();
        return age < TimeSpan.Zero ? TimeSpan.Zero : age;
    }

    /// <summary>True when a snapshot is at or past its expiry.</summary>
    internal static bool IsStale(LibraryReadModelSnapshot snapshot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return now.ToUniversalTime() >= snapshot.ExpiresAt.ToUniversalTime();
    }

    /// <summary>A compact human age for stale and unknown output.</summary>
    internal static string FormatAge(TimeSpan age)
    {
        if (age < TimeSpan.Zero)
            age = TimeSpan.Zero;
        if (age < TimeSpan.FromSeconds(1))
            return "just now";
        if (age < TimeSpan.FromMinutes(1))
            return $"{(int)age.TotalSeconds}s ago";
        if (age < TimeSpan.FromHours(1))
            return $"{(int)age.TotalMinutes}m ago";
        if (age < TimeSpan.FromDays(1))
        {
            var hours = (int)age.TotalHours;
            var minutes = age.Minutes;
            return minutes == 0 ? $"{hours}h ago" : $"{hours}h {minutes}m ago";
        }
        var days = (int)age.TotalDays;
        var remainingHours = age.Hours;
        return remainingHours == 0
            ? $"{days}d ago"
            : $"{days}d {remainingHours}h ago";
    }

    private static byte[] ReadBoundedBytes(string path, int limit)
    {
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 64 * 1024, FileOptions.SequentialScan);
        if (stream.Length > limit)
        {
            throw new IOException(
                $"'{path}' exceeds the {limit}-byte limit.");
        }
        if (stream.Length > int.MaxValue)
            throw new IOException($"'{path}' is too large to read into one array.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }
}

/// <summary>Publishes host-owned library observations through the bounded atomic store. A write
/// failure is an optimization miss, never a command failure; the snapshot is never authority for
/// launch or apply.</summary>
internal sealed class LibraryReadModelPublisher
{
    internal const string ActiveLibraryOrigin = "active-library";
    internal static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(15);

    private readonly LibraryReadModelStore _store;
    private readonly string _origin;
    private readonly string _scope;
    private readonly LibraryReadModelValidationContext _validationContext;
    private readonly TimeSpan _ttl;
    private readonly Func<DateTimeOffset> _clock;

    internal LibraryReadModelPublisher(
        LibraryReadModelStore store,
        string origin,
        string scope,
        LibraryReadModelValidationContext validationContext,
        TimeSpan? ttl = null,
        Func<DateTimeOffset>? clock = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        ArgumentException.ThrowIfNullOrWhiteSpace(origin);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        _origin = origin;
        _scope = scope;
        _validationContext = validationContext
            ?? throw new ArgumentNullException(nameof(validationContext));
        _ttl = ttl ?? DefaultTtl;
        if (_ttl <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(ttl), "A library snapshot TTL must be positive.");
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    internal LibraryReadModelStore Store => _store;

    /// <summary>The launcher product version from the entry assembly, matching the status
    /// read-model validation context.</summary>
    internal static string ProductVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(LibraryReadModelPublisher).Assembly;
        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        if (string.IsNullOrWhiteSpace(informational))
            return assembly.GetName().Version?.ToString(3) ?? "unknown";
        var plus = informational.IndexOf('+');
        return plus < 0 ? informational : informational[..plus];
    }

    /// <summary>Records one completed live library projection. Returns false when the snapshot
    /// could not be validated, bounded or written; the caller keeps rendering its live answer.</summary>
    internal bool Publish(
        IReadOnlyList<LibraryReadModelEntryView> entries,
        IReadOnlyDictionary<string, string>? aliases = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        try
        {
            var observedAt = _clock().ToUniversalTime();
            var context = _validationContext;
            if (string.IsNullOrWhiteSpace(context.CatalogGeneration)
                && _store.TryReadCatalogGeneration(out var catalogGeneration)
                && catalogGeneration is not null)
            {
                context = context with { CatalogGeneration = catalogGeneration };
            }
            var generation = "library-"
                + observedAt.UtcDateTime.Ticks.ToString(CultureInfo.InvariantCulture);
            var snapshot = new LibraryReadModelSnapshot(
                LibraryReadModelStore.CurrentSchemaVersion,
                _origin,
                _scope,
                generation,
                observedAt,
                observedAt.Add(_ttl),
                context,
                entries.ToArray(),
                aliases is null
                    ? null
                    : new Dictionary<string, string>(aliases, StringComparer.Ordinal));
            _store.Write(snapshot);
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException
            and not OperationCanceledException)
        {
            return false;
        }
    }
}
