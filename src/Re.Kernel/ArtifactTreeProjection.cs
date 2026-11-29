using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>Versioned neutral recipe protocol for materializing complete immutable trees.</summary>
internal static class ArtifactTreeProjectionProtocol
{
    public const string SchemaId = "re.artifact-tree/project@1";
    public const string PromisePrefix = "artifact-tree-projection-v1:";
    public const string MismatchToken = PromisePrefix + "mismatch";
    private const int MaxRecipeBytes = 1 << 20;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() },
    };

    public static bool Recognizes(Fingerprint? promise) =>
        promise is { } value && value.Value.StartsWith(PromisePrefix, StringComparison.Ordinal);

    public static string Encode(ArtifactTreeProjectionRecipe recipe)
    {
        Validate(recipe, ArtifactTreeProjectionLimits.Default);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(recipe, Json);
        return PromisePrefix + Base64Url(bytes);
    }

    public static ArtifactTreeProjectionRecipe Decode(Fingerprint promise) =>
        Decode(promise, ArtifactTreeProjectionLimits.Default);

    internal static ArtifactTreeProjectionRecipe Decode(
        Fingerprint promise, ArtifactTreeProjectionLimits limits)
    {
        if (!promise.Value.StartsWith(PromisePrefix, StringComparison.Ordinal)
            || promise.Value == MismatchToken)
            throw Refused("artifact-tree.invalid-promise", "the tree promise has an invalid prefix");

        var encoded = promise.Value[PromisePrefix.Length..];
        if (encoded.Length == 0 || encoded.Length > ((MaxRecipeBytes + 2) / 3 * 4))
            throw Refused("artifact-tree.invalid-promise", "the tree recipe exceeds its size limit");

        byte[] bytes;
        try
        {
            bytes = FromBase64Url(encoded);
        }
        catch (FormatException)
        {
            throw Refused("artifact-tree.invalid-promise", "the tree recipe is not canonical base64url");
        }

        if (bytes.Length > MaxRecipeBytes || Base64Url(bytes) != encoded)
            throw Refused("artifact-tree.invalid-promise", "the tree recipe encoding is not canonical");

        ArtifactTreeProjectionRecipe? recipe;
        try
        {
            recipe = JsonSerializer.Deserialize<ArtifactTreeProjectionRecipe>(bytes, Json);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw Refused("artifact-tree.invalid-promise", "the tree recipe is not valid JSON");
        }

        if (recipe is null)
            throw Refused("artifact-tree.invalid-promise", "the tree recipe is empty");
        Validate(recipe, limits);
        if (!bytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(recipe, Json)))
            throw Refused("artifact-tree.invalid-promise", "the tree recipe JSON is not canonical");
        return recipe;
    }

    internal static void Validate(
        ArtifactTreeProjectionRecipe recipe, ArtifactTreeProjectionLimits limits)
    {
        if (!Enum.IsDefined(recipe.Kind))
            throw Refused("artifact-tree.invalid-promise", "the tree recipe kind is unknown");
        if (recipe.Sources is null || recipe.Sources.Count is 0
            || recipe.Sources.Count > limits.MaxSources)
            throw Refused("artifact-tree.invalid-promise", "the tree recipe has an invalid source count");
        if (recipe.StripLeadingComponents < 0 || recipe.StripLeadingComponents > 256)
            throw Refused("artifact-tree.invalid-promise", "the strip count is outside its bounds");
        // A tree may declare no required executable at all: not every immutable tree is a runtime.
        // A mods directory, for one, is a set of plain jars with nothing to mark executable. Only a
        // tree that names one validates and applies that mode.
        if (recipe.RequiredExecutablePath is { } requiredExecutable)
        {
            ArtifactTreePath.ValidateFile(requiredExecutable);
            if (requiredExecutable != requiredExecutable.Normalize(NormalizationForm.FormC))
                throw Refused("artifact-tree.invalid-promise", "the executable path must use canonical NFC");
            ValidateMode(recipe.ExecutableUnixMode, "executable mode");
        }

        long sourceBytes = 0;
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in recipe.Sources)
        {
            if (source is null || string.IsNullOrWhiteSpace(source.Target)
                || !targets.Add(source.Target) || string.IsNullOrEmpty(source.Promise)
                || !BlobId.TryParse(source.Promise, out _)
                || source.ExactBytes < 0 || source.ExactBytes > limits.MaxSourceBytes
                || sourceBytes > limits.MaxSourceBytes - source.ExactBytes)
                throw Refused("artifact-tree.invalid-promise", "a tree source is invalid or unbounded");
            sourceBytes += source.ExactBytes;
            if (recipe.Kind == ArtifactTreeProjectionKind.Files)
            {
                if (source.OutputPath is null || source.UnixMode is null)
                    throw Refused("artifact-tree.invalid-promise", "file sources need output paths and modes");
                ArtifactTreePath.ValidateFile(source.OutputPath);
                ValidateMode(source.UnixMode.Value, "source mode");
            }
            else if (source.OutputPath is not null || source.UnixMode is not null)
            {
                throw Refused("artifact-tree.invalid-promise", "archive sources cannot declare output paths or modes");
            }
        }
    }

    private static void ValidateMode(int mode, string name)
    {
        if (mode is < 0 or > 0x1FF)
            throw Refused("artifact-tree.invalid-promise", $"the {name} must contain only low 0777 bits");
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes)
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string value)
    {
        if (value.Contains('=') || value.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
            throw new FormatException();
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded += (padded.Length % 4) switch { 2 => "==", 3 => "=", _ => string.Empty };
        return Convert.FromBase64String(padded);
    }

    internal static CapabilityRefusedException Refused(string code, string message) =>
        new(new Diagnostic(code, null, null, message));
}

internal enum ArtifactTreeProjectionKind
{
    Files,
    Zip,
    TarGzip,
}

