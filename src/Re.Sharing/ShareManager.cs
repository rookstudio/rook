using System.Text;
using System.Text.Json;
using Re.Abi;
using Re.Product.Sharing;

namespace Re.Sharing;

/// <summary>One target list plus the adapters that could not be read. A broken game module must
/// not hide the healthy ones, exactly as the overview treats a failed game inspection.</summary>
public sealed record ShareTargetListing(
    IReadOnlyList<ShareLocalTarget> Targets,
    IReadOnlyList<string> Errors);

/// <summary>A hydrated profile plus where its code came from.</summary>
public sealed record ShareSourceRead(
    ShareProfileDocument Document,
    string SourceKind,
    string? Feed);

/// <summary>The encoded form of one durable record.</summary>
public sealed record ShareCodeResult(
    ShareRecord Record,
    string Code);

/// <summary>A read-only import preview with the exact code that was inspected.</summary>
public sealed record SharePreviewResult(
    ShareProfileDocument Document,
    SharePreview Preview,
    int CodeLength,
    string SourceKind,
    string? Feed);

/// <summary>The result of one import or update.</summary>
public sealed record ShareImportResult(
    ShareRecord Record,
    bool Updated,
    IReadOnlyList<string> Applied,
    IReadOnlyList<string> Warnings);

/// <summary>The state of one followed profile relative to its feed.</summary>
public sealed record ShareCheckResult(
    ShareRecord Record,
    string Status,
    ShareProfileDocument? Remote,
    string? Detail);

/// <summary>One item in a synchronisation run.</summary>
public sealed record ShareSyncItem(
    string ProfileId,
    string Name,
    string Status,
    int Revision,
    string? Detail);

/// <summary>The whole synchronisation result. A failure in one profile is data, not an exception
/// that hides the others.</summary>
public sealed record ShareSyncResult(IReadOnlyList<ShareSyncItem> Items)
{
    /// <summary>Whether every profile ended current or was successfully updated.</summary>
    public bool Succeeded => Items.All(item =>
        item.Status is ShareStatuses.Current or ShareStatuses.Updated
            or ShareStatuses.Pinned or ShareStatuses.CheckOnly
            or ShareStatuses.UpdateAvailable);
}

/// <summary>A published code and the file it was written to.</summary>
public sealed record SharePublishResult(ShareRecord Record, string Path);

/// <summary>The consent a caller grants for one import. A follow stores these flags on the record
/// so later automatic updates do not re-ask; a one-shot import does not store a feed.</summary>
public sealed record ShareImportOptions(
    string? Name = null,
    bool Follow = false,
    bool AllowSources = false,
    bool AllowWrite = false,
    bool AllowUserData = false,
    bool Replace = false,
    bool Force = false,
    IReadOnlyList<string>? Include = null,
    IReadOnlyList<string>? Exclude = null);

/// <summary>Game-neutral shared profiles over the adapters registered by game modules. It owns the
/// code format, attachment custody, revisions, durable records, feeds and the safety rules; it knows
/// no game and never touches a game's files itself.</summary>
public sealed class ShareManager
{
    private readonly ShareGameRegistry _games;
    private readonly ShareStore _store;
    private readonly ShareBlobStore _blobs;
    private readonly HttpClient _http;
    private readonly IProgress<ShareProgress>? _progress;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _lockPath;

    /// <summary>Creates the manager over the composition's game adapters, store and transport.</summary>
    public ShareManager(
        ShareGameRegistry games,
        IStore store,
        string dataRoot,
        HttpClient http,
        IProgress<ShareProgress>? progress = null)
    {
        _games = games ?? throw new ArgumentNullException(nameof(games));
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _progress = progress;
        _store = new ShareStore(store ?? throw new ArgumentNullException(nameof(store)));
        _blobs = new ShareBlobStore(Path.Combine(Path.GetFullPath(dataRoot), "sharing", "blobs"));
        _lockPath = Path.Combine(Path.GetFullPath(dataRoot), "sharing", "operation.lock");
    }

