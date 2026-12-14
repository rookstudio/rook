using Re.Product;

namespace Re.GameKit;

/// <summary>The outcome of one executed plan, before the ownership record is written.</summary>
internal sealed record DeploymentExecution(
    int Linked,
    int BackedUp,
    int Removed,
    IReadOnlyList<ContentLockedBackup> Backups,
    IReadOnlyList<string> CreatedFolders);

/// <summary>Executes one planned operation list under an open journal. The executor verifies every
/// created target by size and SHA-256, never creates a target that already exists (so it can never
/// write through a hard link), and moves removed bytes into the journaled undo area so a failure
/// can restore the previous tree exactly.</summary>
internal sealed class ContentDeploymentExecutor
{
    private readonly IReadOnlyDictionary<string, string> _roots;
    private readonly string _stateDirectory;
    private readonly ContentDeploymentJournal _journal;
    private readonly string _operationId;
    private readonly string _method;
    private readonly bool _autoFallback;
    private readonly Dictionary<string, ContentDeploymentFile> _desired;
    private readonly List<string> _createdFolders = [];
    private readonly List<string> _targetFolders = [];

    private readonly string _journalPath;

    internal ContentDeploymentExecutor(
        IReadOnlyDictionary<string, string> roots,
        string stateDirectory,
        ContentDeploymentJournal journal,
        string operationId,
        string method,
        bool autoFallback,
        IReadOnlyList<ContentDeploymentFile> desired)
    {
        _journalPath = Path.Combine(stateDirectory, ContentDeploymentStore.JournalName);
        _roots = roots;
        _stateDirectory = stateDirectory;
        _journal = journal;
        _operationId = operationId;
        _method = method;
        _autoFallback = autoFallback;
        _desired = desired.ToDictionary(
            file => ScannedTree.Key(file.Target.RootId, file.Target.RelativePath),
            StringComparer.Ordinal);
    }