internal sealed record ArtifactTreeProjectionRecipe(
    ArtifactTreeProjectionKind Kind,
    IReadOnlyList<ArtifactTreeProjectionSource> Sources,
    int StripLeadingComponents,
    string? RequiredExecutablePath,
    int ExecutableUnixMode);

internal sealed record ArtifactTreeProjectionSource(
    string Target,
    string Promise,
    long ExactBytes,
    string? OutputPath = null,
    int? UnixMode = null);

internal readonly record struct ArtifactTreeProjectionLimits(
    int MaxSources,
    long MaxSourceBytes,
    int MaxEntries,
    long MaxFileBytes,
    long MaxTotalBytes)
{
    public static ArtifactTreeProjectionLimits Default =>
        new(256, 2L << 30, 65_536, 1L << 30, 2L << 30);

    public void Validate()
    {
        if (MaxSources <= 0 || MaxSourceBytes < 0 || MaxEntries <= 0
            || MaxFileBytes < 0 || MaxTotalBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(ArtifactTreeProjectionLimits));
    }
}

/// <summary>Dispatches neutral full-tree projection recipes before an ordinary executor.</summary>
public sealed class ArtifactTreeProjectionExecutor : IStepExecutor
{
    private readonly IStepExecutor _fallback;
    private readonly ArtifactTreeProjectionLimits _limits;
    private readonly Func<string?, LocalRealm> _realms;

    /// <summary>Creates the standalone decorator with production extraction bounds.</summary>
    public ArtifactTreeProjectionExecutor(LocalRealm realm, IStepExecutor fallback)
        : this(realm, fallback, ArtifactTreeProjectionLimits.Default)
    {
    }

    /// <summary>Creates a decorator that routes a projection step to the realm its
    /// <see cref="StepEnvelope.Root"/> names, falling back to <paramref name="realm"/> when no
    /// resolver is supplied or the step names nothing.</summary>
    public ArtifactTreeProjectionExecutor(
        LocalRealm realm, IStepExecutor fallback, Func<string?, LocalRealm>? realms)
        : this(realm, fallback, ArtifactTreeProjectionLimits.Default, realms)
    {
    }

    internal ArtifactTreeProjectionExecutor(
        LocalRealm realm, IStepExecutor fallback, ArtifactTreeProjectionLimits limits)
        : this(realm, fallback, limits, realms: null)
    {
    }

    internal ArtifactTreeProjectionExecutor(
        LocalRealm realm, IStepExecutor fallback, ArtifactTreeProjectionLimits limits,
        Func<string?, LocalRealm>? realms)
    {
        limits.Validate();
        _fallback = fallback;
        _limits = limits;
        _realms = realms ?? (_ => realm);
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(
        StepEnvelope step,
        ICapability capability,
        IReadOnlyDictionary<string, string> expected,
        CancellationToken ct)
    {
        if (!string.Equals(step.Body.SchemaId, ArtifactTreeProjectionProtocol.SchemaId,
                StringComparison.Ordinal))
        {
            await _fallback.ExecuteAsync(step, capability, expected, ct);
            return;
        }

        var targetRealm = _realms(step.Root);
        var shape = Shape(step, expected, _limits);
        var targetEffect = step.Effects.Single(effect => effect.Write);
        CapabilityGuard.DemandExact(capability, targetEffect);
        targetRealm.Locate(capability, shape.Target, write: true);
        foreach (var source in shape.Recipe.Sources)
        {
            var effect = step.Effects.Single(effect => !effect.Write && effect.Target == source.Target);
            CapabilityGuard.DemandExact(capability, effect);
            targetRealm.Locate(capability, source.Target, write: false);
        }

        await using var workspace = await ProjectionWorkspace.CreateAsync(
            targetRealm, shape.Recipe, _limits, ct);
        var expectedRoot = await ArtifactTreeMaterializer.BuildAsync(
            workspace.Root, shape.Recipe, workspace.Sources, _limits, ct);
        workspace.Own(expectedRoot);

        var targetPath = targetRealm.InspectWithoutFinalLink(shape.Target);
        var existing = await ArtifactTreeProjectionVerifier.CompareTreeAsync(
            targetPath, expectedRoot, _limits, ct);
        if (existing == ArtifactTreeProjectionState.Match)
            return;
        if (existing == ArtifactTreeProjectionState.Mismatch)
            throw ArtifactTreeProjectionProtocol.Refused(
                "artifact-tree.target-exists",
                $"tree target '{shape.Target}' exists but does not match its recipe");

        var stage = targetRealm.PrepareTreeStage(step.Id);
        await ArtifactTreeProjectionVerifier.CopyTreeAsync(expectedRoot, stage, _limits, ct);
        try
        {
            targetRealm.CommitTree(step.Id, shape.Target);
        }
        catch (IOException) when (ArtifactTreeProjectionVerifier.PathExists(targetPath))
        {
            throw ArtifactTreeProjectionProtocol.Refused(
                "artifact-tree.target-exists",
                $"tree target '{shape.Target}' was created before the immutable commit");
        }

        // Record the committed tree's canonical digest so the next satisfaction check is a digest
        // comparison rather than a re-expansion of every source archive. Best-effort: a tree that
        // cannot be re-hashed here simply verifies in full next time.
        var promise = new Fingerprint(expected[shape.Target]);
        var committed = await ArtifactTreeProjectionVerifier.NestedTreeDigestAsync(
            targetPath, _limits, ct);
        if (committed is not null)
            await targetRealm.RecordProjectionAsync(shape.Target, promise, committed, ct);
    }

    internal static void ValidateObservation(
        StepEnvelope step, IReadOnlyDictionary<string, string> expected) =>
        _ = Shape(step, expected, ArtifactTreeProjectionLimits.Default);

    private static ProjectionShape Shape(
        StepEnvelope step,
        IReadOnlyDictionary<string, string> expected,
        ArtifactTreeProjectionLimits limits)
    {
        if (!step.Body.Bytes.IsEmpty)
            throw ArtifactTreeProjectionProtocol.Refused(
                "artifact-tree.shape", "a tree projection payload must be empty");
        if (step.Effects.Count(effect => effect.Kind == "fs" && effect.Write) != 1
            || step.Effects.Any(effect => effect.Kind != "fs")
            || step.Effects.Count(effect => effect.Write) != 1)
            throw ArtifactTreeProjectionProtocol.Refused(
                "artifact-tree.shape", "a tree projection needs one fs write and only fs reads");

        var target = step.Effects.Single(effect => effect.Write).Target;
        if (expected.Count != 1 || !expected.TryGetValue(target, out var token))
            throw ArtifactTreeProjectionProtocol.Refused(
                "artifact-tree.shape", "a tree projection needs exactly one target promise");
        var recipe = ArtifactTreeProjectionProtocol.Decode(new Fingerprint(token), limits);
        var reads = step.Effects.Where(effect => !effect.Write).ToList();
        if (reads.Count != recipe.Sources.Count)
            throw ArtifactTreeProjectionProtocol.Refused(
                "artifact-tree.shape", "the recipe sources differ from the declared fs reads");
        foreach (var source in recipe.Sources)
        {
            var matches = reads.Count(effect => effect.Target == source.Target
                                                  && effect.ExactBytes == source.ExactBytes);
            if (matches != 1)
                throw ArtifactTreeProjectionProtocol.Refused(
                    "artifact-tree.shape", "each source needs one exact bounded fs read");
        }
        return new ProjectionShape(target, recipe);
    }

    private sealed record ProjectionShape(string Target, ArtifactTreeProjectionRecipe Recipe);
}

/// <summary>Observes full-tree projection promises and delegates all other fingerprints.</summary>
public sealed class ArtifactTreeProjectionObserver : IWorldObserver
{
    private readonly IWorldObserver _fallback;
    private readonly Func<string?, LocalRealm> _realms;

