using System.Text;
using Re.GameKit;
using System.Text.Json;
using Re.Abi;
using Re.Product;
using Re.Product.Sharing;

namespace Re.Sharing;

/// <summary>One target list plus the adapters that could not be read. A broken game module must
/// not hide the healthy ones, exactly as the overview treats a failed game inspection.</summary>
public sealed record ShareTargetListing(
    IReadOnlyList<GameTarget> Targets,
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

/// <summary>A read-only import preview with the exact code that was inspected and the opaque plan
/// identity an import can require with <see cref="ShareImportOptions.ExpectedPlanId"/>.</summary>
public sealed record SharePreviewResult(
    ShareProfileDocument Document,
    SharePreview Preview,
    int CodeLength,
    string SourceKind,
    string? Feed,
    string PlanId);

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
    string? Detail)
{
    /// <summary>The stable refusal code when the item failed with a <see cref="ShareException"/>.</summary>
    public string? Code { get; init; }
}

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

/// <summary>A published code and the file it was written to. <see cref="Refreshed"/> is true when
/// publish captured the current local target first instead of writing a stale saved revision.</summary>
public sealed record SharePublishResult(ShareRecord Record, string Path)
{
    /// <summary>Whether publish refreshed the profile before writing.</summary>
    public bool Refreshed { get; init; }
}

/// <summary>The outcome of restoring one stored generation.</summary>
public sealed record ShareRollbackResult(
    ShareRecord Record,
    int FromRevision,
    int ToRevision,
    IReadOnlyList<string> Applied,
    IReadOnlyList<string> Warnings);

/// <summary>How one preview is rendered. <see cref="Replace"/> participates in the plan identity,
/// so a caller that intends to import with replacement consent previews with the same value.</summary>
public sealed record SharePreviewOptions(bool Replace = false)
{
    /// <summary>Manifest entry ids the preview would include, or null for every entry.</summary>
    public IReadOnlyList<string>? Include { get; init; }

    /// <summary>Manifest entry ids the preview would skip, or null for none.</summary>
    public IReadOnlyList<string>? Exclude { get; init; }

    /// <summary>Whether the preview evaluates preserving local additions. Null follows the
    /// existing record's persisted opt-in; true or false previews that exact choice.</summary>
    public bool? PreserveLocalAdditions { get; init; }
}

/// <summary>The consent a caller grants for one import. A follow stores the exact source prefixes
/// on the record so later updates do not re-ask for those hosts; a source added by a later
/// revision still needs a new grant. <see cref="Force"/> applies to this operation only and is
/// never inherited by a later automatic update.</summary>
public sealed record ShareImportOptions(
    string? Name = null,
    bool Follow = false,
    bool AutoApply = false,
    ShareSourceConsent? Sources = null,
    bool AllowWrite = false,
    bool AllowUserData = false,
    bool Replace = false,
    bool Force = false,
    IReadOnlyList<string>? Include = null,
    IReadOnlyList<string>? Exclude = null,
    string? ExpectedPlanId = null,
    string? ExpectedRevisionId = null)
{
    /// <summary>Opt this received profile in to preserving genuine local additions across
    /// updates. Same-feed re-imports keep the stored choice when this is false; a different feed
    /// resets it unless set again.</summary>
    public bool PreserveLocalAdditions { get; init; }
}

