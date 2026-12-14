using System.Text.Json;
using Re.Product;

namespace Re.GameKit;

/// <summary>How one layer relates to a reference digest: absent, equal, or present but different.
/// <see cref="Differ"/> also covers "present but unproven", which is deliberately treated like a
/// user edit: the engine backs the file up instead of deleting it.</summary>
internal enum DeploymentPresence
{
    Absent,
    Match,
    Differ,
}

/// <summary>Everything the pure decision function needs about one target. It carries no file
/// system handle and performs no IO.</summary>
internal sealed record DeploymentEvidence(
    ContentFileTarget Target,
    string? EntryId,
    DeploymentPresence Disk,
    DeploymentPresence Previous,
    DeploymentPresence Current,
    bool DiskMatchesPrevious,
    string? DiskSha256,
    string? PreviousSha256,
    string? CurrentSha256,
    bool DiskUnreadable,
    string Origin);

/// <summary>The pure decision result for one target: a stable state token and the steps it
/// requires, before ordering and before conflicts are considered.</summary>
internal sealed record DeploymentDecision(string Reason, IReadOnlyList<string> Kinds);

/// <summary>The planner's output. It is a preview only; nothing here has touched the disk.</summary>
internal sealed record DeploymentPlanData(
    IReadOnlyList<ContentOperation> Operations,
    IReadOnlyList<ContentFileConflict> Conflicts,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<ContentDeploymentFile> Accepted);

/// <summary>Derives a deployment plan. The decision table is a pure function of the three-way
/// evidence, so a plan is reproducible: the same desired set, record and disk produce the same
/// operations and the same plan hash. No operation removes a file whose bytes are not proven to be
/// ours; an edited or foreign file is moved into the backup area first.</summary>
internal static class ContentDeploymentPlanner
{
    private const string OperationBackup = "backup";
    private const string OperationUnlink = "unlink";
    private const string OperationLink = "link";
    private const string OperationWrite = "write";
    private const string OperationDelete = "delete";

    /// <summary>The three-way decision table. The key is disk/previous/current with
    /// <c>x</c> absent, <c>A</c> equal and <c>B</c> different. Every key is a fixture in the tests;
    /// the reason token is the key itself.</summary>
    internal static DeploymentDecision Decide(
        DeploymentPresence disk,
        DeploymentPresence previous,
        DeploymentPresence current,
        bool diskMatchesPrevious)
    {
        var key = $"{Letter(disk)}/{Letter(previous)}/{Letter(current)}";
        return key switch
        {
            "x/x/A" => new(key, [OperationLink]),
            "A/x/A" => new(key, [OperationBackup, OperationLink]),
            "B/x/A" => new(key, [OperationBackup, OperationLink]),
            "x/A/A" => new(key, [OperationLink]),
            "A/A/A" => new(key, []),
            "B/A/A" => new(key, [OperationBackup, OperationLink]),
            "x/x/x" => new(key, []),
            "A/x/x" => new(key, []),
            "x/A/x" => new(key, []),
            "A/A/x" => new(key, [OperationUnlink]),
            "B/A/x" => new(key, [OperationBackup]),
            "x/B/A" => new(key, [OperationLink]),
            "A/B/A" => new(key, [OperationBackup, OperationLink]),
            "B/B/A" => diskMatchesPrevious
                ? new(key, [OperationUnlink, OperationLink])
                : new(key, [OperationBackup, OperationLink]),
            "B/B/x" => diskMatchesPrevious
                ? new(key, [OperationUnlink])
                : new(key, [OperationBackup]),
            "A/B/x" => new(key, [OperationBackup]),
            // A present but unproven file with no current or previous record is the user's; it is
            // never touched. (Previous=Differ with Current=Absent is unreachable: a record's digest
            // is validated and current absence does not change it.)
            "x/B/x" => new(key, []),
            // A present but unproven file with no record and no desired file is the user's; no
            // operation touches it. Absence of evidence is not an ownership claim.
            _ => new(key, []),
        };
    }

