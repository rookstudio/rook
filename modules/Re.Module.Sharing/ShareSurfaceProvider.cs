using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Re.Product;
using Re.Product.Sharing;
using Re.Sharing;
using Re.Vocab.Core;

namespace Re.Module.Sharing;

/// <summary>The shared-profile capability surface. The management view reads local state and
/// drives explicit, revision-guarded private exchanges over the existing <see cref="ShareManager"/>:
/// received/published profile lists, preview/import with exact plan and source permissions, copy
/// code, publish/republish, sync, auto-apply, local-additions opt-in, refresh and record removal.
/// Capturing a local target into a new profile happens only through the per-target form
/// ("Share via Rook"); the default management view never creates profiles. A read never touches
/// the network or mutates anything. Any action re-resolves the live snapshot, verifies the reviewed
/// revision, and lets the manager enforce its own consent and validation rules. Results are
/// ephemeral direct exchange data: no codes, local paths, feed URLs or raw adapter errors appear in
/// the shared surface snapshot or profile lists.</summary>
internal sealed class ShareSurfaceProvider : ISurfaceExchangeProvider, ISurfaceFormProvider
{
    internal const string SurfaceId = "sharing.status";
    internal const string OverviewSectionId = "sharing.overview";
    internal const string GamesSectionId = "sharing.games";
    internal const string CreateSubmit = "Share via Rook";

    internal const string ListAction = "list";
    internal const string PreviewAction = "preview";
    internal const string PreviewFeedAction = "previewFeed";
    internal const string ImportAction = "import";
    internal const string CodeAction = "code";
    internal const string PublishAction = "publish";
    internal const string SyncAction = "sync";
    internal const string SetAutoApplyAction = "setAutoApply";
    internal const string SetKeepLocalExtrasAction = "setKeepLocalExtras";
    internal const string RefreshAction = "refresh";
    internal const string RemoveAction = "remove";

    private const int MaxGames = 24;
    private const int MaxTargets = 64;
    private const int MaxProfiles = 64;
    private const int MaxListPageRows = 64;
    private const int MaxTitleLength = 256;
    private const int MaxSubtitleLength = 512;
    private const int MaxNameLength = 160;
    private const int MaxGameIdLength = 128;
    private const int MaxTextItems = 16;
    private const int MaxPreviewFiles = 64;
    private const int MaxPreviewSources = 32;
    private const int MaxMessageLength = 320;
    private const int MaxDescriptionLength = 160;
    private const int MaxOutputChars = 120 * 1024;
    private const int MaxOutputBytes = 240 * 1024;
    private const int MaxInputChars = 128 * 1024;
    private const int MaxInputBytes = 256 * 1024;

    private static readonly SurfaceGlyph ShareGlyph = new("Folder")
    {
        Outline = "M8 11L16 6M8 13L16 18M2 12C2 8 8 8 8 12C8 16 2 16 2 12Z",
        Detail = "M16 5C16 1 22 1 22 5C22 9 16 9 16 5ZM16 19C16 15 22 15 22 19C22 23 16 23 16 19Z",
        Lift = 1,
    };

