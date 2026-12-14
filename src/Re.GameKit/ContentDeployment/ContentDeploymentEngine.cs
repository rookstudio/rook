using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Re.Product;

namespace Re.GameKit;

/// <summary>Game-neutral deployment of a desired file set below declared roots.
///
/// The engine owns the mechanics a game should not reimplement: a durable ownership record, a pure
/// three-way plan, verified placement, a fsynced journal with its own recovery, a cross-process
/// lock and a backup area. It is trusted building-block code for a module, not a sandbox and not a
/// kernel feature: a game module calls it as a library and remains responsible for its own consent
/// wording and catalog. Recovery here is the engine's own and does not reuse the kernel journal,
/// because the module owns the effect.
///
/// Invariants: no operation removes a file whose bytes are not proven to be the deployment's; a
/// foreign or edited file is moved into the backup area first; a link is never written through; a
/// created target is verified by size and SHA-256; a malformed record or journal fails closed.</summary>
public sealed class ContentDeploymentEngine
{
    private readonly string _stateDirectory;
    private readonly ContentDeploymentLayout _layout;
    private readonly ContentDeploymentLimits _limits;
    private readonly Dictionary<string, string> _roots;
    private readonly List<(string RootId, string RelativePath)> _ignored;

    /// <summary>Creates an engine for one instance. <paramref name="stateDirectory"/> holds that
    /// instance's lock, journal, ownership record and backups; the layout's roots are normalized
    /// once and never changed afterwards.</summary>
    public ContentDeploymentEngine(string stateDirectory, ContentDeploymentLayout layout)
        : this(stateDirectory, layout, new ContentDeploymentLimits())
    {
    }