    /// <summary>Every local target the installed game adapters can export.</summary>
    public async Task<ShareTargetListing> ListTargetsAsync(CancellationToken ct = default)
    {
        var targets = new List<ShareLocalTarget>();
        var errors = new List<string>();
        foreach (var game in _games.Games)
        {
            try
            {
                targets.AddRange(await game.ListTargetsAsync(ct).ConfigureAwait(false));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                errors.Add($"{game.DisplayName}: {exception.Message}");
            }
        }
        return new ShareTargetListing(
            targets.OrderBy(target => target.GameId, StringComparer.Ordinal)
                .ThenBy(target => target.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            errors);
    }

    /// <summary>Every durable record, owned and followed.</summary>
    public Task<IReadOnlyList<ShareRecord>> ListAsync(CancellationToken ct = default) =>
        _store.ListAsync(ct);

    /// <summary>Resolves one record by profile id first, then by its unique display name.</summary>
    public async Task<ShareRecord> RequireAsync(string reference, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        var records = await _store.ListAsync(ct).ConfigureAwait(false);
        var byId = records.FirstOrDefault(record => string.Equals(
            record.Id, reference, StringComparison.Ordinal));
        if (byId is not null)
            return byId;
        var byName = records.Where(record => string.Equals(
                DisplayName(record), reference, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return byName.Length switch
        {
            1 => byName[0],
            0 => throw new ShareException(
                ShareCodes.ProfileNotFound,
                $"No shared profile '{reference}'. Run: rl share list"),
            _ => throw new ShareException(
                ShareCodes.ProfileNotFound,
                $"'{reference}' matches {byName.Length} shared profiles; use one of: "
                + string.Join(", ", byName.Select(record => record.Id)) + "."),
        };
    }

    /// <summary>Captures one local target into a new owned record. Revision 1 is written; the
    /// caller publishes or prints the code explicitly.</summary>
    public async Task<ShareRecord> CreateAsync(
        string? gameId,
        string targetId,
        string? name,
        string? description,
        string? author,
        bool includeUserFiles,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        await using var lease = await AcquireAsync(ct).ConfigureAwait(false);
        var game = gameId is null
            ? await _games.FindByTargetAsync(targetId, ct).ConfigureAwait(false)
                ?? throw new ShareException(
                    ShareCodes.GameUnsupported,
                    $"No installed share adapter owns target '{targetId}'. Run: rl share targets")
            : _games.Find(gameId)
                ?? throw new ShareException(
                    ShareCodes.GameUnsupported,
                    $"No share adapter is installed for game '{gameId}'. Install that game module.");
        var targets = await game.ListTargetsAsync(ct).ConfigureAwait(false);
        var target = targets.FirstOrDefault(candidate => string.Equals(
                candidate.Id, targetId, StringComparison.OrdinalIgnoreCase))
            ?? throw new ShareException(
                ShareCodes.ProfileNotFound,
                $"{game.DisplayName} has no local target '{targetId}'. Run: rl share targets");
        var effectiveName = string.IsNullOrWhiteSpace(name) ? target.Name : name.Trim();
        Report("capture", $"{game.DisplayName}: {target.Name}");
        var capture = await game.CaptureAsync(
            new ShareCaptureRequest(target, effectiveName, description, author, includeUserFiles),
            ct).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var document = new ShareProfileDocument(
            ShareCodec.SchemaVersion,
            Guid.NewGuid().ToString("N"),
            effectiveName,
            description,
            author,
            game.GameId,
            game.DisplayName,
            Revision: 1,
            RevisionId: string.Empty,
            now,
            now,
            capture.Payload,
            capture.Attachments,
            capture.Sources,
            capture.ApproximateBytes)
        {
            Manifest = capture.Manifest,
        };
        ShareCodec.Validate(document, requireAttachmentData: true);
        document = ShareCodec.Sort(document);
        var revisionId = ShareCodec.ComputeRevisionId(document);
        document = document with { RevisionId = revisionId };
        var stored = await _blobs.SaveAsync(document.Attachments, ct).ConfigureAwait(false);
        document = document with { Attachments = stored };
        var record = new ShareRecord
        {
            Id = document.ProfileId,
            Name = await UniqueNameAsync(document.ProfileId, effectiveName, ct)
                .ConfigureAwait(false),
            Role = ShareRole.Owned,
            Document = document,
            LocalTarget = target.Id,
            LocalTargetName = target.Name,
            Fingerprint = await game.FingerprintAsync(target.Id, ct).ConfigureAwait(false),
            IncludeUserFiles = includeUserFiles,
            CaptureWarning = capture.Warning,
            CreatedAt = now,
            UpdatedAt = now,
            History =
            [
                new ShareAppliedRevision(1, revisionId, target.Id, now),
            ],
        };
        await _store.SaveAsync(record, ct).ConfigureAwait(false);
        return record;
    }

    /// <summary>Captures the owner's local target again, increments the revision and keeps the
    /// profile identity. A missing local target refuses rather than publishing stale content.</summary>
    public async Task<ShareRecord> RefreshAsync(string reference, CancellationToken ct = default)
    {
        await using var lease = await AcquireAsync(ct).ConfigureAwait(false);
        var record = await RequireAsync(reference, ct).ConfigureAwait(false);
        if (record.Role != ShareRole.Owned)
        {
            throw new ShareException(
                ShareCodes.ProfileNotFound,
                $"'{DisplayName(record)}' is a followed profile, not one this machine owns. "
                + "Use 'rl share sync' to fetch its next revision.");
        }
        if (string.IsNullOrWhiteSpace(record.LocalTarget))
        {
            throw new ShareException(
                ShareCodes.ApplyFailed,
                $"'{DisplayName(record)}' has no local target to capture. Re-create the profile.");
        }
        var game = _games.Find(record.Document.GameId)
            ?? throw new ShareException(
                ShareCodes.GameUnsupported,
                $"The '{record.Document.GameDisplayName()}' adapter is no longer installed.");
        var targets = await game.ListTargetsAsync(ct).ConfigureAwait(false);
        var target = targets.FirstOrDefault(candidate => string.Equals(
                candidate.Id, record.LocalTarget, StringComparison.OrdinalIgnoreCase))
            ?? throw new ShareException(
                ShareCodes.ProfileNotFound,
                $"The local target '{record.LocalTarget}' no longer exists. Re-create the "
                + "profile from an existing target.");
        Report("capture", $"{game.DisplayName}: {target.Name}");
        var capture = await game.CaptureAsync(
            new ShareCaptureRequest(
                target,
                record.Document.Name,
                record.Document.Description,
                record.Document.Author,
                record.IncludeUserFiles),
            ct).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var revision = checked(record.Document.Revision + 1);
        var document = record.Document with
        {
            Revision = revision,
            RevisionId = string.Empty,
            UpdatedAt = now,
            Payload = capture.Payload,
            Attachments = capture.Attachments,
            Sources = capture.Sources,
            ApproximateBytes = capture.ApproximateBytes,
            Manifest = capture.Manifest,
        };
        ShareCodec.Validate(document, requireAttachmentData: true);
        document = ShareCodec.Sort(document);
        document = document with { RevisionId = ShareCodec.ComputeRevisionId(document) };
        var stored = await _blobs.SaveAsync(document.Attachments, ct).ConfigureAwait(false);
        document = document with { Attachments = stored };
        var refreshed = record with
        {
            Document = document,
            Fingerprint = await game.FingerprintAsync(target.Id, ct).ConfigureAwait(false),
            CaptureWarning = capture.Warning,
            UpdatedAt = now,
            LastError = null,
            History = Append(record.History, new ShareAppliedRevision(
                revision,
                document.RevisionId,
                target.Id,
                now)),
        };
        await _store.SaveAsync(refreshed, ct).ConfigureAwait(false);
        return refreshed;
    }

    /// <summary>Encodes one record, reading every attachment back from the blob store.</summary>
    public async Task<ShareCodeResult> CodeAsync(
        string reference, CancellationToken ct = default)
    {
        var record = await RequireAsync(reference, ct).ConfigureAwait(false);
        var document = await _blobs.HydrateAsync(record.Document, ct).ConfigureAwait(false);
        return new ShareCodeResult(record, ShareCodec.Encode(document));
    }

    /// <summary>Inspects a code, file, folder or URL without writing anything.</summary>
    public async Task<SharePreviewResult> PreviewAsync(
        string reference, CancellationToken ct = default)
    {
        var source = await ReadSourceAsync(reference, ct).ConfigureAwait(false);
        var game = RequireGame(source.Document);
        var existing = await _store.GetAsync(source.Document.ProfileId, ct).ConfigureAwait(false);
        Report("preview", $"{source.Document.GameName}: {source.Document.Name}");
        var preview = await game.PreviewAsync(
            new SharePreviewRequest(
                source.Document,
                existing?.LocalTarget,
                Replace: false),
            ct).ConfigureAwait(false);
        return new SharePreviewResult(
            source.Document,
            preview,
            ShareCodec.Encode(source.Document).Length,
            source.SourceKind,
            source.Feed);
    }

    /// <summary>Imports one profile and records the local generation. The caller's consent is
    /// checked here and passed unchanged to the adapter; nothing is written before it holds.</summary>
    public async Task<ShareImportResult> ImportAsync(
        string reference,
        ShareImportOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        await using var lease = await AcquireAsync(ct).ConfigureAwait(false);
        var source = await ReadSourceAsync(reference, ct).ConfigureAwait(false);
        var document = source.Document;
        var game = RequireGame(document);
        EnsureConsent(document, options);
        EnsureSelection(document, options);
        if (options.Follow && source.Feed is null)
        {
            throw new ShareException(
                ShareCodes.NoFeed,
                "A one-shot code has no feed to follow. Send the code as a .rlshare file or "
                + "publish it to a folder/URL, then import that location with --follow.");
        }

        var existing = await _store.GetAsync(document.ProfileId, ct).ConfigureAwait(false);
        if (existing is not null
            && !string.Equals(
                existing.Document.GameId, document.GameId, StringComparison.Ordinal))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"Profile id '{document.ProfileId}' is already recorded for "
                + $"'{existing.Document.GameName}', not '{document.GameName}'. Refusing to "
                + "overwrite it.");
        }
        if (existing is { Role: ShareRole.Owned })
        {
            throw new ShareException(
                ShareCodes.ApplyFailed,
                $"'{DisplayName(existing)}' is owned by this machine. Use 'rl share refresh' and "
                + "'rl share publish' instead of importing it.");
        }
        if (existing is not null)
        {
            var comparison = Compare(existing.Document, document);
            if (comparison != 0 && comparison > 0 && !options.Force)
            {
                throw new ShareException(
                    ShareCodes.FeedOlder,
                    $"The incoming profile is revision {document.Revision}, older than the applied "
                    + $"revision {existing.Document.Revision}. Re-run with --force to downgrade.");
            }
            if (comparison == 0
                && !string.Equals(
                    existing.Document.RevisionId,
                    document.RevisionId,
                    StringComparison.OrdinalIgnoreCase)
                && !options.Force)
            {
                throw new ShareException(
                    ShareCodes.RevisionConflict,
                    "The incoming profile reuses a revision number with different content. "
                    + "Re-run with --force only if you trust the sender.");
            }
            await EnsureNoLocalChangesAsync(existing, game, options.Force, ct).ConfigureAwait(false);
        }

        var preview = await game.PreviewAsync(
            new SharePreviewRequest(
                document,
                existing?.LocalTarget,
                options.Replace),
            ct).ConfigureAwait(false);
        if (!preview.CanApply)
        {
            throw new ShareException(
                ShareCodes.ApplyFailed,
                preview.Conflicts.Count == 0
                    ? preview.Summary
                    : preview.Summary + " " + string.Join("; ", preview.Conflicts));
        }

        Report("apply", $"{document.GameName}: {document.Name} r{document.Revision}");
        var applied = await game.ApplyAsync(
            new ShareApplyRequest(
                document,
                existing?.LocalTarget,
                options.AllowSources,
                options.AllowWrite,
                options.AllowUserData,
                options.Replace,
                options.Force,
                existing?.LocalTargetName,
                options.Include,
                options.Exclude),
            ct).ConfigureAwait(false);
        if (!applied.Succeeded || string.IsNullOrWhiteSpace(applied.LocalTargetId))
        {
            throw new ShareException(
                ShareCodes.ApplyFailed,
                string.IsNullOrWhiteSpace(applied.Detail)
                    ? "The game adapter did not materialize the profile."
                    : applied.Detail);
        }

        var fingerprint = await game.FingerprintAsync(applied.LocalTargetId, ct)
            .ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var stored = await _blobs.SaveAsync(document.Attachments, ct).ConfigureAwait(false);
        var recordDocument = ShareCodec.Sort(document with { Attachments = stored });
        var record = new ShareRecord
        {
            Id = document.ProfileId,
            Name = existing is null
                ? await UniqueNameAsync(document.ProfileId, options.Name ?? document.Name, ct)
                    .ConfigureAwait(false)
                : DisplayName(existing),
            Role = ShareRole.Followed,
            Document = recordDocument,
            LocalTarget = applied.LocalTargetId,
            LocalTargetName = applied.LocalTargetId,
            Feed = source.Feed ?? existing?.Feed,
            Policy = options.Follow
                ? PolicyNames.Track
                : existing?.Policy ?? PolicyNames.Pinned,
            Fingerprint = fingerprint,
            SourceKind = source.SourceKind,
            ConsentSources = options.AllowSources || existing?.ConsentSources == true,
            ConsentWrite = options.AllowWrite || existing?.ConsentWrite == true,
            ConsentUserData = options.AllowUserData || existing?.ConsentUserData == true,
            ConsentReplace = options.Replace || existing?.ConsentReplace == true,
            ConsentLocalChanges = options.Force || existing?.ConsentLocalChanges == true,
            Include = options.Include ?? existing?.Include ?? [],
            Exclude = options.Exclude ?? existing?.Exclude ?? [],
            CreatedAt = existing?.CreatedAt ?? now,
            UpdatedAt = now,
            LastCheckedAt = now,
            LastError = null,
            PublishedRevisionId = existing?.PublishedRevisionId,
            PublishedPath = existing?.PublishedPath,
            History = Append(existing?.History ?? [], new ShareAppliedRevision(
                document.Revision,
                document.RevisionId,
                applied.LocalTargetId,
                now)),
        };
        await _store.SaveAsync(record, ct).ConfigureAwait(false);
        return new ShareImportResult(
            record,
            Updated: existing is not null,
            applied.Applied,
            applied.Warnings);
    }

    /// <summary>Checks one followed profile's feed without applying anything.</summary>
    public async Task<ShareCheckResult> CheckAsync(
        string reference, CancellationToken ct = default)
    {
        var record = await RequireAsync(reference, ct).ConfigureAwait(false);
        if (record.Role != ShareRole.Followed)
        {
            return new ShareCheckResult(record, ShareStatuses.Pinned, null,
                "An owned profile is published, not checked.");
        }
        if (record.Policy != PolicyNames.Track || string.IsNullOrWhiteSpace(record.Feed))
        {
            return new ShareCheckResult(record, ShareStatuses.Pinned, null,
                "This profile is pinned; run 'rl share import' with a newer code to update.");
        }
        var remote = await ReadFeedAsync(record, ct).ConfigureAwait(false);
        if (!string.Equals(
                remote.Document.ProfileId, record.Id, StringComparison.Ordinal))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"The feed at '{record.Feed}' serves a different profile "
                + $"('{remote.Document.Name}'). Refusing to apply it.");
        }
        var game = RequireGame(remote.Document);
        var comparison = Compare(record.Document, remote.Document);
        var sameRevision = string.Equals(
            record.Document.RevisionId, remote.Document.RevisionId, StringComparison.OrdinalIgnoreCase);
        if (comparison == 0 && sameRevision)
        {
            return new ShareCheckResult(
                record, ShareStatuses.Current, remote.Document, "Already current.");
        }
        if (comparison > 0)
        {
            return new ShareCheckResult(
                record, ShareStatuses.FeedOlder, remote.Document,
                $"The feed is revision {remote.Document.Revision}, older than the applied "
                + $"{record.Document.Revision}.");
        }
        if (comparison == 0)
        {
            return new ShareCheckResult(
                record, ShareStatuses.RevisionConflict, remote.Document,
                "The feed reuses the applied revision number with different content.");
        }