    private static readonly SurfaceMount SidebarMount = new("sharing.sidebar", SurfaceSlots.Sidebar)
    {
        Title = "Sharing",
        Glyph = ShareGlyph,
        Order = 400,
    };

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> ExchangeEffects =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [ListAction] = Array.Empty<string>(),
            [PreviewAction] = Array.Empty<string>(),
            [PreviewFeedAction] = new[] { SurfaceFormEffects.Network },
            [ImportAction] = new[] { SurfaceFormEffects.Network, SurfaceFormEffects.Write },
            [CodeAction] = Array.Empty<string>(),
            [PublishAction] = new[] { SurfaceFormEffects.Write },
            [SyncAction] = new[] { SurfaceFormEffects.Network, SurfaceFormEffects.Write },
            [SetAutoApplyAction] = new[] { SurfaceFormEffects.Write },
            [SetKeepLocalExtrasAction] = new[] { SurfaceFormEffects.Write },
            [RefreshAction] = new[] { SurfaceFormEffects.Write },
            [RemoveAction] = new[] { SurfaceFormEffects.Delete },
        };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly Regex ShareCodePattern = new(
        @"RLSHARE1:[A-Za-z0-9_\-=.]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex UrlPattern = new(
        @"https?://[^\s""'<>]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex LocalPathPattern = new(
        @"(?<![\w])(?:[A-Za-z]:\\[^\s""'<>|]+|/(?:home|tmp|Users|var|etc|opt|mnt|media|private|root|srv|run|usr|workspace)/[^\s""'<>|]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly ShareManager _manager;
    private readonly ShareGameRegistry _games;

    internal ShareSurfaceProvider(ShareManager manager, ShareGameRegistry games)
    {
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
        _games = games ?? throw new ArgumentNullException(nameof(games));
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Exchanges => ExchangeEffects;

    /// <inheritdoc />
    public async Task<ModuleSurface> ReadAsync(CancellationToken ct = default)
    {
        var snapshot = await BuildSnapshotAsync(strict: false, ct).ConfigureAwait(false);
        return BuildSurface(snapshot).Surface;
    }

    /// <inheritdoc />
    public Task<ModuleSurface> EditAsync(SurfaceEdit edit, CancellationToken ct = default) =>
        throw new NotSupportedException("The sharing surface is form-driven and read-only for catalog edits.");

    /// <inheritdoc />
    public async Task<SurfaceExchangeResult> ExchangeAsync(
        SurfaceExchangeRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (!string.Equals(request.SurfaceId, SurfaceId, StringComparison.Ordinal))
        {
            throw new SurfaceEditException(
                SurfaceErrorCodes.SurfaceNotFound,
                "The exchange does not belong to this surface.");
        }
        if (!ExchangeEffects.ContainsKey(request.Action))
        {
            throw new SurfaceEditException(
                "surface.exchange-unsupported",
                "This sharing action is not available.");
        }

        try
        {
            return request.Action switch
            {
                ListAction => await ListExchangeAsync(request, ct).ConfigureAwait(false),
                PreviewAction => await PreviewExchangeAsync(request, feed: false, ct).ConfigureAwait(false),
                PreviewFeedAction => await PreviewExchangeAsync(request, feed: true, ct).ConfigureAwait(false),
                ImportAction => await ImportExchangeAsync(request, ct).ConfigureAwait(false),
                CodeAction => await CodeExchangeAsync(request, ct).ConfigureAwait(false),
                PublishAction => await PublishExchangeAsync(request, ct).ConfigureAwait(false),
                SyncAction => await SyncExchangeAsync(request, ct).ConfigureAwait(false),
                SetAutoApplyAction => await SetAutoApplyExchangeAsync(request, ct).ConfigureAwait(false),
                SetKeepLocalExtrasAction => await SetKeepLocalExtrasExchangeAsync(request, ct).ConfigureAwait(false),
                RefreshAction => await RefreshExchangeAsync(request, ct).ConfigureAwait(false),
                RemoveAction => await RemoveExchangeAsync(request, ct).ConfigureAwait(false),
                _ => throw new SurfaceEditException(
                    "surface.exchange-unsupported",
                    "This sharing action is not available."),
            };
        }
        catch (SurfaceEditException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ShareException exception)
        {
            throw Refusal(exception, request);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new SurfaceEditException(
                "sharing.action-failed",
                "The sharing action could not be completed.");
        }
    }

    /// <inheritdoc />
    public async Task SubmitAsync(SurfaceFormRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (!string.Equals(request.SurfaceId, SurfaceId, StringComparison.Ordinal))
        {
            throw new SurfaceEditException(
                SurfaceErrorCodes.SurfaceNotFound,
                "The form does not belong to this surface.");
        }

        SurfaceBuild build;
        try
        {
            var snapshot = await BuildSnapshotAsync(strict: true, ct).ConfigureAwait(false);
            build = BuildSurface(snapshot);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new SurfaceEditException(
                "sharing.action-failed",
                "The shared profile state could not be read before the action.");
        }

        if (request.Values is null || !build.Actions.TryGetValue(request.ItemId, out var action))
        {
            throw new SurfaceEditException(
                "surface.item-not-found",
                "This action is no longer available. Refresh and review it again.");
        }
        if (!string.Equals(request.Revision, action.Revision, StringComparison.Ordinal))
        {
            throw new SurfaceEditException(
                "surface.stale-revision",
                "The reviewed state changed. Refresh and review the action again.");
        }
        if (request.Values.Count != 2
            || !request.Values.TryGetValue("name", out var nameValue)
            || !request.Values.TryGetValue("includeUserFiles", out var userFilesValue)
            || !TryValidName(nameValue, out var name)
            || userFilesValue is not ("true" or "false"))
        {
            throw InvalidValues();
        }

        var includeUserFiles = string.Equals(userFilesValue, "true", StringComparison.Ordinal);
        try
        {
            await _manager.CreateAsync(
                    action.TargetGameId,
                    action.TargetId,
                    name,
                    description: null,
                    author: null,
                    includeUserFiles,
                    ct)
                .ConfigureAwait(false);
        }
        catch (ShareException exception)
        {
            throw new SurfaceEditException(
                NormalizeCode(exception.Code, "sharing.action-failed"),
                SanitizeMessage(exception.Message, null, MaxMessageLength, "The local share could not be created."));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new SurfaceEditException(
                "sharing.action-failed",
                "The local share could not be created.");
        }
    }

    private async Task<SurfaceExchangeResult> ListExchangeAsync(
        SurfaceExchangeRequest request,
        CancellationToken ct)
    {
        var offset = ParseListOffset(request);
        var snapshot = await BuildSnapshotAsync(strict: false, ct).ConfigureAwait(false);
        var allProfiles = snapshot.Groups
            .SelectMany(group => group.Profiles)
            .ToArray();
        var totalProfiles = allProfiles.Length;
        var page = allProfiles
            .Skip(offset)
            .Take(MaxListPageRows)
            .ToArray();
        var rows = new List<ProfileRow>(page.Length);
        foreach (var record in page)
            rows.Add(await BuildRowAsync(record, snapshot, ct).ConfigureAwait(false));
        var revision = OverallRevision(snapshot);
        var json = string.Empty;
        int? nextOffset = null;
        while (true)
        {
            nextOffset = offset + rows.Count < totalProfiles
                ? offset + rows.Count
                : null;
            var result = new ListResult(
                revision,
                rows,
                totalProfiles,
                nextOffset.HasValue,
                snapshot.TargetReadFailed,
                snapshot.RecordReadFailed,
                snapshot.Listing.Errors.Count,
                snapshot.Listing.Targets.Count,
                nextOffset);
            json = JsonSerializer.Serialize(result, Json);
            if (FitsOutput(json))
                break;
            if (rows.Count <= 1)
            {
                throw new SurfaceEditException(
                    "sharing.result-too-large",
                    "The profile list page is too large to return.");
            }
            rows.RemoveAt(rows.Count - 1);
        }
        return new SurfaceExchangeResult(json, null, revision);
    }

    private static int ParseListOffset(SurfaceExchangeRequest request)
    {
        var options = ReadOptions(request, "offset");
        if (!options.TryGetValue("offset", out var value))
            return 0;
        if (!int.TryParse(
                value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var offset)
            || offset <= 0)
        {
            throw new SurfaceEditException(
                "sharing.invalid-offset",
                "The list offset must be a positive whole number.");
        }
        return offset;
    }

    private async Task<SurfaceExchangeResult> PreviewExchangeAsync(
        SurfaceExchangeRequest request,
        bool feed,
        CancellationToken ct)
    {
        var options = ReadOptions(
            request,
            "source",
            "replace",
            "include",
            "exclude",
            "preserveLocalAdditions");
        var source = SourceOption(options);
        if (feed && source is not null and not ("url" or "paste" or "code"))
        {
            throw new SurfaceEditException(
                "sharing.invalid-options",
                "The feed preview expects an http(s) link.");
        }
        if (!feed && source == "url")
        {
            throw new SurfaceEditException(
                "sharing.feed-needs-network",
                "Previewing a link uses the network; use the feed preview action.");
        }
        var reference = ValidateReference(request.Input, feed, source, allowFeedUrl: feed);
        var replace = BoolOption(options, "replace", fallback: false);
        var include = ListOption(options, "include");
        var exclude = ListOption(options, "exclude");
        if (include.Count > 0 && exclude.Count > 0)
        {
            throw new SurfaceEditException(
                "sharing.invalid-options",
                "Choose either included or excluded entries, not both.");
        }
        var preserve = NullableBoolOption(options, "preserveLocalAdditions");
        var previewOptions = new SharePreviewOptions(replace)
        {
            Include = include.Count > 0 ? include : null,
            Exclude = exclude.Count > 0 ? exclude : null,
            PreserveLocalAdditions = preserve,
        };

        SharePreviewResult preview;
        try
        {
            preview = await _manager.PreviewAsync(reference, previewOptions, ct).ConfigureAwait(false);
        }
        catch (ShareException exception) when (exception.Code == ShareCodes.GameUnsupported)
        {
            var sourceRead = await _manager.ReadSourceAsync(reference, ct).ConfigureAwait(false);
            var records = await TryListRecordsAsync(ct).ConfigureAwait(false);
            var existingRecord = records.FirstOrDefault(record => string.Equals(
                record.Id, sourceRead.Document.ProfileId, StringComparison.Ordinal));
            var blocked = BuildBlockedPreview(sourceRead, existingRecord, previewOptions);
            return SerializePreview(blocked, null);
        }

        var allRecords = await TryListRecordsAsync(ct).ConfigureAwait(false);
        var existing = allRecords.FirstOrDefault(record => string.Equals(
            record.Id, preview.Document.ProfileId, StringComparison.Ordinal));
        var effectivePreserve = preserve
            ?? existing?.PreserveLocalAdditions
            ?? false;
        var document = preview.Document;
        var adapterPreview = preview.Preview;
        var files = adapterPreview.Files;
        var filesShown = files.Take(MaxPreviewFiles).Select(file => new PreviewFileRow(
            StripText(file.Id, 200, "item"),
            StripText(file.Change, 32, "add"),
            StripText(file.Name, 200, "item"),
            file.Version is null ? null : StripText(file.Version, 120),
            file.Size,
            file.Required,
            file.Trusted,
            file.Reason is null ? null : SanitizeMessage(file.Reason, request, MaxMessageLength, string.Empty)))
            .ToArray();
        var sources = adapterPreview.Sources;
        var sourcesShown = sources.Take(MaxPreviewSources).Select(item => new PreviewSourceRow(
            StripText(item.Kind, 32, "source"),
            item.Prefix,
            StripText(item.Purpose, 512, "declared source")))
            .ToArray();
        var stage = adapterPreview.Stage is { } stagePlan
            ? new PreviewStageRow(
                GameTargetTokens.Kind(stagePlan.Kind),
                StripText(stagePlan.Name, 160, "profile"))
            : null;
        var canApply = adapterPreview.CanApply;
        var previewOutput = new PreviewResult(
            preview.PlanId,
            preview.PlanId,
            SanitizeMessage(document.ProfileId, null, 128, "profile"),
            existing?.Name is { Length: > 0 } localName
                ? StripText(localName, MaxNameLength, document.Name)
                : StripText(document.Name, MaxNameLength, "Shared profile"),
            StripText(document.Name, MaxNameLength, "Shared profile"),
            StripText(document.GameId, MaxGameIdLength, "unknown"),
            StripText(document.GameName, MaxNameLength, document.GameId),
            document.Author is null ? null : StripText(document.Author, MaxNameLength),
            document.Description is null ? null : StripText(document.Description, MaxDescriptionLength),
            document.Revision,
            document.RevisionId,
            preview.CodeLength,
            StripText(preview.SourceKind, 16, "code"),
            FeedLabel(preview.Feed),
            canApply,
            !canApply,
            true,
            StripText(document.GameId, MaxGameIdLength, "unknown"),
            RequiredProviders(document),
            !canApply,
            SanitizeMessage(adapterPreview.Summary, request, MaxMessageLength, "The profile was inspected."),
            adapterPreview.Steps.Take(MaxTextItems)
                .Select(step => SanitizeMessage(step, request, MaxMessageLength, string.Empty))
                .Where(step => step.Length > 0)
                .ToArray(),
            sourcesShown,
            sources.Count > MaxPreviewSources,
            adapterPreview.DownloadBytes,
            adapterPreview.Conflicts.Take(MaxTextItems)
                .Select(conflict => SanitizeMessage(conflict, request, MaxMessageLength, string.Empty))
                .Where(conflict => conflict.Length > 0)
                .ToArray(),
            adapterPreview.Warnings.Take(MaxTextItems)
                .Select(warning => SanitizeMessage(warning, request, MaxMessageLength, string.Empty))
                .Where(warning => warning.Length > 0)
                .ToArray(),
            filesShown,
            files.Count,
            files.Count > MaxPreviewFiles,
            stage,
            document.ApproximateBytes,
            adapterPreview.RequiresUserData,
            adapterPreview.PreserveLocalAdditionsSupported,
            effectivePreserve,
            existing is not null,
            adapterPreview.RefusalCode is { Length: > 0 } refusalCode
                ? NormalizeCodeOrNull(refusalCode)
                : null);
        return SerializePreview(previewOutput, preview.PlanId);
    }

    private static SurfaceExchangeResult SerializePreview(PreviewResult preview, string? revision)
    {
        var output = preview;
        var json = JsonSerializer.Serialize(output, Json);
        while (!FitsOutput(json) && output.Files.Count > 0)
        {
            output = output with
            {
                Files = output.Files.Take(output.Files.Count / 2).ToArray(),
                FilesTruncated = true,
            };
            json = JsonSerializer.Serialize(output, Json);
        }
        if (!FitsOutput(json))
        {
            throw new SurfaceEditException(
                "sharing.result-too-large",
                "This profile has too much review detail to show here. Publish it to a .rlshare file and preview that file instead.");
        }
        return new SurfaceExchangeResult(json, null, revision);
    }

    private static PreviewResult BuildBlockedPreview(
        ShareSourceRead source,
        ShareRecord? existing,
        SharePreviewOptions options)
    {
        var document = source.Document;
        var gameName = StripText(document.GameName, MaxNameLength, "Game");
        var gameId = StripText(document.GameId, MaxGameIdLength, "unknown");
        var conflicts = new[]
        {
            SanitizeMessage(
                $"The '{gameName}' game module ({gameId}) is not installed. Open Manage modules to enable it, then preview this profile again.",
                null,
                MaxMessageLength,
                "The game module is not installed."),
        };
        var summary = SanitizeMessage(
            $"The '{gameName}' game module is not installed; the profile cannot be imported until it is enabled.",
            null,
            MaxMessageLength,
            "The game module is not installed.");
        var files = (document.Manifest?.Entries ?? Array.Empty<ShareContentEntry>())
            .Take(MaxPreviewFiles)
            .Select(entry => new PreviewFileRow(
                StripText(entry.Id, 200, "item"),
                ShareFileChanges.Add,
                StripText(entry.Name, 200, "item"),
                entry.Version is null ? null : StripText(entry.Version, 120),
                entry.Size,
                entry.Required,
                entry.Sha256 is not null,
                null))
            .ToArray();
        var allFiles = document.Manifest?.Entries.Count ?? 0;
        var sources = document.Sources
            .Take(MaxPreviewSources)
            .Select(item => new PreviewSourceRow(
                StripText(item.Kind, 32, "source"),
                item.Prefix,
                StripText(item.Purpose, 512, "declared source")))
            .ToArray();
        return new PreviewResult(
            null,
            null,
            SanitizeMessage(document.ProfileId, null, 128, "profile"),
            existing is null
                ? StripText(document.Name, MaxNameLength, "Shared profile")
                : StripText(existing.Name, MaxNameLength, document.Name),
            StripText(document.Name, MaxNameLength, "Shared profile"),
            gameId,
            gameName,
            document.Author is null ? null : StripText(document.Author, MaxNameLength),
            document.Description is null ? null : StripText(document.Description, MaxDescriptionLength),
            document.Revision,
            document.RevisionId,
            null,
            StripText(source.SourceKind, 16, "code"),
            FeedLabel(source.Feed),
            false,
            true,
            false,
            gameId,
            RequiredProviders(document),
            true,
            summary,
            Array.Empty<string>(),
            sources,
            document.Sources.Count > MaxPreviewSources,
            document.ApproximateBytes,
            conflicts,
            Array.Empty<string>(),
            files,
            allFiles,
            allFiles > MaxPreviewFiles,
            null,
            document.ApproximateBytes,
            false,
            false,
            options.PreserveLocalAdditions
                ?? existing?.PreserveLocalAdditions
                ?? false,
            existing is not null,
            ShareCodes.GameUnsupported);
    }

    private async Task<SurfaceExchangeResult> ImportExchangeAsync(
        SurfaceExchangeRequest request,
        CancellationToken ct)
    {
        var options = ReadOptions(
            request,
            "source",
            "planId",
            "expectedRevision",
            "follow",
            "autoApply",
            "allowWrite",
            "allowUserData",
            "replace",
            "preserveLocalAdditions",
            "sources",
            "include",
            "exclude");
        var source = SourceOption(options);
        var reference = ValidateReference(request.Input, feed: false, source, allowFeedUrl: true);
        if (!options.TryGetValue("planId", out var planId) || string.IsNullOrWhiteSpace(planId))
        {
            throw new SurfaceEditException(
                "sharing.plan-required",
                "Preview this profile before importing it.");
        }
        planId = planId.Trim();
        if (string.IsNullOrEmpty(request.Revision)
            || !string.Equals(request.Revision, planId, StringComparison.OrdinalIgnoreCase))
        {
            throw new SurfaceEditException(
                "surface.stale-revision",
                "The reviewed plan changed. Preview the profile again before importing it.");
        }
        var expectedRevision = options.TryGetValue("expectedRevision", out var expectedValue)
            && !string.IsNullOrWhiteSpace(expectedValue)
            ? expectedValue.Trim()
            : null;
        var follow = BoolOption(options, "follow", fallback: false);
        var autoApply = BoolOption(options, "autoApply", fallback: false);
        var allowWrite = BoolOption(options, "allowWrite", fallback: false);
        if (!allowWrite)
        {
            throw new SurfaceEditException(
                ShareCodes.WriteNotAllowed,
                "Importing creates files in the local game target and needs explicit write permission.");
        }
        var allowUserData = BoolOption(options, "allowUserData", fallback: false);
        var replace = BoolOption(options, "replace", fallback: false);
        var preserve = BoolOption(options, "preserveLocalAdditions", fallback: false);
        var sources = ParseSourcesOption(options);
        var include = ListOption(options, "include");
        var exclude = ListOption(options, "exclude");
        if (include.Count > 0 && exclude.Count > 0)
        {
            throw new SurfaceEditException(
                "sharing.invalid-options",
                "Choose either included or excluded entries, not both.");
        }

        var imported = await _manager.ImportAsync(
                reference,
                new ShareImportOptions(
                    Follow: follow,
                    AutoApply: autoApply,
                    Sources: sources,
                    AllowWrite: true,
                    AllowUserData: allowUserData,
                    Replace: replace,
                    Force: false,
                    Include: include.Count > 0 ? include : null,
                    Exclude: exclude.Count > 0 ? exclude : null,
                    ExpectedPlanId: planId,
                    ExpectedRevisionId: expectedRevision)
                {
                    PreserveLocalAdditions = preserve,
                },
                ct)
            .ConfigureAwait(false);
        var row = await RowForAsync(imported.Record, ct).ConfigureAwait(false);
        var result = new ImportResult(
            row,
            imported.Updated,
            SafeList(imported.Applied, request, 64),
            SafeList(imported.Warnings, request, 32));
        return new SurfaceExchangeResult(
            JsonSerializer.Serialize(result, Json),
            null,
            row.Revision);
    }

    private async Task<SurfaceExchangeResult> CodeExchangeAsync(
        SurfaceExchangeRequest request,
        CancellationToken ct)
    {
        var options = ReadOptions(request, "profileId");
        RejectInput(request);
        var record = await RequireProfileActionAsync(request, options, ct).ConfigureAwait(false);
        var code = await _manager.CodeAsync(record.Id, ct).ConfigureAwait(false);
        if (code.Code.Length > MaxOutputChars
            || Encoding.UTF8.GetByteCount(code.Code) > MaxOutputBytes)
        {
            throw new SurfaceEditException(
                "sharing.code-too-large",
                "This profile's share code is too large to copy here. Publish it to a .rlshare file and share that file instead.");
        }
        var result = new CodeResult(
            request.ItemId!,
            record.Id,
            StripText(record.Name, MaxNameLength, "Shared profile"),
            StripText(record.Document.GameName, MaxNameLength, "Game"),
            record.Document.Revision,
            record.Document.RevisionId,
            code.Code);
        return new SurfaceExchangeResult(JsonSerializer.Serialize(result, Json), null, null);
    }

    private async Task<SurfaceExchangeResult> PublishExchangeAsync(
        SurfaceExchangeRequest request,
        CancellationToken ct)
    {
        var options = ReadOptions(request, "profileId", "update");
        var record = await RequireProfileActionAsync(request, options, ct).ConfigureAwait(false);
        EnsureRevision(request, ProfileRevision(record));
        var update = BoolOption(options, "update", fallback: false);
        string destination;
        if (update)
        {
            destination = !string.IsNullOrWhiteSpace(record.PublishedPath)
                ? record.PublishedPath
                : record.Feed ?? string.Empty;
            if (string.IsNullOrWhiteSpace(destination))
            {
                throw new SurfaceEditException(
                    "sharing.no-published-destination",
                    "This profile has not been published yet. Choose a file to publish to.");
            }
        }
        else
        {
            var input = request.Input?.Trim() ?? string.Empty;
            if (input.Length == 0)
            {
                throw new SurfaceEditException(
                    "sharing.destination-required",
                    "Choose a file or folder to publish to.");
            }
            if (input.StartsWith(ShareCodec.Prefix, StringComparison.Ordinal) || IsHttpUrl(input))
            {
                throw new SurfaceEditException(
                    "sharing.destination-required",
                    "Choose a local file or folder with the file picker.");
            }
            destination = input;
        }
        if (destination.Length > 4096)
        {
            throw new SurfaceEditException(
                "sharing.destination-required",
                "The destination path is too long. Choose a shorter file name or folder.");
        }

        var published = await _manager.PublishAsync(record.Id, destination, ct).ConfigureAwait(false);
        var row = await RowForAsync(published.Record, ct).ConfigureAwait(false);
        var result = new PublishResult(row, published.Path, published.Refreshed);
        return new SurfaceExchangeResult(
            JsonSerializer.Serialize(result, Json),
            null,
            row.Revision);
    }

    private async Task<SurfaceExchangeResult> SyncExchangeAsync(
        SurfaceExchangeRequest request,
        CancellationToken ct)
    {
        var options = ReadOptions(request, "profileId");
        var record = await RequireProfileActionAsync(request, options, ct).ConfigureAwait(false);
        EnsureRevision(request, ProfileRevision(record));
        RejectInput(request);
        if (record.Role != ShareRole.Followed
            || !string.Equals(record.Policy, PolicyNames.Track, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(record.Feed))
        {
            throw new SurfaceEditException(
                ShareCodes.NoFeed,
                "This profile is a one-shot or pinned snapshot and has no feed to sync. Import a newer code instead.");
        }

        var sync = await _manager.SyncAsync(
                record.Id,
                checkOnly: false,
                force: false,
                autoApplyOnly: false,
                ct)
            .ConfigureAwait(false);
        var item = sync.Items.FirstOrDefault(candidate => string.Equals(
            candidate.ProfileId, record.Id, StringComparison.Ordinal));
        if (item is null)
        {
            throw new SurfaceEditException(
                "sharing.action-failed",
                "The sync result did not include this profile.");
        }
        var updated = await _manager.RequireAsync(record.Id, ct).ConfigureAwait(false);
        var row = await RowForAsync(updated, ct).ConfigureAwait(false);
        var blocked = item.Status is ShareStatuses.LocalChanges
            or ShareStatuses.ConsentRequired
            or ShareStatuses.RevisionConflict
            or ShareStatuses.FeedOlder
            or ShareStatuses.PreserveConflict
            or ShareStatuses.Failed;
        var result = new SyncResult(
            row,
            item.Status,
            item.Detail is null
                ? null
                : SanitizeMessage(item.Detail, request, MaxMessageLength, "The sync did not finish."),
            item.Status == ShareStatuses.Updated,
            blocked,
            NormalizeCodeOrNull(item.Code));
        return new SurfaceExchangeResult(
            JsonSerializer.Serialize(result, Json),
            null,
            row.Revision);
    }

    private async Task<SurfaceExchangeResult> SetAutoApplyExchangeAsync(
        SurfaceExchangeRequest request,
        CancellationToken ct)
    {
        var options = ReadOptions(request, "profileId", "enabled");
        var record = await RequireProfileActionAsync(request, options, ct).ConfigureAwait(false);
        EnsureRevision(request, ProfileRevision(record));
        RejectInput(request);
        if (!options.TryGetValue("enabled", out var enabledValue)
            || enabledValue is not ("true" or "false"))
        {
            throw new SurfaceEditException(
                "sharing.invalid-options",
                "The auto-apply option is required.");
        }
        var enabled = string.Equals(enabledValue, "true", StringComparison.Ordinal);
        var updated = await _manager.SetAutoApplyAsync(record.Id, enabled, ct).ConfigureAwait(false);
        var row = await RowForAsync(updated, ct).ConfigureAwait(false);
        return MutationResultFor(row);
    }

    private async Task<SurfaceExchangeResult> SetKeepLocalExtrasExchangeAsync(
        SurfaceExchangeRequest request,
        CancellationToken ct)
    {
        var options = ReadOptions(request, "profileId", "enabled");
        var record = await RequireProfileActionAsync(request, options, ct).ConfigureAwait(false);
        EnsureRevision(request, ProfileRevision(record));
        RejectInput(request);
        if (!options.TryGetValue("enabled", out var enabledValue)
            || enabledValue is not ("true" or "false"))
        {
            throw new SurfaceEditException(
                "sharing.invalid-options",
                "The local-additions option is required.");
        }
        var enabled = string.Equals(enabledValue, "true", StringComparison.Ordinal);
        var updated = await _manager.SetPreserveLocalAdditionsAsync(record.Id, enabled, ct)
            .ConfigureAwait(false);
        var row = await RowForAsync(updated, ct).ConfigureAwait(false);
        return MutationResultFor(row);
    }

    private async Task<SurfaceExchangeResult> RefreshExchangeAsync(
        SurfaceExchangeRequest request,
        CancellationToken ct)
    {
        var options = ReadOptions(request, "profileId");
        var record = await RequireProfileActionAsync(request, options, ct).ConfigureAwait(false);
        EnsureRevision(request, ProfileRevision(record));
        RejectInput(request);
        var updated = await _manager.RefreshAsync(record.Id, ct).ConfigureAwait(false);
        var row = await RowForAsync(updated, ct).ConfigureAwait(false);
        return MutationResultFor(row);
    }

    private async Task<SurfaceExchangeResult> RemoveExchangeAsync(
        SurfaceExchangeRequest request,
        CancellationToken ct)
    {
        var options = ReadOptions(request, "profileId");
        var record = await RequireProfileActionAsync(request, options, ct).ConfigureAwait(false);
        EnsureRevision(request, ProfileRevision(record));
        RejectInput(request);
        await _manager.RemoveAsync(record.Id, ct).ConfigureAwait(false);
        var result = new RemoveResult(request.ItemId!, record.Id, Removed: true);
        return new SurfaceExchangeResult(JsonSerializer.Serialize(result, Json), null, null);
    }

    private static SurfaceExchangeResult MutationResultFor(ProfileRow row)
    {
        var result = new MutationResult(row);
        return new SurfaceExchangeResult(
            JsonSerializer.Serialize(result, Json),
            null,
            row.Revision);
    }

    private async Task<ShareRecord> RequireProfileActionAsync(
        SurfaceExchangeRequest request,
        IReadOnlyDictionary<string, string> options,
        CancellationToken ct)
    {
        if (!options.TryGetValue("profileId", out var profileId)
            || string.IsNullOrWhiteSpace(profileId))
        {
            throw new SurfaceEditException(
                "sharing.invalid-options",
                "The 'profileId' option is required.");
        }
        if (string.IsNullOrWhiteSpace(request.ItemId))
        {
            throw new SurfaceEditException(
                "sharing.invalid-options",
                "The group item id is required.");
        }
        var snapshot = await BuildSnapshotAsync(strict: false, ct).ConfigureAwait(false);
        if (snapshot.RecordReadFailed)
        {
            throw new SurfaceEditException(
                "sharing.action-failed",
                "The shared profile state could not be read before the action.");
        }
        ShareRecord? record = null;
        GameGroup? group = null;
        foreach (var candidateGroup in snapshot.Groups)
        {
            foreach (var candidate in candidateGroup.Profiles)
            {
                if (!string.Equals(candidate.Id, profileId, StringComparison.Ordinal))
                    continue;
                record = candidate;
                group = candidateGroup;
                break;
            }
            if (record is not null)
                break;
        }
        if (record is null || group is null)
        {
            throw new SurfaceEditException(
                "surface.item-not-found",
                "This profile is no longer available. Refresh and review it again.");
        }
        if (!string.Equals(request.ItemId, GroupItemId(group.GameId), StringComparison.Ordinal))
        {
            throw new SurfaceEditException(
                "sharing.group-mismatch",
                "The selected game group does not match this profile. Refresh and try again.");
        }
        return record;
    }

    private static void EnsureRevision(SurfaceExchangeRequest request, string current)
    {
        if (string.IsNullOrEmpty(request.Revision)
            || !string.Equals(request.Revision, current, StringComparison.Ordinal))
        {
            throw new SurfaceEditException(
                "surface.stale-revision",
                "The reviewed state changed. Refresh and review the action again.");
        }
    }

    private static void RejectInput(SurfaceExchangeRequest request)
    {
        if (!string.IsNullOrEmpty(request.Input))
        {
            throw new SurfaceEditException(
                "sharing.invalid-options",
                "This action does not accept input.");
        }
    }

    private async Task<ProfileRow> RowForAsync(ShareRecord record, CancellationToken ct)
    {
        var snapshot = await BuildSnapshotAsync(strict: false, ct).ConfigureAwait(false);
        return await BuildRowAsync(record, snapshot, ct).ConfigureAwait(false);
    }

    private async Task<ProfileRow> BuildRowAsync(
        ShareRecord record,
        Snapshot snapshot,
        CancellationToken ct)
    {
        var document = record.Document;
        var group = snapshot.Groups.FirstOrDefault(candidate => candidate is not null
            && string.Equals(candidate.GameId, document.GameId, StringComparison.OrdinalIgnoreCase));
        var gameInstalled = group?.HasAdapter == true
            || _games.Find(document.GameId) is not null;
        var canRefresh = record.Role == ShareRole.Owned
            && !string.IsNullOrWhiteSpace(record.LocalTarget)
            && group is not null
            && group.HasAdapter
            && group.Targets.Any(target => target is not null
                && string.Equals(target.Id, record.LocalTarget, StringComparison.OrdinalIgnoreCase)
                && string.Equals(target.GameId, document.GameId, StringComparison.OrdinalIgnoreCase));
        var hasFeed = !string.IsNullOrWhiteSpace(record.Feed);
        var canSync = record.Role == ShareRole.Followed
            && gameInstalled
            && string.Equals(record.Policy, PolicyNames.Track, StringComparison.Ordinal)
            && hasFeed;
        var canToggleAutoApply = canSync
            && await AutoApplyAvailableSafeAsync(record.Id, ct).ConfigureAwait(false);
        var canKeepLocalExtras = record.Role == ShareRole.Followed
            && await SupportsLocalAdditionsSafeAsync(record.Id, ct).ConfigureAwait(false);
        var groupKey = group?.GameId
            ?? (string.IsNullOrWhiteSpace(document.GameId) ? "unknown" : document.GameId);
        var itemId = GroupItemId(groupKey);
        var published = record.Role == ShareRole.Owned
            && !string.IsNullOrWhiteSpace(record.PublishedRevisionId)
            && string.Equals(record.PublishedRevisionId, document.RevisionId, StringComparison.Ordinal);
        var hasPublishedDestination = record.Role == ShareRole.Owned
            && (!string.IsNullOrWhiteSpace(record.PublishedPath)
                || !string.IsNullOrWhiteSpace(record.Feed));
        var canPublish = record.Role == ShareRole.Owned && gameInstalled;
        var canPublishAgain = hasPublishedDestination && gameInstalled;
        var publishedName = record.Role == ShareRole.Owned
            ? FileNameOnly(record.PublishedPath)
                ?? (IsHttpUrl(record.Feed ?? string.Empty) ? null : FileNameOnly(record.Feed))
            : null;
        return new ProfileRow(
            record.Id,
            itemId,
            itemId,
            ProfileRevision(record),
            StripText(record.Name, MaxNameLength, "Shared profile"),
            StripText(document.Name, MaxNameLength, "Shared profile"),
            StripText(document.GameId, MaxGameIdLength, "unknown"),
            StripText(document.GameName, MaxNameLength, "Game"),
            record.Role == ShareRole.Owned ? "owned" : "followed",
            StripText(record.Policy, 16, PolicyNames.Pinned),
            record.AutoApply,
            document.Revision,
            document.RevisionId,
            StripText(record.SourceKind, 16, "code"),
            hasFeed,
            FeedLabel(record.Feed),
            document.ApproximateBytes,
            document.Attachments.Count,
            document.Description is null
                ? null
                : NullIfEmpty(SanitizeMessage(document.Description, null, MaxDescriptionLength, string.Empty)),
            document.Author is null
                ? null
                : NullIfEmpty(SanitizeMessage(document.Author, null, MaxNameLength, string.Empty)),
            record.LocalTarget is null ? null : StripText(record.LocalTarget, MaxNameLength),
            record.LocalTargetName is null ? null : StripText(record.LocalTargetName, MaxNameLength),
            published,
            published ? record.PublishedRevisionId : null,
            publishedName,
            hasPublishedDestination,
            record.CaptureWarning is null
                ? null
                : SanitizeMessage(record.CaptureWarning, null, MaxDescriptionLength, "Capture warning"),
            record.LastError is null
                ? null
                : SanitizeMessage(record.LastError, null, MaxDescriptionLength, "Last check failed"),
            record.UpdatedAt.ToString("O", CultureInfo.InvariantCulture),
            record.LastCheckedAt?.ToString("O", CultureInfo.InvariantCulture),
            canSync,
            canSync,
            canPublish,
            canPublishAgain,
            canRefresh,
            true,
            canToggleAutoApply,
            canKeepLocalExtras,
            record.Role == ShareRole.Followed && record.PreserveLocalAdditions,
            gameInstalled,
            !gameInstalled,
            RequiredProviders(document));
    }

    private async Task<bool> AutoApplyAvailableSafeAsync(string profileId, CancellationToken ct)
    {
        try
        {
            return await _manager.AutoApplyAvailableAsync(profileId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return false;
        }
    }

    private async Task<bool> SupportsLocalAdditionsSafeAsync(string profileId, CancellationToken ct)
    {
        try
        {
            return await _manager.SupportsLocalAdditionsAsync(profileId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return false;
        }
    }

    private async Task<IReadOnlyList<ShareRecord>> TryListRecordsAsync(CancellationToken ct)
    {
        try
        {
            return await _manager.ListAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Array.Empty<ShareRecord>();
        }
    }

    private async Task<Snapshot> BuildSnapshotAsync(bool strict, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ShareTargetListing listing = new([], []);
        var targetReadFailed = false;
        try
        {
            listing = await _manager.ListTargetsAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && !strict)
        {
            targetReadFailed = true;
            listing = new ShareTargetListing([], []);
        }

        IReadOnlyList<ShareRecord> records = Array.Empty<ShareRecord>();
        var recordReadFailed = false;
        try
        {
            records = await _manager.ListAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && !strict)
        {
            recordReadFailed = true;
            records = Array.Empty<ShareRecord>();
        }

        var groups = new Dictionary<string, GameGroup>(StringComparer.OrdinalIgnoreCase);
        foreach (var game in _games.Games)
        {
            if (string.IsNullOrWhiteSpace(game.GameId))
                continue;
            var group = EnsureGroup(groups, game.GameId, game.DisplayName);
            group.HasAdapter = true;
            if (!string.IsNullOrWhiteSpace(game.DisplayName))
                group.GameName = SafeText(game.DisplayName, group.GameId, MaxGameIdLength);
        }
        foreach (var target in listing.Targets)
        {
            if (target is null || string.IsNullOrWhiteSpace(target.GameId))
                continue;
            var group = EnsureGroup(groups, target.GameId, target.GameName);
            group.Targets.Add(target);
        }
        foreach (var record in records)
        {
            if (record is null || record.Document is null)
                continue;
            var gameId = string.IsNullOrWhiteSpace(record.Document.GameId)
                ? "unknown"
                : record.Document.GameId;
            var group = EnsureGroup(groups, gameId, record.Document.GameName);
            group.Profiles.Add(record);
        }

        var ordered = groups.Values
            .OrderByDescending(group =>
                group.Profiles.Count > 0 ? 2 : group.Targets.Count > 0 ? 1 : 0)
            .ThenBy(group => SafeText(group.GameName, group.GameId, MaxGameIdLength),
                StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => group.GameId, StringComparer.Ordinal)
            .ToArray();
        var totalTargets = ordered.Sum(group => group.Targets.Count);
        var totalProfiles = ordered.Sum(group => group.Profiles.Count);
        var visibleGroups = new List<VisibleGroup>();
        var gamesShown = 0;
        var targetsShown = 0;
        var profilesShown = 0;
        var omittedGroups = 0;
        var omittedTargets = false;
        var omittedProfiles = false;
        foreach (var group in ordered)
        {
            var active = group.Profiles.Count > 0 || group.Targets.Count > 0;
            if (!active && gamesShown >= MaxGames)
            {
                omittedGroups++;
                continue;
            }
            gamesShown++;
            var visible = new VisibleGroup(
                group,
                IsCanonicalGameId(group.GameId) ? group.GameId : null);
            visibleGroups.Add(visible);
            foreach (var target in group.Targets)
            {
                if (targetsShown >= MaxTargets)
                {
                    omittedTargets = true;
                    break;
                }
                targetsShown++;
                visible.Targets.Add(target);
            }
            foreach (var record in group.Profiles)
            {
                if (profilesShown >= MaxProfiles)
                {
                    omittedProfiles = true;
                    break;
                }
                profilesShown++;
                visible.Profiles.Add(record);
            }
        }
        var truncated = omittedGroups > 0 || omittedTargets || omittedProfiles;
        return new Snapshot(
            ordered,
            visibleGroups,
            records,
            listing,
            targetReadFailed,
            recordReadFailed,
            totalTargets,
            totalProfiles,
            truncated);
    }

    private static SurfaceBuild BuildSurface(Snapshot snapshot)
    {
        var overview = BuildOverview(snapshot);
        var items = new List<SurfaceItem>();
        var actions = new Dictionary<string, CaptureAction>(StringComparer.Ordinal);
        foreach (var visible in snapshot.VisibleGroups)
        {
            var group = visible.Group;
            items.Add(GroupSummaryItem(group, visible.GameId));
            foreach (var target in visible.Targets)
                AddTarget(visible, target, items, actions);
            foreach (var record in visible.Profiles)
                AddProfile(visible, group, record, items);
        }
        if (snapshot.Groups.Count == 0)
        {
            items.Add(new SurfaceItem(
                "sharing.games.empty",
                "No supported games",
                "Install or enable a game module that supports sharing to create a local profile."));
        }
        else if (snapshot.Truncated)
        {
            var targetsShown = snapshot.VisibleGroups.Sum(group => group.Targets.Count);
            var profilesShown = snapshot.VisibleGroups.Sum(group => group.Profiles.Count);
            items.Add(new SurfaceItem(
                "sharing.games.more",
                "Some entries are not shown",
                SafeText(
                    $"Showing {snapshot.VisibleGroups.Count} of {snapshot.Groups.Count} games, "
                    + $"{targetsShown} of {snapshot.TotalTargets} targets, and "
                    + $"{profilesShown} of {snapshot.TotalProfiles} profiles.",
                    "Additional games, targets or profiles are not shown.",
                    MaxSubtitleLength)));
        }
        var surface = new ModuleSurface(
            SurfaceId,
            "Sharing",
            [
                new SurfaceSection(OverviewSectionId, "Sharing", overview),
                new SurfaceSection(GamesSectionId, "Games", items),
            ])
        {
            Mounts = BuildMounts(items),
        };
        return new SurfaceBuild(surface, actions);
    }

    private static IReadOnlyList<SurfaceItem> BuildOverview(Snapshot snapshot)
    {
        var overview = new List<SurfaceItem>(4);
        if (snapshot.TargetReadFailed || snapshot.Listing.Errors.Count > 0)
        {
            overview.Add(new SurfaceItem(
                "sharing.overview.target-warning",
                "Some share adapters could not be read",
                snapshot.Listing.Errors.Count > 0
                    ? $"{snapshot.Listing.Errors.Count} adapter(s) reported a problem; their targets are omitted."
                    : "The local target list could not be read; no targets are shown."));
        }
        if (snapshot.RecordReadFailed)
        {
            overview.Add(new SurfaceItem(
                "sharing.overview.records-warning",
                "Shared profile records could not be read",
                "Profile actions are unavailable until the shared profile store can be read again."));
        }
        else if (snapshot.Groups.Count == 0)
        {
            overview.Add(new SurfaceItem(
                "sharing.overview.no-adapters",
                "No sharing adapters",
                "No installed game module provides shared profiles yet."));
        }
        else if (snapshot.Records.Count == 0)
        {
            overview.Add(new SurfaceItem(
                "sharing.overview.empty",
                "No shared profiles yet",
                snapshot.Listing.Targets.Count > 0
                    ? "Use Share via Rook from a game's Share menu to create a local profile. Nothing is published until you choose a destination."
                    : "No local targets are ready to share yet."));
        }
        else
        {
            var owned = snapshot.Records.Count(record => record.Role == ShareRole.Owned);
            var followed = snapshot.Records.Count - owned;
            overview.Add(new SurfaceItem(
                "sharing.overview.summary",
                "Shared profiles",
                $"{owned} owned · {followed} followed"));
        }
        if (snapshot.Listing.Targets.Count > 0)
        {
            overview.Add(new SurfaceItem(
                "sharing.overview.targets",
                "Local targets",
                $"{snapshot.Listing.Targets.Count} available to share"));
        }
        return overview;
    }

    private static IReadOnlyList<SurfaceMount> BuildMounts(IReadOnlyList<SurfaceItem> gameItems)
    {
        var mounts = new List<SurfaceMount>(2) { SidebarMount };
        if (!gameItems.Any(item => item.GameId is not null && item.Form is not null))
            return mounts;
        mounts.Add(new SurfaceMount("sharing.game-menu", SurfaceSlots.GameMenu)
        {
            Title = "Share…",
            SectionId = GamesSectionId,
            Glyph = ShareGlyph,
            Order = 400,
        });
        return mounts;
    }

    private static SurfaceItem GroupSummaryItem(GameGroup group, string? gameId)
    {
        var title = SafeText(group.GameName, SafeText(group.GameId, "Game", MaxGameIdLength), MaxTitleLength);
        var parts = new List<string>(2);
        if (!group.HasAdapter)
            parts.Add("share adapter not installed");
        if (group.Targets.Count == 0 && group.HasAdapter)
            parts.Add("no local targets yet");
        else if (group.Targets.Count > 0)
            parts.Add($"{group.Targets.Count} local target(s)");
        if (group.Profiles.Count > 0)
            parts.Add($"{group.Profiles.Count} profile(s)");
        return new SurfaceItem(
            GroupItemId(group.GameId),
            title,
            SafeText(string.Join(" · ", parts), "No shared profiles or targets", MaxSubtitleLength),
            gameId);
    }

    private static void AddTarget(
        VisibleGroup visible,
        GameTarget target,
        List<SurfaceItem> items,
        Dictionary<string, CaptureAction> actions)
    {
        var itemId = TargetItemId(target);
        var revision = TargetRevision(target);
        var defaultName = SafeText(target.Name, "Shared profile", MaxNameLength);
        var fields = new SettingField[]
        {
            new("name", "string", "Profile name", defaultName, null, false),
            new(
                "includeUserFiles",
                "bool",
                "Include user-owned config files",
                "false",
                null,
                false),
        };
        actions[itemId] = new CaptureAction(revision, target.GameId, target.Id);
        items.Add(new SurfaceItem(
            itemId,
            SafeText(target.Name, "Local target", MaxTitleLength),
            TargetSubtitle(target),
            visible.GameId)
        {
            TargetId = target.Id,
            Form = new SurfaceForm(
                fields,
                Submit: CreateSubmit,
                Revision: revision,
                Effects: new[] { SurfaceFormEffects.Write }),
        });
    }

    private static void AddProfile(
        VisibleGroup visible,
        GameGroup group,
        ShareRecord record,
        List<SurfaceItem> items)
    {
        var name = DisplayName(record);
        items.Add(new SurfaceItem(
            ProfileItemId(record),
            SafeText(name, "Shared profile", MaxTitleLength),
            ProfileSubtitle(record, group.HasAdapter),
            visible.GameId));
    }

    private static string TargetSubtitle(GameTarget target)
    {
        var parts = new List<string>(3) { SafeText(target.GameName, "Game", MaxGameIdLength) };
        if (!string.IsNullOrWhiteSpace(target.Version))
            parts.Add(SafeText(target.Version, "unknown", 64));
        if (target.ContentCount > 0)
            parts.Add(target.ContentCount == 1 ? "1 item" : $"{target.ContentCount} items");
        return SafeText(string.Join(" · ", parts), "Share via Rook", MaxSubtitleLength);
    }

    private static string ProfileSubtitle(ShareRecord record, bool adapterInstalled)
    {
        var parts = new List<string>(6)
        {
            record.Role == ShareRole.Owned ? "Owned" : "Followed",
            $"revision {record.Document.Revision.ToString(CultureInfo.InvariantCulture)}",
        };
        if (!string.IsNullOrWhiteSpace(record.LocalTargetName))
            parts.Add("target " + SafeText(record.LocalTargetName, "local target", 64));
        else if (string.IsNullOrWhiteSpace(record.LocalTarget))
            parts.Add("not materialized");
        if (record.Role == ShareRole.Owned)
        {
            parts.Add(string.Equals(
                    record.PublishedRevisionId,
                    record.Document.RevisionId,
                    StringComparison.Ordinal)
                ? "published"
                : "not published");
        }
        else
        {
            parts.Add(string.Equals(record.Policy, PolicyNames.Track, StringComparison.Ordinal)
                ? record.AutoApply ? "auto-apply on" : "auto-apply off"
                : "pinned snapshot");
        }
        if (!adapterInstalled)
            parts.Add("game module not installed");
        if (!string.IsNullOrWhiteSpace(record.LastError))
            parts.Add("last check failed");
        if (!string.IsNullOrWhiteSpace(record.CaptureWarning))
            parts.Add("capture warning");
        return SafeText(string.Join(" · ", parts), "Shared profile", MaxSubtitleLength);
    }

    private static string DisplayName(ShareRecord record)
    {
        if (!string.IsNullOrWhiteSpace(record.Name))
            return record.Name;
        if (!string.IsNullOrWhiteSpace(record.Document.Name))
            return record.Document.Name;
        return "Shared profile";
    }

    private static SurfaceEditException Refusal(
        ShareException exception,
        SurfaceExchangeRequest request)
    {
        var code = NormalizeCode(exception.Code, "sharing.action-failed");
        var message = exception.Code switch
        {
            ShareCodes.SourcesNotAllowed =>
                "This profile needs explicit permission for its declared sources. Review the source permissions and approve them before importing.",
            ShareCodes.WriteNotAllowed =>
                "This profile writes user-owned config files and needs explicit user-files permission. Review the preview and approve it before importing.",
            ShareCodes.PlanChanged =>
                "The source or local target changed since it was previewed. Preview the profile again before applying it.",
            ShareCodes.GameUnsupported =>
                "The game module required by this profile is not installed. Enable it in Manage modules, then preview again.",
            ShareCodes.LocalChanges =>
                "The local target changed since the last apply. The import stopped; review the local changes before retrying.",
            ShareCodes.FeedOlder =>
                "The source is older than the applied revision. The update was refused.",
            ShareCodes.RevisionConflict =>
                "The source reuses an applied revision with different content. The update was refused.",
            ShareCodes.AutoApplyUnsupported =>
                "This profile's target does not allow background auto-apply. Run sync explicitly instead.",
            _ => string.Empty,
        };
        if (message.Length == 0)
        {
            message = SanitizeMessage(
                exception.Message,
                request,
                MaxMessageLength,
                "The sharing action was refused.");
        }
        return new SurfaceEditException(code, message);
    }

    private static SurfaceEditException InvalidValues() =>
        new("surface.invalid-values", "The form values are not valid for this action.");

    private static string GroupItemId(string gameId) =>
        ItemId("sharing.game", gameId);

    private static string TargetItemId(GameTarget target) =>
        ItemId("sharing.target", target.GameId, target.Id);

    private static string TargetRevision(GameTarget target) =>
        Digest(
            "sharing.create",
            target.GameId,
            target.Id,
            target.Name,
            target.Version,
            target.ContentCount.ToString(CultureInfo.InvariantCulture),
            GameTargetTokens.Kind(target.Kind),
            GameTargetTokens.Isolation(target.Isolation));

    private static string ProfileItemId(ShareRecord record) =>
        ItemId("sharing.profile", record.Id);

    private static string ProfileRevision(ShareRecord record) =>
        Digest(
            "sharing.profile",
            record.Id,
            record.Role.ToString(),
            record.Document.ProfileId,
            record.Document.GameId,
            record.Document.GameName,
            record.Document.Name,
            record.Document.Revision.ToString(CultureInfo.InvariantCulture),
            record.Document.RevisionId,
            record.Name,
            record.LocalTarget,
            record.LocalTargetName,
            record.TargetKind,
            record.Policy,
            record.AutoApply ? "1" : "0",
            record.PreserveLocalAdditions ? "1" : "0",
            record.Feed,
            record.Fingerprint,
            record.SourceKind,
            record.ConsentSources ? "1" : "0",
            string.Join(",", record.ConsentSourcePrefixes),
            record.ConsentWrite ? "1" : "0",
            record.ConsentUserData ? "1" : "0",
            record.ConsentReplace ? "1" : "0",
            record.IncludeUserFiles ? "1" : "0",
            string.Join(",", record.Include),
            string.Join(",", record.Exclude),
            record.CaptureWarning is null ? "0" : "1",
            record.CreatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture),
            record.UpdatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture),
            record.LastCheckedAt?.UtcTicks.ToString(CultureInfo.InvariantCulture),
            record.LastError is null ? "0" : "1",
            record.PublishedRevisionId,
            record.PublishedPath,
            record.History.Count.ToString(CultureInfo.InvariantCulture),
            string.Join(
                ",",
                record.History.Select(entry =>
                    entry.Revision.ToString(CultureInfo.InvariantCulture) + ":"
                    + entry.RevisionId + ":"
                    + entry.LocalTarget + ":"
                    + entry.AppliedAt.UtcTicks.ToString(CultureInfo.InvariantCulture) + ":"
                    + (entry.Document?.RevisionId ?? string.Empty) + ":"
                    + (entry.CheckpointId ?? string.Empty))));

    private static string OverallRevision(Snapshot snapshot)
    {
        var allProfiles = snapshot.Groups
            .SelectMany(group => group.Profiles)
            .ToArray();
        return Digest(
            "sharing.list",
            string.Join(
                ",",
                allProfiles.Select(record => record.Id + ":" + ProfileRevision(record))),
            snapshot.TargetReadFailed ? "1" : "0",
            snapshot.RecordReadFailed ? "1" : "0",
            snapshot.Listing.Errors.Count.ToString(CultureInfo.InvariantCulture),
            snapshot.Listing.Targets.Count.ToString(CultureInfo.InvariantCulture),
            allProfiles.Length.ToString(CultureInfo.InvariantCulture));
    }

    private static IReadOnlyList<string> RequiredProviders(ShareProfileDocument document)
    {
        var providers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var displays = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var display = new List<string>();
        void Add(ShareContentEntry? entry)
        {
            if (entry is null
                || !string.Equals(entry.Kind, "provider", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            var identifier = CleanProviderIdentifier(entry.Provider);
            if (identifier.Length == 0 || IsPlaceholderProvider(identifier))
            {
                var fallback = CleanProviderIdentifier(entry.ProjectId);
                if (fallback.Length == 0
                    || IsPlaceholderProvider(fallback)
                    || LooksLikeVersion(fallback))
                {
                    return;
                }
                identifier = fallback;
            }
            if (!providers.Add(identifier))
                return;
            var friendly = FriendlyProviderName(identifier);
            if (displays.Add(friendly))
                display.Add(friendly);
        }
        foreach (var entry in document.Manifest?.Entries ?? Array.Empty<ShareContentEntry>())
            Add(entry);
        foreach (var entry in document.Payload.References ?? Array.Empty<ShareContentEntry>())
            Add(entry);
        return display
            .OrderBy(provider => provider, StringComparer.OrdinalIgnoreCase)
            .ThenBy(provider => provider, StringComparer.Ordinal)
            .Take(8)
            .ToArray();
    }

    private static string CleanProviderIdentifier(string? value)
    {
        var provider = SanitizeMessage(value, null, 64, string.Empty);
        if (provider.StartsWith("provider:", StringComparison.OrdinalIgnoreCase))
            provider = provider["provider:".Length..].Trim();
        return provider;
    }

    private static bool IsPlaceholderProvider(string value) =>
        value.Equals("provider", StringComparison.OrdinalIgnoreCase)
        || value.Equals("local", StringComparison.OrdinalIgnoreCase)
        || value.Equals("unknown", StringComparison.OrdinalIgnoreCase)
        || value.Equals("none", StringComparison.OrdinalIgnoreCase)
        || value.Equals("builtin", StringComparison.OrdinalIgnoreCase)
        || value.Equals("default", StringComparison.OrdinalIgnoreCase);

    private static bool LooksLikeVersion(string value) =>
        value.Length > 0
        && (char.IsAsciiDigit(value[0])
            || value.All(character =>
                char.IsAsciiDigit(character) || character is '.' or '-' or '+' or '_'));

    private static string FriendlyProviderName(string identifier)
    {
        var parts = identifier
            .Split(
                new[] { '-', '_', ' ', ':' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return identifier;
        var builder = new StringBuilder(identifier.Length);
        foreach (var part in parts)
        {
            if (builder.Length > 0)
                builder.Append(' ');
            if (part.All(char.IsAsciiLetter) && part.Length <= 3)
            {
                builder.Append(part.ToUpperInvariant());
            }
            else
            {
                builder.Append(char.ToUpperInvariant(part[0])).Append(part.AsSpan(1));
            }
        }
        return builder.Length == 0 ? identifier : builder.ToString();
    }

    private static Dictionary<string, string> ReadOptions(
        SurfaceExchangeRequest request,
        params string[] allowed)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        if (request.Options is null)
            return options;
        foreach (var pair in request.Options)
        {
            if (!allowed.Contains(pair.Key, StringComparer.Ordinal))
            {
                throw new SurfaceEditException(
                    "sharing.invalid-options",
                    "The request contains an unsupported option.");
            }
            options[pair.Key] = pair.Value;
        }
        return options;
    }

    private static string? SourceOption(Dictionary<string, string> options)
    {
        if (!options.TryGetValue("source", out var value))
            return null;
        if (value is "paste" or "code" or "file" or "url")
            return value;
        throw new SurfaceEditException(
            "sharing.invalid-options",
            "The source option is not supported.");
    }

    private static bool BoolOption(Dictionary<string, string> options, string name, bool fallback)
    {
        if (!options.TryGetValue(name, out var value))
            return fallback;
        return value switch
        {
            "true" => true,
            "false" => false,
            _ => throw new SurfaceEditException(
                "sharing.invalid-options",
                "A boolean option must be true or false."),
        };
    }

    private static bool? NullableBoolOption(Dictionary<string, string> options, string name)
    {
        if (!options.TryGetValue(name, out var value))
            return null;
        return value switch
        {
            "true" => true,
            "false" => false,
            _ => throw new SurfaceEditException(
                "sharing.invalid-options",
                "A boolean option must be true or false."),
        };
    }

    private static IReadOnlyList<string> ListOption(Dictionary<string, string> options, string name)
    {
        if (!options.TryGetValue(name, out var value) || string.IsNullOrWhiteSpace(value))
            return Array.Empty<string>();
        var parts = value
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (parts.Length > 128)
        {
            throw new SurfaceEditException(
                "sharing.invalid-options",
                "Too many content entries were selected for one request.");
        }
        return parts;
    }

    private static ShareSourceConsent ParseSourcesOption(Dictionary<string, string> options)
    {
        if (!options.TryGetValue("sources", out var value) || string.IsNullOrWhiteSpace(value))
            return ShareSourceConsent.None;
        var trimmed = value.Trim();
        if (string.Equals(trimmed, "all", StringComparison.OrdinalIgnoreCase))
            return ShareSourceConsent.All;
        var prefixes = trimmed
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (prefixes.Length == 0)
        {
            throw new SurfaceEditException(
                "sharing.invalid-options",
                "The source permission list is empty.");
        }
        return new ShareSourceConsent(false, prefixes);
    }

    private static string ValidateReference(
        string? input,
        bool feed,
        string? sourceOption,
        bool allowFeedUrl)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            throw new SurfaceEditException(
                "sharing.invalid-source",
                feed
                    ? "Enter an http(s) feed link."
                    : "Provide a share code, a .rlshare file or an http(s) feed link.");
        }
        if (input.Length > MaxInputChars || Encoding.UTF8.GetByteCount(input) > MaxInputBytes)
        {
            throw new SurfaceEditException(
                "sharing.input-too-large",
                "This code or link is too large to paste here. Use a .rlshare file or feed link instead.");
        }
        var trimmed = input.Trim();
        if (feed || sourceOption == "url")
        {
            if (!IsHttpUrl(trimmed))
            {
                throw new SurfaceEditException(
                    "sharing.invalid-source",
                    "Enter an http(s) feed link.");
            }
            return trimmed;
        }
        if (sourceOption == "file")
        {
            if (trimmed.StartsWith(ShareCodec.Prefix, StringComparison.Ordinal) || IsHttpUrl(trimmed))
            {
                throw new SurfaceEditException(
                    "sharing.invalid-source",
                    "Choose a .rlshare file instead of a share code or link.");
            }
            return trimmed;
        }
        if (trimmed.StartsWith(ShareCodec.Prefix, StringComparison.Ordinal))
            return trimmed;
        if (IsHttpUrl(trimmed))
        {
            if (allowFeedUrl)
                return trimmed;
            throw new SurfaceEditException(
                "sharing.feed-needs-network",
                "Previewing a link uses the network; use the feed preview action.");
        }
        if (sourceOption == "code")
        {
            throw new SurfaceEditException(
                "sharing.invalid-source",
                "Paste a share code that starts with RLSHARE1:.");
        }
        throw new SurfaceEditException(
            "sharing.invalid-source",
            "Paste a share code or choose a .rlshare file.");
    }

    private static bool IsHttpUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https"
        && !string.IsNullOrWhiteSpace(uri.Host);

    private static string? FeedLabel(string? feed)
    {
        if (string.IsNullOrWhiteSpace(feed))
            return null;
        var text = feed.Trim();
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https")
        {
            return StripText(UriOrigin(uri), 120);
        }
        return FileNameOnly(text) ?? "local file";
    }

    private static string? FileNameOnly(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        var trimmed = path.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https")
        {
            var segment = uri.Segments.LastOrDefault()?.Trim('/');
            return string.IsNullOrWhiteSpace(segment)
                ? null
                : StripText(Uri.UnescapeDataString(segment), 120, "local file");
        }
        try
        {
            var name = Path.GetFileName(trimmed.TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar));
            return string.IsNullOrWhiteSpace(name)
                ? StripText(trimmed, 120, "local file")
                : StripText(name, 120, "local file");
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string SafeText(string? value, string fallback, int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;
        var cleaned = new string(value.Where(character => !char.IsControl(character)).ToArray())
            .Trim();
        if (cleaned.Length == 0)
            return fallback;
        return cleaned.Length <= maximumLength ? cleaned : cleaned[..maximumLength].TrimEnd();
    }

    private static string StripText(string? value, int maximumLength, string fallback = "")
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;
        var cleaned = new string(value.Where(character => !char.IsControl(character)).ToArray())
            .Trim();
        if (cleaned.Length == 0)
            return fallback;
        return cleaned.Length <= maximumLength ? cleaned : cleaned[..maximumLength].TrimEnd();
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    private static bool FitsOutput(string json) =>
        json.Length <= MaxOutputChars
        && Encoding.UTF8.GetByteCount(json) <= MaxOutputBytes;

    private static string UrlOrigin(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
            ? UriOrigin(uri)
            : "link";

    private static string UriOrigin(Uri uri)
    {
        var builder = new StringBuilder(uri.Scheme).Append("://").Append(uri.Host);
        if (!uri.IsDefaultPort && uri.Port >= 0)
            builder.Append(':').Append(uri.Port.ToString(CultureInfo.InvariantCulture));
        return builder.ToString();
    }

    private static string SanitizeMessage(
        string? text,
        SurfaceExchangeRequest? request,
        int maximumLength,
        string fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
            return fallback;
        var cleaned = new StringBuilder(text.Length);
        foreach (var character in text)
            cleaned.Append(char.IsControl(character) ? ' ' : character);
        var value = cleaned.ToString();
        value = ShareCodePattern.Replace(value, "share code");
        value = UrlPattern.Replace(value, match => UrlOrigin(match.Value));
        value = LocalPathPattern.Replace(value, "[local path]");
        if (request is not null)
        {
            var secrets = new List<string>();
            if (!string.IsNullOrEmpty(request.Input) && request.Input.Length >= 8)
                secrets.Add(request.Input);
            if (request.Options is not null)
            {
                foreach (var pair in request.Options)
                {
                    if (pair.Value is { Length: >= 12 }
                        && pair.Value is not ("true" or "false" or "all")
                        && !string.Equals(pair.Key, "planId", StringComparison.Ordinal))
                    {
                        secrets.Add(pair.Value);
                    }
                }
            }
            foreach (var secret in secrets
                .Distinct(StringComparer.Ordinal)
                .OrderByDescending(item => item.Length))
            {
                if (value.Contains(secret, StringComparison.Ordinal))
                    value = value.Replace(secret, "***", StringComparison.Ordinal);
            }
        }
        value = Regex.Replace(value, @"\s+", " ").Trim();
        if (value.Length == 0)
            return fallback;
        return value.Length <= maximumLength ? value : value[..maximumLength].TrimEnd();
    }

    private static IReadOnlyList<string> SafeList(
        IReadOnlyList<string>? values,
        SurfaceExchangeRequest request,
        int maximum)
    {
        if (values is null || values.Count == 0)
            return Array.Empty<string>();
        return values
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Take(maximum)
            .Select(value => SanitizeMessage(value, request, MaxMessageLength, string.Empty))
            .Where(value => value.Length > 0)
            .ToArray();
    }

    private static bool TryValidName(string? value, out string name)
    {
        name = string.Empty;
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxSubtitleLength)
            return false;
        if (value.Any(char.IsControl))
            return false;
        name = value.Trim();
        return name.Length is > 0 and <= MaxNameLength;
    }

    private static GameGroup EnsureGroup(
        Dictionary<string, GameGroup> groups,
        string gameId,
        string? gameName)
    {
        if (!groups.TryGetValue(gameId, out var group))
        {
            group = new GameGroup(gameId, SafeText(gameName, gameId, MaxGameIdLength));
            groups[gameId] = group;
        }
        else if (group.GameName == group.GameId && !string.IsNullOrWhiteSpace(gameName))
        {
            group.GameName = SafeText(gameName, gameId, MaxGameIdLength);
        }
        return group;
    }

    private static bool IsCanonicalGameId(string? value)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length > MaxGameIdLength
            || !char.IsAsciiLetterOrDigit(value[0])
            || value.Contains("..", StringComparison.Ordinal)
            || value[^1] is ':' or '.')
        {
            return false;
        }
        return value.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or ':' or '.');
    }

    private static string NormalizeCode(string? code, string fallback)
    {
        if (code is { Length: > 0 and <= 128 }
            && char.IsAsciiLetter(code[0])
            && code.All(character =>
                char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-'))
        {
            return code;
        }
        return fallback;
    }

    private static string? NormalizeCodeOrNull(string? code)
    {
        if (code is { Length: > 0 and <= 128 }
            && char.IsAsciiLetter(code[0])
            && code.All(character =>
                char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-'))
        {
            return code;
        }
        return null;
    }

    private static string Digest(string domain, params string?[] parts)
    {
        var builder = new StringBuilder(domain);
        foreach (var part in parts)
            builder.Append('\u001f').Append(part ?? string.Empty);
        return Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    private static string ItemId(string prefix, params string?[] parts) =>
        prefix + "." + Digest(prefix, parts)[..24];

    private sealed record ListResult(
        string Revision,
        IReadOnlyList<ProfileRow> Profiles,
        int ProfileCount,
        bool Truncated,
        bool TargetReadFailed,
        bool RecordReadFailed,
        int AdapterErrorCount,
        int TargetCount,
        int? NextOffset);

    private sealed record ProfileRow(
        string Id,
        string ItemId,
        string? OpenItemId,
        string Revision,
        string Name,
        string ProfileName,
        string GameId,
        string GameName,
        string Role,
        string Policy,
        bool AutoApply,
        int RevisionNumber,
        string RevisionId,
        string SourceKind,
        bool HasFeed,
        string? FeedLabel,
        long ApproximateBytes,
        int Attachments,
        string? Description,
        string? Author,
        string? LocalTarget,
        string? LocalTargetName,
        bool Published,
        string? PublishedRevisionId,
        string? PublishedName,
        bool HasPublishedDestination,
        string? CaptureWarning,
        string? LastError,
        string UpdatedAt,
        string? LastCheckedAt,
        bool CanSync,
        bool CanUpdate,
        bool CanPublish,
        bool CanPublishAgain,
        bool CanRefresh,
        bool CanRemove,
        bool CanToggleAutoApply,
        bool CanKeepLocalExtras,
        bool KeepLocalExtras,
        bool GameInstalled,
        bool ManageModules,
        IReadOnlyList<string> RequiredProviders);

    private sealed record PreviewResult(
        string? Revision,
        string? PlanId,
        string ProfileId,
        string Name,
        string ProfileName,
        string GameId,
        string GameName,
        string? Author,
        string? Description,
        int RevisionNumber,
        string RevisionId,
        int? CodeLength,
        string SourceKind,
        string? FeedLabel,
        bool CanApply,
        bool Blocked,
        bool GameInstalled,
        string RequiredGameId,
        IReadOnlyList<string> RequiredProviders,
        bool ManageModules,
        string Summary,
        IReadOnlyList<string> Steps,
        IReadOnlyList<PreviewSourceRow> Sources,
        bool SourcesTruncated,
        long DownloadBytes,
        IReadOnlyList<string> Conflicts,
        IReadOnlyList<string> Warnings,
        IReadOnlyList<PreviewFileRow> Files,
        int FilesTotal,
        bool FilesTruncated,
        PreviewStageRow? Stage,
        long ApproximateBytes,
        bool NeedsUserData,
        bool PreserveLocalAdditionsSupported,
        bool PreserveLocalAdditions,
        bool UpdatesExisting,
        string? RefusalCode);

    private sealed record PreviewSourceRow(string Kind, string Prefix, string Purpose);

    private sealed record PreviewFileRow(
        string Id,
        string Change,
        string Name,
        string? Version,
        long Size,
        bool Required,
        bool Trusted,
        string? Reason);

    private sealed record PreviewStageRow(string Kind, string Name);

    private sealed record ImportResult(
        ProfileRow Profile,
        bool Updated,
        IReadOnlyList<string> Applied,
        IReadOnlyList<string> Warnings);

    private sealed record CodeResult(
        string ItemId,
        string ProfileId,
        string Name,
        string GameName,
        int RevisionNumber,
        string RevisionId,
        string Code);

    private sealed record PublishResult(ProfileRow Profile, string Path, bool Refreshed);

    private sealed record SyncResult(
        ProfileRow Profile,
        string Status,
        string? Detail,
        bool Updated,
        bool Blocked,
        string? ErrorCode);

    private sealed record MutationResult(ProfileRow Profile);

    private sealed record RemoveResult(string ItemId, string ProfileId, bool Removed);

    private sealed record CaptureAction(string Revision, string TargetGameId, string TargetId);

    private sealed record SurfaceBuild(ModuleSurface Surface, Dictionary<string, CaptureAction> Actions);

    private sealed record Snapshot(
        IReadOnlyList<GameGroup> Groups,
        IReadOnlyList<VisibleGroup> VisibleGroups,
        IReadOnlyList<ShareRecord> Records,
        ShareTargetListing Listing,
        bool TargetReadFailed,
        bool RecordReadFailed,
        int TotalTargets,
        int TotalProfiles,
        bool Truncated);

    private sealed class VisibleGroup(GameGroup group, string? gameId)
    {
        public GameGroup Group { get; } = group;
        public string? GameId { get; } = gameId;
        public List<GameTarget> Targets { get; } = [];
        public List<ShareRecord> Profiles { get; } = [];
    }

    private sealed class GameGroup(string gameId, string gameName)
    {
        public string GameId { get; } = gameId;
        public string GameName { get; set; } = gameName;
        public bool HasAdapter { get; set; }
        public List<GameTarget> Targets { get; } = [];
        public List<ShareRecord> Profiles { get; } = [];
    }
}