    internal ContentDeploymentEngine(
        string stateDirectory,
        ContentDeploymentLayout layout,
        ContentDeploymentLimits limits)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stateDirectory);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(layout.Roots);
        ArgumentNullException.ThrowIfNull(layout.IgnoredPrefixes);
        _stateDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stateDirectory));
        _layout = layout;
        _limits = limits;
        _roots = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var root in layout.Roots)
        {
            if (string.IsNullOrWhiteSpace(root.Id))
                throw new ArgumentException("A content root needs an id.", nameof(layout));
            if (!_roots.TryAdd(root.Id, NormalizeRoot(root.Path)))
            {
                throw new ArgumentException(
                    $"The content root id '{root.Id}' is declared twice.", nameof(layout));
            }
        }

        foreach (var (id, path) in _roots)
        {
            if (new DirectoryInfo(path).LinkTarget is not null)
            {
                throw new ArgumentException(
                    $"The content root '{id}' is a symbolic link; roots must be real folders.",
                    nameof(layout));
            }
            if (IsWithin(path, _stateDirectory) || IsWithin(_stateDirectory, path))
            {
                throw new ArgumentException(
                    $"The deployment state directory overlaps the content root '{id}'.",
                    nameof(layout));
            }
        }
        foreach (var left in _roots)
        {
            foreach (var right in _roots)
            {
                if (!string.Equals(left.Key, right.Key, StringComparison.Ordinal)
                    && IsWithin(left.Value, right.Value))
                {
                    throw new ArgumentException(
                        $"The content root '{left.Key}' contains the root '{right.Key}'.",
                        nameof(layout));
                }
            }
        }

        _ignored = [];
        foreach (var prefix in layout.IgnoredPrefixes)
        {
            if (!_roots.ContainsKey(prefix.RootId)
                || !PathSafety.TryRelative(prefix.RelativePath, out var normalized))
            {
                throw new ArgumentException(
                    $"The ignored prefix '{prefix.RelativePath}' is invalid.", nameof(layout));
            }
            _ignored.Add((prefix.RootId, normalized));
        }
    }

    /// <summary>Reads the record and the roots without writing. A shallow sweep respects the hash
    /// budget; <paramref name="deep"/> re-hashes every recorded target regardless of the budget.</summary>
    public async Task<ContentDeploymentState> InspectAsync(
        string instanceId, bool deep = false, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        var lockfile = ContentDeploymentStore.Read(_stateDirectory, instanceId);
        var proofs = deep
            ? null
            : lockfile.Files.ToDictionary(
                file => ScannedTree.Key(file.RootId, file.RelativePath),
                file => file,
                StringComparer.Ordinal);
        var scan = await ContentDeploymentScanner
            .ScanAsync(
                _roots, _ignored, _limits, RequiredHashes(lockfile), deep, proofs, ct)
            .ConfigureAwait(false);
        return InspectState(instanceId, lockfile, scan);
    }

    /// <summary>Recovers one interrupted apply or purge under the instance lock. It never applies a
    /// desired set; a launched game must never see a journal whose effects are half committed.</summary>
    public async Task<ContentDeploymentRecovery> RecoverAsync(
        string instanceId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        using var handle = await AcquireLockAsync(ct).ConfigureAwait(false);
        var lockfile = ContentDeploymentStore.Read(_stateDirectory, instanceId);
        return Recover(lockfile);
    }

    /// <summary>Forgets one instance's ownership record, journal and backups under the engine
    /// lock. Recovery runs first; a journal that cannot be recovered refuses the forget so an
    /// instance id cannot be reused while its files are half committed.</summary>
    public async Task<bool> ForgetAsync(string instanceId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        using var handle = await AcquireLockAsync(ct).ConfigureAwait(false);
        var lockfile = ContentDeploymentStore.Read(_stateDirectory, instanceId);
        var hadState = lockfile.Files.Count > 0
            || lockfile.Backups.Count > 0
            || lockfile.Directories.Count > 0
            || Directory.Exists(Path.Combine(_stateDirectory, ContentDeploymentStore.BackupDirectory));
        _ = Recover(lockfile);
        ContentDeploymentStore.Write(_stateDirectory, lockfile, delete: true);
        ContentDeploymentJournal.TryDelete(
            Path.Combine(_stateDirectory, ContentDeploymentStore.JournalName));
        TryDeleteDirectory(Path.Combine(_stateDirectory, ContentDeploymentStore.BackupDirectory));
        return hadState;
    }

    /// <summary>Adopts existing files into the ownership record without touching their bytes.
    /// Each adopted target is recorded with <see cref="ContentDeploymentOrigins.External"/>, so a
    /// later desired set that does not name it preserves it instead of removing or backing it up.
    /// The write is one atomic lockfile replacement; there is no file effect to journal.</summary>
    public async Task<ContentDeploymentIngestResult> IngestAsync(
        string instanceId,
        ContentDeploymentIngestRequest request,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Confirmed)
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.ConsentRequired,
                "The caller did not confirm adopting external files.");
        }
        if (!string.Equals(request.InstanceId, instanceId, StringComparison.Ordinal))
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.PlanMismatch,
                "The request names a different instance than the call.");
        }
        if (request.Targets is not { Count: > 0 })
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.PlanMismatch,
                "No targets were supplied for adoption.");
        }

        using var handle = await AcquireLockAsync(ct).ConfigureAwait(false);
        var lockfile = ContentDeploymentStore.Read(_stateDirectory, instanceId);
        _ = Recover(lockfile);
        var files = lockfile.Files.ToList();
        var warnings = new List<string>();
        var adopted = 0;
        var missing = 0;
        var folded = new Dictionary<string, ContentLockedFile>(StringComparer.Ordinal);
        foreach (var file in files)
            folded[Fold(file.RootId, file.RelativePath)] = file;

        foreach (var item in request.Targets)
        {
            ct.ThrowIfCancellationRequested();
            var target = item.Target;
            if (IsIgnored(target.RootId, target.RelativePath))
            {
                warnings.Add(
                    $"The target '{target.RootId}/{target.RelativePath}' is below an ignored prefix "
                    + "and is left to the game.");
                missing++;
                continue;
            }

            string path;
            try
            {
                path = TargetPath(target);
                if (PathSafety.TryRelative(target.RelativePath, out var relative)
                    && !string.Equals(relative, target.RelativePath, StringComparison.Ordinal))
                {
                    throw new ContentCapabilityException(
                        ContentDeploymentErrorCodes.PathEscape,
                        $"The target '{target.RelativePath}' is not a confined relative path.");
                }
                ContentDeploymentExecutor.EnsureNoSymlinkParents(path, _roots[target.RootId]);
            }
            catch (ContentCapabilityException exception)
            {
                warnings.Add(
                    $"The target '{target.RootId}/{target.RelativePath}' cannot be adopted: "
                    + exception.Message);
                missing++;
                continue;
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
                warnings.Add(
                    $"The target '{target.RootId}/{target.RelativePath}' cannot be read: "
                    + exception.Message);
                missing++;
                continue;
            }

            FileInfo info;
            try
            {
                info = new FileInfo(path);
                if (!info.Exists || info.LinkTarget is not null)
                {
                    warnings.Add(
                        $"The target '{target.RootId}/{target.RelativePath}' is not a regular file "
                        + "and was not adopted.");
                    missing++;
                    continue;
                }
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException or ArgumentException)
            {
                warnings.Add(
                    $"The target '{target.RootId}/{target.RelativePath}' cannot be read: "
                    + exception.Message);
                missing++;
                continue;
            }

            string sha;
            long size;
            DateTimeOffset modified;
            try
            {
                sha = await AtomicFile.Sha256Async(path, ct).ConfigureAwait(false);
                size = info.Length;
                modified = info.LastWriteTimeUtc;
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
                warnings.Add(
                    $"The target '{target.RootId}/{target.RelativePath}' cannot be hashed: "
                    + exception.Message);
                missing++;
                continue;
            }

            var key = Fold(target.RootId, target.RelativePath);
            if (folded.TryGetValue(key, out var existing)
                && string.Equals(existing.Origin, ContentDeploymentOrigins.Game, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add(
                    $"The target '{target.RootId}/{target.RelativePath}' is a baseline game file "
                    + "and was not adopted.");
                missing++;
                continue;
            }
            if (folded.TryGetValue(key, out existing)
                && !string.Equals(existing.RelativePath, target.RelativePath, StringComparison.Ordinal)
                && UsesCaseInsensitiveFileSystem())
            {
                warnings.Add(
                    $"The target '{target.RootId}/{target.RelativePath}' collides by case with "
                    + $"'{existing.RelativePath}' and was not adopted.");
                missing++;
                continue;
            }

            var entryId = string.IsNullOrWhiteSpace(item.EntryId)
                ? $"external:{target.RootId}:{target.RelativePath}"
                : item.EntryId!;
            var record = new ContentLockedFile(
                entryId,
                target.RootId,
                target.RelativePath,
                sha.ToLowerInvariant(),
                size,
                modified,
                ContentDeploymentOrigins.External);
            var index = files.FindIndex(file =>
                string.Equals(file.RootId, target.RootId, StringComparison.Ordinal)
                && string.Equals(file.RelativePath, target.RelativePath, StringComparison.Ordinal));
            if (index >= 0)
                files[index] = record;
            else
                files.Add(record);
            folded[key] = record;
            adopted++;
        }

        if (adopted == 0)
        {
            return new ContentDeploymentIngestResult(
                false, string.Empty, ContentDeploymentStore.Revision(lockfile.Files),
                0, missing, warnings);
        }

        var revision = ContentDeploymentStore.Revision(files);
        var operationId = "ingest-" + revision[..16];
        var updated = lockfile with
        {
            Files = files,
            OperationId = operationId,
        };
        var written = ContentDeploymentStore.Write(_stateDirectory, updated);
        return new ContentDeploymentIngestResult(
            true, operationId, written, adopted, missing, warnings);
    }

    /// <summary>Previews the operations an apply with the same arguments would run. The plan hash
    /// depends only on the instance, method and ordered operations, so planning twice for the same
    /// inputs yields the same hash and an apply can be pinned to it.</summary>
    public async Task<ContentDeploymentPlan> PlanAsync(
        string instanceId,
        IReadOnlyList<ContentDeploymentFile> desired,
        string method = ContentDeploymentMethods.Auto,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ArgumentNullException.ThrowIfNull(desired);
        var (resolved, _) = ResolveMethod(method);
        var lockfile = ContentDeploymentStore.Read(_stateDirectory, instanceId);
        var scan = await ContentDeploymentScanner
            .ScanAsync(
                _roots,
                _ignored,
                _limits,
                RequiredHashes(lockfile),
                true,
                ct: ct)
            .ConfigureAwait(false);
        var data = BuildPlanData(instanceId, desired, lockfile, scan, resolved);
        return BuildPlan(instanceId, resolved, data);
    }

    /// <summary>Applies a consented, pinned plan. Refusals surface as
    /// <see cref="ContentCapabilityException"/> with a <see cref="ContentDeploymentErrorCodes"/>
    /// value before any effect. A failure or cancellation rolls the executed steps back; if the
    /// rollback itself fails the journal is left for the next run and the refusal names it.</summary>
    public async Task<ContentDeploymentResult> ApplyAsync(
        string instanceId,
        IReadOnlyList<ContentDeploymentFile> desired,
        ContentDeploymentRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ArgumentNullException.ThrowIfNull(desired);
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Confirmed)
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.ConsentRequired,
                "The caller did not confirm the deployment.");
        }
        if (!string.Equals(request.InstanceId, instanceId, StringComparison.Ordinal))
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.PlanMismatch,
                "The request names a different instance than the call.");
        }
        if (string.IsNullOrWhiteSpace(request.ExpectedPlanHash))
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.PlanMismatch,
                "The request must carry the approved plan hash.");
        }

        var (resolved, autoFallback) = ResolveMethod(request.Method);
        using var handle = await AcquireLockAsync(ct).ConfigureAwait(false);
        var lockfile = ContentDeploymentStore.Read(_stateDirectory, instanceId);
        _ = Recover(lockfile);
        var scan = await ContentDeploymentScanner
            .ScanAsync(
                _roots,
                _ignored,
                _limits,
                RequiredHashes(lockfile),
                true,
                ct: ct)
            .ConfigureAwait(false);
        var data = BuildPlanData(instanceId, desired, lockfile, scan, resolved);
        var planHash = ContentDeploymentPlanner.Hash(instanceId, resolved, data.Operations);
        // A plan hash names the decision; an attempt id names this run. Backups and the journal
        // are keyed by the attempt so a retried identical plan never collides with old backups.
        var operationId = ContentDeploymentPlanner.AttemptId(planHash);
        if (!string.Equals(request.ExpectedPlanHash, planHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.PlanMismatch,
                "The desired set no longer produces the approved plan.");
        }
        ThrowFirstConflict(data.Conflicts);

        if (data.Operations.Count == 0)
        {
            var revision = WriteRecord(
                instanceId, resolved, lockfile, data, [], operationId, []);
            return new ContentDeploymentResult(
                true, operationId, revision, 0, 0, 0, data.Warnings);
        }

        var targetRevision = ContentDeploymentStore.Revision(data.Accepted);
        var journal = ContentDeploymentJournal.Create(
            _stateDirectory, operationId, planHash, data.Operations.Count, targetRevision);
        var executor = new ContentDeploymentExecutor(
            _roots, _stateDirectory, journal, operationId, resolved, autoFallback, data.Accepted);
        var execution = await executor
            .ExecuteAsync(data.Operations, progress, ct)
            .ConfigureAwait(false);

        // The record is written before the close marker. A crash between the two leaves the new
        // record with the old content; recovery then removes the uncommitted content and the next
        // apply relinks it, which Inspect reports as Missing. A close marker therefore always means
        // "the record already names these files".
        ContentDeploymentFaults.Reach("effects-before-record");
        var appliedRevision = WriteRecord(
            instanceId,
            resolved,
            lockfile,
            data,
            execution.Backups,
            operationId,
            execution.CreatedFolders);
        ContentDeploymentFaults.Reach("record-before-close");
        journal.Close();
        ContentDeploymentFaults.Reach("close-before-delete");
        journal.Delete();
        CleanupUndo(operationId);
        return new ContentDeploymentResult(
            true,
            operationId,
            appliedRevision,
            execution.Linked,
            execution.BackedUp,
            execution.Removed,
            data.Warnings);
    }

    /// <summary>Removes what the record owns. An edited target is backed up, never deleted in
    /// place; recorded backups are restored where the target is now absent. A missing record is an
    /// empty, successful purge.</summary>
    public async Task<ContentDeploymentResult> PurgeAsync(
        string instanceId,
        ContentDeploymentPurgeRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Confirmed)
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.ConsentRequired,
                "The caller did not confirm the purge.");
        }
        if (!string.Equals(request.InstanceId, instanceId, StringComparison.Ordinal))
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.PlanMismatch,
                "The request names a different instance than the call.");
        }

        using var handle = await AcquireLockAsync(ct).ConfigureAwait(false);
        var lockfile = ContentDeploymentStore.Read(_stateDirectory, instanceId);
        Recover(lockfile);
        if (lockfile.Files.Count == 0
            && lockfile.Backups.Count == 0
            && lockfile.Directories.Count == 0)
        {
            ContentDeploymentStore.Write(_stateDirectory, lockfile, delete: true);
            return new ContentDeploymentResult(
                true, EmptyOperationId(instanceId), null, 0, 0, 0, []);
        }

        var method = ResolvePurgeMethod(lockfile.Method);
        var scan = await ContentDeploymentScanner
            .ScanAsync(_roots, _ignored, _limits, RequiredHashes(lockfile), true, ct: ct)
            .ConfigureAwait(false);
        var empty = Array.Empty<ContentDeploymentFile>();
        var data = BuildPlanData(instanceId, empty, lockfile, scan, method);
        ThrowFirstConflict(data.Conflicts);
        var operations = data.Operations.ToList();
        var warnings = data.Warnings.ToList();
        if (request.Force)
            operations = AddForcedBackups(operations, lockfile, scan);
        var planHash = ContentDeploymentPlanner.Hash(instanceId, method, operations);
        var operationId = ContentDeploymentPlanner.AttemptId(planHash);

        var execution = new DeploymentExecution(0, 0, 0, [], []);
        ContentDeploymentJournal? journal = null;
        if (operations.Count > 0)
        {
            journal = ContentDeploymentJournal.Create(
                _stateDirectory,
                operationId,
                planHash,
                operations.Count,
                ContentDeploymentStore.Revision(empty));
            var executor = new ContentDeploymentExecutor(
                _roots, _stateDirectory, journal, operationId, method, true, empty);
            execution = await executor
                .ExecuteAsync(operations, progress, ct)
                .ConfigureAwait(false);
        }

        // Restoring a previous backup moves bytes back to a path the purge may have just
        // journaled. If that happens before the commit point, a crash leaves both the undo copy
        // and the restored target; rollback cannot tell the restored bytes from a foreign edit and
        // refuses the journal forever. Record every restorable backup first so a post-commit crash
        // still leaves it discoverable, commit, then restore.
        var restorable = new List<ContentLockedBackup>();
        foreach (var backup in lockfile.Backups)
        {
            var backupFull = ContentDeploymentStore.BackupFull(_stateDirectory, backup.BackupPath);
            if (ContentDeploymentExecutor.PathExists(backupFull))
            {
                restorable.Add(backup);
            }
            else
            {
                warnings.Add(
                    $"The backup '{backup.BackupPath}' for '{backup.RelativePath}' is missing.");
            }
        }
        var preserved = restorable.Concat(execution.Backups).ToList();
        if (preserved.Count > 0)
        {
            WritePurgeManifest(operationId, instanceId, preserved);
            warnings.Add(
                "Preserved files are recorded at "
                + $"'{Path.Combine(ContentDeploymentStore.BackupDirectory, operationId, "manifest.json")}'.");
        }

        // Deleting the ownership record is the purge's commit point. The journal must outlive it:
        // recovery compares the journal's empty revision with the record, so a crash before this
        // line rolls the effects back, while a crash after it completes the purge.
        ContentDeploymentFaults.Reach("purge-record-before-close");
        ContentDeploymentStore.Write(_stateDirectory, lockfile, delete: true);
        if (journal is not null)
        {
            ContentDeploymentFaults.Reach("purge-close-before-delete");
            journal.Close();
            journal.Delete();
            CleanupUndo(operationId);
        }

        var (restoreWarnings, remaining) = RestoreBackups(restorable);
        warnings.AddRange(restoreWarnings);
        if (preserved.Count > 0)
        {
            // Rewrite the manifest with the entries whose bytes are still in the backup area.
            // Restored entries have returned to their targets; failed or tampered entries stay
            // named so they remain discoverable after the ownership record is gone.
            var stillPreserved = remaining.Concat(execution.Backups).ToList();
            WritePurgeManifest(operationId, instanceId, stillPreserved);
        }
        RemoveEmptyDirectories(lockfile.Directories);
        return new ContentDeploymentResult(
            true,
            operationId,
            null,
            execution.Linked,
            execution.BackedUp,
            execution.Removed,
            warnings);
    }

    private ContentDeploymentPlan BuildPlan(
        string instanceId,
        string method,
        DeploymentPlanData data)
    {
        var planHash = ContentDeploymentPlanner.Hash(instanceId, method, data.Operations);
        var operationId = ContentDeploymentPlanner.OperationId(planHash);
        return new ContentDeploymentPlan(
            instanceId,
            operationId,
            planHash,
            method,
            data.Conflicts.All(conflict => !conflict.Blocking),
            data.Operations,
            data.Conflicts,
            data.Warnings);
    }

    private DeploymentPlanData BuildPlanData(
        string instanceId,
        IReadOnlyList<ContentDeploymentFile> desired,
        ContentDeploymentLockfile lockfile,
        ScannedTree scan,
        string method)
    {
        var data = ContentDeploymentPlanner.Plan(
            instanceId,
            desired,
            lockfile,
            scan,
            _roots,
            _ignored,
            _layout.CaseInsensitive ?? UsesCaseInsensitiveFileSystem(),
            _layout.FileConflictPolicy,
            _limits.MaxUntracked,
            _limits.MaxHashedFiles);

        var conflicts = data.Conflicts.ToList();
        var needed = data.Operations
            .Where(operation => operation.Kind is ContentDeploymentOperationKinds.Link
                or ContentDeploymentOperationKinds.Write)
            .Select(operation => ScannedTree.Key(
                operation.Target.RootId, operation.Target.RelativePath))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var file in data.Accepted)
        {
            if (!needed.Contains(ScannedTree.Key(
                file.Target.RootId, file.Target.RelativePath)))
            {
                // An unchanged file needs no source; a removed source must not block a plan that
                // does not read it.
                continue;
            }
            if (!Path.IsPathFullyQualified(file.SourcePath))
            {
                conflicts.Add(new ContentFileConflict(
                    file.Target,
                    [file.EntryId],
                    ContentDeploymentErrorCodes.SourceMissing,
                    $"The source '{file.SourcePath}' is not absolute."));
                continue;
            }
            FileInfo source;
            try
            {
                source = new FileInfo(file.SourcePath);
                if (!source.Exists || source.LinkTarget is not null)
                {
                    conflicts.Add(new ContentFileConflict(
                        file.Target,
                        [file.EntryId],
                        ContentDeploymentErrorCodes.SourceMissing,
                        $"The source '{file.SourcePath}' is not a regular file."));
                    continue;
                }
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException)
            {
                conflicts.Add(new ContentFileConflict(
                    file.Target,
                    [file.EntryId],
                    ContentDeploymentErrorCodes.SourceMissing,
                    $"The source '{file.SourcePath}' cannot be read: {exception.Message}"));
                continue;
            }
            if (source.Length != file.Size)
            {
                conflicts.Add(new ContentFileConflict(
                    file.Target,
                    [file.EntryId],
                    ContentDeploymentErrorCodes.HashMismatch,
                    $"The source '{file.SourcePath}' does not have the declared size."));
            }
        }

        if (conflicts.Count == data.Conflicts.Count)
            return data;
        return new DeploymentPlanData(data.Operations, conflicts, data.Warnings, data.Accepted);
    }

    private ContentDeploymentState InspectState(
        string instanceId,
        ContentDeploymentLockfile lockfile,
        ScannedTree scan)
    {
        var warnings = new List<string>(scan.Warnings);
        var conflicts = new List<ContentFileConflict>();
        var files = new List<ContentFileState>();
        var locked = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in lockfile.Files)
        {
            var key = ScannedTree.Key(record.RootId, record.RelativePath);
            locked.Add(key);
            var target = new ContentFileTarget(record.RootId, record.RelativePath);
            if (string.Equals(record.Origin, "game", StringComparison.OrdinalIgnoreCase))
            {
                files.Add(new ContentFileState(
                    target,
                    record.EntryId,
                    ContentDeploymentStates.GameFile,
                    null,
                    record.Sha256,
                    "A baseline game file; the engine does not mutate it."));
                continue;
            }
            if (IsIgnored(record.RootId, record.RelativePath))
            {
                // The scanner skips ignored paths, so absence here means the game owns the
                // prefix, not that the file vanished.
                files.Add(new ContentFileState(
                    target,
                    record.EntryId,
                    ContentDeploymentStates.Ignored,
                    null,
                    record.Sha256,
                    "The path is below an ignored prefix and is left to the game."));
                continue;
            }
            if (!scan.Files.TryGetValue(key, out var disk))
            {
                if (scan.UnderUnreadableDirectory(record.RootId, record.RelativePath))
                {
                    warnings.Add(
                        $"The file '{record.RelativePath}' could not be read; it is not reported "
                        + "as missing.");
                    files.Add(new ContentFileState(
                        target, record.EntryId, ContentDeploymentStates.Unhashed, null,
                        record.Sha256));
                }
                else
                {
                    files.Add(new ContentFileState(
                        target, record.EntryId, ContentDeploymentStates.Missing, null,
                        record.Sha256));
                }
                continue;
            }

            if (disk.Unreadable)
            {
                warnings.Add($"The file '{record.RelativePath}' could not be read.");
                files.Add(new ContentFileState(
                    target, record.EntryId, ContentDeploymentStates.Unhashed, null,
                    record.Sha256, disk.Detail));
                continue;
            }

            if (string.Equals(
                    record.Origin,
                    ContentDeploymentOrigins.External,
                    StringComparison.OrdinalIgnoreCase))
            {
                files.Add(new ContentFileState(
                    target,
                    record.EntryId,
                    ContentDeploymentStates.External,
                    disk.Sha256,
                    record.Sha256,
                    "Adopted external bytes; a desired set does not remove them."));
                continue;
            }

            var state = StateOf(record, disk);
            files.Add(new ContentFileState(
                target, record.EntryId, state, disk.Sha256, record.Sha256));
        }

        var untracked = 0;
        foreach (var disk in scan.Files.Values
                     .Where(file => !locked.Contains(
                         ScannedTree.Key(file.RootId, file.RelativePath)))
                     .OrderBy(file => file.RootId, StringComparer.Ordinal)
                     .ThenBy(file => file.RelativePath, StringComparer.Ordinal))
        {
            if (IsIgnored(disk.RootId, disk.RelativePath))
                continue;
            if (untracked >= _limits.MaxUntracked)
            {
                warnings.Add(
                    $"Inspection reports the first {_limits.MaxUntracked} untracked files.");
                break;
            }
            untracked++;
            files.Add(new ContentFileState(
                new ContentFileTarget(disk.RootId, disk.RelativePath),
                null,
                ContentDeploymentStates.Untracked,
                disk.Sha256,
                null));
        }

        if (_layout.CaseInsensitive ?? UsesCaseInsensitiveFileSystem())
            DetectCaseCollisions(scan, conflicts);

        files.Sort((left, right) =>
        {
            var byRoot = string.CompareOrdinal(left.Target.RootId, right.Target.RootId);
            return byRoot != 0
                ? byRoot
                : string.CompareOrdinal(left.Target.RelativePath, right.Target.RelativePath);
        });

        return new ContentDeploymentState(
            instanceId,
            lockfile.Files.Count == 0
                ? null
                : ContentDeploymentStore.Revision(lockfile.Files),
            lockfile.Files.Count == 0 ? null : lockfile.Method,
            files,
            conflicts,
            warnings);
    }

    private static string StateOf(ContentLockedFile record, ScannedFile disk)
    {
        if (disk.Sha256 is { Length: > 0 } actual)
        {
            return string.Equals(actual, record.Sha256, StringComparison.OrdinalIgnoreCase)
                ? ContentDeploymentStates.Deployed
                : ContentDeploymentStates.Modified;
        }
        // Without a digest the record cannot prove what the bytes are; a shallow inspection says
        // so honestly instead of claiming the metadata equivalence is byte evidence.
        return ContentDeploymentStates.Unhashed;
    }

    private void DetectCaseCollisions(
        ScannedTree scan,
        List<ContentFileConflict> conflicts)
    {
        var folded = new Dictionary<string, ScannedFile>(StringComparer.Ordinal);
        foreach (var file in scan.Files.Values)
        {
            var key = file.RootId + "\0" + file.RelativePath.ToLowerInvariant();
            if (folded.TryGetValue(key, out var clash))
            {
                conflicts.Add(new ContentFileConflict(
                    new ContentFileTarget(file.RootId, file.RelativePath),
                    [],
                    ContentDeploymentErrorCodes.CaseCollision,
                    $"'{clash.RelativePath}' and '{file.RelativePath}' differ only by case."));
            }
            else
            {
                folded[key] = file;
            }
        }
    }

    private string WriteRecord(
        string instanceId,
        string method,
        ContentDeploymentLockfile lockfile,
        DeploymentPlanData data,
        IReadOnlyList<ContentLockedBackup> added,
        string operationId,
        IReadOnlyList<string> createdFolders)
    {
        var files = new List<ContentLockedFile>(data.Accepted.Count);
        foreach (var file in data.Accepted)
        {
            var target = TargetPath(file.Target);
            DateTimeOffset modified;
            try
            {
                modified = new FileInfo(target).LastWriteTimeUtc;
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
                throw new ContentCapabilityException(
                    ContentDeploymentErrorCodes.HashMismatch,
                    $"'{target}' cannot be recorded: {exception.Message}");
            }
            files.Add(new ContentLockedFile(
                file.EntryId,
                file.Target.RootId,
                file.Target.RelativePath,
                file.Sha256.ToLowerInvariant(),
                file.Size,
                modified,
                file.Origin));
        }

        var backups = lockfile.Backups.ToList();
        foreach (var backup in added)
        {
            var index = backups.FindIndex(existing =>
                string.Equals(existing.RootId, backup.RootId, StringComparison.Ordinal)
                && string.Equals(
                    existing.RelativePath, backup.RelativePath, StringComparison.Ordinal));
            if (index >= 0)
                backups[index] = backup;
            else
                backups.Add(backup);
        }

        var directories = lockfile.Directories.ToList();
        foreach (var folder in createdFolders)
        {
            foreach (var (rootId, root) in _roots)
            {
                var relative = Path.GetRelativePath(root, folder);
                if (relative == "." || relative.StartsWith("..", StringComparison.Ordinal)
                    || Path.IsPathRooted(relative))
                {
                    continue;
                }
                var normalized = relative.Replace(Path.DirectorySeparatorChar, '/');
                if (!directories.Any(directory =>
                    string.Equals(directory.RootId, rootId, StringComparison.Ordinal)
                    && string.Equals(
                        directory.RelativePath, normalized, StringComparison.Ordinal)))
                {
                    directories.Add(new ContentLockedDirectory(rootId, normalized));
                }
                break;
            }
        }

        return ContentDeploymentStore.Write(
            _stateDirectory,
            new ContentDeploymentLockfile(
                ContentDeploymentLockfile.SchemaVersion,
                instanceId,
                method,
                files,
                backups)
            {
                OperationId = operationId,
                Directories = directories,
            });
    }

    /// <summary>Adds a backup for an owned target the normal plan did not cover. Forced purge never
    /// looks at an untracked file: the ownership record, not the disk, decides what may be touched.
    /// A file the record names is moved into the backup area, never deleted in place.</summary>
    private List<ContentOperation> AddForcedBackups(
        List<ContentOperation> operations,
        ContentDeploymentLockfile lockfile,
        ScannedTree scan)
    {
        var covered = operations
            .Select(operation => ScannedTree.Key(
                operation.Target.RootId, operation.Target.RelativePath))
            .ToHashSet(StringComparer.Ordinal);
        var forced = new List<ContentOperation>();
        foreach (var file in lockfile.Files
                     .OrderBy(file => file.RootId, StringComparer.Ordinal)
                     .ThenBy(file => file.RelativePath, StringComparer.Ordinal))
        {
            var key = ScannedTree.Key(file.RootId, file.RelativePath);
            if (covered.Contains(key)
                || IsIgnored(file.RootId, file.RelativePath)
                || string.Equals(file.Origin, "game", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (!scan.Files.ContainsKey(key))
                continue;
            forced.Add(new ContentOperation(
                ContentDeploymentOperationKinds.Backup,
                new ContentFileTarget(file.RootId, file.RelativePath),
                file.EntryId,
                "force",
                null));
        }
        if (forced.Count == 0)
            return operations;
        return [.. forced, .. operations];
    }

    private (List<string> Warnings, List<ContentLockedBackup> Remaining) RestoreBackups(
        IReadOnlyList<ContentLockedBackup> backups)
    {
        var warnings = new List<string>();
        var remaining = new List<ContentLockedBackup>();
        for (var index = backups.Count - 1; index >= 0; index--)
        {
            var backup = backups[index];
            var backupFull = ContentDeploymentStore.BackupFull(
                _stateDirectory, backup.BackupPath);
            if (!ContentDeploymentExecutor.PathExists(backupFull))
            {
                warnings.Add(
                    $"The backup '{backup.BackupPath}' for '{backup.RelativePath}' is missing.");
                continue;
            }
            string target;
            try
            {
                target = TargetPath(
                    new ContentFileTarget(backup.RootId, backup.RelativePath));
            }
            catch (ContentCapabilityException exception)
            {
                warnings.Add(
                    $"The backup for '{backup.RelativePath}' cannot be restored: "
                    + $"{exception.Message} Its bytes remain at '{backup.BackupPath}'.");
                remaining.Add(backup);
                continue;
            }
            if (ContentDeploymentExecutor.PathExists(target))
            {
                warnings.Add(
                    $"The backup for '{backup.RelativePath}' is kept because the target exists. "
                    + $"Its bytes remain at '{backup.BackupPath}'.");
                remaining.Add(backup);
                continue;
            }
            try
            {
                var root = _roots[backup.RootId];
                ContentDeploymentExecutor.EnsureNoSymlinkParents(target, root);
                VerifyBackupIntegrity(backup, backupFull);
                ContentDeploymentExecutor.EnsureDirectorySafe(Path.GetDirectoryName(target)!, root);
                ContentDeploymentExecutor.MovePath(backupFull, target, _stateDirectory, root);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ContentCapabilityException)
            {
                warnings.Add(
                    $"The backup for '{backup.RelativePath}' could not be restored: "
                    + $"{exception.Message} Its bytes remain at '{backup.BackupPath}'.");
                remaining.Add(backup);
            }
        }
        return (warnings, remaining);
    }

    /// <summary>Fails closed when a backup has no recorded fingerprint (a record from an older
    /// build) or when its bytes no longer match the size and SHA-256 captured when it was made.
    /// The preserved bytes are never moved over a target after a mismatch.</summary>
    private static void VerifyBackupIntegrity(
        ContentLockedBackup backup,
        string backupFull)
    {
        if (backup.Sha256 is not { Length: 64 })
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.JournalInvalid,
                $"The backup '{backup.BackupPath}' has no recorded digest and cannot be verified.");
        }
        var actual = ContentBackupIntegrity.Capture(backupFull);
        if (!ContentBackupIntegrity.Matches(backup, actual))
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.JournalInvalid,
                $"The backup '{backup.BackupPath}' failed its integrity check: recorded "
                + $"{backup.Size} bytes / {backup.Sha256}, found {actual.Size} bytes / "
                + $"{actual.Sha256}.");
        }
    }

    /// <summary>Removes folders the deployment created when purge leaves them empty. A non-empty
    /// folder is never touched; ownership records a path, not a recursive delete.</summary>
    private void RemoveEmptyDirectories(IReadOnlyList<ContentLockedDirectory> directories)
    {
        foreach (var directory in directories
            .OrderByDescending(item => item.RelativePath.Count(character => character == '/')))
        {
            try
            {
                var root = _roots[directory.RootId];
                var path = TargetPath(
                    new ContentFileTarget(directory.RootId, directory.RelativePath));
                ContentDeploymentExecutor.EnsureNoSymlinkParents(path, root);
                _ = ConfinedPaths.TryDeleteEmptyDirectory(root, path);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ContentCapabilityException)
            {
                // A folder that became non-empty or unreadable stays; it is not a file claim.
            }
        }
    }

    /// <summary>Deletes the rollback-only copies of a committed run. A persistent backup created
    /// by the plan keeps its numbered path; only the <c>undo-</c> copies are scratch.</summary>
    private void CleanupUndo(string operationId)
    {
        var directory = Path.Combine(
            _stateDirectory, ContentDeploymentStore.BackupDirectory, operationId);
        if (!Directory.Exists(directory))
            return;
        foreach (var path in Directory.GetFiles(directory, "undo-*"))
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
                // A leftover undo copy is inert; it is never presented as a backup.
            }
        }
    }

    /// <summary>Records where a purge put a preserved file. The ownership record is deleted by a
    /// purge, so without this manifest an edited or forced-out file would be unreachable.</summary>
    private void WritePurgeManifest(
        string operationId,
        string instanceId,
        IReadOnlyList<ContentLockedBackup> backups)
    {
        var directory = Path.Combine(
            _stateDirectory, ContentDeploymentStore.BackupDirectory, operationId);
        Directory.CreateDirectory(directory);
        AtomicFile.WriteJson(
            Path.Combine(directory, "manifest.json"),
            new PurgeManifest(instanceId, backups));
    }

    private sealed record PurgeManifest(
        string InstanceId,
        IReadOnlyList<ContentLockedBackup> Backups);

    private ContentDeploymentRecovery Recover(ContentDeploymentLockfile lockfile)
    {
        var parsed = ContentDeploymentJournal.Read(_stateDirectory);
        if (parsed is null)
        {
            return new ContentDeploymentRecovery(
                lockfile.InstanceId, false, null, ContentDeploymentRecoveryOutcomes.None, []);
        }
        if (parsed.Closed)
        {
            // The run reached its close record after the ownership record was written: the effects
            // are committed and the record is authoritative.
            ContentDeploymentJournal.TryDelete(
                Path.Combine(_stateDirectory, ContentDeploymentStore.JournalName));
            CleanupUndo(parsed.OperationId);
            return new ContentDeploymentRecovery(
                lockfile.InstanceId, true, parsed.OperationId,
                ContentDeploymentRecoveryOutcomes.Committed, []);
        }

        var recordRevision = ContentDeploymentStore.Revision(lockfile.Files);
        var revisionMatches = parsed.Revision is { Length: > 0 } revision
            && string.Equals(revision, recordRevision, StringComparison.OrdinalIgnoreCase);
        // An ownership revision alone is not proof: a retry that relinks an accepted set keeps the
        // same revision. The operation id distinguishes a record written by this attempt from the
        // record that was already there when the attempt started.
        var recordWrittenByThisAttempt = revisionMatches
            && parsed.OperationId is { Length: > 0 } operationId
            && string.Equals(lockfile.OperationId, operationId, StringComparison.Ordinal);
        // Purge deletes the ownership record before closing its journal. An empty record is the
        // only remaining evidence that the delete happened; the journal revision is the hash of
        // an empty file set, not the old set.
        var purgeRecordDeleted = lockfile.Files.Count == 0
            && lockfile.Backups.Count == 0
            && lockfile.Directories.Count == 0
            && revisionMatches
            && string.Equals(
                parsed.Revision,
                ContentDeploymentStore.Revision(Array.Empty<ContentLockedFile>()),
                StringComparison.OrdinalIgnoreCase);
        if (recordWrittenByThisAttempt || purgeRecordDeleted)
        {
            // The record was written (or deliberately deleted) and only the close marker is
            // missing. Rolling back now would un-own files the record names; complete the commit.
            ContentDeploymentJournal.TryDelete(
                Path.Combine(_stateDirectory, ContentDeploymentStore.JournalName));
            CleanupUndo(parsed.OperationId);
            return new ContentDeploymentRecovery(
                lockfile.InstanceId, true, parsed.OperationId,
                ContentDeploymentRecoveryOutcomes.Committed, []);
        }
        try
        {
            ContentDeploymentExecutor.Undo(
                _roots, _stateDirectory, parsed.Entries, parsed.Done, parsed.Folders);
        }
        catch (ContentCapabilityException exception)
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.JournalInvalid,
                $"The interrupted deployment in '{Path.Combine(_stateDirectory, ContentDeploymentStore.JournalName)}' "
                + $"could not be rolled back: {exception.Message}");
        }
        ContentDeploymentJournal.TryDelete(
            Path.Combine(_stateDirectory, ContentDeploymentStore.JournalName));
        return new ContentDeploymentRecovery(
            lockfile.InstanceId, true, parsed.OperationId,
            ContentDeploymentRecoveryOutcomes.RolledBack, []);
    }

    private static IReadOnlySet<string> RequiredHashes(ContentDeploymentLockfile lockfile)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in lockfile.Files)
            keys.Add(ScannedTree.Key(file.RootId, file.RelativePath));
        return keys;
    }

    private static bool UsesCaseInsensitiveFileSystem() =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    private (string Method, bool AutoFallback) ResolveMethod(string requested)
    {
        var method = string.IsNullOrWhiteSpace(requested)
            ? ContentDeploymentMethods.Auto
            : requested;
        var auto = string.Equals(method, ContentDeploymentMethods.Auto, StringComparison.Ordinal);
        if (auto)
        {
            method = string.IsNullOrWhiteSpace(_layout.DefaultMethod)
                ? ContentDeploymentMethods.Auto
                : _layout.DefaultMethod;
            auto = string.Equals(method, ContentDeploymentMethods.Auto, StringComparison.Ordinal);
        }

        if (auto)
            return (ContentDeploymentMethods.Hardlink, true);
        if (method is ContentDeploymentMethods.Hardlink
            or ContentDeploymentMethods.Symlink
            or ContentDeploymentMethods.Copy)
        {
            return (method, false);
        }

        throw new ContentCapabilityException(
            ContentDeploymentErrorCodes.UnsupportedMethod,
            $"The deployment method '{requested}' is not supported.");
    }

    private string ResolvePurgeMethod(string recorded)
    {
        try
        {
            return ResolveMethod(recorded).Method;
        }
        catch (ContentCapabilityException)
        {
            return ContentDeploymentMethods.Copy;
        }
    }

    private void ThrowFirstConflict(IReadOnlyList<ContentFileConflict> conflicts)
    {
        // A non-blocking conflict was resolved deterministically by the planner (for example a
        // duplicate target under the highest-priority policy); the plan still carries it for the
        // surface to report, but it must not refuse the effect.
        var first = conflicts.FirstOrDefault(conflict => conflict.Blocking);
        if (first is null)
            return;
        throw new ContentCapabilityException(first.Kind, first.Message);
    }

    private string TargetPath(ContentFileTarget target)
    {
        if (!_roots.TryGetValue(target.RootId, out var root))
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.PathEscape,
                $"The root '{target.RootId}' is not declared.");
        }
        try
        {
            return PathSafety.CombineWithin(root, target.RelativePath);
        }
        catch (PathSafetyException exception)
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.PathEscape, exception.Message);
        }
    }

    private string Fold(string rootId, string relativePath) =>
        (_layout.CaseInsensitive ?? UsesCaseInsensitiveFileSystem())
            ? rootId + "\0" + relativePath.ToLowerInvariant()
            : rootId + "\0" + relativePath;

    private bool IsIgnored(string rootId, string relativePath)
    {
        foreach (var (ignoredRoot, prefix) in _ignored)
        {
            if (!string.Equals(ignoredRoot, rootId, StringComparison.Ordinal))
                continue;
            if (relativePath.Equals(prefix, StringComparison.Ordinal)
                || relativePath.StartsWith(prefix + "/", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private async Task<LockHandle> AcquireLockAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(_stateDirectory);
        var path = Path.Combine(_stateDirectory, ContentDeploymentStore.LockName);
        var started = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return new LockHandle(
                    new FileStream(
                        path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None),
                    path);
            }
            catch (IOException) when (started.Elapsed < _limits.LockTimeout)
            {
                await Task.Delay(25, ct).ConfigureAwait(false);
            }
            catch (IOException exception)
            {
                throw new ContentCapabilityException(
                    ContentDeploymentErrorCodes.Busy,
                    $"Another deployment holds '{path}': {exception.Message}");
            }
        }
    }

    private static string EmptyOperationId(string instanceId) =>
        "op-" + Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(instanceId + "|purge|empty")))[..16];

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover backup directory is inert; the engine record is already gone.
        }
    }

    private static string NormalizeRoot(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static bool IsWithin(string parent, string child)
    {
        var relative = Path.GetRelativePath(parent, child);
        if (relative == ".")
            return true;
        if (relative.StartsWith("..", StringComparison.Ordinal)
            || Path.IsPathRooted(relative))
        {
            return false;
        }
        return true;
    }

    private sealed class LockHandle(FileStream stream, string path) : IDisposable
    {
        internal string Path { get; } = path;

        public void Dispose() => stream.Dispose();
    }
}