    internal static DeploymentPlanData Plan(
        string instanceId,
        IReadOnlyList<ContentDeploymentFile> desired,
        ContentDeploymentLockfile lockfile,
        ScannedTree scan,
        IReadOnlyDictionary<string, string> roots,
        IReadOnlyList<(string RootId, string RelativePath)> ignored,
        bool caseInsensitive,
        string conflictPolicy,
        int maxUntracked,
        int maxHashedFiles)
    {
        _ = instanceId;
        var conflicts = new List<ContentFileConflict>();
        var warnings = new List<string>(scan.Warnings);
        var accepted = ValidateDesired(
            desired, roots, ignored, caseInsensitive, conflictPolicy, conflicts, warnings,
            out var resolvedWinners);
        var desiredMap = new Dictionary<string, ContentDeploymentFile>(StringComparer.Ordinal);
        foreach (var file in accepted)
            desiredMap[ScannedTree.Key(file.Target.RootId, file.Target.RelativePath)] = file;

        var protectedKeys = desired
            .Where(file => string.Equals(
                file.Origin, "game", StringComparison.OrdinalIgnoreCase))
            .Select(file => ScannedTree.Key(file.Target.RootId, file.Target.RelativePath))
            .ToHashSet(StringComparer.Ordinal);
        var previousMap = new Dictionary<string, ContentLockedFile>(StringComparer.Ordinal);
        var externalRecords = new List<ContentLockedFile>();
        foreach (var file in lockfile.Files)
        {
            if (IsIgnored(ignored, file.RootId, file.RelativePath))
            {
                // The game now owns this prefix. A record does not outrank a later explicit
                // ownership boundary; the file stays where it is.
                warnings.Add(
                    $"The record '{file.RelativePath}' is below an ignored prefix and is left "
                    + "to the game.");
                continue;
            }
            if (file.Origin is not ("content" or "generated" or "game" or "external"))
            {
                conflicts.Add(new ContentFileConflict(
                    new ContentFileTarget(file.RootId, file.RelativePath),
                    [file.EntryId],
                    ContentDeploymentErrorCodes.OriginInvalid,
                    $"The record '{file.EntryId}' has an unknown origin '{file.Origin}'."));
                continue;
            }

            if (string.Equals(file.Origin, "game", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add(
                    $"The record '{file.RelativePath}' is a baseline game file and is left alone.");
                continue;
            }
            if (string.Equals(
                    file.Origin,
                    ContentDeploymentOrigins.External,
                    StringComparison.OrdinalIgnoreCase))
            {
                // Adopted bytes are not part of the desirable set and are never planned for
                // removal. Keeping them out of previousMap also makes a desired entry at the
                // same path look like a fresh replacement, which is backed up first.
                externalRecords.Add(file);
                continue;
            }
            if (!roots.ContainsKey(file.RootId))
            {
                // A record for a root this layout no longer declares cannot be executed; the
                // engine refuses to guess which folder it meant and leaves the file alone.
                warnings.Add(
                    $"The record '{file.RelativePath}' names an undeclared root '{file.RootId}' "
                    + "and is skipped.");
                continue;
            }
            var key = ScannedTree.Key(file.RootId, file.RelativePath);
            if (protectedKeys.Contains(key)
                || IsIgnored(ignored, file.RootId, file.RelativePath))
            {
                // The game now owns this path (baseline or ignored prefix). Dropping the record
                // later is fine; removing the file is not.
                warnings.Add(
                    $"The recorded file '{file.RelativePath}' is now game-owned or ignored and "
                    + "is left untouched.");
                continue;
            }
            if (resolvedWinners.TryGetValue(key, out var winnerEntryId)
                && !string.Equals(file.EntryId, winnerEntryId, StringComparison.Ordinal)
                && desiredMap.TryGetValue(key, out var winningFile)
                && !string.Equals(file.Sha256, winningFile.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                // The record was written by a candidate that no longer wins. Keeping it as the
                // previous digest would let the engine unlink the old bytes as if they were the
                // winner's; treating it as previous-absent routes the replacement through the
                // normal backup step so a winner change preserves the bytes it displaces. Equal
                // bytes need no backup, so that case keeps the record.
                continue;
            }
            previousMap[key] = file;
        }

        var targets = new Dictionary<string, ContentFileTarget>(StringComparer.Ordinal);
        foreach (var file in desiredMap.Values)
            targets[ScannedTree.Key(file.Target.RootId, file.Target.RelativePath)] = file.Target;
        foreach (var file in previousMap.Values)
            targets.TryAdd(
                ScannedTree.Key(file.RootId, file.RelativePath),
                new ContentFileTarget(file.RootId, file.RelativePath));
        foreach (var file in scan.Files.Values)
        {
            if (IsIgnored(ignored, file.RootId, file.RelativePath))
                continue;
            targets.TryAdd(
                ScannedTree.Key(file.RootId, file.RelativePath),
                new ContentFileTarget(file.RootId, file.RelativePath));
        }

        CheckFileVsFolder(targets, scan, conflicts);
        CheckCaseCollisions(accepted, previousMap, scan, ignored, caseInsensitive, conflicts);

        var decisions = new List<(DeploymentEvidence Evidence, DeploymentDecision Decision)>();
        var unproven = new List<(ContentFileTarget Target, string EntryId)>();
        foreach (var (key, target) in targets)
        {
            desiredMap.TryGetValue(key, out var current);
            previousMap.TryGetValue(key, out var previous);
            scan.Files.TryGetValue(key, out var disk);

            if (disk is not null && disk.Unreadable && current is null)
            {
                warnings.Add(
                    $"The file '{target.RelativePath}' could not be read; it is left untouched.");
            }

            if (disk is null
                && scan.UnderUnreadableDirectory(target.RootId, target.RelativePath)
                && (current is not null || previous is not null))
            {
                conflicts.Add(new ContentFileConflict(
                    target,
                    [current?.EntryId ?? previous?.EntryId ?? string.Empty],
                    ContentDeploymentErrorCodes.Unverified,
                    $"'{target.RelativePath}' is below an unreadable folder and cannot be "
                    + "proven; nothing is changed."));
            }
            var evidence = Evidence(target, current, previous, disk, scan);
            if (previous is not null && disk is not null && !disk.Unreadable
                && !disk.IsSymlink && disk.Sha256 is null)
            {
                unproven.Add((target, evidence.EntryId ?? previous.EntryId));
            }
            decisions.Add((evidence, Decide(
                evidence.Disk,
                evidence.Previous,
                evidence.Current,
                evidence.DiskMatchesPrevious)));
        }

        if (unproven.Count > 0)
        {
            // One refusal for the whole set: a caller needs the size of the problem and where to
            // look first, not hundreds of identical lines.
            conflicts.Add(new ContentFileConflict(
                unproven[0].Target,
                [unproven[0].EntryId],
                ContentDeploymentErrorCodes.Unverified,
                $"{unproven.Count} recorded file(s) could not be proven within the hash cap of "
                + $"{maxHashedFiles} files; nothing is changed. The first is "
                + $"'{unproven[0].Target.RelativePath}'."));
        }

        var operations = new List<ContentOperation>();
        var early = new List<(string Key, int Order, ContentOperation Operation)>();
        var late = new List<(string Key, int Order, ContentOperation Operation)>();
        var deletes = new List<(string Key, int Order, ContentOperation Operation)>();
        foreach (var (evidence, decision) in decisions)
        {
            var key = ScannedTree.Key(evidence.Target.RootId, evidence.Target.RelativePath);
            for (var index = 0; index < decision.Kinds.Count; index++)
            {
                var kind = decision.Kinds[index];
                if (kind == OperationUnlink && evidence.DiskSha256 is null)
                {
                    // Ownership without a digest is metadata evidence only. It may justify
                    // replacing a file behind a backup, never a bare delete.
                    kind = OperationBackup;
                }
                if (kind == OperationLink
                    && string.Equals(evidence.Origin, "generated", StringComparison.OrdinalIgnoreCase))
                {
                    // A generated file is written as an owning copy; sharing bytes with a cache
                    // would make a later in-place edit of the generated file mutate the source.
                    kind = OperationWrite;
                }
                var operation = kind switch
                {
                    OperationBackup => new ContentOperation(
                        ContentDeploymentOperationKinds.Backup,
                        evidence.Target,
                        evidence.EntryId,
                        decision.Reason),
                    OperationUnlink => new ContentOperation(
                        ContentDeploymentOperationKinds.Unlink,
                        evidence.Target,
                        evidence.EntryId,
                        decision.Reason,
                        evidence.PreviousSha256),
                    OperationLink => new ContentOperation(
                        ContentDeploymentOperationKinds.Link,
                        evidence.Target,
                        evidence.EntryId,
                        decision.Reason,
                        evidence.CurrentSha256),
                    OperationWrite => new ContentOperation(
                        ContentDeploymentOperationKinds.Write,
                        evidence.Target,
                        evidence.EntryId,
                        decision.Reason,
                        evidence.CurrentSha256),
                    OperationDelete => new ContentOperation(
                        ContentDeploymentOperationKinds.Delete,
                        evidence.Target,
                        evidence.EntryId,
                        decision.Reason,
                        evidence.PreviousSha256),
                    _ => throw new InvalidOperationException(
                        $"The planner produced the unknown operation '{kind}'."),
                };
                var bucket = kind is OperationBackup or OperationUnlink
                    ? early
                    : kind == OperationDelete
                        ? deletes
                        : late;
                bucket.Add((key, index, operation));
            }
        }

        foreach (var entry in early.OrderBy(e => e.Key, StringComparer.Ordinal)
                     .ThenBy(e => e.Order))
        {
            operations.Add(entry.Operation);
        }
        foreach (var entry in late.OrderBy(e => e.Key, StringComparer.Ordinal)
                     .ThenBy(e => e.Order))
        {
            operations.Add(entry.Operation);
        }
        foreach (var entry in deletes.OrderBy(e => e.Key, StringComparer.Ordinal)
                     .ThenBy(e => e.Order))
        {
            operations.Add(entry.Operation);
        }

        var untracked = scan.Files.Values.Count(file =>
            !previousMap.ContainsKey(ScannedTree.Key(file.RootId, file.RelativePath))
            && !IsIgnored(ignored, file.RootId, file.RelativePath));
        if (untracked > maxUntracked)
        {
            warnings.Add(
                $"The roots hold {untracked} untracked files; inspection reports the first "
                + $"{maxUntracked}.");
        }

        // External records are deliberately outside the game's desired set. A plan must carry
        // them forward; otherwise a single apply would silently drop the ownership proof for
        // bytes the person just adopted. A desired entry for the same key wins and is planned
        // normally, so adoption never shadows a game-owned file.
        var acceptedWithExternal = accepted.ToList();
        foreach (var previous in externalRecords)
        {
            var key = ScannedTree.Key(previous.RootId, previous.RelativePath);
            if (desiredMap.ContainsKey(key)
                || acceptedWithExternal.Any(file => string.Equals(
                    ScannedTree.Key(file.Target.RootId, file.Target.RelativePath),
                    key,
                    StringComparison.Ordinal)))
            {
                continue;
            }
            acceptedWithExternal.Add(new ContentDeploymentFile(
                previous.EntryId,
                new ContentFileTarget(previous.RootId, previous.RelativePath),
                string.Empty,
                previous.Sha256,
                previous.Size,
                ContentDeploymentOrigins.External));
        }

        return new DeploymentPlanData(
            operations, conflicts, warnings, acceptedWithExternal);
    }

    /// <summary>Computes the plan hash from the method and the exact ordered operations. A caller
    /// that approves a plan can therefore refuse a different desired set or a changed method.</summary>
    internal static string Hash(
        string instanceId,
        string method,
        IReadOnlyList<ContentOperation> operations)
    {
        var canonical = new
        {
            instanceId,
            method,
            operations = operations.Select(operation => new
            {
                kind = operation.Kind,
                rootId = operation.Target.RootId,
                relativePath = operation.Target.RelativePath,
                entryId = operation.EntryId,
                reason = operation.Reason,
                expectedSha256 = operation.ExpectedSha256,
            }).ToArray(),
        };
        var json = JsonSerializer.Serialize(canonical, AtomicFile.JsonOptions);
        return Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json)));
    }

    /// <summary>A stable preview id derived from the plan hash. Apply uses
    /// <see cref="AttemptId"/> instead so a retried identical plan gets fresh backup slots.</summary>
    internal static string OperationId(string planHash) => "op-" + planHash[..16];

    /// <summary>A unique-run id. Backups and the journal are scoped by it, so two attempts that
    /// share a plan hash can never collide on a backup path.</summary>
    internal static string AttemptId(string planHash) =>
        "op-" + planHash[..16] + "-" + Guid.NewGuid().ToString("n")[..12];

    private static List<ContentDeploymentFile> ValidateDesired(
        IReadOnlyList<ContentDeploymentFile> desired,
        IReadOnlyDictionary<string, string> roots,
        IReadOnlyList<(string RootId, string RelativePath)> ignored,
        bool caseInsensitive,
        string conflictPolicy,
        List<ContentFileConflict> conflicts,
        List<string> warnings,
        out Dictionary<string, string> resolvedWinners)
    {
        var accepted = new List<ContentDeploymentFile>(desired.Count);
        resolvedWinners = new Dictionary<string, string>(StringComparer.Ordinal);
        var highestPriorityWins = string.Equals(
            conflictPolicy,
            ContentDeploymentConflictPolicies.HighestPriorityWins,
            StringComparison.Ordinal);
        var seen = new Dictionary<string, ContentDeploymentFile>(StringComparer.Ordinal);
        var grouped = new Dictionary<string, List<ContentDeploymentFile>>(StringComparer.Ordinal);
        foreach (var file in desired)
        {
            var target = file.Target;
            if (string.IsNullOrWhiteSpace(file.EntryId)
                || !IsLowerHex(file.Sha256)
                || file.Size < 0)
            {
                conflicts.Add(new ContentFileConflict(
                    target,
                    [file.EntryId ?? string.Empty],
                    ContentDeploymentErrorCodes.HashMismatch,
                    $"The entry '{file.EntryId}' does not carry a usable digest and size."));
                continue;
            }

            if (!roots.ContainsKey(target.RootId))
            {
                conflicts.Add(new ContentFileConflict(
                    target,
                    [file.EntryId],
                    ContentDeploymentErrorCodes.PathEscape,
                    $"The root '{target.RootId}' is not declared by the layout."));
                continue;
            }

            if (!PathSafety.TryRelative(target.RelativePath, out var relative)
                || !string.Equals(relative, target.RelativePath, StringComparison.Ordinal))
            {
                conflicts.Add(new ContentFileConflict(
                    target,
                    [file.EntryId],
                    ContentDeploymentErrorCodes.PathEscape,
                    $"The path '{target.RelativePath}' is not a confined relative path."));
                continue;
            }

            if (IsIgnored(ignored, target.RootId, relative))
            {
                warnings.Add(
                    $"The entry '{file.EntryId}' targets the ignored prefix '{relative}' and is "
                    + "left to the game.");
                continue;
            }

            if (file.Origin is not ("content" or "generated" or "game" or "external"))
            {
                conflicts.Add(new ContentFileConflict(
                    target,
                    [file.EntryId],
                    ContentDeploymentErrorCodes.OriginInvalid,
                    $"The entry '{file.EntryId}' has an unknown origin '{file.Origin}'."));
                continue;
            }

            if (string.Equals(file.Origin, "game", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add(
                    $"The entry '{file.EntryId}' is a baseline game file; the engine does not "
                    + "mutate it.");
                continue;
            }

            var key = ScannedTree.Key(target.RootId, relative);
            if (highestPriorityWins)
            {
                if (!grouped.TryGetValue(key, out var group))
                {
                    group = [];
                    grouped.Add(key, group);
                }
                group.Add(file);
                continue;
            }
            if (seen.TryGetValue(key, out var duplicate))
            {
                conflicts.Add(new ContentFileConflict(
                    target,
                    [duplicate.EntryId, file.EntryId],
                    ContentDeploymentErrorCodes.DuplicateTarget,
                    $"Both '{duplicate.EntryId}' and '{file.EntryId}' target '{relative}'."));
                continue;
            }
            seen[key] = file;
            accepted.Add(file);

        }

        if (highestPriorityWins)
        {
            // Group keys are visited in ordinal order so a plan does not depend on the desired
            // set's order. A group of one is just accepted; a group of several keeps the highest
            // priority, then the earliest owner, entry id and source path, and reports the others.
            foreach (var (key, group) in grouped
                         .OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (group.Count == 1)
                {
                    accepted.Add(group[0]);
                    continue;
                }
                var ordered = group
                    .OrderByDescending(file => file.Priority)
                    .ThenBy(file => file.Owner ?? string.Empty, StringComparer.Ordinal)
                    .ThenBy(file => file.EntryId, StringComparer.Ordinal)
                    .ThenBy(file => file.SourcePath, StringComparer.Ordinal)
                    .ToList();
                var winner = ordered[0];
                var runnerUp = ordered[1];
                var ambiguous = runnerUp.Priority == winner.Priority
                    && string.Equals(
                        runnerUp.Owner ?? string.Empty,
                        winner.Owner ?? string.Empty,
                        StringComparison.Ordinal)
                    && string.Equals(runnerUp.EntryId, winner.EntryId, StringComparison.Ordinal)
                    && string.Equals(runnerUp.SourcePath, winner.SourcePath, StringComparison.Ordinal);
                var entryIds = ordered.Select(file => file.EntryId).ToArray();
                conflicts.Add(new ContentFileConflict(
                    winner.Target,
                    entryIds,
                    ContentDeploymentErrorCodes.DuplicateTarget,
                    ambiguous
                        ? $"The entries '{string.Join("', '", entryIds)}' target "
                          + $"'{winner.Target.RelativePath}' with the same priority, owner, entry id "
                          + "and source; the winner is ambiguous."
                        : $"The entries '{string.Join("', '", entryIds)}' target "
                          + $"'{winner.Target.RelativePath}'; '{winner.EntryId}' wins.",
                    WinnerEntryId: ambiguous ? null : winner.EntryId)
                {
                    Blocking = ambiguous,
                });
                if (!ambiguous)
                    resolvedWinners[key] = winner.EntryId;
                accepted.Add(winner);
            }
        }

        CheckPrefixes(accepted, conflicts);
        return accepted;
    }

    private static void CheckPrefixes(
        IReadOnlyList<ContentDeploymentFile> accepted,
        List<ContentFileConflict> conflicts)
    {
        var ordered = accepted
            .OrderBy(file => file.Target.RootId, StringComparer.Ordinal)
            .ThenBy(file => file.Target.RelativePath, StringComparer.Ordinal)
            .ToArray();
        for (var left = 0; left < ordered.Length; left++)
        {
            for (var right = left + 1; right < ordered.Length; right++)
            {
                if (!string.Equals(
                    ordered[left].Target.RootId,
                    ordered[right].Target.RootId,
                    StringComparison.Ordinal))
                {
                    break;
                }
                var parent = ordered[left].Target.RelativePath;
                var child = ordered[right].Target.RelativePath;
                if (!child.StartsWith(parent + "/", StringComparison.Ordinal))
                    continue;
                conflicts.Add(new ContentFileConflict(
                    ordered[right].Target,
                    [ordered[left].EntryId, ordered[right].EntryId],
                    ContentDeploymentErrorCodes.FileVsFolder,
                    $"'{parent}' is a file but is also a parent folder of '{child}'."));
            }
        }
    }

    private static void CheckFileVsFolder(
        IReadOnlyDictionary<string, ContentFileTarget> targets,
        ScannedTree scan,
        List<ContentFileConflict> conflicts)
    {
        foreach (var (key, target) in targets)
        {
            if (scan.Directories.Contains(key) && !scan.Files.ContainsKey(key))
            {
                conflicts.Add(new ContentFileConflict(
                    target,
                    [],
                    ContentDeploymentErrorCodes.FileVsFolder,
                    $"'{target.RelativePath}' is a folder on disk but the plan needs a file."));
                continue;
            }
            var parent = target.RelativePath;
            while (parent.LastIndexOf('/') is var slash && slash >= 0)
            {
                parent = parent[..slash];
                if (scan.SymlinkDirectories.Contains(ScannedTree.Key(target.RootId, parent)))
                {
                    conflicts.Add(new ContentFileConflict(
                        target,
                        [],
                        ContentDeploymentErrorCodes.PathEscape,
                        $"'{parent}' is a symbolic link; writing below it could leave the root."));
                    break;
                }
                if (scan.Files.ContainsKey(ScannedTree.Key(target.RootId, parent)))
                {
                    conflicts.Add(new ContentFileConflict(
                        target,
                        [],
                        ContentDeploymentErrorCodes.FileVsFolder,
                        $"'{parent}' is a file on disk but the plan needs it as a folder."));
                    break;
                }
            }
        }
    }

    private static DeploymentEvidence Evidence(
        ContentFileTarget target,
        ContentDeploymentFile? current,
        ContentLockedFile? previous,
        ScannedFile? disk,
        ScannedTree scan)
    {
        var key = ScannedTree.Key(target.RootId, target.RelativePath);
        var currentSha = current?.Sha256;
        var previousSha = previous?.Sha256;
        var diskSha = disk?.Sha256;

        DeploymentPresence diskPresence;
        if (disk is null)
        {
            diskPresence = scan.UnderUnreadableDirectory(target.RootId, target.RelativePath)
                && (current is not null || previous is not null)
                    ? DeploymentPresence.Differ
                    : DeploymentPresence.Absent;
        }
        else if (disk.Unreadable || disk.IsSymlink)
        {
            // A link is unproven by definition: the bytes behind it are not necessarily ours and
            // may live outside the root, so it is replaced behind a backup, never unlinked.
            diskPresence = DeploymentPresence.Differ;
        }
        else if (current is not null)
        {
            diskPresence = Same(diskSha, currentSha)
                ? DeploymentPresence.Match
                : DeploymentPresence.Differ;
        }
        else if (previous is not null)
        {
            // Size and modification time are not ownership proof: a same-size edit with a
            // preserved timestamp is still the user's. Only a matching digest proves ownership.
            diskPresence = Same(diskSha, previousSha)
                ? DeploymentPresence.Match
                : DeploymentPresence.Differ;
        }
        else
        {
            diskPresence = DeploymentPresence.Match;
        }

        var previousPresence = previous is null
            ? DeploymentPresence.Absent
            : current is null
                ? string.IsNullOrWhiteSpace(previousSha)
                    ? DeploymentPresence.Differ
                    : DeploymentPresence.Match
                : Same(previousSha, currentSha)
                    ? DeploymentPresence.Match
                    : DeploymentPresence.Differ;

        var matchesPrevious = disk is { Unreadable: false, IsSymlink: false }
            && previous is not null
            && Same(diskSha, previousSha);

        return new DeploymentEvidence(
            target,
            current?.EntryId ?? previous?.EntryId,
            diskPresence,
            previousPresence,
            current is null ? DeploymentPresence.Absent : DeploymentPresence.Match,
            matchesPrevious,
            diskSha,
            previousSha,
            currentSha,
            disk?.Unreadable == true,
            current?.Origin ?? previous?.Origin ?? "content");
    }

    private static bool IsIgnored(
        IReadOnlyList<(string RootId, string RelativePath)> ignored,
        string rootId,
        string relativePath)
    {
        foreach (var (ignoredRoot, prefix) in ignored)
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

    private static bool Same(string? left, string? right) =>
        left is not null
        && right is not null
        && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool IsLowerHex(string? value) =>
        value is { Length: 64 }
        && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static void CheckCaseCollisions(
        IReadOnlyList<ContentDeploymentFile> accepted,
        IReadOnlyDictionary<string, ContentLockedFile> previous,
        ScannedTree scan,
        IReadOnlyList<(string RootId, string RelativePath)> ignored,
        bool caseInsensitive,
        List<ContentFileConflict> conflicts)
    {
        if (!caseInsensitive)
            return;
        var folded = new Dictionary<string, (string RelativePath, string EntryId)>(StringComparer.Ordinal);
        var acceptedExact = accepted
            .Select(file => ScannedTree.Key(file.Target.RootId, file.Target.RelativePath))
            .ToHashSet(StringComparer.Ordinal);
        var knownExact = acceptedExact
            .Concat(previous.Values.Select(file =>
                ScannedTree.Key(file.RootId, file.RelativePath)))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var file in accepted)
        {
            var key = file.Target.RootId + "\0" + file.Target.RelativePath.ToLowerInvariant();
            if (folded.TryGetValue(key, out var clash))
            {
                conflicts.Add(new ContentFileConflict(
                    file.Target,
                    [clash.EntryId, file.EntryId],
                    ContentDeploymentErrorCodes.CaseCollision,
                    $"Entries '{clash.EntryId}' and '{file.EntryId}' differ only by case."));
            }
            else
            {
                folded[key] = (file.Target.RelativePath, file.EntryId);
            }
        }
        foreach (var file in previous.Values)
        {
            if (acceptedExact.Contains(ScannedTree.Key(file.RootId, file.RelativePath)))
                continue;
            var key = file.RootId + "\0" + file.RelativePath.ToLowerInvariant();
            if (folded.TryGetValue(key, out var clash)
                && !string.Equals(clash.EntryId, file.EntryId, StringComparison.Ordinal)
                && !string.Equals(clash.RelativePath, file.RelativePath, StringComparison.Ordinal))
            {
                conflicts.Add(new ContentFileConflict(
                    new ContentFileTarget(file.RootId, file.RelativePath),
                    [clash.EntryId, file.EntryId],
                    ContentDeploymentErrorCodes.CaseCollision,
                    $"The record '{file.RelativePath}' and '{clash.RelativePath}' differ only by case."));
            }
            else
            {
                folded[key] = (file.RelativePath, file.EntryId);
            }
        }
        foreach (var file in scan.Files.Values)
        {
            if (IsIgnored(ignored, file.RootId, file.RelativePath)
                || knownExact.Contains(ScannedTree.Key(file.RootId, file.RelativePath)))
            {
                continue;
            }
            var key = file.RootId + "\0" + file.RelativePath.ToLowerInvariant();
            if (folded.TryGetValue(key, out var clash)
                && !string.Equals(clash.RelativePath, file.RelativePath, StringComparison.Ordinal))
            {
                conflicts.Add(new ContentFileConflict(
                    new ContentFileTarget(file.RootId, file.RelativePath),
                    [clash.EntryId],
                    ContentDeploymentErrorCodes.CaseCollision,
                    $"The disk path '{file.RelativePath}' and '{clash.RelativePath}' differ only by case."));
            }
        }
    }

    private static char Letter(DeploymentPresence presence) => presence switch
    {
        DeploymentPresence.Absent => 'x',
        DeploymentPresence.Match => 'A',
        _ => 'B',
    };
}