/// <summary>Game-neutral shared profiles over the adapters registered by game modules. It owns the
/// code format, attachment custody, revisions, durable records, feeds and the safety rules; it knows
/// no game and never touches a game's files itself.</summary>
public sealed class ShareManager
{
    private readonly ShareGameRegistry _games;
    private readonly IGameTargetRegistry? _targets;
    private readonly IGameTargetCheckpoints? _checkpoints;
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
        IProgress<ShareProgress>? progress = null,
        IGameTargetRegistry? targets = null,
        IGameTargetCheckpoints? checkpoints = null)
    {
        _games = games ?? throw new ArgumentNullException(nameof(games));
        _targets = targets;
        _checkpoints = checkpoints;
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
        var shareGameIds = _games.Games
            .Select(game => game.GameId)
            .ToHashSet(StringComparer.Ordinal);
        var targets = new List<GameTarget>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_targets is not null)
        {
            foreach (var target in await _targets.ListAsync(null, ct).ConfigureAwait(false))
            {
                if (target is null
                    || !shareGameIds.Contains(target.GameId)
                    || !target.HasCapability(GameTargetCapabilities.Share))
                {
                    continue;
                }
                if (seen.Add(TargetKey(target.GameId, target.Id)))
                    targets.Add(target);
            }
        }

        var errors = new List<string>();
        foreach (var game in _games.Games)
        {
            try
            {
                var local = await game.ListTargetsAsync(ct).ConfigureAwait(false) ?? [];
                foreach (var adapterTarget in local)
                {
                    if (adapterTarget is null)
                        continue;
                    var target = FromAdapter(game, adapterTarget);
                    if (seen.Add(TargetKey(target.GameId, target.Id)))
                        targets.Add(target);
                }
            }
            catch (Exception exception)
                when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                errors.Add($"{game.DisplayName}: {exception.Message}");
            }
        }
        return new ShareTargetListing(
            targets.OrderBy(target => target.GameId, StringComparer.Ordinal)
                .ThenBy(target => target.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(target => target.Id, StringComparer.Ordinal)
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
        var platformTarget = await FindTargetAsync(gameId, targetId, ct).ConfigureAwait(false);
        var game = platformTarget is not null
            ? _games.Find(platformTarget.GameId)
                ?? throw new ShareException(
                    ShareCodes.GameUnsupported,
                    $"No share adapter is installed for game '{platformTarget.GameId}'. "
                    + "Install that game module.")
            : gameId is null
                ? await _games.FindByTargetAsync(targetId, ct).ConfigureAwait(false)
                    ?? throw new ShareException(
                        ShareCodes.GameUnsupported,
                        $"No installed share adapter owns target '{targetId}'. Run: rl share targets")
                : _games.Find(gameId)
                    ?? throw new ShareException(
                        ShareCodes.GameUnsupported,
                        $"No share adapter is installed for game '{gameId}'. Install that game module.");
        var target = platformTarget;
        if (target is null)
        {
            var targets = await game.ListTargetsAsync(ct).ConfigureAwait(false) ?? [];
            target = targets.FirstOrDefault(candidate => candidate is not null && string.Equals(
                    candidate.Id, targetId, StringComparison.OrdinalIgnoreCase))
                is { } matched
                ? FromAdapter(game, matched)
                : throw new ShareException(
                    ShareCodes.ProfileNotFound,
                    $"{game.DisplayName} has no local target '{targetId}'. Run: rl share targets");
        }
        EnsurePayloadContract(game);
        var adapterTarget = ToAdapterTarget(target);
        var effectiveName = string.IsNullOrWhiteSpace(name) ? target.Name : name.Trim();
        Report("capture", $"{game.DisplayName}: {target.Name}");
        var capture = await game.CaptureAsync(
            new ShareCaptureRequest(
                adapterTarget, effectiveName, description, author, includeUserFiles),
            ct).ConfigureAwait(false)
            ?? throw new ShareException(
                ShareCodes.InvalidProfile,
                $"{game.DisplayName} returned no capture.");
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
            TargetKind = GameTargetTokens.Kind(target.Kind),
            Fingerprint = await game.FingerprintAsync(target.Id, ct).ConfigureAwait(false),
            IncludeUserFiles = includeUserFiles,
            CaptureWarning = capture.Warning,
            CreatedAt = now,
            UpdatedAt = now,
            History =
            [
                new ShareAppliedRevision(1, revisionId, target.Id, now)
                {
                    Document = document,
                },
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
        return await RefreshCoreAsync(record, ct).ConfigureAwait(false);
    }

    /// <summary>Refreshes one already-loaded owner record while the caller holds the operation
    /// lease. Publish uses it to write the current target instead of a stale saved revision.</summary>
    private async Task<ShareRecord> RefreshCoreAsync(ShareRecord record, CancellationToken ct)
    {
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
        EnsurePayloadContract(game);
        var targets = await game.ListTargetsAsync(ct).ConfigureAwait(false) ?? [];
        var target = targets.FirstOrDefault(candidate => candidate is not null && string.Equals(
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
            ct).ConfigureAwait(false)
            ?? throw new ShareException(
                ShareCodes.InvalidProfile,
                $"{game.DisplayName} returned no capture.");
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
        var history = Append(
            record.History,
            new ShareAppliedRevision(
                revision,
                document.RevisionId,
                target.Id,
                now)
            {
                Document = document,
            },
            out var droppedCheckpoints);
        var refreshed = record with
        {
            Document = document,
            Fingerprint = await game.FingerprintAsync(target.Id, ct).ConfigureAwait(false),
            CaptureWarning = capture.Warning,
            UpdatedAt = now,
            LastError = null,
            History = history,
        };
        await _store.SaveAsync(refreshed, ct).ConfigureAwait(false);
        await RemoveCheckpointsAsync(droppedCheckpoints).ConfigureAwait(false);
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
        string reference,
        SharePreviewOptions? options = null,
        CancellationToken ct = default)
    {
        options ??= new SharePreviewOptions();
        var source = await ReadSourceAsync(reference, ct).ConfigureAwait(false);
        var game = RequireGame(source.Document);
        EnsureSelection(source.Document, options.Include, options.Exclude);
        var existing = await _store.GetAsync(source.Document.ProfileId, ct).ConfigureAwait(false);
        if (existing is not null
            && !string.Equals(existing.Document.GameId, source.Document.GameId, StringComparison.Ordinal))
        {
            throw new ShareException(
                ShareCodes.FeedIdentityChanged,
                $"Profile id '{source.Document.ProfileId}' is already recorded for "
                + $"'{existing.Document.GameName}', not '{source.Document.GameName}'.");
        }
        Report("preview", $"{source.Document.GameName}: {source.Document.Name}");
        var preserve = options.PreserveLocalAdditions
            ?? existing?.PreserveLocalAdditions
            ?? false;
        if (preserve)
        {
            EnsurePreserveSupported(game);
            if (existing is not null)
                await EnsurePreserveTargetAsync(game, existing, ct).ConfigureAwait(false);
        }
        var preview = await game.PreviewAsync(
            new SharePreviewRequest(
                source.Document,
                existing?.LocalTarget,
                options.Replace)
            {
                Include = options.Include,
                Exclude = options.Exclude,
                PreserveLocalAdditions = preserve,
                Previous = existing?.Document,
            },
            ct).ConfigureAwait(false)
            ?? throw new ShareException(
                ShareCodes.InvalidProfile,
                $"{game.DisplayName} returned no preview.");
        preview = WithCapabilities(game, preview);
        var planId = ShareCodec.ComputePlanId(
            source.Document, preview, existing?.LocalTarget, options.Replace,
            options.Include, options.Exclude, preserve);
        return new SharePreviewResult(
            source.Document,
            preview,
            ShareCodec.Encode(source.Document).Length,
            source.SourceKind,
            source.Feed,
            planId);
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
        EnsureExpectedRevision(options, document);
        if (options.Follow && source.Feed is null)
        {
            throw new ShareException(
                ShareCodes.NoFeed,
                "A one-shot code has no feed to follow. Send the code as a .rlshare file or "
                + "publish it to a folder/URL, then import that location with --follow.");
        }
        if (options.AutoApply && !options.Follow)
        {
            throw new ShareException(
                ShareCodes.NoFeed,
                "Auto-apply needs a followed feed. Import a file, folder or URL with --follow "
                + "--auto-apply, or enable it later with 'rl share policy'.");
        }

        var existing = await _store.GetAsync(document.ProfileId, ct).ConfigureAwait(false);
        if (existing is not null
            && !string.Equals(
                existing.Document.GameId, document.GameId, StringComparison.Ordinal))
        {
            throw new ShareException(
                ShareCodes.FeedIdentityChanged,
                $"Profile id '{document.ProfileId}' is already recorded for "
                + $"'{existing.Document.GameName}', not '{document.GameName}'. Refusing to "
                + "overwrite the followed identity; import it as a separate profile.");
        }
        if (existing is { Role: ShareRole.Owned })
        {
            throw new ShareException(
                ShareCodes.ApplyFailed,
                $"'{DisplayName(existing)}' is owned by this machine. Use 'rl share refresh' and "
                + "'rl share publish' instead of importing it.");
        }

        var feedChanged = !string.IsNullOrWhiteSpace(source.Feed)
            && !SameFeed(existing?.Feed, source.Feed);
        var consentPrefixes = ResolveImportConsent(document, options, existing, feedChanged);
        EnsureSelection(document, options.Include, options.Exclude);
        var preserveLocalAdditions = options.PreserveLocalAdditions
            || (!feedChanged && existing?.PreserveLocalAdditions == true);
        if (preserveLocalAdditions)
            EnsurePreserveSupported(game);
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
            if (preserveLocalAdditions)
                await EnsurePreserveTargetAsync(game, existing, ct).ConfigureAwait(false);
            else
                await EnsureNoLocalChangesAsync(existing, game, options.Force, ct)
                    .ConfigureAwait(false);
        }

        var preview = await game.PreviewAsync(
            new SharePreviewRequest(
                document,
                existing?.LocalTarget,
                options.Replace)
            {
                Include = options.Include,
                Exclude = options.Exclude,
                PreserveLocalAdditions = preserveLocalAdditions,
                Previous = existing?.Document,
            },
            ct).ConfigureAwait(false)
            ?? throw new ShareException(
                ShareCodes.InvalidProfile,
                $"{game.DisplayName} returned no preview.");
        preview = WithCapabilities(game, preview);
        EnsureExpectedPlan(
            options,
            ShareCodec.ComputePlanId(
                document, preview, existing?.LocalTarget, options.Replace,
                options.Include, options.Exclude, preserveLocalAdditions));
        if (!preview.CanApply)
            throw PreviewRefusal(preview);
        if (preview.RequiresUserData && !options.AllowUserData)
        {
            throw new ShareException(
                ShareCodes.WriteNotAllowed,
                "This profile writes user-owned config files. Re-run with --allow-user-data "
                + "after reviewing the preview.");
        }

        var stored = await _blobs.SaveAsync(document.Attachments, ct).ConfigureAwait(false);
        var staged = existing is null
            ? await StageAsync(document, preview, ct).ConfigureAwait(false)
            : null;
        var applyTarget = staged?.Id ?? existing?.LocalTarget;
        string? checkpointId;
        try
        {
            checkpointId = staged is null
                ? await CheckpointAsync(
                    document.GameId,
                    applyTarget,
                    $"share import {document.Name} r{document.Revision}",
                    ct).ConfigureAwait(false)
                : null;
        }
        catch
        {
            await DeleteStageAsync(staged, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        Report("apply", $"{document.GameName}: {document.Name} r{document.Revision}");
        ShareApplyResult applied;
        try
        {
            applied = await game.ApplyAsync(
                new ShareApplyRequest(
                    document,
                    applyTarget,
                    consentPrefixes.Count > 0,
                    options.AllowWrite,
                    options.AllowUserData,
                    options.Replace,
                    options.Force,
                    staged?.Name ?? existing?.LocalTargetName,
                    options.Include,
                    options.Exclude)
                {
                    Sources = new ShareSourceConsent(false, consentPrefixes),
                    PreserveLocalAdditions = preserveLocalAdditions,
                    Previous = existing?.Document,
                },
                ct).ConfigureAwait(false);
            if (!applied.Succeeded || string.IsNullOrWhiteSpace(applied.LocalTargetId))
            {
                throw new ShareException(
                    ShareCodes.ApplyFailed,
                    string.IsNullOrWhiteSpace(applied.Detail)
                        ? "The game adapter did not materialize the profile."
                        : applied.Detail);
            }
        }
        catch (OperationCanceledException)
        {
            await CompensateAsync(checkpointId, staged).ConfigureAwait(false);
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var restore = await CompensateAsync(checkpointId, staged).ConfigureAwait(false);
            throw AsApplyFailure(exception, restore);
        }

        try
        {
            var fingerprint = await game.FingerprintAsync(applied.LocalTargetId, ct)
                .ConfigureAwait(false);
            var resolvedTargetKind = await ResolveTargetKindAsync(
                document.GameId, applied.LocalTargetId, ct).ConfigureAwait(false);
            if (resolvedTargetKind is null && staged is not null)
                resolvedTargetKind = GameTargetTokens.Kind(staged.Kind);
            var now = DateTimeOffset.UtcNow;
            var recordDocument = ShareCodec.Sort(document with { Attachments = stored });
            var history = Append(
                existing?.History ?? [],
                new ShareAppliedRevision(
                    document.Revision,
                    document.RevisionId,
                    applied.LocalTargetId,
                    now)
                {
                    Document = recordDocument,
                    CheckpointId = checkpointId,
                },
                out var droppedCheckpoints);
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
                TargetKind = resolvedTargetKind ?? existing?.TargetKind,
                Feed = source.Feed ?? existing?.Feed,
                Policy = options.Follow
                    ? PolicyNames.Track
                    : existing?.Policy ?? PolicyNames.Pinned,
                AutoApply = options.AutoApply || (!feedChanged && existing?.AutoApply == true),
                PreserveLocalAdditions = preserveLocalAdditions,
                Fingerprint = fingerprint,
                SourceKind = source.SourceKind,
                ConsentSources = false,
                ConsentSourcePrefixes = consentPrefixes,
                ConsentWrite = options.AllowWrite || existing?.ConsentWrite == true,
                ConsentUserData = options.AllowUserData
                    || (!feedChanged && existing?.ConsentUserData == true),
                ConsentReplace = options.Replace
                    || (!feedChanged && existing?.ConsentReplace == true),
                Include = options.Include ?? existing?.Include ?? [],
                Exclude = options.Exclude ?? existing?.Exclude ?? [],
                CreatedAt = existing?.CreatedAt ?? now,
                UpdatedAt = now,
                LastCheckedAt = now,
                LastError = null,
                PublishedRevisionId = existing?.PublishedRevisionId,
                PublishedPath = existing?.PublishedPath,
                History = history,
            };
            await _store.SaveAsync(record, ct).ConfigureAwait(false);
            if (staged is not null
                && !string.Equals(staged.Id, applied.LocalTargetId, StringComparison.Ordinal))
            {
                await DeleteStageAsync(staged, CancellationToken.None).ConfigureAwait(false);
            }
            await RemoveCheckpointsAsync(droppedCheckpoints).ConfigureAwait(false);
            return new ShareImportResult(
                record,
                Updated: existing is not null,
                applied.Applied,
                applied.Warnings);
        }
        catch (OperationCanceledException)
        {
            await CompensateAsync(checkpointId, staged).ConfigureAwait(false);
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var restore = await CompensateAsync(checkpointId, staged).ConfigureAwait(false);
            throw AsApplyFailure(exception, restore);
        }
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
        await EnsureFeedIdentityAsync(record, remote.Document, ct).ConfigureAwait(false);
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

        var missingSources = MissingSources(remote.Document, StoredSourcePrefixes(record));
        if (missingSources.Length > 0)
        {
            return new ShareCheckResult(
                record, ShareStatuses.ConsentRequired, remote.Document,
                $"Revision {remote.Document.Revision} declares new source(s): "
                + string.Join(", ", missingSources)
                + ". Review it and re-run 'rl share import' with --allow-sources "
                + string.Join(",", missingSources) + ".");
        }

        if (record.PreserveLocalAdditions)
        {
            if (!SupportsLocalAdditions(game))
            {
                return new ShareCheckResult(
                    record,
                    ShareStatuses.PreserveConflict,
                    remote.Document,
                    $"{game.DisplayName} cannot safely preserve local additions. Turn the "
                    + "opt-in off before updating.");
            }
            var localTarget = record.LocalTarget;
            if (string.IsNullOrWhiteSpace(localTarget)
                || string.IsNullOrEmpty(await game.FingerprintAsync(localTarget, ct)
                    .ConfigureAwait(false)))
            {
                return new ShareCheckResult(
                    record,
                    ShareStatuses.PreserveConflict,
                    remote.Document,
                    "The local target is unknown or unreadable; refusing to preserve local "
                    + "additions on an unknown target.");
            }
            var guarded = WithCapabilities(
                game,
                await game.PreviewAsync(
                    new SharePreviewRequest(
                        remote.Document, record.LocalTarget, record.ConsentReplace)
                    {
                        Include = record.Include,
                        Exclude = record.Exclude,
                        PreserveLocalAdditions = true,
                        Previous = record.Document,
                    },
                    ct).ConfigureAwait(false)
                    ?? throw new ShareException(
                        ShareCodes.InvalidProfile,
                        $"{game.DisplayName} returned no preview."));
            if (!guarded.CanApply)
            {
                if (guarded.RefusalCode is ShareCodes.PreserveConflict
                    or ShareCodes.PreserveUnsupported)
                {
                    return new ShareCheckResult(
                        record,
                        ShareStatuses.PreserveConflict,
                        remote.Document,
                        guarded.Conflicts.Count == 0
                            ? guarded.Summary
                            : string.Join("; ", guarded.Conflicts));
                }
                throw PreviewRefusal(guarded);
            }
            var kept = guarded.Files.Count(row => row.Change == ShareFileChanges.Preserve);
            return new ShareCheckResult(
                record,
                ShareStatuses.UpdateAvailable,
                remote.Document,
                $"Revision {record.Document.Revision} -> {remote.Document.Revision}"
                + (kept == 0 ? "." : $"; {kept} local addition(s) will be preserved."));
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
        bool autoApplyOnly = false,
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
                    case ShareStatuses.UpdateAvailable:
                        var automatic = autoApplyOnly
                            && record.AutoApply
                            && await AutoApplyAllowedAsync(record, ct).ConfigureAwait(false);
                        if (checkOnly || (autoApplyOnly && !automatic))
                        {
                            items.Add(new ShareSyncItem(
                                record.Id,
                                DisplayName(record),
                                checkOnly ? ShareStatuses.UpdateAvailable : ShareStatuses.CheckOnly,
                                check.Remote!.Revision,
                                checkOnly
                                    ? check.Detail
                                    : "Auto-apply is off or the target rules do not allow it; "
                                        + $"run 'rl share update {record.Name}' to apply."));
                            break;
                        }
                        var updated = await ApplyUpdateAsync(
                            record, check.Remote!, force, automatic, ct).ConfigureAwait(false);
                        items.Add(new ShareSyncItem(
                            record.Id, DisplayName(record), ShareStatuses.Updated,
                            updated.Document.Revision, null));
                        break;
                    case ShareStatuses.LocalChanges when force:
                        var forced = await ApplyUpdateAsync(
                            record, check.Remote!, force: true, automatic: false, ct)
                            .ConfigureAwait(false);
                        items.Add(new ShareSyncItem(
                            record.Id, DisplayName(record), ShareStatuses.Updated,
                            forced.Document.Revision, check.Detail));
                        break;
                    case ShareStatuses.LocalChanges:
                        items.Add(new ShareSyncItem(
                            record.Id, DisplayName(record), ShareStatuses.LocalChanges,
                            record.Document.Revision, check.Detail));
                        break;
                    case ShareStatuses.ConsentRequired:
                        items.Add(new ShareSyncItem(
                            record.Id, DisplayName(record), ShareStatuses.ConsentRequired,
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
                var preserveConflict = exception.Code is ShareCodes.PreserveConflict
                    or ShareCodes.PreserveUnsupported;
                items.Add(new ShareSyncItem(
                    record.Id,
                    DisplayName(record),
                    preserveConflict ? ShareStatuses.PreserveConflict : ShareStatuses.Failed,
                    record.Document.Revision,
                    $"{exception.Code}: {exception.Message}")
                {
                    Code = exception.Code,
                });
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
            // Every non-applying outcome still records that the check ran, so a status page can
            // show freshness without inventing work. Updated rows were already saved by the apply.
            foreach (var item in items.Where(item => item.Status is ShareStatuses.Current
                         or ShareStatuses.Pinned
                         or ShareStatuses.CheckOnly
                         or ShareStatuses.UpdateAvailable
                         or ShareStatuses.LocalChanges
                         or ShareStatuses.ConsentRequired
                         or ShareStatuses.FeedOlder
                         or ShareStatuses.RevisionConflict
                         or ShareStatuses.PreserveConflict))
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

    /// <summary>Turns the background apply permission on or off for one followed profile. The
    /// timer still checks a tracked feed when this is off; it only reports the newer revision.</summary>
    public async Task<ShareRecord> SetAutoApplyAsync(
        string reference, bool enabled, CancellationToken ct = default)
    {
        await using var lease = await AcquireAsync(ct).ConfigureAwait(false);
        var record = await RequireAsync(reference, ct).ConfigureAwait(false);
        if (record.Role != ShareRole.Followed)
        {
            throw new ShareException(
                ShareCodes.ProfileNotFound,
                $"'{DisplayName(record)}' is owned by this machine. Auto-apply only applies to a "
                + "followed profile.");
        }
        if (enabled
            && (record.Policy != PolicyNames.Track || string.IsNullOrWhiteSpace(record.Feed)))
        {
            throw new ShareException(
                ShareCodes.NoFeed,
                $"'{DisplayName(record)}' is not following a feed. Import it with --follow before "
                + "enabling auto-apply.");
        }
        if (enabled && !await AutoApplyAllowedAsync(record, ct).ConfigureAwait(false))
        {
            throw new ShareException(
                ShareCodes.AutoApplyUnsupported,
                $"'{DisplayName(record)}' targets a global state that does not allow a background "
                + "apply. Run 'rl share update' explicitly instead.");
        }
        var updated = record with
        {
            AutoApply = enabled,
            UpdatedAt = DateTimeOffset.UtcNow,
            LastError = null,
        };
        await _store.SaveAsync(updated, ct).ConfigureAwait(false);
        return updated;
    }

    /// <summary>Whether the record's installed game adapter declares safe local-additions
    /// preservation. A missing adapter or one without the declaration returns false.</summary>
    public async Task<bool> SupportsLocalAdditionsAsync(
        string reference, CancellationToken ct = default)
    {
        var record = await RequireAsync(reference, ct).ConfigureAwait(false);
        return _games.Find(record.Document.GameId) is { } game
            && SupportsLocalAdditions(game);
    }

    /// <summary>Whether the background timer may currently apply a newer revision to this
    /// profile: it must be followed from a feed and the target's declared rules, isolation or
    /// checkpoint capability must permit a background write.</summary>
    public async Task<bool> AutoApplyAvailableAsync(
        string reference, CancellationToken ct = default)
    {
        var record = await RequireAsync(reference, ct).ConfigureAwait(false);
        if (record.Role != ShareRole.Followed
            || record.Policy != PolicyNames.Track
            || string.IsNullOrWhiteSpace(record.Feed))
        {
            return false;
        }
        return await AutoApplyAllowedAsync(record, ct).ConfigureAwait(false);
    }

    /// <summary>Turns explicit preservation of genuine local additions on or off for one followed
    /// profile. Enabling requires an adapter that declares safe preservation and a readable local
    /// target; it never opts in automatically.</summary>
    public async Task<ShareRecord> SetPreserveLocalAdditionsAsync(
        string reference, bool enabled, CancellationToken ct = default)
    {
        await using var lease = await AcquireAsync(ct).ConfigureAwait(false);
        var record = await RequireAsync(reference, ct).ConfigureAwait(false);
        if (record.Role != ShareRole.Followed)
        {
            throw new ShareException(
                ShareCodes.ProfileNotFound,
                $"'{DisplayName(record)}' is owned by this machine. Preserving local additions "
                + "only applies to a received profile.");
        }
        if (enabled)
        {
            var game = RequireGame(record.Document);
            EnsurePreserveSupported(game);
            await EnsurePreserveTargetAsync(game, record, ct).ConfigureAwait(false);
        }
        var updated = record with
        {
            PreserveLocalAdditions = enabled,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        await _store.SaveAsync(updated, ct).ConfigureAwait(false);
        return updated;
    }

    /// <summary>Restores one generation already stored on this machine. Applying an older
    /// document is the adapter's normal materialize path; the stored snapshot removes the need to
    /// read a feed that may no longer serve it. Auto-apply is turned off so the next timer cannot
    /// immediately undo the rollback.</summary>
    public async Task<ShareRollbackResult> RollbackAsync(
        string reference,
        int? revision = null,
        bool force = false,
        CancellationToken ct = default)
    {
        await using var lease = await AcquireAsync(ct).ConfigureAwait(false);
        var record = await RequireAsync(reference, ct).ConfigureAwait(false);
        if (record.Role != ShareRole.Followed)
        {
            throw new ShareException(
                ShareCodes.ProfileNotFound,
                $"'{DisplayName(record)}' is owned by this machine. Roll back a followed profile.");
        }
        if (string.IsNullOrWhiteSpace(record.LocalTarget))
        {
            throw new ShareException(
                ShareCodes.RollbackUnavailable,
                $"'{DisplayName(record)}' has no materialized target to restore.");
        }
        if (!record.ConsentWrite)
        {
            throw new ShareException(
                ShareCodes.WriteNotAllowed,
                "This record never granted local write consent. Re-import it with --yes first.");
        }

        var snapshots = record.History
            .Where(entry => entry.Document is not null)
            .ToArray();
        var target = revision is not null
            ? snapshots.LastOrDefault(entry => entry.Revision == revision.Value)
            : PreviousGeneration(snapshots, record.Document.RevisionId);
        if (target?.Document is null)
        {
            throw new ShareException(
                ShareCodes.RollbackUnavailable,
                revision is not null
                    ? $"No stored generation r{revision} is available for "
                        + $"'{DisplayName(record)}'. Only this build's applied snapshots can be "
                        + "restored."
                    : $"'{DisplayName(record)}' has no earlier stored generation to restore. "
                        + "Apply at least one update first.");
        }
        if (string.Equals(
                target.RevisionId, record.Document.RevisionId, StringComparison.OrdinalIgnoreCase))
        {
            throw new ShareException(
                ShareCodes.RollbackUnavailable,
                $"Revision {target.Revision} is already the active generation.");
        }

        var snapshot = target.Document;
        var sourcePrefixes = ResolveUpdateConsent(record, snapshot);
        var game = RequireGame(snapshot);
        var preserve = record.PreserveLocalAdditions;
        if (preserve)
        {
            EnsurePreserveSupported(game);
            await EnsurePreserveTargetAsync(game, record, ct).ConfigureAwait(false);
        }
        var hydrated = await _blobs.HydrateAsync(snapshot, ct).ConfigureAwait(false);
        var preview = await game.PreviewAsync(
            new SharePreviewRequest(hydrated, record.LocalTarget, record.ConsentReplace)
            {
                Include = record.Include,
                Exclude = record.Exclude,
                PreserveLocalAdditions = preserve,
                Previous = record.Document,
            },
            ct).ConfigureAwait(false)
            ?? throw new ShareException(
                ShareCodes.InvalidProfile,
                $"{game.DisplayName} returned no preview.");
        preview = WithCapabilities(game, preview);
        if (!preview.CanApply)
            throw PreviewRefusal(preview);
        if (preview.RequiresUserData && !record.ConsentUserData)
        {
            throw new ShareException(
                ShareCodes.WriteNotAllowed,
                "This stored generation writes user-owned config files, but the follow never "
                + "granted user-data consent.");
        }

        var checkpointId = await CheckpointAsync(
            snapshot.GameId,
            record.LocalTarget,
            $"share rollback {snapshot.Name} to r{snapshot.Revision}",
            ct).ConfigureAwait(false);
        var fromRevision = record.Document.Revision;
        Report("rollback", $"{snapshot.GameName}: {snapshot.Name} r{snapshot.Revision}");
        ShareApplyResult applied;
        try
        {
            applied = await game.ApplyAsync(
                new ShareApplyRequest(
                    hydrated,
                    record.LocalTarget,
                    sourcePrefixes.Count > 0,
                    record.ConsentWrite,
                    record.ConsentUserData,
                    record.ConsentReplace,
                    force,
                    record.LocalTargetName,
                    record.Include,
                    record.Exclude)
                {
                    Sources = new ShareSourceConsent(false, sourcePrefixes),
                    PreserveLocalAdditions = preserve,
                    Previous = record.Document,
                },
                ct).ConfigureAwait(false);
            if (!applied.Succeeded || string.IsNullOrWhiteSpace(applied.LocalTargetId))
            {
                throw new ShareException(
                    ShareCodes.ApplyFailed,
                    string.IsNullOrWhiteSpace(applied.Detail)
                        ? "The game adapter did not restore the stored generation."
                        : applied.Detail);
            }
        }
        catch (OperationCanceledException)
        {
            await CompensateAsync(checkpointId, null).ConfigureAwait(false);
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var restore = await CompensateAsync(checkpointId, null).ConfigureAwait(false);
            throw AsApplyFailure(exception, restore);
        }

        try
        {
            var fingerprint = await game.FingerprintAsync(applied.LocalTargetId, ct)
                .ConfigureAwait(false);
            var now = DateTimeOffset.UtcNow;
            var recordDocument = ShareCodec.Sort(snapshot);
            var history = Append(
                record.History,
                new ShareAppliedRevision(
                    recordDocument.Revision,
                    recordDocument.RevisionId,
                    applied.LocalTargetId,
                    now)
                {
                    Document = recordDocument,
                    CheckpointId = checkpointId,
                },
                out var droppedCheckpoints);
            var updated = record with
            {
                Document = recordDocument,
                AutoApply = false,
                LocalTarget = applied.LocalTargetId,
                TargetKind = await ResolveTargetKindAsync(
                    recordDocument.GameId, applied.LocalTargetId, ct).ConfigureAwait(false)
                    ?? record.TargetKind,
                Fingerprint = fingerprint,
                UpdatedAt = now,
                LastCheckedAt = now,
                LastError = null,
                History = history,
            };
            await _store.SaveAsync(updated, ct).ConfigureAwait(false);
            await RemoveCheckpointsAsync(droppedCheckpoints).ConfigureAwait(false);
            return new ShareRollbackResult(
                updated,
                fromRevision,
                recordDocument.Revision,
                applied.Applied,
                applied.Warnings);
        }
        catch (OperationCanceledException)
        {
            await CompensateAsync(checkpointId, null).ConfigureAwait(false);
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var restore = await CompensateAsync(checkpointId, null).ConfigureAwait(false);
            throw AsApplyFailure(exception, restore);
        }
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
        if (string.IsNullOrWhiteSpace(record.LocalTarget))
        {
            throw new ShareException(
                ShareCodes.ApplyFailed,
                $"'{DisplayName(record)}' has no local target to capture. Re-create the profile.");
        }
        var game = RequireGame(record.Document);
        var currentFingerprint = await game.FingerprintAsync(record.LocalTarget, ct)
            .ConfigureAwait(false);
        var refreshed = false;
        var fingerprintKnown = !string.IsNullOrEmpty(currentFingerprint)
            || !string.IsNullOrEmpty(record.Fingerprint);
        if (!fingerprintKnown
            || !string.Equals(currentFingerprint, record.Fingerprint, StringComparison.Ordinal))
        {
            record = await RefreshCoreAsync(record, ct).ConfigureAwait(false);
            refreshed = true;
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
        return new SharePublishResult(updated, target)
        {
            Refreshed = refreshed,
        };
    }

    /// <summary>Deletes the durable record and unreferenced attachment blobs. A local instance or
    /// game profile is never deleted by this operation; the game's own delete command remains the
    /// destructive surface.</summary>
    public async Task<ShareRecord> RemoveAsync(
        string reference, CancellationToken ct = default)
    {
        await using var lease = await AcquireAsync(ct).ConfigureAwait(false);
        var record = await RequireAsync(reference, ct).ConfigureAwait(false);
        var checkpointIds = record.History
            .Select(entry => entry.CheckpointId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        await _store.DeleteAsync(record.Id, ct).ConfigureAwait(false);
        await RemoveCheckpointsAsync(checkpointIds).ConfigureAwait(false);
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var remaining in await _store.ListAsync(ct).ConfigureAwait(false))
        {
            foreach (var attachment in remaining.Document.Attachments)
                referenced.Add(attachment.Sha256);
            foreach (var generation in remaining.History)
            {
                if (generation.Document is null)
                    continue;
                foreach (var attachment in generation.Document.Attachments)
                    referenced.Add(attachment.Sha256);
            }
        }
        await _blobs.CollectAsync(referenced, ct).ConfigureAwait(false);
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
                    ShareCodec.Decode(await RegularFile.ReadAllTextAsync(files[0], ct)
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
            var body = await RegularFile.ReadAllTextAsync(path, ct).ConfigureAwait(false);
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
            var slugs = new[]
            {
                Slug(record.Document.Name),
                Slug(DisplayName(record)),
            }.Distinct(StringComparer.Ordinal).ToArray();
            foreach (var slug in slugs)
            {
                var named = Path.Combine(path, slug + ".rlshare");
                if (File.Exists(named))
                {
                    return new ShareSourceRead(
                        ShareCodec.Decode(await RegularFile.ReadAllTextAsync(named, ct)
                            .ConfigureAwait(false)),
                        "file",
                        path);
                }
            }
            var files = Directory.EnumerateFiles(path, "*.rlshare", SearchOption.TopDirectoryOnly)
                .OrderBy(file => file, StringComparer.Ordinal)
                .ToArray();
            if (files.Length == 1)
                return new ShareSourceRead(
                    ShareCodec.Decode(await RegularFile.ReadAllTextAsync(files[0], ct)
                        .ConfigureAwait(false)),
                    "file",
                    path);
            throw new ShareException(
                ShareCodes.FeedUnreachable,
                $"The feed folder '{path}' has no "
                + string.Join(" or ", slugs.Select(slug => $"'{slug}.rlshare'"))
                + " and "
                + (files.Length == 0
                    ? "no other profile to read."
                    : $"{files.Length} candidates; publish with the same profile name."));
        }
        if (File.Exists(path))
        {
            return new ShareSourceRead(
                ShareCodec.Decode(await RegularFile.ReadAllTextAsync(path, ct).ConfigureAwait(false)),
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
        bool automatic,
        CancellationToken ct)
    {
        await EnsureFeedIdentityAsync(record, remote, ct).ConfigureAwait(false);
        var sourcePrefixes = ResolveUpdateConsent(record, remote);
        var game = RequireGame(remote);
        var preserve = record.PreserveLocalAdditions;
        if (preserve)
        {
            EnsurePreserveSupported(game);
            await EnsurePreserveTargetAsync(game, record, ct).ConfigureAwait(false);
        }
        var preview = await game.PreviewAsync(
            new SharePreviewRequest(remote, record.LocalTarget, record.ConsentReplace)
            {
                Include = record.Include,
                Exclude = record.Exclude,
                PreserveLocalAdditions = preserve,
                Previous = record.Document,
            }, ct)
            .ConfigureAwait(false)
            ?? throw new ShareException(
                ShareCodes.InvalidProfile,
                $"{game.DisplayName} returned no preview.");
        preview = WithCapabilities(game, preview);
        if (!preview.CanApply)
            throw PreviewRefusal(preview);
        if (preview.RequiresUserData && !record.ConsentUserData)
        {
            throw new ShareException(
                ShareCodes.WriteNotAllowed,
                "This revision writes user-owned config files, but the follow never granted "
                + "user-data consent. Re-import it with --allow-user-data.");
        }
        var stored = await _blobs.SaveAsync(remote.Attachments, ct).ConfigureAwait(false);
        var checkpointId = await CheckpointAsync(
            remote.GameId,
            record.LocalTarget,
            $"share {(automatic ? "auto-update" : "update")} {remote.Name} r{remote.Revision}",
            ct).ConfigureAwait(false);
        Report("update", $"{remote.GameName}: {remote.Name} r{remote.Revision}");
        ShareApplyResult applied;
        try
        {
            applied = await game.ApplyAsync(
                new ShareApplyRequest(
                    remote,
                    record.LocalTarget,
                    sourcePrefixes.Count > 0,
                    record.ConsentWrite,
                    record.ConsentUserData,
                    record.ConsentReplace,
                    force,
                    record.LocalTargetName,
                    record.Include,
                    record.Exclude)
                {
                    Sources = new ShareSourceConsent(false, sourcePrefixes),
                    PreserveLocalAdditions = preserve,
                    Previous = record.Document,
                },
                ct).ConfigureAwait(false);
            if (!applied.Succeeded || string.IsNullOrWhiteSpace(applied.LocalTargetId))
            {
                throw new ShareException(
                    ShareCodes.ApplyFailed,
                    string.IsNullOrWhiteSpace(applied.Detail)
                        ? "The game adapter did not materialize the new revision."
                        : applied.Detail);
            }
        }
        catch (OperationCanceledException)
        {
            await CompensateAsync(checkpointId, null).ConfigureAwait(false);
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var restore = await CompensateAsync(checkpointId, null).ConfigureAwait(false);
            throw AsApplyFailure(exception, restore);
        }

        try
        {
            var fingerprint = await game.FingerprintAsync(applied.LocalTargetId, ct)
                .ConfigureAwait(false);
            var now = DateTimeOffset.UtcNow;
            var recordDocument = ShareCodec.Sort(remote with { Attachments = stored });
            var history = Append(
                record.History,
                new ShareAppliedRevision(
                    remote.Revision,
                    remote.RevisionId,
                    applied.LocalTargetId,
                    now)
                {
                    Document = recordDocument,
                    CheckpointId = checkpointId,
                },
                out var droppedCheckpoints);
            var updated = record with
            {
                Document = recordDocument,
                ConsentSources = false,
                ConsentSourcePrefixes = sourcePrefixes,
                LocalTarget = applied.LocalTargetId,
                TargetKind = await ResolveTargetKindAsync(
                    recordDocument.GameId, applied.LocalTargetId, ct).ConfigureAwait(false)
                    ?? record.TargetKind,
                Fingerprint = fingerprint,
                UpdatedAt = now,
                LastCheckedAt = now,
                LastError = null,
                History = history,
            };
            await _store.SaveAsync(updated, ct).ConfigureAwait(false);
            await RemoveCheckpointsAsync(droppedCheckpoints).ConfigureAwait(false);
            return updated;
        }
        catch (OperationCanceledException)
        {
            await CompensateAsync(checkpointId, null).ConfigureAwait(false);
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var restore = await CompensateAsync(checkpointId, null).ConfigureAwait(false);
            throw AsApplyFailure(exception, restore);
        }
    }

    private static bool SupportsLocalAdditions(IShareGame game) =>
        game is IShareGameLocalAdditions { SupportsLocalAdditions: true };

    private static void EnsurePreserveSupported(IShareGame game)
    {
        if (!SupportsLocalAdditions(game))
        {
            throw new ShareException(
                ShareCodes.PreserveUnsupported,
                $"{game.DisplayName} cannot safely preserve local additions. Turn the opt-in off "
                + "or update the game module.");
        }
    }

    private static async Task EnsurePreserveTargetAsync(
        IShareGame game, ShareRecord record, CancellationToken ct)
    {
        var target = record.LocalTarget;
        if (string.IsNullOrWhiteSpace(target)
            || string.IsNullOrEmpty(await game.FingerprintAsync(target, ct)
                .ConfigureAwait(false)))
        {
            throw new ShareException(
                ShareCodes.PreserveConflict,
                $"The local target '{(string.IsNullOrWhiteSpace(target) ? "—" : target)}' "
                + "is unknown or unreadable; refusing to update while preserving local additions.");
        }
    }

    private static SharePreview WithCapabilities(IShareGame game, SharePreview preview) =>
        preview with { PreserveLocalAdditionsSupported = SupportsLocalAdditions(game) };

    private static ShareException PreviewRefusal(SharePreview preview) =>
        new(
            preview.RefusalCode ?? ShareCodes.ApplyFailed,
            preview.Conflicts.Count == 0
                ? preview.Summary
                : preview.Summary + " " + string.Join("; ", preview.Conflicts));

    private async Task EnsureNoLocalChangesAsync(
        ShareRecord existing,
        IShareGame game,
        bool force,
        CancellationToken ct)
    {
        if (force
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

    private static void EnsureExpectedRevision(
        ShareImportOptions options, ShareProfileDocument document)
    {
        if (string.IsNullOrWhiteSpace(options.ExpectedRevisionId))
            return;
        var expected = options.ExpectedRevisionId.Trim();
        if (!string.Equals(expected, document.RevisionId, StringComparison.OrdinalIgnoreCase))
        {
            throw new ShareException(
                ShareCodes.PlanChanged,
                $"The source is revision {document.Revision} ({document.RevisionId}), not the "
                + $"reviewed {expected}. Run 'rl share preview' again.");
        }
    }

    private static void EnsureExpectedPlan(ShareImportOptions options, string planId)
    {
        if (string.IsNullOrWhiteSpace(options.ExpectedPlanId))
            return;
        var expected = options.ExpectedPlanId.Trim();
        if (!string.Equals(expected, planId, StringComparison.OrdinalIgnoreCase))
        {
            throw new ShareException(
                ShareCodes.PlanChanged,
                "The import plan changed since preview: the source or the local target moved. "
                + "Run 'rl share preview' again and import the plan it returns.");
        }
    }

    private static IReadOnlyList<string> ResolveImportConsent(
        ShareProfileDocument document,
        ShareImportOptions options,
        ShareRecord? existing,
        bool feedChanged)
    {
        if (!options.AllowWrite)
        {
            throw new ShareException(
                ShareCodes.WriteNotAllowed,
                "Importing creates and writes a local game instance or profile. Re-run with --yes "
                + "after previewing with 'rl share preview'.");
        }

        var declared = DeclaredSourcePrefixes(document);
        var requested = ResolveRequestedPrefixes(
            options.Sources ?? ShareSourceConsent.None, declared);
        IReadOnlyList<string> prior = existing is null || feedChanged
            ? []
            : StoredSourcePrefixes(existing);
        var effective = prior
            .Concat(requested)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(prefix => prefix, StringComparer.Ordinal)
            .ToArray();
        var missing = declared
            .Where(prefix => !effective.Contains(prefix, StringComparer.Ordinal))
            .ToArray();
        if (missing.Length > 0)
        {
            throw new ShareException(
                ShareCodes.SourcesNotAllowed,
                "This profile downloads from: " + string.Join(", ", missing)
                + ". Re-run with --allow-sources " + string.Join(",", missing)
                + " after reviewing the preview.");
        }
        return effective;
    }

    private static IReadOnlyList<string> ResolveRequestedPrefixes(
        ShareSourceConsent consent, IReadOnlyList<string> declared)
    {
        if (consent.AllDeclared)
            return declared;
        var unknown = consent.Prefixes
            .Where(prefix => !declared.Contains(prefix, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (unknown.Length > 0)
        {
            throw new ShareException(
                ShareCodes.SourcesNotAllowed,
                "The profile does not declare source(s): " + string.Join(", ", unknown)
                + ". Run 'rl share preview' to list the exact prefixes.");
        }
        return consent.Prefixes.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static IReadOnlyList<string> ResolveUpdateConsent(
        ShareRecord record, ShareProfileDocument remote)
    {
        var allowed = StoredSourcePrefixes(record);
        var missing = MissingSources(remote, allowed);
        if (missing.Length > 0)
        {
            throw new ShareException(
                ShareCodes.SourcesNotAllowed,
                $"Revision {remote.Revision} declares new source(s): {string.Join(", ", missing)}. "
                + "Review it and re-run 'rl share import' with --allow-sources "
                + string.Join(",", missing) + ".");
        }
        return allowed;
    }

    private static string[] MissingSources(
        ShareProfileDocument document, IReadOnlyList<string> allowed)
    {
        var granted = allowed.ToHashSet(StringComparer.Ordinal);
        return DeclaredSourcePrefixes(document)
            .Where(prefix => !granted.Contains(prefix))
            .ToArray();
    }

    private static string[] DeclaredSourcePrefixes(ShareProfileDocument document) =>
        document.Sources
            .Select(source => source.Prefix)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    private static IReadOnlyList<string> StoredSourcePrefixes(ShareRecord record)
    {
        if (record.ConsentSourcePrefixes is { Count: > 0 } prefixes)
            return prefixes;
        return record.ConsentSources
            ? DeclaredSourcePrefixes(record.Document)
            : [];
    }

    private static void EnsureSelection(
        ShareProfileDocument document,
        IReadOnlyList<string>? include,
        IReadOnlyList<string>? exclude)
    {
        include ??= [];
        exclude ??= [];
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
        var required = document.Manifest.Entries
            .Where(entry => entry.Required)
            .Select(entry => entry.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var skipped = exclude.FirstOrDefault(required.Contains);
        if (skipped is not null)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"Content entry '{skipped}' is required by this profile and cannot be skipped.");
        }
        if (include.Count != 0)
        {
            var selected = include.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var missing = required.Where(id => !selected.Contains(id)).ToArray();
            if (missing.Length != 0)
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    "The selection omits required content: " + string.Join(", ", missing)
                    + ". Use --skip only for optional entries.");
            }
        }
    }

    private IShareGame RequireGame(ShareProfileDocument document)
    {
        var game = _games.Find(document.GameId)
            ?? throw new ShareException(
                ShareCodes.GameUnsupported,
                $"No share adapter is installed for game '{document.GameId}' "
                + $"({document.GameName}). Install that game module first.");
        EnsurePayloadContract(game);
        return game;
    }

    private static void EnsurePayloadContract(IShareGame game)
    {
        if (game is not IShareGamePayloadContract provider || provider.PayloadContract is not { } contract)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"{game.DisplayName} does not declare a share payload contract. Update the game "
                + "module to implement IShareGamePayloadContract.");
        }

        if (!contract.NormalizedReferences && string.IsNullOrWhiteSpace(contract.AcceptedGap))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"{game.DisplayName} keeps its payload game-owned but declares no accepted gap.");
        }
    }

    /// <summary>Resolves a target through the platform catalog when one is composed. A legacy
    /// module with no platform target falls back to its own adapter list in the caller.</summary>
    private async Task<GameTarget?> FindTargetAsync(
        string? gameId, string targetId, CancellationToken ct)
    {
        if (_targets is null)
            return null;
        var matches = (await _targets.ListAsync(gameId, ct).ConfigureAwait(false))
            .Where(target => target.HasCapability(GameTargetCapabilities.Share)
                && string.Equals(target.Id, targetId, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return matches.Length switch
        {
            0 => null,
            1 => matches[0],
            _ => throw new ShareException(
                ShareCodes.ProfileNotFound,
                $"Target '{targetId}' exists in {matches.Length} games; name the game explicitly."),
        };
    }

    /// <summary>Whether the target's compiled rules allow the background timer to write it. A
    /// missing catalog or target is not permission. A destructive target also needs a checkpoint
    /// capability so an automatic write can be undone.</summary>
    private async Task<bool> AutoApplyAllowedAsync(
        ShareRecord record, CancellationToken ct)
    {
        if (_targets is null)
            return true;
        if (string.IsNullOrWhiteSpace(record.LocalTarget))
            return false;
        var target = await _targets.FindAsync(
            record.Document.GameId, record.LocalTarget, ct).ConfigureAwait(false);
        if (target?.Rules.AllowsAutoApply != true)
            return false;
        return target.Isolation == GameTargetIsolation.Isolated
            || (_checkpoints is not null
                && target.HasCapability(GameTargetCapabilities.Backup));
    }

    /// <summary>Captures the target's game-declared bytes before a write. A destructive target
    /// without a checkpoint capability is refused rather than written without a return point.</summary>
    private async Task<string?> CheckpointAsync(
        string gameId,
        string? targetId,
        string reason,
        CancellationToken ct)
    {
        var target = await FindApplyTargetAsync(gameId, targetId, ct).ConfigureAwait(false);
        if (target is null)
            return null;
        if (!target.HasCapability(GameTargetCapabilities.Backup))
        {
            if (target.Isolation is GameTargetIsolation.Switched
                or GameTargetIsolation.GlobalMutation)
            {
                throw new ShareException(
                    ShareCodes.CheckpointRequired,
                    $"'{target.Name}' changes shared game state but declares no checkpoint set. "
                    + "Refusing to apply without a return point.");
            }
            return null;
        }
        if (_checkpoints is null)
        {
            throw new ShareException(
                ShareCodes.CheckpointRequired,
                "The platform checkpoint service is not available in this composition.");
        }
        try
        {
            var checkpoint = await _checkpoints.CreateAsync(gameId, target.Id, reason, ct)
                .ConfigureAwait(false);
            return checkpoint.Id;
        }
        catch (GameTargetException exception)
        {
            throw new ShareException(
                ShareCodes.CheckpointFailed,
                $"The checkpoint before apply failed: {exception.Message}");
        }
    }

    /// <summary>Creates the adapter's declared staging target before a first import. The platform
    /// owns the target lifecycle and cleanup; the adapter supplies the target kind, name and
    /// options because only it understands its payload.</summary>
    private async Task<GameTarget?> StageAsync(
        ShareProfileDocument document,
        SharePreview preview,
        CancellationToken ct)
    {
        var stage = preview.Stage;
        if (_targets is null || stage is null)
            return null;
        try
        {
            return await _targets.CreateAsync(
                document.GameId,
                new GameTargetCreateRequest(stage.Name, stage.Kind, stage.Options),
                ct).ConfigureAwait(false);
        }
        catch (GameTargetException exception)
        {
            throw new ShareException(
                ShareCodes.ApplyFailed,
                $"The staged target could not be created: {exception.Message}");
        }
    }

    /// <summary>Removes a staging target after a failed apply or when the adapter chose another
    /// target. A cleanup failure is returned as a suffix instead of hiding the original error.</summary>
    private async Task<string> DeleteStageAsync(GameTarget? staged, CancellationToken ct)
    {
        if (staged is null || _targets is null)
            return string.Empty;
        try
        {
            await _targets.DeleteAsync(staged.GameId, staged.Id, ct).ConfigureAwait(false);
            return $" The staged target '{staged.Name}' was removed.";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return $" The staged target '{staged.Name}' could not be removed: {exception.Message}";
        }
    }

    /// <summary>Runs both compensation steps with a live token so cancellation after apply never
    /// skips restoring the target or removing a staging target. Failures are returned as a suffix.</summary>
    private async Task<string> CompensateAsync(string? checkpointId, GameTarget? staged)
    {
        var restore = await RestoreCheckpointAsync(checkpointId, CancellationToken.None)
            .ConfigureAwait(false);
        restore += await DeleteStageAsync(staged, CancellationToken.None).ConfigureAwait(false);
        return restore;
    }

    /// <summary>Best-effort checkpoint removal; a missing service or a failed removal never hides
    /// the record operation that prompted it.</summary>
    private async Task RemoveCheckpointsAsync(IReadOnlyList<string> checkpointIds)
    {
        if (_checkpoints is null || checkpointIds.Count == 0)
            return;
        foreach (var checkpointId in checkpointIds)
        {
            try
            {
                await _checkpoints.RemoveAsync(checkpointId, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Best effort: the record no longer references this checkpoint, and a failed
                // cleanup must not turn a completed record operation into a refusal.
            }
        }
    }

    /// <summary>Reads the platform kind of one local target. Null means the target is not in the
    /// catalog, so an older record keeps its unknown kind rather than guessing.</summary>
    private async Task<string?> ResolveTargetKindAsync(
        string gameId, string? targetId, CancellationToken ct)
    {
        if (_targets is null || string.IsNullOrWhiteSpace(targetId))
            return null;
        var target = await _targets.FindAsync(gameId, targetId, ct).ConfigureAwait(false);
        return target is null ? null : GameTargetTokens.Kind(target.Kind);
    }

    /// <summary>A feed may revise content, but not silently become another game or target kind.
    /// Refusing here keeps the followed record and its local target associated with the identity
    /// the person reviewed.</summary>
    private async Task EnsureFeedIdentityAsync(
        ShareRecord record,
        ShareProfileDocument remote,
        CancellationToken ct)
    {
        if (!string.Equals(
                remote.GameId, record.Document.GameId, StringComparison.Ordinal))
        {
            throw new ShareException(
                ShareCodes.FeedIdentityChanged,
                $"The feed at '{record.Feed}' now serves '{remote.GameName}' "
                + $"('{remote.GameId}'), not '{record.Document.GameName}'. Refusing to apply it "
                + "to the followed target; import it as a separate profile.");
        }
        if (_targets is null
            || string.IsNullOrWhiteSpace(record.LocalTarget)
            || string.IsNullOrWhiteSpace(record.TargetKind))
        {
            return;
        }
        var current = await ResolveTargetKindAsync(
            record.Document.GameId, record.LocalTarget, ct).ConfigureAwait(false);
        if (current is not null
            && !string.Equals(current, record.TargetKind, StringComparison.Ordinal))
        {
            throw new ShareException(
                ShareCodes.FeedIdentityChanged,
                $"The local target '{record.LocalTarget}' is now a '{current}' target, but this "
                + $"profile was applied to a '{record.TargetKind}' target. Refusing to cross "
                + "target kinds; import it as a separate profile.");
        }
    }

    /// <summary>Finds the target a first import will write when the adapter has not named one yet.
    /// A single share target for the game is the only unambiguous case.</summary>
    private async Task<GameTarget?> FindApplyTargetAsync(
        string gameId,
        string? targetId,
        CancellationToken ct)
    {
        if (_targets is null)
            return null;
        if (!string.IsNullOrWhiteSpace(targetId))
            return await _targets.FindAsync(gameId, targetId, ct).ConfigureAwait(false);
        var candidates = (await _targets.ListAsync(gameId, ct).ConfigureAwait(false))
            .Where(target => target.HasCapability(GameTargetCapabilities.Share))
            .Take(2)
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    /// <summary>Restores a pre-apply checkpoint after a failed write. A restore failure is
    /// appended to the original refusal instead of being hidden.</summary>
    private async Task<string> RestoreCheckpointAsync(
        string? checkpointId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(checkpointId) || _checkpoints is null)
            return string.Empty;
        try
        {
            var restored = await _checkpoints.RestoreAsync(checkpointId, ct).ConfigureAwait(false);
            if (restored.Failures.Count == 0)
                return " The pre-apply checkpoint was restored.";
            return " Checkpoint restore reported: " + string.Join("; ", restored.Failures);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return $" The pre-apply checkpoint could not be restored: {exception.Message}";
        }
    }

    private static ShareException AsApplyFailure(Exception exception, string restore)
    {
        var suffix = string.IsNullOrWhiteSpace(restore) ? string.Empty : " " + restore.Trim();
        return exception is ShareException share
            ? new ShareException(share.Code, share.Message + suffix)
            : new ShareException(ShareCodes.ApplyFailed, exception.Message + suffix);
    }

    private static ShareLocalTarget ToAdapterTarget(GameTarget target) =>
        new(
            target.GameId,
            target.GameName,
            target.Id,
            target.Name,
            target.Version,
            target.Detail ?? string.Empty,
            target.ContentCount);

    private static GameTarget FromAdapter(IShareGame game, ShareLocalTarget target) =>
        new(
            game.GameId,
            game.DisplayName,
            target.Id,
            target.Name,
            GameTargetKind.Global,
            GameTargetIsolation.GlobalMutation,
            target.Version,
            target.ContentCount,
            Active: true)
        {
            Detail = target.Detail,
            Capabilities = [GameTargetCapabilities.Share],
            Rules = new GameTargetRules(CanSelect: false),
        };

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

    private static ShareAppliedRevision? PreviousGeneration(
        IReadOnlyList<ShareAppliedRevision> snapshots, string currentRevisionId)
    {
        for (var index = snapshots.Count - 1; index >= 0; index--)
        {
            if (!string.Equals(
                    snapshots[index].RevisionId,
                    currentRevisionId,
                    StringComparison.OrdinalIgnoreCase))
            {
                return snapshots[index];
            }
        }
        return null;
    }

    private const int MaximumHistoryEntries = 20;

    private static IReadOnlyList<ShareAppliedRevision> Append(
        IReadOnlyList<ShareAppliedRevision> history,
        ShareAppliedRevision entry,
        out IReadOnlyList<string> droppedCheckpoints)
    {
        var combined = history.Append(entry).ToArray();
        if (combined.Length <= MaximumHistoryEntries)
        {
            droppedCheckpoints = [];
            return combined;
        }
        var retained = combined[^MaximumHistoryEntries..];
        var retainedCheckpoints = retained
            .Select(item => item.CheckpointId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.Ordinal);
        droppedCheckpoints = combined[..^MaximumHistoryEntries]
            .Select(item => item.CheckpointId)
            .Where(id => !string.IsNullOrWhiteSpace(id) && !retainedCheckpoints.Contains(id!))
            .Select(id => id!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return retained;
    }

    private static string TargetKey(string gameId, string targetId) =>
        gameId.ToUpperInvariant() + "\u0000" + targetId.ToUpperInvariant();

    private static bool SameFeed(string? existing, string? incoming) =>
        string.Equals(
            NormalizeFeed(existing),
            NormalizeFeed(incoming),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static string? NormalizeFeed(string? feed)
    {
        if (string.IsNullOrWhiteSpace(feed))
            return null;
        var trimmed = feed.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https")
        {
            return uri.AbsoluteUri;
        }
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException
            or PathTooLongException)
        {
            return trimmed;
        }
    }

    private async Task<string> ReadHttpTextAsync(Uri uri, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        try
        {
            for (var redirects = 0; ; redirects++)
            {
                using var response = await _http.GetAsync(
                    uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    if (redirects >= 3)
                    {
                        throw new ShareException(
                            ShareCodes.FeedUnreachable,
                            "The profile URL redirected more than three times.");
                    }
                    var location = response.Headers.Location
                        ?? throw new ShareException(
                            ShareCodes.FeedUnreachable,
                            "The profile URL returned a redirect without a Location header.");
                    var next = location.IsAbsoluteUri ? location : new Uri(uri, location);
                    if (next.Scheme is not ("http" or "https"))
                    {
                        throw new ShareException(
                            ShareCodes.FeedUnreachable,
                            $"The profile URL redirected to unsupported scheme '{next.Scheme}'.");
                    }
                    uri = next;
                    continue;
                }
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
                await using var stream = await response.Content.ReadAsStreamAsync(token)
                    .ConfigureAwait(false);
                using var reader = new StreamReader(
                    stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true,
                    bufferSize: 16 * 1024, leaveOpen: false);
                var buffer = new char[16 * 1024];
                var text = new StringBuilder();
                while (true)
                {
                    var read = await reader.ReadAsync(buffer, token).ConfigureAwait(false);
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
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ShareException(
                ShareCodes.FeedUnreachable,
                "The profile URL did not finish within 30 seconds.");
        }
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
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_lockPath)!);
            }
            catch (IOException exception)
            {
                throw new ShareException(
                    ShareCodes.ApplyFailed,
                    $"The sharing lock directory could not be created for '{_lockPath}'. "
                    + $"Check that the launcher data directory is writable. {exception.Message}");
            }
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
                catch (IOException exception)
                {
                    if (DateTimeOffset.UtcNow >= deadline)
                    {
                        throw new ShareException(
                            ShareCodes.ApplyFailed,
                            "Another sharing operation still holds the sharing lock after waiting "
                            + $"30 minutes ('{_lockPath}'). Wait for it to finish or close the "
                            + $"other launcher process, then run the command again. {exception.Message}");
                    }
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