    /// <summary>Creates an observer over one realm.</summary>
    public ArtifactTreeProjectionObserver(LocalRealm realm, IWorldObserver fallback)
        : this(realm, fallback, realms: null)
    {
    }

    /// <summary>Creates an observer that verifies a projection in the realm its step names.</summary>
    public ArtifactTreeProjectionObserver(
        LocalRealm realm, IWorldObserver fallback, Func<string?, LocalRealm>? realms)
    {
        _fallback = fallback;
        _realms = realms ?? (_ => realm);
    }

    /// <inheritdoc />
    public Task<Fingerprint?> ObserveAsync(
        Effect effect, Fingerprint? promised, CancellationToken ct) =>
        ObserveAsync(null, effect, promised, ct);

    /// <inheritdoc />
    public async Task<Fingerprint?> ObserveAsync(
        string? root, Effect effect, Fingerprint? promised, CancellationToken ct)
    {
        if (!ArtifactTreeProjectionProtocol.Recognizes(promised))
            return await _fallback.ObserveAsync(root, effect, promised, ct);
        return await ArtifactTreeProjectionVerifier.VerifyAsync(
            _realms(root), effect.Target, promised!.Value, ct) switch
        {
            ArtifactTreeProjectionState.Missing => null,
            ArtifactTreeProjectionState.Match => promised,
            _ => new Fingerprint(ArtifactTreeProjectionProtocol.MismatchToken),
        };
    }

    /// <inheritdoc />
    public Task<bool> ExistsAsync(string? root, Effect effect, CancellationToken ct) =>
        _fallback.ExistsAsync(root, effect, ct);

    /// <inheritdoc />
    public Task<bool> HasStagedAsync(StepId step, CancellationToken ct) =>
        _fallback.HasStagedAsync(step, ct);

    /// <inheritdoc />
    public Task DiscardStagedAsync(StepId step, CancellationToken ct) =>
        _fallback.DiscardStagedAsync(step, ct);
}

internal sealed class ProjectionWorkspace : IAsyncDisposable
{
    private readonly List<string> _owned = [];

    private ProjectionWorkspace(IReadOnlyDictionary<string, string> sources)
    {
        Sources = sources;
    }

    public IReadOnlyDictionary<string, string> Sources { get; }

    public string Root => _owned[0];

    public static async Task<ProjectionWorkspace> CreateAsync(
        LocalRealm realm,
        ArtifactTreeProjectionRecipe recipe,
        ArtifactTreeProjectionLimits limits,
        CancellationToken ct)
    {
        var root = realm.CreatePrivateProjectionWorkspace("sources");
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        var workspace = new ProjectionWorkspace(paths);
        workspace.Own(root);
        try
        {
            for (var index = 0; index < recipe.Sources.Count; index++)
            {
                var source = recipe.Sources[index];
                var snapshot = Path.Combine(root, index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture));
                FileStream input;
                try
                {
                    input = realm.OpenRegularRead(source.Target);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                               or PlatformNotSupportedException)
                {
                    throw ArtifactTreeProjectionProtocol.Refused(
                        "artifact-tree.source-changed",
                        $"source '{source.Target}' is not a stable regular file: {ex.Message}");
                }
                await SnapshotAsync(input, snapshot, source, limits, ct);
                paths[source.Target] = snapshot;
            }
            return workspace;
        }
        catch
        {
            await workspace.DisposeAsync();
            throw;
        }
    }

    public void Own(string path) => _owned.Add(path);

