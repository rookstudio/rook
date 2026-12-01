using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>The neutral protocol for projecting selected archive entries into one immutable
/// tree. The complete recipe lives in the promise because recovery has the journal, not the
/// payload.</summary>
internal static class ArchiveProjectionProtocol
{
    public const string SchemaId = "re.archive/project@1";
    private const string Prefix = "archive-projection-v1:";
    private const int MaxRecipeBytes = 1 << 20;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static bool Recognizes(Fingerprint? promise) =>
        promise is { } value && value.Value.StartsWith(Prefix, StringComparison.Ordinal);

    public static string Encode(ArchiveProjectionRecipe recipe)
    {
        Validate(recipe);
        return Prefix + Base64Url(JsonSerializer.SerializeToUtf8Bytes(recipe, Json));
    }

    public static ArchiveProjectionRecipe Decode(Fingerprint promise)
    {
        if (!promise.Value.StartsWith(Prefix, StringComparison.Ordinal))
            throw Refused(
                "archive.invalid-promise",
                $"'{promise.Value}' is not an archive projection promise");

        byte[] bytes;
        try
        {
            bytes = FromBase64Url(promise.Value[Prefix.Length..]);
        }
        catch (FormatException)
        {
            throw Refused(
                "archive.invalid-promise",
                "the archive projection recipe is not base64url");
        }

        if (bytes.Length > MaxRecipeBytes)
            throw Refused(
                "archive.invalid-promise", "the archive projection recipe exceeds its 1 MiB limit");

        ArchiveProjectionRecipe? recipe;
        try
        {
            recipe = JsonSerializer.Deserialize<ArchiveProjectionRecipe>(bytes, Json);
        }
        catch (JsonException)
        {
            throw Refused(
                "archive.invalid-promise", "the archive projection recipe is not valid JSON");
        }

        if (recipe is null)
            throw Refused("archive.invalid-promise", "the archive projection recipe is empty");

        Validate(recipe);
        return recipe;
    }

    private static void Validate(ArchiveProjectionRecipe recipe)
    {
        if (!recipe.Flatten)
            throw Refused(
                "archive.invalid-promise", "archive projection version 1 supports flat trees only");
        if (recipe.Sources.Count > 256)
            throw Refused(
                "archive.invalid-promise", "an archive projection may read at most 256 sources");
        if (recipe.Suffixes.Count is 0 or > 32)
            throw Refused(
                "archive.invalid-promise", "an archive projection needs 1 to 32 selected suffixes");

        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in recipe.Sources)
        {
            if (string.IsNullOrWhiteSpace(source.Target) || !targets.Add(source.Target))
                throw Refused(
                    "archive.invalid-promise", "archive projection source targets must be unique");
            if (!BlobId.TryParse(source.Promise, out _))
                throw Refused(
                    "archive.invalid-promise",
                    $"'{source.Promise}' is not a verifiable promise for '{source.Target}'");
            foreach (var prefix in source.ExcludePrefixes)
                ArchiveEntryName.ValidatePrefix(prefix);
        }

        foreach (var suffix in recipe.Suffixes)
            if (suffix.Length < 2 || suffix[0] != '.' || suffix.Contains('/')
                || suffix.Contains('\\'))
                throw Refused(
                    "archive.invalid-promise", $"'{suffix}' is not a safe archive suffix");
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes)
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded += (padded.Length % 4) switch { 2 => "==", 3 => "=", _ => string.Empty };
        return Convert.FromBase64String(padded);
    }

    internal static CapabilityRefusedException Refused(string code, string message) =>
        new(new Diagnostic(code, null, null, message));
}

internal sealed record ArchiveProjectionRecipe(
    IReadOnlyList<ArchiveProjectionSource> Sources,
    IReadOnlyList<string> Suffixes,
    bool Flatten,
    bool UnixExecutable);

internal sealed record ArchiveProjectionSource(
    string Target,
    string Promise,
    IReadOnlyList<string> ExcludePrefixes);

/// <summary>Dispatches the archive protocol before the ordinary byte/fetch executor.</summary>
public sealed class ArchiveProjectionExecutor : IStepExecutor
{
    private const int MaxEntries = 4096;
    private const long MaxEntryBytes = 256L << 20;
    private const long MaxTotalBytes = 512L << 20;

    private readonly IStepExecutor _fallback;
    private readonly Func<string?, LocalRealm> _realms;

    /// <summary>Creates a decorator over one realm.</summary>
    public ArchiveProjectionExecutor(LocalRealm realm, IStepExecutor fallback)
        : this(realm, fallback, realms: null)
    {
    }

