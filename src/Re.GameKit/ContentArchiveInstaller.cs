using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Product;

namespace Re.GameKit;

/// <summary>Maps archive entries through explicit manual mappings, asks for headless choice data,
/// extracts the selected files and hands them to the deployment engine as one desired set. It
/// never interprets a vendor installer dialect: a FOMOD or pack-specific module supplies mappings
/// and choices, while this class owns the bounded mechanics.</summary>
public sealed class ContentArchiveInstaller(
    string gameId,
    ContentDeploymentEngine engine,
    string stagingDirectory) : IContentInstaller
{
    private static readonly JsonSerializerOptions CanonicalJson =
        new(JsonSerializerDefaults.Web) { WriteIndented = false };

    /// <inheritdoc />
    public string GameId { get; } = string.IsNullOrWhiteSpace(gameId)
        ? throw new ArgumentException("An installer needs a game id.", nameof(gameId))
        : gameId;

    /// <inheritdoc />
    public async Task<ContentArchiveInstallPlan> PlanAsync(
        string instanceId,
        string archivePath,
        IReadOnlyList<ContentArchiveMapping> mappings,
        ContentInstallChoices choices,
        CancellationToken ct = default)
    {
        RequireInstanceId(instanceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentNullException.ThrowIfNull(mappings);
        ArgumentNullException.ThrowIfNull(choices);
        var archive = Path.GetFullPath(archivePath);
        if (!File.Exists(archive))
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.SourceMissing,
                $"The archive '{archive}' does not exist.");
        }

        string archiveSha;
        try
        {
            archiveSha = await AtomicFile.Sha256Async(archive, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.SourceMissing,
                $"The archive '{archive}' cannot be read: {exception.Message}");
        }

        IReadOnlyList<ArchiveEntryInfo> entries;
        try
        {
            entries = await Archives.ListAsync(archive, ct: ct).ConfigureAwait(false);
        }
        catch (ArchiveUnsupportedException exception)
        {
            throw new ContentCapabilityException(ContentInstallErrorCodes.UnsupportedFormat,
                exception.Message);
        }
        catch (Exception exception) when (exception is InvalidDataException
            or IOException or UnauthorizedAccessException or ArchiveLimitException)
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.SourceMissing,
                $"The archive '{archive}' cannot be read: {exception.Message}");
        }

        var conflicts = new List<ContentFileConflict>();
        var warnings = new List<string>();
        var normalizedMappings = NormalizeMappings(mappings, choices, conflicts, warnings);
        var files = new List<ContentArchiveFile>();
        var seen = new Dictionary<string, ContentArchiveFile>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.IsDirectory)
                continue;
            var mapping = Match(normalizedMappings, entry.Path);
            if (mapping is null)
                continue;
            var relative = Strip(entry.Path, mapping.ArchivePrefix);
            if (relative is null)
                continue;
            var targetRelative = string.IsNullOrEmpty(mapping.TargetPrefix)
                ? relative
                : mapping.TargetPrefix + "/" + relative;
            if (!PathSafety.TryRelative(targetRelative, out var safe)
                || !string.Equals(safe, targetRelative, StringComparison.Ordinal))
            {
                conflicts.Add(new ContentFileConflict(
                    new ContentFileTarget(mapping.RootId, targetRelative),
                    [],
                    ContentInstallErrorCodes.PathEscape,
                    $"The archive entry '{entry.Path}' does not map to a confined target."));
                continue;
            }

            var file = new ContentArchiveFile(
                entry.Path,
                new ContentFileTarget(mapping.RootId, safe),
                entry.Length);
            var key = ScannedTree.Key(mapping.RootId, safe);
            if (seen.TryGetValue(key, out var duplicate))
            {
                conflicts.Add(new ContentFileConflict(
                    file.Target,
                    [duplicate.ArchivePath, file.ArchivePath],
                    ContentInstallErrorCodes.DuplicateTarget,
                    $"Both '{duplicate.ArchivePath}' and '{file.ArchivePath}' map to '{safe}'."));
                continue;
            }
            seen[key] = file;
            files.Add(file);
        }

        CheckFileVsFolder(files, conflicts);
        if (files.Count == 0 && conflicts.Count == 0)
        {
            conflicts.Add(new ContentFileConflict(
                new ContentFileTarget("root", string.Empty),
                [],
                ContentInstallErrorCodes.Empty,
                "The mappings selected no file from this archive."));
        }

        var ordered = files
            .OrderBy(file => file.Target.RootId, StringComparer.Ordinal)
            .ThenBy(file => file.Target.RelativePath, StringComparer.Ordinal)
            .ToArray();
        var choiceMap = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (choices.Values is not null)
        {
            foreach (var (key, value) in choices.Values)
                choiceMap[key] = value;
        }
        var planHash = Hash(
            GameId, instanceId, archiveSha, ordered,
            normalizedMappings, choiceMap);
        return new ContentArchiveInstallPlan(
            GameId,
            instanceId,
            archive,
            archiveSha,
            planHash,
            conflicts.Count == 0,
            ordered,
            conflicts,
            warnings,
            choiceMap);
    }

    /// <inheritdoc />
    public async Task<ContentArchiveInstallResult> ApplyAsync(
        ContentArchiveInstallRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Confirmed)
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.ConsentRequired,
                "The caller did not confirm the archive install.");
        }
        if (!string.Equals(request.GameId, GameId, StringComparison.OrdinalIgnoreCase))
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.PlanMismatch,
                "The request names a different installer game.");
        }
        if (string.IsNullOrWhiteSpace(request.ExpectedPlanHash))
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.PlanMismatch,
                "Applying an archive install requires the approved plan hash.");
        }

        var plan = await PlanAsync(
                request.InstanceId,
                request.ArchivePath,
                request.Mappings,
                request.Choices,
                ct)
            .ConfigureAwait(false);
        if (!string.Equals(request.ExpectedPlanHash, plan.PlanHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.PlanMismatch,
                "The archive plan no longer matches the approved hash.");
        }
        if (!plan.CanApply)
        {
            var first = plan.Conflicts[0];
            throw new ContentCapabilityException(first.Kind, first.Message);
        }

        // A predictable staging name is a pre-plantable write target: a link already at that path
        // turns the trusted extraction root into a pointer outside the staging area. A fresh random
        // sibling removes the pre-plant, and the reparse check refuses a race that still created one.
        var stagingRoot = Path.GetFullPath(stagingDirectory);
        Directory.CreateDirectory(stagingRoot);
        var staging = Path.Combine(
            stagingRoot,
            "install-" + plan.PlanHash[..16] + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        if (new DirectoryInfo(staging).LinkTarget is not null
            || (File.GetAttributes(staging) & FileAttributes.ReparsePoint) != 0)
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.PathEscape,
                $"The staging directory '{staging}' is a symbolic link or reparse point.");
        }
        try
        {
            string snapshot;
            try
            {
                snapshot = await InstallerArchiveSnapshot.CopyAndVerifyAsync(
                        plan.ArchivePath,
                        staging,
                        plan.ArchiveSha256,
                        ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                throw new ContentCapabilityException(
                    ContentInstallErrorCodes.SourceMissing,
                    $"The archive '{plan.ArchivePath}' cannot be read: {exception.Message}");
            }

            var content = Path.Combine(staging, "content");
            Directory.CreateDirectory(content);
            try
            {
                await Archives.ExtractAsync(snapshot, content, ct: ct)
                    .ConfigureAwait(false);
            }
            catch (ArchiveUnsupportedException exception)
            {
                throw new ContentCapabilityException(
                    ContentInstallErrorCodes.UnsupportedFormat, exception.Message);
            }

            var desired = new List<ContentDeploymentFile>(plan.Files.Count);
            foreach (var file in plan.Files)
            {
                ct.ThrowIfCancellationRequested();
                string source;
                try
                {
                    source = PathSafety.CombineWithin(content, file.ArchivePath);
                }
                catch (PathSafetyException exception)
                {
                    throw new ContentCapabilityException(
                        ContentInstallErrorCodes.PathEscape, exception.Message);
                }
                if (!File.Exists(source) || new FileInfo(source).LinkTarget is not null)
                {
                    throw new ContentCapabilityException(
                        ContentInstallErrorCodes.SourceMissing,
                        $"The archive entry '{file.ArchivePath}' did not extract to a regular file.");
                }
                var size = new FileInfo(source).Length;
                var sha = await AtomicFile.Sha256Async(source, ct).ConfigureAwait(false);
                desired.Add(new ContentDeploymentFile(
                    "install:" + plan.ArchiveSha256 + ":" + file.Target.RootId + "/"
                        + file.Target.RelativePath,
                    file.Target,
                    source,
                    sha,
                    size));
            }

            var deploymentPlan = await engine.PlanAsync(
                    request.InstanceId,
                    desired,
                    ContentDeploymentMethods.Copy,
                    ct)
                .ConfigureAwait(false);
            var deployment = await engine.ApplyAsync(
                    request.InstanceId,
                    desired,
                    new ContentDeploymentRequest(
                        request.InstanceId,
                        Confirmed: true,
                        Method: ContentDeploymentMethods.Copy,
                        ExpectedPlanHash: deploymentPlan.PlanHash),
                    progress,
                    ct)
                .ConfigureAwait(false);
            return new ContentArchiveInstallResult(
                GameId,
                request.InstanceId,
                plan.PlanHash,
                desired.Count,
                deployment,
                plan.Warnings);
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                    Directory.Delete(staging, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A staging directory is rebuildable; a failed cleanup must not turn a committed
                // install into a failure. It is removed by the next plan's staging name.
            }
        }
    }

    private static void RequireInstanceId(string instanceId)
    {
        if (!PathSafety.TryFileStem(instanceId, 64, out var reason))
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.PathEscape,
                $"The instance id '{instanceId}' is not a safe state directory name: {reason}");
        }
    }

    private static List<NormalizedMapping> NormalizeMappings(
        IReadOnlyList<ContentArchiveMapping> mappings,
        ContentInstallChoices choices,
        List<ContentFileConflict> conflicts,
        List<string> warnings)
    {
        var normalized = new List<NormalizedMapping>(mappings.Count);
        foreach (var mapping in mappings)
        {
            if (string.IsNullOrWhiteSpace(mapping.RootId))
            {
                conflicts.Add(new ContentFileConflict(
                    new ContentFileTarget("root", mapping.TargetPrefix),
                    [],
                    ContentInstallErrorCodes.PathEscape,
                    "A mapping must name a declared root id."));
                continue;
            }
            if (!TryPrefix(mapping.ArchivePrefix, out var archivePrefix)
                || !TryPrefix(mapping.TargetPrefix, out var targetPrefix))
            {
                conflicts.Add(new ContentFileConflict(
                    new ContentFileTarget(mapping.RootId, mapping.TargetPrefix),
                    [],
                    ContentInstallErrorCodes.PathEscape,
                    "An archive or target mapping prefix is not a confined relative path."));
                continue;
            }
            if (mapping.ChoiceKey is { Length: > 0 } key)
            {
                var selected = choices.Get(key);
                if (selected is null
                    || (mapping.ChoiceValue is { Length: > 0 } value
                        && !string.Equals(selected, value, StringComparison.Ordinal)))
                {
                    conflicts.Add(new ContentFileConflict(
                        new ContentFileTarget(mapping.RootId, targetPrefix),
                        [],
                        ContentInstallErrorCodes.ChoiceRequired,
                        $"The mapping requires choice '{key}'"
                        + (mapping.ChoiceValue is { Length: > 0 }
                            ? $" to be '{mapping.ChoiceValue}'."
                            : ".")));
                    continue;
                }
            }
            normalized.Add(new NormalizedMapping(
                archivePrefix, targetPrefix, mapping.RootId));
        }
        if (normalized.Count == 0 && conflicts.Count == 0)
            warnings.Add("No mapping selected an archive prefix.");
        return normalized;
    }

    private static bool TryPrefix(string value, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            normalized = string.Empty;
            return true;
        }
        var trimmed = value.Trim().Trim('/').Replace('\\', '/');
        if (trimmed.Length == 0)
        {
            normalized = string.Empty;
            return true;
        }
        if (!PathSafety.TryRelative(trimmed, out normalized))
            return false;
        return true;
    }

    private static NormalizedMapping? Match(
        IReadOnlyList<NormalizedMapping> mappings,
        string path)
    {
        NormalizedMapping? best = null;
        foreach (var mapping in mappings)
        {
            if (!IsBelow(path, mapping.ArchivePrefix))
                continue;
            if (best is null || mapping.ArchivePrefix.Length > best.ArchivePrefix.Length)
                best = mapping;
        }
        return best;
    }

    private static bool IsBelow(string path, string prefix) =>
        prefix.Length == 0
        || path.Equals(prefix, StringComparison.Ordinal)
        || path.StartsWith(prefix + "/", StringComparison.Ordinal);

    private static string? Strip(string path, string prefix)
    {
        if (prefix.Length == 0)
            return path;
        if (path.Equals(prefix, StringComparison.Ordinal))
            return string.Empty;
        return path.StartsWith(prefix + "/", StringComparison.Ordinal)
            ? path[(prefix.Length + 1)..]
            : null;
    }

    private static void CheckFileVsFolder(
        IReadOnlyList<ContentArchiveFile> files,
        List<ContentFileConflict> conflicts)
    {
        var targets = files
            .Select(file => file.Target)
            .OrderBy(target => target.RootId, StringComparer.Ordinal)
            .ThenBy(target => target.RelativePath, StringComparer.Ordinal)
            .ToArray();
        for (var index = 1; index < targets.Length; index++)
        {
            var previous = targets[index - 1];
            var current = targets[index];
            if (string.Equals(previous.RootId, current.RootId, StringComparison.Ordinal)
                && current.RelativePath.StartsWith(
                    previous.RelativePath + "/", StringComparison.Ordinal))
            {
                conflicts.Add(new ContentFileConflict(
                    current,
                    [],
                    ContentInstallErrorCodes.FileVsFolder,
                    $"'{previous.RelativePath}' is both a file and a parent folder."));
            }
        }
    }

    private static string Hash(
        string gameId,
        string instanceId,
        string archiveSha,
        IReadOnlyList<ContentArchiveFile> files,
        IReadOnlyList<NormalizedMapping> mappings,
        IReadOnlyDictionary<string, string> choices)
    {
        var document = new
        {
            gameId,
            instanceId,
            archiveSha,
            files = files.Select(file => new
            {
                path = file.ArchivePath,
                rootId = file.Target.RootId,
                target = file.Target.RelativePath,
                size = file.Size,
            }),
            mappings = mappings.Select(mapping => new
            {
                archive = mapping.ArchivePrefix,
                target = mapping.TargetPrefix,
                rootId = mapping.RootId,
            }),
            choices,
        };
        return Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(document, CanonicalJson))));
    }

    private sealed record NormalizedMapping(
        string ArchivePrefix,
        string TargetPrefix,
        string RootId);
}

/// <summary>Copies an archive into a private staging directory while hashing the exact bytes,
/// then refuses when they no longer match the approved plan. Extraction reads only this snapshot,
/// so replacing the caller's path after the plan cannot substitute different bytes.</summary>
internal static class InstallerArchiveSnapshot
{
    internal static async Task<string> CopyAndVerifyAsync(
        string sourcePath,
        string destinationDirectory,
        string expectedSha256,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256))
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.PlanMismatch,
                "The approved archive plan has no archive digest.");
        }

        var snapshot = Path.Combine(destinationDirectory, "archive.snapshot");
        using var input = RegularFile.OpenRead(sourcePath);
        await using var output = new FileStream(
            snapshot,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            81920,
            FileOptions.Asynchronous);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var read = await input.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            if (read == 0)
                break;
            hash.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }
        await output.FlushAsync(ct).ConfigureAwait(false);

        var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
        if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.PlanMismatch,
                "The archive bytes no longer match the approved plan.");
        }

        return snapshot;
    }
}