    public ValueTask DisposeAsync()
    {
        foreach (var path in _owned.OrderByDescending(path => path.Length))
            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, recursive: true);
                else
                    File.Delete(path);
            }
            catch (IOException)
            {
                // Temporary snapshots are best-effort cleanup after the verification result exists.
            }
        return ValueTask.CompletedTask;
    }

    private static async Task SnapshotAsync(
        FileStream input,
        string snapshot,
        ArtifactTreeProjectionSource source,
        ArtifactTreeProjectionLimits limits,
        CancellationToken ct)
    {
        if (source.ExactBytes > limits.MaxSourceBytes)
            throw ArtifactTreeProjectionProtocol.Refused(
                "artifact-tree.limit", "a source exceeds the source byte limit");
        await using (input)
        try
        {
            await using var output = new FileStream(
                snapshot, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var hash = IncrementalHash.CreateHash(BlobId.Name(BlobId.Parse(source.Promise).Algorithm));
            var buffer = new byte[1 << 16];
            long written = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, ct)) != 0)
            {
                if (written > source.ExactBytes - read)
                    throw new IOException("source exceeded its declared byte count");
                written += read;
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
            }
            await output.FlushAsync(ct);
            output.Flush(flushToDisk: true);
            var actual = new BlobId(
                BlobId.Parse(source.Promise).Algorithm,
                Convert.ToHexStringLower(hash.GetHashAndReset()));
            if (written != source.ExactBytes || actual.ToString() != source.Promise)
                throw new IOException($"source is {actual} with {written} bytes");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or PlatformNotSupportedException)
        {
            throw ArtifactTreeProjectionProtocol.Refused(
                "artifact-tree.source-changed",
                $"source '{source.Target}' does not match its digest and exact size: {ex.Message}");
        }
    }
}

internal static class ArtifactTreeMaterializer
{
    public static async Task<string> BuildAsync(
        string workspaceRoot,
        ArtifactTreeProjectionRecipe recipe,
        IReadOnlyDictionary<string, string> sources,
        ArtifactTreeProjectionLimits limits,
        CancellationToken ct)
    {
        var root = Path.Combine(workspaceRoot, "expected");
        Directory.CreateDirectory(root);
        SetMode(root, 0x1ED);
        var builder = new TreeBuilder(root, recipe, limits);
        try
        {
            await WalkAsync(builder, recipe,
                source => OpenSnapshot(sources[source.Target]), verifySources: false, limits, ct);
            return root;
        }
        catch
        {
            Directory.Delete(root, recursive: true);
            throw;
        }
    }

    internal static async Task<IReadOnlyDictionary<string, ArtifactTreeManifestEntry>> InspectAsync(
        LocalRealm realm,
        ArtifactTreeProjectionRecipe recipe,
        ArtifactTreeProjectionLimits limits,
        CancellationToken ct)
    {
        var builder = new TreeBuilder(null, recipe, limits);
        await WalkAsync(builder, recipe,
            source => realm.OpenRegularRead(source.Target), verifySources: true, limits, ct);
        return builder.Manifest;
    }

    private static async Task WalkAsync(
        TreeBuilder builder,
        ArtifactTreeProjectionRecipe recipe,
        Func<ArtifactTreeProjectionSource, FileStream> openSource,
        bool verifySources,
        ArtifactTreeProjectionLimits limits,
        CancellationToken ct)
    {
        foreach (var source in recipe.Sources)
        {
            ct.ThrowIfCancellationRequested();
            await using var stream = openSource(source);
            if (verifySources)
                await VerifySourceAsync(stream, source, ct);
            stream.Position = 0;
            using var input = new ArtifactTreeReadStream(stream, source.ExactBytes, ct);
            switch (recipe.Kind)
            {
                case ArtifactTreeProjectionKind.Files:
                    builder.CountEntry();
                    var name = ArtifactTreePath.ValidateFile(source.OutputPath!);
                    var output = ArtifactTreePath.Strip(name, recipe.StripLeadingComponents);
                    await builder.AddFileAsync(output, source.ExactBytes, source.UnixMode!.Value, input, ct);
                    break;
                case ArtifactTreeProjectionKind.Zip:
                    await AddZipAsync(builder, recipe, input, ct);
                    break;
                case ArtifactTreeProjectionKind.TarGzip:
                    await AddTarGzipAsync(builder, recipe, input, limits, ct);
                    break;
                default:
                    throw ArtifactTreeProjectionProtocol.Refused(
                        "artifact-tree.invalid-promise", "the tree recipe kind is unknown");
            }
            if (verifySources)
            {
                // Keep the same no-follow handle across verification and parsing. A second bounded
                // digest also rejects a source changed in place while its manifest was inspected.
                await VerifySourceAsync(stream, source, ct);
            }
        }
        ct.ThrowIfCancellationRequested();
        builder.Finish();
    }

    private static async Task VerifySourceAsync(
        FileStream stream, ArtifactTreeProjectionSource source, CancellationToken ct)
    {
        if (stream.Length != source.ExactBytes)
            throw new IOException($"source '{source.Target}' changed its declared size");
        stream.Position = 0;
        var digest = await DigestExactAsync(
            stream, source.ExactBytes, BlobId.Parse(source.Promise).Algorithm, null, ct);
        if (stream.Length != source.ExactBytes || digest.ToString() != source.Promise)
            throw new IOException($"source '{source.Target}' changed its declared digest or size");
    }