        var localChanged = false;
        if (record.Fingerprint is { Length: > 0 } && record.LocalTarget is { Length: > 0 })
        {
            var current = await game.FingerprintAsync(record.LocalTarget, ct).ConfigureAwait(false);
            localChanged = !string.IsNullOrEmpty(current)
                && !string.Equals(current, record.Fingerprint, StringComparison.Ordinal);
        }
        return localChanged
            ? new ShareCheckResult(
                record,
                ShareStatuses.LocalChanges,
                remote.Document,
                "The local target changed since the last apply; an automatic update would "
                + "overwrite those edits.")
            : new ShareCheckResult(
                record, ShareStatuses.UpdateAvailable, remote.Document,
                $"Revision {record.Document.Revision} -> {remote.Document.Revision}.");
    }

    /// <summary>Checks and, for tracked profiles, applies newer revisions using the consent stored
    /// at follow time. A failure on one profile is returned as data and its previous generation
    /// stays active.</summary>
    public async Task<ShareSyncResult> SyncAsync(
        string? reference = null,
        bool checkOnly = false,
        bool force = false,
        CancellationToken ct = default)
    {
        await using var lease = await AcquireAsync(ct).ConfigureAwait(false);
        var records = new List<ShareRecord>();
        if (string.IsNullOrWhiteSpace(reference))
        {
            records.AddRange((await _store.ListAsync(ct).ConfigureAwait(false))
                .Where(record => record.Role == ShareRole.Followed));
        }
        else
        {
            records.Add(await RequireAsync(reference, ct).ConfigureAwait(false));
        }

        var items = new List<ShareSyncItem>();
        foreach (var record in records)
        {
            if (record.Role != ShareRole.Followed || record.Policy != PolicyNames.Track
                || string.IsNullOrWhiteSpace(record.Feed))
            {
                items.Add(new ShareSyncItem(
                    record.Id, DisplayName(record), ShareStatuses.Pinned,
                    record.Document.Revision, null));
                continue;
            }
            try
            {
                var check = await CheckAsync(record.Id, ct).ConfigureAwait(false);
                switch (check.Status)
                {
                    case ShareStatuses.Current:
                        items.Add(new ShareSyncItem(
                            record.Id, DisplayName(record), ShareStatuses.Current,
                            record.Document.Revision, check.Detail));
                        break;
                    case ShareStatuses.UpdateAvailable when checkOnly:
                        items.Add(new ShareSyncItem(
                            record.Id, DisplayName(record), ShareStatuses.UpdateAvailable,
                            check.Remote!.Revision, check.Detail));
                        break;
                    case ShareStatuses.UpdateAvailable:
                        var updated = await ApplyUpdateAsync(
                            record, check.Remote!, force, ct).ConfigureAwait(false);
                        items.Add(new ShareSyncItem(
                            record.Id, DisplayName(record), ShareStatuses.Updated,
                            updated.Document.Revision, null));
                        break;
                    case ShareStatuses.LocalChanges when force || record.ConsentLocalChanges:
                        var forced = await ApplyUpdateAsync(
                            record, check.Remote!, force, ct).ConfigureAwait(false);
                        items.Add(new ShareSyncItem(
                            record.Id, DisplayName(record), ShareStatuses.Updated,
                            forced.Document.Revision, check.Detail));
                        break;
                    case ShareStatuses.LocalChanges:
                        items.Add(new ShareSyncItem(
                            record.Id, DisplayName(record), ShareStatuses.LocalChanges,
                            record.Document.Revision, check.Detail));
                        break;
                    default:
                        items.Add(new ShareSyncItem(
                            record.Id, DisplayName(record), check.Status,
                            record.Document.Revision, check.Detail));
                        break;
                }
            }
            catch (ShareException exception)
            {
                items.Add(new ShareSyncItem(
                    record.Id, DisplayName(record), ShareStatuses.Failed,
                    record.Document.Revision, $"{exception.Code}: {exception.Message}"));
                if (!checkOnly)
                {
                    await _store.SaveAsync(record with
                    {
                        LastCheckedAt = DateTimeOffset.UtcNow,
                        LastError = exception.Message,
                    }, ct).ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                items.Add(new ShareSyncItem(
                    record.Id, DisplayName(record), ShareStatuses.Failed,
                    record.Document.Revision, exception.Message));
                if (!checkOnly)
                {
                    await _store.SaveAsync(record with
                    {
                        LastCheckedAt = DateTimeOffset.UtcNow,
                        LastError = exception.Message,
                    }, ct).ConfigureAwait(false);
                }
            }
        }

        if (!checkOnly)
        {
            // A current profile still records that the check ran, so a status page can show
            // freshness without inventing a background daemon.
            foreach (var item in items.Where(item => item.Status is ShareStatuses.Current
                         or ShareStatuses.Pinned))
            {
                var record = records.First(candidate => candidate.Id == item.ProfileId);
                await _store.SaveAsync(record with
                {
                    LastCheckedAt = DateTimeOffset.UtcNow,
                    LastError = null,
                }, ct).ConfigureAwait(false);
            }
        }
        return new ShareSyncResult(items);
    }

    /// <summary>Writes an owned profile's newest code to a file, or into a folder as
    /// <c>&lt;name&gt;.rlshare</c>. The write is atomic; the folder is the transport a cloud-synced
    /// directory or a static web root can serve without a launcher server.</summary>
    public async Task<SharePublishResult> PublishAsync(
        string reference, string destination, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        await using var lease = await AcquireAsync(ct).ConfigureAwait(false);
        var record = await RequireAsync(reference, ct).ConfigureAwait(false);
        if (record.Role != ShareRole.Owned)
        {
            throw new ShareException(
                ShareCodes.ProfileNotFound,
                $"'{DisplayName(record)}' is followed, not owned. Only a profile this machine "
                + "captured can be published.");
        }
        var code = await CodeAsync(record.Id, ct).ConfigureAwait(false);
        var target = ResolvePublishPath(destination, DisplayName(record), out var isDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(temporary, code.Code + Environment.NewLine, ct)
                .ConfigureAwait(false);
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (IOException)
            {
            }
        }
        var feed = isDirectory ? Path.GetDirectoryName(target)! : target;
        var updated = record with
        {
            Feed = feed,
            PublishedRevisionId = record.Document.RevisionId,
            PublishedPath = target,
            UpdatedAt = DateTimeOffset.UtcNow,
            LastError = null,
        };
        await _store.SaveAsync(updated, ct).ConfigureAwait(false);
        return new SharePublishResult(updated, target);
    }

    /// <summary>Deletes the durable record only. A local instance or game profile is never deleted
    /// by this operation; the game's own delete command remains the destructive surface.</summary>
    public async Task<ShareRecord> RemoveAsync(
        string reference, CancellationToken ct = default)
    {
        await using var lease = await AcquireAsync(ct).ConfigureAwait(false);
        var record = await RequireAsync(reference, ct).ConfigureAwait(false);
        await _store.DeleteAsync(record.Id, ct).ConfigureAwait(false);
        return record;
    }

    /// <summary>Reads a code, a file containing one, a folder containing one, or an http(s) URL.
    /// A file/folder/URL also yields the feed location a follow can poll.</summary>
    public async Task<ShareSourceRead> ReadSourceAsync(
        string reference, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        var text = reference.Trim();
        if (text.StartsWith(ShareCodec.Prefix, StringComparison.Ordinal))
            return new ShareSourceRead(ShareCodec.Decode(text), "code", null);

        if (Uri.TryCreate(text, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https")
        {
            var body = await ReadHttpTextAsync(uri, ct).ConfigureAwait(false);
            return new ShareSourceRead(ShareCodec.Decode(body), "url", uri.AbsoluteUri);
        }

        var path = Path.GetFullPath(text);
        if (Directory.Exists(path))
        {
            var files = Directory.EnumerateFiles(path, "*.rlshare", SearchOption.TopDirectoryOnly)
                .OrderBy(file => file, StringComparer.Ordinal)
                .ToArray();
            if (files.Length == 1)
                return new ShareSourceRead(
                    ShareCodec.Decode(await File.ReadAllTextAsync(files[0], ct)
                        .ConfigureAwait(false)),
                    "file",
                    path);
            throw new ShareException(
                ShareCodes.InvalidProfile,
                files.Length == 0
                    ? $"No .rlshare file was found in '{path}'."
                    : $"'{path}' contains {files.Length} profiles; name one of them: "
                    + string.Join(", ", files.Select(Path.GetFileName)) + ".");
        }
        if (File.Exists(path))
        {
            var body = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            return new ShareSourceRead(ShareCodec.Decode(body), "file", path);
        }
        throw new ShareException(
            ShareCodes.InvalidProfile,
            $"'{reference}' is not a share code, a .rlshare file, a folder or an http(s) URL.");
    }

    private async Task<ShareSourceRead> ReadFeedAsync(
        ShareRecord record, CancellationToken ct)
    {
        var feed = record.Feed
            ?? throw new ShareException(
                ShareCodes.NoFeed,
                $"'{DisplayName(record)}' has no feed. Import it with --follow from a file, folder "
                + "or URL to track updates.");
        if (Uri.TryCreate(feed, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https")
        {
            var body = await ReadHttpTextAsync(uri, ct).ConfigureAwait(false);
            return new ShareSourceRead(ShareCodec.Decode(body), "url", uri.AbsoluteUri);
        }

        var path = Path.GetFullPath(feed);
        if (Directory.Exists(path))
        {
            var named = Path.Combine(path, Slug(DisplayName(record)) + ".rlshare");
            if (File.Exists(named))
                return new ShareSourceRead(
                    ShareCodec.Decode(await File.ReadAllTextAsync(named, ct)
                        .ConfigureAwait(false)),
                    "file",
                    path);
            var files = Directory.EnumerateFiles(path, "*.rlshare", SearchOption.TopDirectoryOnly)
                .OrderBy(file => file, StringComparer.Ordinal)
                .ToArray();
            if (files.Length == 1)
                return new ShareSourceRead(
                    ShareCodec.Decode(await File.ReadAllTextAsync(files[0], ct)
                        .ConfigureAwait(false)),
                    "file",
                    path);
            throw new ShareException(
                ShareCodes.FeedUnreachable,
                $"The feed folder '{path}' has no '{Slug(DisplayName(record))}.rlshare' and "
                + (files.Length == 0
                    ? "no other profile to read."
                    : $"{files.Length} candidates; publish with the same profile name."));
        }
        if (File.Exists(path))
        {
            return new ShareSourceRead(
                ShareCodec.Decode(await File.ReadAllTextAsync(path, ct).ConfigureAwait(false)),
                "file",
                path);
        }
        throw new ShareException(
            ShareCodes.FeedUnreachable,
            $"The feed '{feed}' is not reachable. The last applied profile is untouched.");
    }

    private async Task<ShareRecord> ApplyUpdateAsync(
        ShareRecord record,
        ShareProfileDocument remote,
        bool force,
        CancellationToken ct)
    {
        var game = RequireGame(remote);
        var preview = await game.PreviewAsync(
            new SharePreviewRequest(remote, record.LocalTarget, record.ConsentReplace), ct)
            .ConfigureAwait(false);
        if (!preview.CanApply)
        {
            throw new ShareException(
                ShareCodes.ApplyFailed,
                preview.Conflicts.Count == 0
                    ? preview.Summary
                    : preview.Summary + " " + string.Join("; ", preview.Conflicts));
        }
        Report("update", $"{remote.GameName}: {remote.Name} r{remote.Revision}");
        var applied = await game.ApplyAsync(
            new ShareApplyRequest(
                remote,
                record.LocalTarget,
                record.ConsentSources,
                record.ConsentWrite,
                record.ConsentUserData,
                record.ConsentReplace,
                force || record.ConsentLocalChanges,
                record.LocalTargetName,
                record.Include,
                record.Exclude),
            ct).ConfigureAwait(false);
        if (!applied.Succeeded || string.IsNullOrWhiteSpace(applied.LocalTargetId))
        {
            throw new ShareException(
                ShareCodes.ApplyFailed,
                string.IsNullOrWhiteSpace(applied.Detail)
                    ? "The game adapter did not materialize the new revision."
                    : applied.Detail);
        }
        var fingerprint = await game.FingerprintAsync(applied.LocalTargetId, ct)
            .ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var stored = await _blobs.SaveAsync(remote.Attachments, ct).ConfigureAwait(false);
        var updated = record with
        {
            Document = ShareCodec.Sort(remote with { Attachments = stored }),
            LocalTarget = applied.LocalTargetId,
            Fingerprint = fingerprint,
            UpdatedAt = now,
            LastCheckedAt = now,
            LastError = null,
            History = Append(record.History, new ShareAppliedRevision(
                remote.Revision,
                remote.RevisionId,
                applied.LocalTargetId,
                now)),
        };
        await _store.SaveAsync(updated, ct).ConfigureAwait(false);
        return updated;
    }

    private async Task EnsureNoLocalChangesAsync(
        ShareRecord existing,
        IShareGame game,
        bool force,
        CancellationToken ct)
    {
        if (force || existing.ConsentLocalChanges
            || string.IsNullOrEmpty(existing.Fingerprint)
            || string.IsNullOrEmpty(existing.LocalTarget))
        {
            return;
        }
        var current = await game.FingerprintAsync(existing.LocalTarget, ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(current)
            && !string.Equals(current, existing.Fingerprint, StringComparison.Ordinal))
        {
            throw new ShareException(
                ShareCodes.LocalChanges,
                $"'{DisplayName(existing)}' has local changes since the last apply. Re-run with "
                + "--force to replace them, or copy them aside first.");
        }
    }

    private static void EnsureSelection(
        ShareProfileDocument document, ShareImportOptions options)
    {
        var include = options.Include ?? [];
        var exclude = options.Exclude ?? [];
        if (include.Count == 0 && exclude.Count == 0)
            return;
        if (document.Manifest is null)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                "This profile has no content manifest, so it cannot be filtered per file.");
        }

        var known = document.Manifest.Entries
            .Select(entry => entry.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var id in include.Concat(exclude))
        {
            if (!known.Contains(id))
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    $"The profile has no content entry '{id}'. Run 'rl share preview' to list "
                    + "the exact ids.");
            }
        }
        if (include.Count != 0 && exclude.Count != 0)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                "Use --only or --skip, not both, for one import.");
        }
    }

    private static void EnsureConsent(
        ShareProfileDocument document, ShareImportOptions options)
    {
        if (!options.AllowWrite)
        {
            throw new ShareException(
                ShareCodes.WriteNotAllowed,
                "Importing creates and writes a local game instance or profile. Re-run with --yes "
                + "after previewing with 'rl share preview'.");
        }
        if (document.Sources.Count > 0 && !options.AllowSources)
        {
            throw new ShareException(
                ShareCodes.SourcesNotAllowed,
                "This profile downloads from: "
                + string.Join(", ", document.Sources.Select(source => source.Prefix).Distinct())
                + ". Re-run with --allow-sources all after reviewing the preview.");
        }
    }

    private IShareGame RequireGame(ShareProfileDocument document) =>
        _games.Find(document.GameId)
        ?? throw new ShareException(
            ShareCodes.GameUnsupported,
            $"No share adapter is installed for game '{document.GameId}' "
            + $"({document.GameName}). Install that game module first.");

    private async Task<string> UniqueNameAsync(
        string profileId, string desired, CancellationToken ct)
    {
        var records = await _store.ListAsync(ct).ConfigureAwait(false);
        var name = string.IsNullOrWhiteSpace(desired) ? "shared profile" : desired.Trim();
        if (name.Length > 80)
            name = name[..80].TrimEnd();
        if (records.Any(record => record.Id != profileId && string.Equals(
                DisplayName(record), name, StringComparison.OrdinalIgnoreCase)))
        {
            for (var suffix = 2; ; suffix++)
            {
                var candidate = $"{name} ({suffix})";
                if (records.All(record => record.Id == profileId || !string.Equals(
                        DisplayName(record), candidate, StringComparison.OrdinalIgnoreCase)))
                {
                    return candidate;
                }
            }
        }
        return name;
    }

    private static int Compare(ShareProfileDocument left, ShareProfileDocument right) =>
        left.Revision.CompareTo(right.Revision);

    private static string DisplayName(ShareRecord record) =>
        string.IsNullOrWhiteSpace(record.Name) ? record.Document.Name : record.Name;

    private static IReadOnlyList<ShareAppliedRevision> Append(
        IReadOnlyList<ShareAppliedRevision> history,
        ShareAppliedRevision entry) =>
        history.Append(entry).TakeLast(20).ToArray();

    private async Task<string> ReadHttpTextAsync(Uri uri, CancellationToken ct)
    {
        using var response = await _http.GetAsync(
            uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new ShareException(
                ShareCodes.FeedUnreachable,
                $"The profile URL returned {(int)response.StatusCode} {response.ReasonPhrase}.");
        }
        if (response.Content.Headers.ContentLength is > ShareCodec.MaximumCodeCharacters)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                "The profile URL serves more data than a share code can carry.");
        }
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(
            stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true,
            bufferSize: 16 * 1024, leaveOpen: false);
        var buffer = new char[16 * 1024];
        var text = new StringBuilder();
        while (true)
        {
            var read = await reader.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
                break;
            text.Append(buffer, 0, read);
            if (text.Length > ShareCodec.MaximumCodeCharacters)
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    "The profile URL serves more data than a share code can carry.");
            }
        }
        return text.ToString();
    }

    private static string ResolvePublishPath(
        string destination, string name, out bool isDirectory)
    {
        var path = Path.GetFullPath(destination);
        isDirectory = Directory.Exists(path)
            || destination.EndsWith(Path.DirectorySeparatorChar)
            || destination.EndsWith('/')
            || string.IsNullOrEmpty(Path.GetExtension(path));
        return isDirectory ? Path.Combine(path, Slug(name) + ".rlshare") : path;
    }

    private static string Slug(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(character))
                builder.Append(character);
            else if (character is ' ' or '-' or '_' or '.')
                builder.Append('-');
        }
        var slug = builder.ToString().Trim('-', '.');
        return slug.Length == 0 ? "profile" : slug;
    }

    /// <summary>Serializes mutating sharing work inside this process and, through an exclusive lock
    /// file, across a daemon and a one-shot CLI. A profile apply can download for minutes; the
    /// second process waits rather than writing the same instance or record concurrently. Read-only
    /// previews and checks do not take the lock.</summary>
    private async Task<ShareLease> AcquireAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_lockPath)!);
            var deadline = DateTimeOffset.UtcNow + TimeSpan.FromMinutes(30);
            while (true)
            {
                try
                {
                    var stream = new FileStream(
                        _lockPath,
                        FileMode.OpenOrCreate,
                        FileAccess.ReadWrite,
                        FileShare.None,
                        bufferSize: 1,
                        FileOptions.None);
                    return new ShareLease(stream, _gate);
                }
                catch (IOException) when (DateTimeOffset.UtcNow < deadline)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(250), ct).ConfigureAwait(false);
                }
            }
        }
        catch
        {
            _gate.Release();
            throw;
        }
    }

    private sealed class ShareLease(FileStream stream, SemaphoreSlim gate) : IAsyncDisposable
    {
        private FileStream? _stream = stream;
        private SemaphoreSlim? _gate = gate;

        public ValueTask DisposeAsync()
        {
            _stream?.Dispose();
            _stream = null;
            _gate?.Release();
            _gate = null;
            return ValueTask.CompletedTask;
        }
    }

    private void Report(string stage, string detail) =>
        _progress?.Report(new ShareProgress(stage, detail));
}

/// <summary>A star-import is not available for extension methods on a record; this one keeps the
/// adapter's error text readable without repeating a fallback.</summary>
internal static class ShareDocumentExtensions
{
    public static string GameDisplayName(this ShareProfileDocument document) =>
        string.IsNullOrWhiteSpace(document.GameName) ? document.GameId : document.GameName;
}