    /// <summary>Creates a decorator that routes a step to the realm its
    /// <see cref="StepEnvelope.Root"/> names, falling back to <paramref name="realm"/> when the step
    /// names nothing.</summary>
    public ArchiveProjectionExecutor(
        LocalRealm realm, IStepExecutor fallback, Func<string?, LocalRealm>? realms)
    {
        _fallback = fallback;
        _realms = realms ?? (_ => realm);
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(
        StepEnvelope step,
        ICapability capability,
        IReadOnlyDictionary<string, string> expected,
        CancellationToken ct)
    {
        if (!string.Equals(step.Body.SchemaId, ArchiveProjectionProtocol.SchemaId,
                StringComparison.Ordinal))
        {
            await _fallback.ExecuteAsync(step, capability, expected, ct);
            return;
        }

        var targetRealm = _realms(step.Root);
        var (target, promise, recipe) = Shape(step, expected);
        var sourcePaths = new Dictionary<string, string>(StringComparer.Ordinal);

        // Demand the entire declared reach before creating a staged form. A missing read grant must
        // therefore leave no filesystem trace, just as a refused fetch sends no packet.
        targetRealm.Locate(capability, target, write: true);
        foreach (var source in recipe.Sources)
            sourcePaths[source.Target] = targetRealm.Locate(capability, source.Target, write: false);

        foreach (var source in recipe.Sources)
        {
            var actual = await ContentStore.DigestAsync(
                sourcePaths[source.Target], BlobId.Parse(source.Promise).Algorithm, ct);
            if (!string.Equals(actual.ToString(), source.Promise, StringComparison.Ordinal))
                throw ArchiveProjectionProtocol.Refused(
                    "archive.source-changed",
                    $"archive source '{source.Target}' is {actual}, expected {source.Promise}");
        }

        var existing = await ArchiveProjectionVerifier.VerifyAsync(targetRealm, target, promise, ct);
        if (existing is ProjectionState.Match)
            return;
        if (existing is ProjectionState.Mismatch)
            throw ArchiveProjectionProtocol.Refused(
                "archive.target-exists",
                $"archive projection target '{target}' exists but does not match its recipe");

        var stage = targetRealm.PrepareTreeStage(step.Id);
        try
        {
            await WalkAsync(recipe, sourcePaths, targetRealm.Features.CaseSensitive,
                async (entry, output, token) =>
                {
                    var destination = Path.Combine(stage, output);
                    await using var input = entry.Open();
                    await using var file = new FileStream(
                        destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                        1 << 16, useAsync: true);
                    await CopyBoundedAsync(input, file, entry.Length, token);
                    await file.FlushAsync(token);
                    file.Flush(flushToDisk: true);
                    SetMode(destination, recipe.UnixExecutable);
                }, ct);
        }
        catch (InvalidDataException ex)
        {
            throw ArchiveProjectionProtocol.Refused(
                "archive.invalid-container", $"an archive source cannot be read: {ex.Message}");
        }

        targetRealm.CommitTree(step.Id, target);

        // Record the canonical tree digest so the next satisfaction check is a digest comparison
        // rather than a re-derivation from sources. Best-effort: a tree that cannot be re-hashed
        // here simply verifies in full next time.
        var committed = await ArchiveProjectionVerifier.FlatTreeDigestAsync(targetRealm.Inspect(target), ct);
        if (committed is not null)
            await targetRealm.RecordProjectionAsync(target, promise, committed, ct);
    }

    internal static void ValidateObservation(
        StepEnvelope step, IReadOnlyDictionary<string, string> expected) =>
        _ = Shape(step, expected);

    private static (
        string Target, Fingerprint Promise, ArchiveProjectionRecipe Recipe) Shape(
        StepEnvelope step, IReadOnlyDictionary<string, string> expected)
    {
        if (!step.Body.Bytes.IsEmpty)
            throw ArchiveProjectionProtocol.Refused(
                "archive.shape", "an archive projection carries its recipe in the promise only");

        var writes = step.Effects.Where(e => e.Kind == "fs" && e.Write).ToList();
        if (writes.Count != 1 || step.Effects.Any(e => e.Kind != "fs"))
            throw ArchiveProjectionProtocol.Refused(
                "archive.shape", "an archive projection has one fs tree write and only fs reads");

        var target = writes[0].Target;
        if (!expected.TryGetValue(target, out var token) || expected.Count != 1)
            throw ArchiveProjectionProtocol.Refused(
                "archive.shape", $"archive projection '{target}' needs exactly one tree promise");

        var promise = new Fingerprint(token);
        var recipe = ArchiveProjectionProtocol.Decode(promise);
        var declared = step.Effects
            .Where(e => e.Kind == "fs" && !e.Write)
            .Select(e => e.Target)
            .ToHashSet(StringComparer.Ordinal);
        var requested = recipe.Sources.Select(s => s.Target).ToHashSet(StringComparer.Ordinal);
        if (!declared.SetEquals(requested))
            throw ArchiveProjectionProtocol.Refused(
                "archive.shape", "the archive recipe sources differ from its declared fs reads");

        return (target, promise, recipe);
    }

    internal static async Task WalkAsync(
        ArchiveProjectionRecipe recipe,
        IReadOnlyDictionary<string, string> sourcePaths,
        bool caseSensitive,
        Func<ZipArchiveEntry, string, CancellationToken, Task> selected,
        CancellationToken ct)
    {
        var outputs = new HashSet<string>(
            caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        var entries = 0;
        long total = 0;

        foreach (var source in recipe.Sources)
        {
            await using var stream = new FileStream(
                sourcePaths[source.Target], FileMode.Open, FileAccess.Read, FileShare.Read,
                1 << 16, useAsync: true);
            var opened = await ContentStore.DigestAsync(
                stream, BlobId.Parse(source.Promise).Algorithm, ct);
            if (!string.Equals(opened.ToString(), source.Promise, StringComparison.Ordinal))
                throw ArchiveProjectionProtocol.Refused(
                    "archive.source-changed",
                    $"archive source '{source.Target}' changed before it was opened");
            stream.Position = 0;
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);

            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();
                entries++;
                if (entries > MaxEntries)
                    throw ArchiveProjectionProtocol.Refused(
                        "archive.limit", $"archive projection exceeds {MaxEntries} entries");

                var name = ArchiveEntryName.Validate(entry.FullName);
                if (ArchiveEntryName.IsUnsupported(entry))
                    throw ArchiveProjectionProtocol.Refused(
                        "archive.unsupported-entry",
                        $"archive entry '{entry.FullName}' is not a regular file or directory");
                if (name.EndsWith("/", StringComparison.Ordinal))
                    continue;
                if (source.ExcludePrefixes.Any(
                        prefix => name.StartsWith(
                            ArchiveEntryName.NormalizePrefix(prefix),
                            StringComparison.OrdinalIgnoreCase)))
                    continue;

                var output = name[(name.LastIndexOf('/') + 1)..];
                if (!recipe.Suffixes.Any(
                        suffix => output.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
                    continue;

                ArchiveEntryName.ValidateOutput(output);
                if (!outputs.Add(output))
                    throw ArchiveProjectionProtocol.Refused(
                        "archive.collision",
                        $"more than one selected archive entry maps to '{output}'");
                if (entry.Length < 0 || entry.Length > MaxEntryBytes)
                    throw ArchiveProjectionProtocol.Refused(
                        "archive.limit",
                        $"archive entry '{entry.FullName}' exceeds its size limit");
                if (entry.Length > MaxTotalBytes - total)
                    throw ArchiveProjectionProtocol.Refused(
                        "archive.limit", "archive projection exceeds its 512 MiB output limit");
                total += entry.Length;

                await selected(entry, output, ct);
            }
        }
    }

    private static async Task CopyBoundedAsync(
        Stream input, Stream output, long declared, CancellationToken ct)
    {
        var buffer = new byte[1 << 16];
        long written = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            written += read;
            if (written > declared || written > MaxEntryBytes)
                throw ArchiveProjectionProtocol.Refused(
                    "archive.limit", "an archive entry expanded beyond its declared size");
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
        }

        if (written != declared)
            throw new InvalidDataException(
                $"an archive entry declared {declared} bytes but produced {written}");
    }

    internal static void SetMode(string path, bool executable)
    {
        if (OperatingSystem.IsWindows())
            return;

        File.SetUnixFileMode(path, executable
            ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
              | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
              | UnixFileMode.OtherRead | UnixFileMode.OtherExecute
            : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead
              | UnixFileMode.OtherRead);
    }
}

/// <summary>Answers a derivation promise by comparing the visible tree with the promised sources,
/// selection and modes; ordinary byte promises pass to the realm observer unchanged.</summary>
public sealed class ArchiveProjectionObserver : IWorldObserver
{
    private readonly IWorldObserver _fallback;
    private readonly Func<string?, LocalRealm> _realms;