    private static async Task AddZipAsync(
        TreeBuilder builder,
        ArtifactTreeProjectionRecipe recipe,
        Stream stream,
        CancellationToken ct)
    {
        try
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();
                builder.CountEntry();
                var directory = ZipDirectory(entry);
                if (ZipUnsupported(entry, directory))
                    throw ArtifactTreeProjectionProtocol.Refused(
                        "artifact-tree.unsupported-entry",
                        $"zip entry '{entry.FullName}' is not a regular file or directory");
                var name = ArtifactTreePath.ValidateArchive(entry.FullName, directory);
                var output = ArtifactTreePath.Strip(name, recipe.StripLeadingComponents);
                if (directory)
                {
                    if (entry.Length != 0)
                        throw new InvalidDataException("a zip directory contains file data");
                    if (output is not null)
                        builder.AddDirectory(output);
                    continue;
                }
                await using var input = entry.Open();
                await builder.AddFileAsync(output, entry.Length, ZipMode(entry), input, ct);
            }
        }
        catch (InvalidDataException ex)
        {
            throw ArtifactTreeProjectionProtocol.Refused(
                "artifact-tree.invalid-container", $"a zip source is invalid: {ex.Message}");
        }
    }

    private static async Task AddTarGzipAsync(
        TreeBuilder builder,
        ArtifactTreeProjectionRecipe recipe,
        Stream stream,
        ArtifactTreeProjectionLimits limits,
        CancellationToken ct)
    {
        try
        {
            await using var gzip = new GZipStream(stream, CompressionMode.Decompress, leaveOpen: true);
            // TarReader consumes padding and extended headers itself, not through AddFileAsync.
            // Bound that work too, including discarded data after the tar end marker.
            var overhead = ((long)limits.MaxEntries + 1) * (1 << 16);
            var expandedLimit = limits.MaxTotalBytes > long.MaxValue - overhead
                ? long.MaxValue : limits.MaxTotalBytes + overhead;
            using var expanded = new ArtifactTreeReadStream(gzip, expandedLimit, ct);
            using var reader = new TarReader(expanded, leaveOpen: true);
            TarEntry? entry;
            while ((entry = await reader.GetNextEntryAsync(copyData: false, ct)) is not null)
            {
                ct.ThrowIfCancellationRequested();
                builder.CountEntry();
                var directory = entry.EntryType == TarEntryType.Directory;
                if (!directory && entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                    throw ArtifactTreeProjectionProtocol.Refused(
                        "artifact-tree.unsupported-entry",
                        $"tar entry '{entry.Name}' has unsupported type {entry.EntryType}");
                var name = ArtifactTreePath.ValidateArchive(entry.Name, directory);
                var output = ArtifactTreePath.Strip(name, recipe.StripLeadingComponents);
                if (directory)
                {
                    if (entry.Length != 0)
                        throw new InvalidDataException("a tar directory contains file data");
                    if (output is not null)
                        builder.AddDirectory(output);
                    continue;
                }
                if (entry.DataStream is null && entry.Length != 0)
                    throw new InvalidDataException("a regular tar entry has no data stream");
                await builder.AddFileAsync(output, entry.Length, (int)entry.Mode & 0x1FF,
                    entry.DataStream ?? Stream.Null, ct);
            }
            await expanded.CopyToAsync(Stream.Null, ct);
        }
        catch (InvalidDataException ex)
        {
            throw ArtifactTreeProjectionProtocol.Refused(
                "artifact-tree.invalid-container", $"a tar.gz source is invalid: {ex.Message}");
        }
    }

    internal static async Task<BlobId> DigestExactAsync(
        Stream input, long declared, string algorithm, Stream? output, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(BlobId.Name(algorithm));
        var buffer = new byte[1 << 16];
        long consumed = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var remaining = declared - consumed;
            var count = remaining >= buffer.Length ? buffer.Length : (int)remaining + 1;
            var read = await input.ReadAsync(buffer.AsMemory(0, count), ct);
            if (read == 0)
                break;
            if (consumed > declared - read)
                throw ArtifactTreeProjectionProtocol.Refused(
                    "artifact-tree.limit", "file content exceeded its declared byte count");
            consumed += read;
            hash.AppendData(buffer, 0, read);
            if (output is not null)
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        if (consumed != declared)
            throw new InvalidDataException($"file declared {declared} bytes but produced {consumed}");
        return new BlobId(algorithm, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private static FileStream OpenSnapshot(string path) => new(
        path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16,
        FileOptions.Asynchronous | FileOptions.SequentialScan);

    private static bool ZipDirectory(ZipArchiveEntry entry)
    {
        var unixKind = ((uint)entry.ExternalAttributes >> 16) & 0xF000;
        var dos = (FileAttributes)(entry.ExternalAttributes & 0xFFFF);
        return entry.FullName.EndsWith("/", StringComparison.Ordinal)
            || unixKind == 0x4000 || dos.HasFlag(FileAttributes.Directory);
    }

    private static bool ZipUnsupported(ZipArchiveEntry entry, bool directory)
    {
        var unixKind = ((uint)entry.ExternalAttributes >> 16) & 0xF000;
        var dos = (FileAttributes)(entry.ExternalAttributes & 0xFFFF);
        if (dos.HasFlag(FileAttributes.ReparsePoint))
            return true;
        if (unixKind is not (0 or 0x4000 or 0x8000))
            return true;
        return directory ? unixKind == 0x8000 : unixKind == 0x4000;
    }

    private static int ZipMode(ZipArchiveEntry entry)
    {
        var mode = (entry.ExternalAttributes >> 16) & 0x1FF;
        return mode == 0 ? 0x1A4 : mode;
    }

    internal static void SetMode(string path, int mode)
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, (UnixFileMode)(mode & 0x1FF));
    }

    private sealed class TreeBuilder(
        string? root, ArtifactTreeProjectionRecipe recipe, ArtifactTreeProjectionLimits limits)
    {
        private readonly Dictionary<string, (string Path, ArtifactTreeManifestEntry Entry)> _nodes =
            new(StringComparer.OrdinalIgnoreCase);
        private int _entries;
        private long _total;

        public IReadOnlyDictionary<string, ArtifactTreeManifestEntry> Manifest =>
            _nodes.Values.ToDictionary(node => node.Path, node => node.Entry, StringComparer.Ordinal);

        public void CountEntry()
        {
            if (++_entries > limits.MaxEntries)
                throw ArtifactTreeProjectionProtocol.Refused(
                    "artifact-tree.limit", "the archive entry count exceeds its limit");
        }

        public void AddDirectory(string path)
        {
            EnsureParents(path);
            Register(path, new ArtifactTreeManifestEntry(true, 0x1ED, 0, null));
            CreateDirectory(path);
        }

        public async Task AddFileAsync(
            string? path, long declared, int mode, Stream input, CancellationToken ct)
        {
            if (declared < 0 || declared > limits.MaxFileBytes
                || _total > limits.MaxTotalBytes - declared)
                throw ArtifactTreeProjectionProtocol.Refused(
                    "artifact-tree.limit", $"file '{path}' exceeds an expansion limit");
            if (recipe.RequiredExecutablePath is { } executable
                && string.Equals(path, executable, StringComparison.Ordinal))
                mode = recipe.ExecutableUnixMode;
            var entry = new ArtifactTreeManifestEntry(false, mode, declared, null);
            if (path is not null)
            {
                EnsureParents(path);
                Register(path, entry);
            }
            var destination = root is null || path is null ? null :
                Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
            await using var output = destination is null ? null : new FileStream(
                destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var digest = await DigestExactAsync(input, declared, "sha256", output, ct);
            if (output is not null)
            {
                await output.FlushAsync(ct);
                output.Flush(flushToDisk: true);
                SetMode(destination!, mode);
            }
            _total += declared;
            if (path is not null)
                _nodes[path] = (path, entry with { Digest = digest });
        }

        public void Finish()
        {
            if (recipe.RequiredExecutablePath is { } required
                && (!_nodes.TryGetValue(required, out var node)
                    || node.Entry.Directory || node.Path != required))
                throw ArtifactTreeProjectionProtocol.Refused(
                    "artifact-tree.missing-executable",
                    $"required executable '{required}' is not a regular file");
        }

        private void Register(string path, ArtifactTreeManifestEntry entry)
        {
            if (_nodes.TryGetValue(path, out var existing))
            {
                if (entry.Directory && existing.Entry.Directory && existing.Path == path)
                    return;
                throw ArtifactTreeProjectionProtocol.Refused(
                    "artifact-tree.collision", $"more than one output maps to '{path}'");
            }
            if (_nodes.Count >= limits.MaxEntries || path.Count(c => c == '/') >= 256)
                throw ArtifactTreeProjectionProtocol.Refused(
                    "artifact-tree.limit", "tree exceeds its entry or depth limit");
            _nodes[path] = (path, entry);
        }

        private void EnsureParents(string path)
        {
            foreach (var parent in ArtifactTreePath.Ancestors(path))
            {
                Register(parent, new ArtifactTreeManifestEntry(true, 0x1ED, 0, null));
                CreateDirectory(parent);
            }
        }

        private void CreateDirectory(string path)
        {
            if (root is null)
                return;
            var directory = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(directory);
            SetMode(directory, 0x1ED);
        }
    }
}

internal sealed record ArtifactTreeManifestEntry(bool Directory, int Mode, long Length, BlobId? Digest);

/// <summary>Bounds both sequential expansion and seekable archive reads without owning the source.</summary>
internal sealed class ArtifactTreeReadStream(Stream inner, long limit, CancellationToken cancellation) : Stream
{
    private long _position;

    public override bool CanRead => true;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => CanSeek ? limit : throw new NotSupportedException();
    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        cancellation.ThrowIfCancellationRequested();
        return Count(inner.Read(buffer[..ReadCount(buffer.Length)]));
    }

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellation.ThrowIfCancellationRequested();
        return Count(await inner.ReadAsync(buffer[..ReadCount(buffer.Length)], cancellationToken));
    }

    public override Task<int> ReadAsync(
        byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override long Seek(long offset, SeekOrigin origin)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!CanSeek)
            throw new NotSupportedException();
        var basis = origin switch
        {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => _position,
            SeekOrigin.End => limit,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (offset < -basis || offset > limit - basis)
            throw new IOException("an archive seek exceeded its declared source bounds");
        _position = inner.Seek(basis + offset, SeekOrigin.Begin);
        return _position;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private int ReadCount(int requested)
    {
        var remaining = limit - _position;
        return remaining >= requested ? requested : (int)remaining + 1;
    }

    private int Count(int read)
    {
        if (_position > limit - read)
            throw ArtifactTreeProjectionProtocol.Refused(
                "artifact-tree.limit", "an archive read exceeded its byte limit");
        _position += read;
        return read;
    }
}