    internal async Task<DeploymentExecution> ExecuteAsync(
        IReadOnlyList<ContentOperation> operations,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct = default)
    {
        var entries = new List<ContentJournalOperation>(operations.Count);
        for (var index = 0; index < operations.Count; index++)
        {
            var operation = operations[index];
            var entry = JournalEntry(index, operation);
            entries.Add(entry);
            _journal.AppendEntry(index, entry);
        }
        ContentDeploymentFaults.Reach("entries-before-effects");

        var linked = 0;
        var backedUp = 0;
        var removed = 0;
        var backups = new List<ContentLockedBackup>();
        var done = new List<int>(operations.Count);
        try
        {
        for (var index = 0; index < operations.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var operation = operations[index];
            var target = TargetPath(operation.Target);
            var root = _roots[operation.Target.RootId];
            EnsureNoSymlinkParents(target, root);
            switch (operation.Kind)
            {
                case ContentDeploymentOperationKinds.Backup:
                {
                    var backup = entries[index].UndoPath
                        ?? throw new InvalidOperationException("A backup needs an undo path.");
                    var backupFull = ContentDeploymentStore.BackupFull(_stateDirectory, backup);
                    if (PathExists(backupFull))
                    {
                        throw new ContentCapabilityException(
                            ContentDeploymentErrorCodes.BackupExists,
                            $"The backup '{backupFull}' already exists.");
                    }
                    if (!PathExists(target))
                    {
                        throw new ContentCapabilityException(
                            ContentDeploymentErrorCodes.ModifiedTarget,
                            $"'{target}' disappeared before it could be backed up.");
                    }
                    EnsureDirectory(
                        Path.GetDirectoryName(backupFull)!, ownedTarget: false, _stateDirectory);
                    MovePath(target, backupFull, root, _stateDirectory);
                    var integrity = ContentBackupIntegrity.Capture(backupFull);
                    backups.Add(new ContentLockedBackup(
                        operation.Target.RootId,
                        operation.Target.RelativePath,
                        backup,
                        DateTimeOffset.UtcNow,
                        integrity.Size,
                        integrity.Sha256,
                        integrity.IsSymbolicLink));
                    backedUp++;
                    break;
                }
                case ContentDeploymentOperationKinds.Unlink:
                {
                    var undo = entries[index].UndoPath
                        ?? throw new InvalidOperationException("An unlink needs an undo path.");
                    var undoFull = ContentDeploymentStore.BackupFull(_stateDirectory, undo);
                    if (!PathExists(target))
                        break;
                    if (operation.ExpectedSha256 is { Length: > 0 } expected)
                    {
                        var actual = await HashOrThrow(target, ct).ConfigureAwait(false);
                        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new ContentCapabilityException(
                                ContentDeploymentErrorCodes.HashMismatch,
                                $"'{target}' does not match its recorded digest; it is not "
                                + "deleted.");
                        }
                    }
                    EnsureDirectory(
                        Path.GetDirectoryName(undoFull)!, ownedTarget: false, _stateDirectory);
                    MovePath(target, undoFull, root, _stateDirectory);
                    removed++;
                    break;
                }
                case ContentDeploymentOperationKinds.Link:
                case ContentDeploymentOperationKinds.Write:
                {
                    var desired = _desired.GetValueOrDefault(
                        ScannedTree.Key(operation.Target.RootId, operation.Target.RelativePath))
                        ?? throw new ContentCapabilityException(
                            ContentDeploymentErrorCodes.SourceMissing,
                            $"No desired source is known for '{operation.Target.RelativePath}'.");
                    await CreateAsync(
                        desired,
                        target,
                        root,
                        operation.Kind == ContentDeploymentOperationKinds.Write,
                        ct).ConfigureAwait(false);
                    linked++;
                    break;
                }
                case ContentDeploymentOperationKinds.Delete:
                {
                    var undo = entries[index].UndoPath;
                    if (!PathExists(target))
                        break;
                    if (operation.ExpectedSha256 is { Length: > 0 } expected)
                    {
                        var actual = await HashOrThrow(target, ct).ConfigureAwait(false);
                        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new ContentCapabilityException(
                                ContentDeploymentErrorCodes.HashMismatch,
                                $"'{target}' does not match its recorded digest; it is not "
                                + "deleted.");
                        }
                    }
                    var undoFull = ContentDeploymentStore.BackupFull(_stateDirectory, undo!);
                    EnsureDirectory(
                        Path.GetDirectoryName(undoFull)!, ownedTarget: false, _stateDirectory);
                    MovePath(target, undoFull, root, _stateDirectory);
                    removed++;
                    break;
                }
                default:
                    throw new InvalidOperationException(
                        $"Unknown deployment operation kind '{operation.Kind}'.");
            }

            ContentDeploymentFaults.Reach($"{operation.Kind}-before-done", index);
            _journal.Done(index);
            done.Add(index);
            progress?.Report(new ContentApplyProgress(
                ContentApplyStages.Write, index + 1, operations.Count));
        }
        }
        catch (Exception failure)
        {
            RollBack(entries, done);
            if (failure is OperationCanceledException)
                throw;
            throw;
        }

        return new DeploymentExecution(linked, backedUp, removed, backups, _targetFolders);
    }

    /// <summary>Undoes the steps whose effect ran. A journal or undo failure is reported as
    /// <see cref="ContentDeploymentErrorCodes.JournalInvalid"/> naming the journal; the journal is
    /// then left in place so the next run can retry the rollback.</summary>
    private void RollBack(
        IReadOnlyList<ContentJournalOperation> entries,
        IReadOnlyList<int> done)
    {
        try
        {
            _journal.Phase(ContentDeploymentJournal.PhaseRollingBack);
            var map = done.ToDictionary(index => index, index => entries[index]);
            Undo(_roots, _stateDirectory, map, map.Keys.ToHashSet(), _createdFolders);
            _journal.Delete();
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ContentCapabilityException)
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.JournalInvalid,
                "The deployment failed and its rollback also failed; the journal at "
                + $"'{_journalPath}' records the interrupted run: {exception.Message}");
        }
    }

    private ContentJournalOperation JournalEntry(int index, ContentOperation operation)
    {
        var relative = operation.Target.RelativePath;
        var undo = operation.Kind switch
        {
            ContentDeploymentOperationKinds.Backup => ContentDeploymentStore.BackupRelative(
                _operationId, index),
            ContentDeploymentOperationKinds.Unlink or ContentDeploymentOperationKinds.Delete =>
                $"{ContentDeploymentStore.BackupDirectory}/{_operationId}/undo-{index}",
            _ => null,
        };
        return new ContentJournalOperation(
            operation.Kind,
            operation.Target.RootId,
            relative,
            operation.EntryId,
            operation.ExpectedSha256,
            undo);
    }

    private async Task CreateAsync(
        ContentDeploymentFile desired,
        string target,
        string root,
        bool forceCopy,
        CancellationToken ct)
    {
        if (!File.Exists(desired.SourcePath))
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.SourceMissing,
                $"The source '{desired.SourcePath}' is missing.");
        }
        if (new FileInfo(desired.SourcePath).LinkTarget is not null)
        {
            // Deploying a link would place a link to a link and could expose bytes outside the
            // root; the game must resolve the source to a regular file before asking.
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.UnsupportedMethod,
                $"The source '{desired.SourcePath}' is a symbolic link.");
        }
        if (PathExists(target))
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.ModifiedTarget,
                $"'{target}' is not empty; a link is never written through.");
        }

        var parent = Path.GetDirectoryName(target);
        if (OperatingSystem.IsLinux())
        {
            await CreateLinuxAsync(desired, target, root, forceCopy, ct).ConfigureAwait(false);
            return;
        }
        if (!string.IsNullOrEmpty(parent))
            EnsureDirectory(parent, ownedTarget: true, root);

        var placed = false;
        try
        {
            EnsureNoSymlinkParents(target, root);
            Place(desired.SourcePath, target, forceCopy);
            placed = true;
            var allowLink = !forceCopy
                && string.Equals(_method, ContentDeploymentMethods.Symlink, StringComparison.Ordinal);
            await VerifyAsync(target, desired, allowLink, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (placed)
                TryDelete(target);
            if (!File.Exists(desired.SourcePath))
            {
                throw new ContentCapabilityException(
                    ContentDeploymentErrorCodes.SourceMissing,
                    $"The source '{desired.SourcePath}' disappeared before it could be placed.");
            }
            throw;
        }
        catch
        {
            if (placed)
                TryDelete(target);
            throw;
        }
    }

    /// <summary>Linux placement keeps the target parent open with <c>O_NOFOLLOW</c> and creates,
    /// publishes and verifies the payload through annotated paths anchored to that descriptor.
    /// Swapping the parent directory for a symbolic link therefore cannot redirect the temporary
    /// file, the publication or the verification outside the root.</summary>
    private async Task CreateLinuxAsync(
        ContentDeploymentFile desired,
        string target,
        string root,
        bool forceCopy,
        CancellationToken ct)
    {
        var parentDirectory = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(parentDirectory))
            EnsureDirectory(parentDirectory, ownedTarget: true, root);

        using var parent = ConfinedPaths.OpenParentForWrite(root, target);
        var temporary = ".re-" + Guid.NewGuid().ToString("n") + ".tmp";
        var temporaryCreated = false;
        var placed = false;
        try
        {
            var anchoredTemporary = ConfinedPaths.AnchoredPath(parent.Descriptor, temporary);
            temporaryCreated = true;
            if (forceCopy
                || string.Equals(_method, ContentDeploymentMethods.Copy, StringComparison.Ordinal))
            {
                ContentDeploymentLinks.Copy(desired.SourcePath, anchoredTemporary);
            }
            else if (string.Equals(
                _method, ContentDeploymentMethods.Symlink, StringComparison.Ordinal))
            {
                if (!ContentDeploymentLinks.TrySymlink(desired.SourcePath, anchoredTemporary))
                {
                    throw new ContentCapabilityException(
                        ContentDeploymentErrorCodes.UnsupportedMethod,
                        "The platform refused to create a symbolic link.");
                }
            }
            else
            {
                var sameVolume = ContentDeploymentLinks.SameVolume(
                    desired.SourcePath, anchoredTemporary);
                if (sameVolume == false)
                {
                    if (!_autoFallback)
                    {
                        throw new ContentCapabilityException(
                            ContentDeploymentErrorCodes.UnsupportedMethod,
                            "A hard link cannot cross volumes.");
                    }
                    ContentDeploymentLinks.Copy(desired.SourcePath, anchoredTemporary);
                }
                else if (!ContentDeploymentLinks.TryHardlink(
                    desired.SourcePath, anchoredTemporary))
                {
                    if (!_autoFallback)
                    {
                        throw new ContentCapabilityException(
                            ContentDeploymentErrorCodes.UnsupportedMethod,
                            "The volume refused a hard link.");
                    }
                    ContentDeploymentLinks.Copy(desired.SourcePath, anchoredTemporary);
                }
            }

            ContentDeploymentFaults.Reach("temp-before-rename", 0);
            ConfinedPaths.PublishNoReplace(parent.Descriptor, temporary, parent.Name);
            temporaryCreated = false;
            placed = true;
            var allowLink = !forceCopy
                && string.Equals(_method, ContentDeploymentMethods.Symlink, StringComparison.Ordinal);
            await VerifyAsync(
                ConfinedPaths.AnchoredPath(parent.Descriptor, parent.Name),
                desired,
                allowLink,
                ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (placed)
                _ = ConfinedPaths.TryUnlinkAt(parent.Descriptor, parent.Name);
            if (temporaryCreated)
                _ = ConfinedPaths.TryUnlinkAt(parent.Descriptor, temporary, flush: false);
            if (!File.Exists(desired.SourcePath))
            {
                throw new ContentCapabilityException(
                    ContentDeploymentErrorCodes.SourceMissing,
                    $"The source '{desired.SourcePath}' disappeared before it could be placed.");
            }
            throw;
        }
        catch
        {
            if (placed)
                _ = ConfinedPaths.TryUnlinkAt(parent.Descriptor, parent.Name);
            if (temporaryCreated)
                _ = ConfinedPaths.TryUnlinkAt(parent.Descriptor, temporary, flush: false);
            throw;
        }
    }

    /// <summary>Places the payload at a unique sibling and publishes it with one no-overwrite
    /// move. A concurrent file at the target therefore fails the move instead of being deleted or
    /// overwritten, and a failed copy leaves no partial target.</summary>
    private void Place(string source, string target, bool forceCopy)
    {
        var temporary = target + ".re-" + Guid.NewGuid().ToString("n") + ".tmp";
        var temporaryCreated = false;
        try
        {
            if (forceCopy
                || string.Equals(_method, ContentDeploymentMethods.Copy, StringComparison.Ordinal))
            {
                ContentDeploymentLinks.Copy(source, temporary);
                temporaryCreated = true;
            }
            else if (string.Equals(
                _method, ContentDeploymentMethods.Symlink, StringComparison.Ordinal))
            {
                if (!ContentDeploymentLinks.TrySymlink(source, temporary))
                {
                    throw new ContentCapabilityException(
                        ContentDeploymentErrorCodes.UnsupportedMethod,
                        "The platform refused to create a symbolic link.");
                }
                temporaryCreated = true;
            }
            else
            {
                var sameVolume = ContentDeploymentLinks.SameVolume(source, temporary);
                if (sameVolume == false)
                {
                    if (!_autoFallback)
                    {
                        throw new ContentCapabilityException(
                            ContentDeploymentErrorCodes.UnsupportedMethod,
                            "A hard link cannot cross volumes.");
                    }
                    ContentDeploymentLinks.Copy(source, temporary);
                    temporaryCreated = true;
                }
                else if (!ContentDeploymentLinks.TryHardlink(source, temporary))
                {
                    if (!_autoFallback)
                    {
                        throw new ContentCapabilityException(
                            ContentDeploymentErrorCodes.UnsupportedMethod,
                            "The volume refused a hard link.");
                    }
                    ContentDeploymentLinks.Copy(source, temporary);
                    temporaryCreated = true;
                }
                else
                {
                    temporaryCreated = true;
                }
            }

            ContentDeploymentFaults.Reach("temp-before-rename", 0);
            File.Move(temporary, target, overwrite: false);
            DurableFileSystem.FlushDirectory(Path.GetDirectoryName(target));
        }
        catch
        {
            if (temporaryCreated)
                TryDelete(temporary);
            throw;
        }
    }

    private static async Task VerifyAsync(
        string target,
        ContentDeploymentFile desired,
        bool allowLink,
        CancellationToken ct)
    {
        var info = new FileInfo(target);
        var isLink = info.LinkTarget is not null;
        if (isLink && !allowLink)
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.HashMismatch,
                $"'{target}' was created as a link but the method does not permit one.");
        }
        if (!info.Exists && !isLink)
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.HashMismatch,
                $"'{target}' does not exist after creation.");
        }
        // A link's own length is the length of its target path, not of the bytes; only the digest,
        // which follows the link, proves what was placed.
        if (!isLink && info.Length != desired.Size)
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.HashMismatch,
                $"'{target}' does not have the expected size after creation.");
        }
        var actual = await AtomicFile.Sha256Async(target, ct).ConfigureAwait(false);
        if (!string.Equals(actual, desired.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.HashMismatch,
                $"'{target}' does not match its declared digest after creation.");
        }
    }

    private static async Task<string> HashOrThrow(string path, CancellationToken ct)
    {
        try
        {
            return await AtomicFile.Sha256Async(path, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.HashMismatch,
                $"'{path}' cannot be verified and is therefore not deleted: {exception.Message}");
        }
    }

    internal string TargetPath(ContentFileTarget target)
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

    /// <summary>Undoes the journaled effects of a failed or interrupted run, newest first. The
    /// filesystem, not an in-memory flag, is the source of truth, so the same routine recovers a
    /// process that died between two moves. Undo never deletes a path it cannot prove it created:
    /// a target that changed after the crash stops the rollback and leaves the journal instead of
    /// destroying the new bytes.</summary>
    internal static void Undo(
        IReadOnlyDictionary<string, string> roots,
        string stateDirectory,
        IReadOnlyDictionary<int, ContentJournalOperation> entries,
        IReadOnlySet<int> done,
        IReadOnlyList<string>? createdFolders = null)
    {
        // Operations run strictly in order and Done is appended immediately after each effect, so
        // the only step that can have an effect without a Done marker is the one after the last
        // finished step. That one step is probed from the filesystem; later steps cannot have run.
        var candidates = new List<int>(done);
        var lastDone = done.Count == 0 ? -1 : done.Max();
        var inFlight = lastDone + 1;
        if (inFlight < entries.Count && !done.Contains(inFlight))
            candidates.Add(inFlight);
        candidates.Sort();
        candidates.Reverse();

        var failures = new List<Exception>();
        foreach (var index in candidates)
        {
            if (!entries.TryGetValue(index, out var entry))
                continue;
            var isInFlight = !done.Contains(index);
            try
            {
                var root = roots[entry.RootId];
                var target = TargetPath(roots, entry);
                EnsureNoSymlinkParents(target, root);
                if (isInFlight && !EffectVisible(entry, target, stateDirectory))
                    continue;
                switch (entry.Kind)
                {
                    case ContentDeploymentOperationKinds.Backup:
                    case ContentDeploymentOperationKinds.Unlink:
                    case ContentDeploymentOperationKinds.Delete:
                        if (entry.UndoPath is not { Length: > 0 } undo)
                            break;
                        var undoFull = ContentDeploymentStore.BackupFull(stateDirectory, undo);
                        var hasUndo = PathExists(undoFull);
                        var hasTarget = PathExists(target);
                        if (hasUndo && hasTarget)
                        {
                            if (SameContent(undoFull, target))
                            {
                                // A cross-volume move copies first and publishes the destination
                                // before deleting the source. A crash in that window leaves both
                                // paths with the same bytes; the effect completed, so only the
                                // duplicate undo copy is removed.
                                DeletePath(undoFull, stateDirectory);
                                break;
                            }
                            throw Conflict(
                                $"'{target}' exists again; the undo copy '{undoFull}' is kept and "
                                + "nothing was deleted.");
                        }
                        if (!hasUndo)
                            break;
                        EnsureDirectorySafe(Path.GetDirectoryName(target)!, root);
                        MovePath(undoFull, target, stateDirectory, root);
                        break;
                    case ContentDeploymentOperationKinds.Link:
                    case ContentDeploymentOperationKinds.Write:
                        if (!PathExists(target))
                            break;
                        var expected = entry.ExpectedSha256;
                        if (expected is not { Length: > 0 })
                        {
                            throw Conflict(
                                $"'{target}' has no recorded digest; it is left untouched.");
                        }
                        var actual = HashForUndo(target);
                        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                        {
                            throw Conflict(
                                $"'{target}' changed after the crash; it is left untouched.");
                        }
                        DeletePath(target, root);
                        break;
                }
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ContentCapabilityException)
            {
                failures.Add(exception);
            }
        }

        if (failures.Count > 0)
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.JournalInvalid,
                "The interrupted deployment could not be rolled back: "
                + string.Join("; ", failures.Select(failure => failure.Message)));
        }

        PruneEmptyDirectories(createdFolders, roots.Values);
    }

    /// <summary>True when the journal entry left an observable effect. A move leaves its undo copy;
    /// a creation leaves a target with the expected digest. Anything else means the step never ran
    /// and must not be undone.</summary>
    private static bool EffectVisible(
        ContentJournalOperation entry,
        string target,
        string stateDirectory)
    {
        switch (entry.Kind)
        {
            case ContentDeploymentOperationKinds.Backup:
            case ContentDeploymentOperationKinds.Unlink:
            case ContentDeploymentOperationKinds.Delete:
                return entry.UndoPath is { Length: > 0 } undo
                    && PathExists(ContentDeploymentStore.BackupFull(stateDirectory, undo));
            case ContentDeploymentOperationKinds.Link:
            case ContentDeploymentOperationKinds.Write:
                if (entry.ExpectedSha256 is not { Length: > 0 } expected
                    || !PathExists(target))
                {
                    return false;
                }
                try
                {
                    return string.Equals(
                        AtomicFile.Sha256File(target), expected, StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException)
                {
                    return false;
                }
            default:
                return false;
        }
    }

    /// <summary>True when both paths are regular files with identical bytes. Used only on the
    /// rollback conflict path, where a matching pair means a copy-based move completed before its
    /// source was deleted.</summary>
    private static bool SameContent(string first, string second)
    {
        try
        {
            var left = new FileInfo(first);
            var right = new FileInfo(second);
            if (!left.Exists || !right.Exists || left.Length != right.Length)
                return false;
            return string.Equals(
                AtomicFile.Sha256File(first),
                AtomicFile.Sha256File(second),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            return false;
        }
    }

    private static void PruneEmptyDirectories(
        IReadOnlyList<string>? folders,
        IEnumerable<string> roots)
    {
        if (folders is null)
            return;
        var declared = roots.ToArray();
        for (var index = folders.Count - 1; index >= 0; index--)
        {
            try
            {
                var folder = Path.GetFullPath(folders[index]);
                var root = declared.FirstOrDefault(candidate =>
                    !string.Equals(candidate, folder, StringComparison.Ordinal)
                    && PathSafety.IsWithin(candidate, folder));
                if (root is null)
                    continue; // a journal cannot name a folder the deployment does not own

                EnsureNoSymlinkParents(folder, root);
                _ = ConfinedPaths.TryDeleteEmptyDirectory(root, folder);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ContentCapabilityException)
            {
                // A non-empty, linked or in-use folder stays; it is not evidence of corruption.
            }
        }
    }

    /// <summary>Creates a folder chain through an anchored walk, journaling only the folders that
    /// did not exist. A folder that pre-existed is never recorded, so rollback cannot delete it.</summary>
    private void EnsureDirectory(string folder, bool ownedTarget, string root)
    {
        ConfinedPaths.EnsureDirectory(root, folder, created =>
        {
            _journal.Folder(created);
            _createdFolders.Add(created);
            if (ownedTarget)
                _targetFolders.Add(created);
        });
    }

    internal static void EnsureDirectorySafe(string folder, string root) =>
        ConfinedPaths.EnsureDirectory(root, folder);

    private static ContentCapabilityException Conflict(string message) =>
        new(ContentDeploymentErrorCodes.JournalInvalid, message);

    private static string HashForUndo(string path)
    {
        try
        {
            return AtomicFile.Sha256File(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw Conflict($"'{path}' cannot be verified and is therefore left untouched: "
                + exception.Message);
        }
    }

    /// <summary>Refuses a target whose existing parent chain contains a link. Lexical confinement
    /// cannot protect a write that the OS resolves through a link.</summary>
    internal static void EnsureNoSymlinkParents(string target, string root)
    {
        var parent = Path.GetDirectoryName(target);
        while (!string.IsNullOrEmpty(parent)
            && (string.Equals(parent, root, StringComparison.Ordinal)
                || parent.StartsWith(
                    Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar,
                    StringComparison.Ordinal)))
        {
            if (Directory.Exists(parent)
                && new DirectoryInfo(parent).LinkTarget is not null)
            {
                throw new ContentCapabilityException(
                    ContentDeploymentErrorCodes.PathEscape,
                    $"'{parent}' is a symbolic link; the target is not written through it.");
            }
            if (string.Equals(parent, root, StringComparison.Ordinal))
                break;
            parent = Path.GetDirectoryName(parent);
        }
    }

    private static string TargetPath(
        IReadOnlyDictionary<string, string> roots,
        ContentJournalOperation entry)
    {
        if (!roots.TryGetValue(entry.RootId, out var root))
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.PathEscape,
                $"The root '{entry.RootId}' is not declared.");
        return PathSafety.CombineWithin(root, entry.RelativePath);
    }

    /// <summary>True for a regular file, a folder or a link, including a dangling link that
    /// <see cref="File.Exists(string)"/> would hide.</summary>
    internal static bool PathExists(string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
            return true;
        try
        {
            return new FileInfo(path).LinkTarget is not null;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Moves one entry, falling back to a copy when the state directory and a root live on
    /// different volumes. A link is recreated rather than copied so the bytes behind it are never
    /// read or duplicated. Linux anchors every parent through <c>O_NOFOLLOW</c> descriptors; other
    /// platforms re-check parents before the path operation and document the remaining race.</summary>
    internal static void MovePath(
        string source,
        string destination,
        string sourceRoot,
        string destinationRoot)
    {
        if (OperatingSystem.IsLinux())
        {
            ConfinedPaths.Move(
                source,
                sourceRoot,
                destination,
                destinationRoot,
                crossVolumeFallback: true);
            return;
        }

        EnsureNoSymlinkParents(source, sourceRoot);
        EnsureNoSymlinkParents(destination, destinationRoot);
        try
        {
            File.Move(source, destination);
            DurableFileSystem.FlushDirectory(Path.GetDirectoryName(destination));
            return;
        }
        catch (IOException)
        {
            if (!PathExists(source))
                throw;
        }

        var linkTarget = new FileInfo(source).LinkTarget;
        if (linkTarget is not null)
        {
            File.CreateSymbolicLink(destination, linkTarget);
            DurableFileSystem.FlushDirectory(Path.GetDirectoryName(destination));
            File.Delete(source);
            DurableFileSystem.FlushDirectory(Path.GetDirectoryName(source));
            return;
        }

        // A cross-volume copy must be durable before it is published, and a crash inside it must
        // not leave a half-written file at the undo path. Copy to a sibling, flush, then rename;
        // the source is deleted only after the destination exists in full.
        var partial = destination + ".move-partial";
        TryDelete(partial);
        try
        {
            ContentDeploymentLinks.Copy(source, partial);
            File.Move(partial, destination);
            DurableFileSystem.FlushDirectory(Path.GetDirectoryName(destination));
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
        File.Delete(source);
        DurableFileSystem.FlushDirectory(Path.GetDirectoryName(source));
    }

    private static void DeletePath(string path, string root)
    {
        if (OperatingSystem.IsLinux())
        {
            _ = ConfinedPaths.Delete(path, root, recursive: true);
            return;
        }
        EnsureNoSymlinkParents(path, root);
        if (Directory.Exists(path) && new DirectoryInfo(path).LinkTarget is null)
            Directory.Delete(path, recursive: true);
        else
            File.Delete(path);
        DurableFileSystem.FlushDirectory(Path.GetDirectoryName(path));
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (PathExists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The verification failure is the actionable one.
        }
    }
}