    /// <summary>Creates an observer over one realm.</summary>
    public ArchiveProjectionObserver(LocalRealm realm, IWorldObserver fallback)
        : this(realm, fallback, realms: null)
    {
    }

    /// <summary>Creates an observer that verifies a projection in the realm its step names.</summary>
    public ArchiveProjectionObserver(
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
        if (!ArchiveProjectionProtocol.Recognizes(promised))
            return await _fallback.ObserveAsync(root, effect, promised, ct);

        return await ArchiveProjectionVerifier.VerifyAsync(
            _realms(root), effect.Target, promised!.Value, ct)
            switch
            {
                ProjectionState.Missing => null,
                ProjectionState.Match => promised,
                _ => new Fingerprint("archive-projection-v1:mismatch"),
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

internal enum ProjectionState
{
    Missing,
    Match,
    Mismatch,
}

internal static class ArchiveProjectionVerifier
{
    public static async Task<ProjectionState> VerifyAsync(
        LocalRealm realm, string target, Fingerprint promise, CancellationToken ct)
    {
        var recipe = ArchiveProjectionProtocol.Decode(promise);
        var root = realm.Inspect(target);
        if (!Directory.Exists(root))
            return File.Exists(root) ? ProjectionState.Mismatch : ProjectionState.Missing;

        // A recorded digest the visible tree still hashes to is a match without reopening a single
        // source archive — the durability the fast path exists for. It is fail-safe: an absent,
        // stale or unreadable record falls through to the full verification below, and a digest can
        // only ever confirm an unchanged tree, never mask a change, so this never returns a verdict
        // other than Match.
        var recorded = await realm.RecordedProjectionDigestAsync(target, promise, ct);
        if (recorded is not null)
        {
            var seen = await FlatTreeDigestAsync(root, ct);
            if (seen is not null && string.Equals(seen, recorded, StringComparison.Ordinal))
                return ProjectionState.Match;
        }

        try
        {
            var sources = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var source in recipe.Sources)
            {
                var path = realm.Inspect(source.Target);
                if (!File.Exists(path))
                    return ProjectionState.Mismatch;
                var actual = await ContentStore.DigestAsync(
                    path, BlobId.Parse(source.Promise).Algorithm, ct);
                if (!string.Equals(actual.ToString(), source.Promise, StringComparison.Ordinal))
                    return ProjectionState.Mismatch;
                sources[source.Target] = path;
            }

            var expected = new HashSet<string>(
                realm.Features.CaseSensitive
                    ? StringComparer.Ordinal
                    : StringComparer.OrdinalIgnoreCase);
            await ArchiveProjectionExecutor.WalkAsync(
                recipe, sources, realm.Features.CaseSensitive,
                async (entry, output, token) =>
                {
                    expected.Add(output);
                    var path = Path.Combine(root, output);
                    if (!File.Exists(path) || new FileInfo(path).LinkTarget is not null
                        || !ModeMatches(path, recipe.UnixExecutable)
                        || !await BytesMatchAsync(entry, path, token))
                        throw new ProjectionMismatchException();
                }, ct);

            var visible = Directory.EnumerateFileSystemEntries(
                    root, "*", SearchOption.TopDirectoryOnly)
                .ToList();
            if (visible.Any(path =>
                    !File.Exists(path) || new FileInfo(path).LinkTarget is not null))
                return ProjectionState.Mismatch;
            var names = visible.Select(path => Path.GetFileName(path)!)
                .ToHashSet(expected.Comparer);
            if (!names.SetEquals(expected))
                return ProjectionState.Mismatch;

            // The tree matches its recipe; record its canonical digest so the next check can take
            // the fast path above and skip reopening the sources entirely.
            var digest = await FlatTreeDigestAsync(root, ct);
            if (digest is not null)
                await realm.RecordProjectionAsync(target, promise, digest, ct);
            return ProjectionState.Match;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or InvalidDataException or ProjectionMismatchException
                                       or CapabilityRefusedException)
        {
            return ProjectionState.Mismatch;
        }
    }

    /// <summary>The canonical digest of a flat projected tree: every top-level entry must be a
    /// regular non-symlink file, captured as {name, unix mode, sha256(content)}, ordered by ordinal
    /// name and folded into one SHA256. Returns null when the tree holds anything but regular files
    /// or cannot be read, so a caller falls to full verification rather than trusting a digest it
    /// could not honestly form. Because a tampered output hashes differently, a recorded digest can
    /// only ever confirm an unchanged tree.</summary>
    internal static async Task<string?> FlatTreeDigestAsync(string root, CancellationToken ct)
    {
        List<string> paths;
        try
        {
            paths = Directory
                .EnumerateFileSystemEntries(root, "*", SearchOption.TopDirectoryOnly)
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        paths.Sort((a, b) => string.CompareOrdinal(Path.GetFileName(a), Path.GetFileName(b)));

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            foreach (var path in paths)
            {
                ct.ThrowIfCancellationRequested();
                var info = new FileInfo(path);
                if (!info.Exists || info.LinkTarget is not null)
                    return null;

                var mode = OperatingSystem.IsWindows() ? 0 : (int)File.GetUnixFileMode(path);
                hash.AppendData(Encoding.UTF8.GetBytes(Path.GetFileName(path)!));
                hash.AppendData([0]);
                hash.AppendData(BitConverter.GetBytes(mode));

                await using var file = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
                hash.AppendData(await SHA256.HashDataAsync(file, ct));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static async Task<bool> BytesMatchAsync(
        ZipArchiveEntry entry, string path, CancellationToken ct)
    {
        if (new FileInfo(path).Length != entry.Length)
            return false;

        await using var expected = entry.Open();
        await using var actual = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);

        // Hash each stream to its end and compare the digests — never per-read chunk counts. A zip
        // entry opens as a decompression stream that hands back block-boundary chunks while a file
        // stream fills the buffer, so identical content reads back in differently sized pieces; the
        // lengths are already known equal from the check above.
        var expectedHash = await SHA256.HashDataAsync(expected, ct);
        var actualHash = await SHA256.HashDataAsync(actual, ct);
        return expectedHash.AsSpan().SequenceEqual(actualHash);
    }

    private static bool ModeMatches(string path, bool executable)
    {
        if (OperatingSystem.IsWindows())
            return true;

        var expected = executable
            ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
              | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
              | UnixFileMode.OtherRead | UnixFileMode.OtherExecute
            : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead
              | UnixFileMode.OtherRead;
        return File.GetUnixFileMode(path) == expected;
    }

    private sealed class ProjectionMismatchException : Exception;
}

internal static class ArchiveEntryName
{
    private static readonly char[] Unsafe = ['<', '>', ':', '"', '|', '?', '*', '\0'];
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string Validate(string raw)
    {
        if (string.IsNullOrEmpty(raw) || raw.Contains('\\')
            || raw.StartsWith("/", StringComparison.Ordinal))
            throw UnsafeEntry(raw);

        var trailing = raw.EndsWith("/", StringComparison.Ordinal);
        var parts = raw.Split('/', StringSplitOptions.None);
        var count = trailing ? parts.Length - 1 : parts.Length;
        if (count == 0)
            throw UnsafeEntry(raw);
        for (var i = 0; i < count; i++)
            ValidateSegment(parts[i], raw);
        if (parts.Skip(count).Any(part => part.Length != 0))
            throw UnsafeEntry(raw);

        return raw.Normalize(NormalizationForm.FormC);
    }

    public static void ValidatePrefix(string prefix)
    {
        if (string.IsNullOrEmpty(prefix))
            throw UnsafeEntry(prefix);
        Validate(NormalizePrefix(prefix));
    }

    public static string NormalizePrefix(string prefix) =>
        prefix.EndsWith("/", StringComparison.Ordinal) ? prefix : prefix + "/";

    public static void ValidateOutput(string output) => ValidateSegment(output, output);

    public static bool IsUnsupported(ZipArchiveEntry entry)
    {
        var unixKind = (entry.ExternalAttributes >> 16) & 0xF000;
        var dos = (FileAttributes)(entry.ExternalAttributes & 0xFFFF);
        return unixKind is not (0 or 0x4000 or 0x8000)
            || dos.HasFlag(FileAttributes.ReparsePoint);
    }

    private static void ValidateSegment(string segment, string raw)
    {
        if (segment.Length == 0 || segment is "." or ".."
            || segment.EndsWith(' ') || segment.EndsWith('.')
            || segment.IndexOfAny(Unsafe) >= 0
            || segment.Any(char.IsControl))
            throw UnsafeEntry(raw);

        var stem = segment.Split('.')[0];
        if (Reserved.Contains(stem))
            throw UnsafeEntry(raw);
    }

    private static CapabilityRefusedException UnsafeEntry(string raw) =>
        ArchiveProjectionProtocol.Refused(
            "archive.unsafe-entry", $"archive entry '{raw}' is not a canonical safe path");
}