internal enum ArtifactTreeProjectionState
{
    Missing,
    Match,
    Mismatch,
}

internal static class ArtifactTreeProjectionVerifier
{
    public static async Task<ArtifactTreeProjectionState> VerifyAsync(
        LocalRealm realm, string target, Fingerprint promise, CancellationToken ct) =>
        await VerifyAsync(realm, target, promise, ArtifactTreeProjectionLimits.Default, ct);

    internal static async Task<ArtifactTreeProjectionState> VerifyAsync(
        LocalRealm realm,
        string target,
        Fingerprint promise,
        ArtifactTreeProjectionLimits limits,
        CancellationToken ct)
    {
        limits.Validate();
        ct.ThrowIfCancellationRequested();
        ArtifactTreeProjectionRecipe recipe;
        try
        {
            recipe = ArtifactTreeProjectionProtocol.Decode(promise, limits);
        }
        catch (CapabilityRefusedException)
        {
            return ArtifactTreeProjectionState.Mismatch;
        }
        try
        {
            var targetRoot = realm.InspectWithoutFinalLink(target);
            if (!PathExists(targetRoot))
                return ArtifactTreeProjectionState.Missing;

            // Fast path: a recorded digest the visible tree still hashes to is a Match without
            // reopening and re-expanding a single source archive — the win this record exists for.
            // Fail-safe: an absent, stale, unreadable or non-matching record falls through to the
            // full inspection below, and the digest can only ever short-circuit to Match, never mask
            // a change, so no other verdict is reachable from here.
            var recorded = await realm.RecordedProjectionDigestAsync(target, promise, ct);
            if (recorded is not null)
            {
                var seen = await NestedTreeDigestAsync(targetRoot, limits, ct);
                if (seen is not null && string.Equals(seen, recorded, StringComparison.Ordinal))
                    return ArtifactTreeProjectionState.Match;
            }

            var expected = await ArtifactTreeMaterializer.InspectAsync(realm, recipe, limits, ct);
            var state = await CompareManifestAsync(targetRoot, expected, limits, ct);
            if (state == ArtifactTreeProjectionState.Match)
            {
                // The tree matches its recipe; record its canonical digest so the next check can
                // take the fast path above rather than re-expand the sources.
                var digest = await NestedTreeDigestAsync(targetRoot, limits, ct);
                if (digest is not null)
                    await realm.RecordProjectionAsync(target, promise, digest, ct);
            }
            return state;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or InvalidDataException or CapabilityRefusedException
                                       or PlatformNotSupportedException)
        {
            return ArtifactTreeProjectionState.Mismatch;
        }
    }

    private static async Task<ArtifactTreeProjectionState> CompareManifestAsync(
        string actual,
        IReadOnlyDictionary<string, ArtifactTreeManifestEntry> expected,
        ArtifactTreeProjectionLimits limits,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!PathExists(actual))
            return ArtifactTreeProjectionState.Missing;
        var root = new DirectoryInfo(actual);
        if (!root.Exists || IsLink(root) || !RootModeMatches(actual, 0x1ED))
            return ArtifactTreeProjectionState.Mismatch;
        var visible = EnumerateSafe(actual, limits, ct);
        if (expected.Count != visible.Count)
            return ArtifactTreeProjectionState.Mismatch;
        foreach (var (path, entry) in expected)
        {
            ct.ThrowIfCancellationRequested();
            if (!visible.TryGetValue(path, out var node) || node.Directory != entry.Directory
                || !ModeMatches(node, entry.Mode))
                return ArtifactTreeProjectionState.Mismatch;
            if (entry.Directory)
                continue;
            await using var input = RegularFileHandle.Open(node.FullPath);
            if (input.Length != entry.Length)
                return ArtifactTreeProjectionState.Mismatch;
            var digest = await ArtifactTreeMaterializer.DigestExactAsync(
                input, entry.Length, "sha256", null, ct);
            if (input.Length != entry.Length || digest != entry.Digest)
                return ArtifactTreeProjectionState.Mismatch;
        }
        return ArtifactTreeProjectionState.Match;
    }

    /// <summary>The canonical digest of a nested projected tree: the root mode, then every visible
    /// entry ordered by ordinal relative path as {path, directory flag, unix mode, and for a file
    /// its sha256}. Returns null when the tree holds a link, a special file, or anything that trips
    /// the safe enumeration, or cannot be read — so a caller falls to the full inspection rather
    /// than trusting a digest it could not honestly form. Because a tampered tree hashes
    /// differently, a recorded digest can only ever confirm an unchanged tree.</summary>
    internal static async Task<string?> NestedTreeDigestAsync(
        string root, ArtifactTreeProjectionLimits limits, CancellationToken ct)
    {
        Dictionary<string, VisibleNode> visible;
        int rootMode;
        try
        {
            var info = new DirectoryInfo(root);
            if (!info.Exists || IsLink(info))
                return null;
            rootMode = OperatingSystem.IsWindows() ? 0 : (int)File.GetUnixFileMode(root) & 0x1FF;
            visible = EnumerateSafe(root, limits, ct);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                       or InvalidDataException or PlatformNotSupportedException)
        {
            return null;
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(BitConverter.GetBytes(rootMode));
        try
        {
            foreach (var path in visible.Keys.OrderBy(key => key, StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                var node = visible[path];
                hash.AppendData(Encoding.UTF8.GetBytes(path));
                hash.AppendData([0]);
                hash.AppendData([(byte)(node.Directory ? 1 : 0)]);
                hash.AppendData(BitConverter.GetBytes(node.Mode));
                if (node.Directory)
                    continue;
                await using var file = RegularFileHandle.Open(node.FullPath);
                hash.AppendData(await SHA256.HashDataAsync(file, ct));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                       or PlatformNotSupportedException)
        {
            return null;
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    internal static Task<ArtifactTreeProjectionState> CompareTreeAsync(
        string actual, string expected, CancellationToken ct) =>
        CompareTreeAsync(actual, expected, ArtifactTreeProjectionLimits.Default, ct);
    internal static async Task<ArtifactTreeProjectionState> CompareTreeAsync(
        string actual, string expected, ArtifactTreeProjectionLimits limits, CancellationToken ct)
    {
        if (!PathExists(actual))
            return ArtifactTreeProjectionState.Missing;
        try
        {
            var actualRoot = new DirectoryInfo(actual);
            if (!actualRoot.Exists || IsLink(actualRoot)
                || !RootModeMatches(actual, 0x1ED))
                return ArtifactTreeProjectionState.Mismatch;
            var wanted = EnumerateSafe(expected, limits, ct);
            var visible = EnumerateSafe(actual, limits, ct);
            if (wanted.Count != visible.Count || !wanted.Keys.ToHashSet(StringComparer.Ordinal)
                    .SetEquals(visible.Keys))
                return ArtifactTreeProjectionState.Mismatch;
            foreach (var (path, expectedNode) in wanted)
            {
                ct.ThrowIfCancellationRequested();
                var actualNode = visible[path];
                if (actualNode.Directory != expectedNode.Directory
                    || !ModeMatches(actualNode, expectedNode.Mode))
                    return ArtifactTreeProjectionState.Mismatch;
                if (!actualNode.Directory
                    && !await BytesMatchAsync(expectedNode.FullPath, actualNode.FullPath, ct))
                    return ArtifactTreeProjectionState.Mismatch;
            }
            return ArtifactTreeProjectionState.Match;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or InvalidDataException or CapabilityRefusedException
                                       or PlatformNotSupportedException)
        {
            return ArtifactTreeProjectionState.Mismatch;
        }
    }

    internal static Task CopyTreeAsync(string source, string destination, CancellationToken ct) =>
        CopyTreeAsync(source, destination, ArtifactTreeProjectionLimits.Default, ct);

    internal static async Task CopyTreeAsync(
        string source, string destination, ArtifactTreeProjectionLimits limits, CancellationToken ct)
    {
        ArtifactTreeMaterializer.SetMode(destination, 0x1ED);
        foreach (var (relative, node) in EnumerateSafe(source, limits, ct)
                     .OrderBy(item => item.Key.Count(c => c == '/')))
        {
            ct.ThrowIfCancellationRequested();
            var target = Path.Combine(destination, relative.Replace('/', Path.DirectorySeparatorChar));
            if (node.Directory)
            {
                Directory.CreateDirectory(target);
                ArtifactTreeMaterializer.SetMode(target, 0x1ED);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var input = new FileStream(
                node.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var output = new FileStream(
                target, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await input.CopyToAsync(output, ct);
            await output.FlushAsync(ct);
            output.Flush(flushToDisk: true);
            ArtifactTreeMaterializer.SetMode(target, node.Mode);
        }
    }

    private static Dictionary<string, VisibleNode> EnumerateSafe(
        string root, ArtifactTreeProjectionLimits limits, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = new Dictionary<string, VisibleNode>(StringComparer.Ordinal);
        var pending = new Stack<(string Full, string Relative, int Depth)>();
        pending.Push((root, string.Empty, 0));
        long total = 0;
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var path in Directory.EnumerateFileSystemEntries(current.Full))
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(path);
                var relative = current.Relative.Length == 0 ? name : current.Relative + "/" + name;
                if (result.Count >= limits.MaxEntries || current.Depth >= 256)
                    throw new IOException("tree exceeds its entry or depth limit");
                FileSystemInfo info = new FileInfo(path);
                var attributes = File.GetAttributes(path);
                var directory = attributes.HasFlag(FileAttributes.Directory);
                if (directory)
                    info = new DirectoryInfo(path);
                if (IsLink(info))
                    throw new IOException($"tree contains link or reparse point '{relative}'");
                if (!directory && !attributes.HasFlag(FileAttributes.Normal)
                    && attributes.HasFlag(FileAttributes.Device))
                    throw new IOException($"tree contains special entry '{relative}'");
                var mode = directory ? ReadDirectoryMode(path) : ReadRegularMode(path);
                var length = directory ? 0 : RegularFileLength(path);
                if (length < 0 || length > limits.MaxFileBytes
                    || total > limits.MaxTotalBytes - length)
                    throw new IOException("tree exceeds its byte limit");
                total += length;
                result.Add(relative, new VisibleNode(path, directory, mode));
                if (directory)
                    pending.Push((path, relative, current.Depth + 1));
            }
        }
        return result;
    }

    private static int ReadRegularMode(string path)
    {
        using var file = RegularFileHandle.Open(path);
        return OperatingSystem.IsWindows()
            ? 0 : (int)File.GetUnixFileMode(file.SafeFileHandle) & 0x1FF;
    }

    private static int ReadDirectoryMode(string path) => OperatingSystem.IsWindows()
        ? 0 : (int)File.GetUnixFileMode(path) & 0x1FF;

    private static long RegularFileLength(string path)
    {
        using var file = RegularFileHandle.Open(path);
        return file.Length;
    }

    internal static bool PathExists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    private static bool IsLink(FileSystemInfo info) =>
        info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint);

    private static bool RootModeMatches(string path, int expected) =>
        OperatingSystem.IsWindows()
        || ((int)File.GetUnixFileMode(path) & 0x1FF) == expected;

    private static bool ModeMatches(VisibleNode node, int expected)
    {
        if (OperatingSystem.IsWindows())
            return true;
        var actual = node.Directory
            ? (int)File.GetUnixFileMode(node.FullPath) & 0x1FF
            : ReadRegularMode(node.FullPath);
        return actual == expected;
    }

    private static async Task<bool> BytesMatchAsync(
        string expected, string actual, CancellationToken ct)
    {
        await using var leftStream = RegularFileHandle.Open(expected);
        await using var rightStream = RegularFileHandle.Open(actual);
        if (leftStream.Length != rightStream.Length)
            return false;
        var length = leftStream.Length;
        var left = await ArtifactTreeMaterializer.DigestExactAsync(leftStream, length, "sha256", null, ct);
        var right = await ArtifactTreeMaterializer.DigestExactAsync(rightStream, length, "sha256", null, ct);
        return leftStream.Length == length && rightStream.Length == length && left == right;
    }

    private sealed record VisibleNode(string FullPath, bool Directory, int Mode);
}

internal static class ArtifactTreePath
{
    private static readonly char[] Unsafe = ['<', '>', ':', '"', '|', '?', '*', '\0'];
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³",
    };

    public static string ValidateFile(string raw) => Validate(raw, directory: false);

    public static string ValidateDirectory(string raw) => Validate(raw, directory: true);

    public static string ValidateArchive(string raw, bool directory) => Validate(raw, directory);

    public static string? Strip(string path, int count)
    {
        var parts = path.Split('/');
        return parts.Length <= count ? null : string.Join('/', parts.Skip(count));
    }

    public static IEnumerable<string> Ancestors(string path)
    {
        var index = path.IndexOf('/');
        while (index >= 0)
        {
            yield return path[..index].Normalize(NormalizationForm.FormC);
            index = path.IndexOf('/', index + 1);
        }
    }

    private static string Validate(string raw, bool directory)
    {
        if (string.IsNullOrEmpty(raw) || raw.Contains('\\') || raw.StartsWith("/", StringComparison.Ordinal)
            || Path.IsPathRooted(raw))
            UnsafePath(raw);
        var value = directory && raw.EndsWith("/", StringComparison.Ordinal) ? raw[..^1] : raw;
        if (value.Length == 0 || (!directory && raw.EndsWith("/", StringComparison.Ordinal)))
            UnsafePath(raw);
        var parts = value.Split('/', StringSplitOptions.None);
        foreach (var segment in parts)
        {
            if (segment.Length == 0 || segment is "." or ".."
                || segment.EndsWith(' ') || segment.EndsWith('.')
                || segment.IndexOfAny(Unsafe) >= 0 || segment.Any(char.IsControl)
                || Reserved.Contains(segment.Split('.')[0]))
                UnsafePath(raw);
        }
        return value.Normalize(NormalizationForm.FormC);
    }

    private static void UnsafePath(string raw) =>
        throw ArtifactTreeProjectionProtocol.Refused(
            "artifact-tree.unsafe-entry", $"'{raw}' is not a canonical confined tree path");
}
