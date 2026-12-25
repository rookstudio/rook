using System.Globalization;
using System.Text.Json;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Sdk;

namespace Re.Module.Sharing.Desktop;

/// <summary>Translates the sharing provider's private exchange actions into the view model's
/// typed gateway. Every write uses the provider's live surface item id, the row's opaque write
/// revision and the exact preview plan id; ambiguities become stable refusals, never guesses.</summary>
internal sealed class SharingExchangeGateway : IShareGateway
{
    private const string SurfaceId = "sharing.status";
    private const int MaxListPages = 1024;

    private readonly DesktopSurfaceContext _context;

    internal SharingExchangeGateway(DesktopSurfaceContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    /// <inheritdoc />
    public async Task<ShareListData> ListAsync(CancellationToken ct)
    {
        const string listAction = "list";
        var profiles = new List<ShareProfileData>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? revision = null;
        int? total = null;
        long lastOffset = 0;
        long? nextOffset = null;
        var pages = 0;
        var targetReadFailed = false;
        var recordReadFailed = false;
        var adapterErrorCount = 0;
        var targetCount = 0;
        var anyTruncated = false;
        var firstPage = true;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            pages++;
            if (pages > MaxListPages)
                throw InvalidListPage();

            IReadOnlyDictionary<string, string>? options = null;
            if (nextOffset is { } offset)
            {
                options = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["offset"] = offset.ToString(CultureInfo.InvariantCulture),
                };
            }

            var root = await ExecuteAsync(listAction, null, null, options, null, ct)
                .ConfigureAwait(false);

            var pageRevision = String(root, "revision") ?? string.Empty;
            if (revision is null)
                revision = pageRevision;
            else if (!string.Equals(revision, pageRevision, StringComparison.Ordinal))
                throw ListChanged();

            var pageTotal = NullableInt(root, "profileCount");
            if (total is null)
            {
                total = pageTotal;
            }
            else if (pageTotal is { } reported && reported != total.Value)
            {
                throw ListChanged();
            }

            anyTruncated |= Bool(root, "truncated");

            if (root.TryGetProperty("profiles", out var array)
                && array.ValueKind == JsonValueKind.Array)
            {
                foreach (var row in array.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Object)
                        continue;
                    if (ParseProfile(row) is { } profile && seen.Add(profile.Id))
                        profiles.Add(profile);
                }
            }

            if (firstPage)
            {
                targetReadFailed = Bool(root, "targetReadFailed");
                recordReadFailed = Bool(root, "recordReadFailed");
                adapterErrorCount = Int(root, "adapterErrorCount");
                targetCount = Int(root, "targetCount");
                firstPage = false;
            }

            if (total is { } declared && profiles.Count > declared)
                throw ListChanged();

            long? next = null;
            if (root.TryGetProperty("nextOffset", out var nextElement)
                && nextElement.ValueKind != JsonValueKind.Null)
            {
                if (nextElement.ValueKind != JsonValueKind.Number
                    || !nextElement.TryGetInt64(out var parsed))
                {
                    throw InvalidListPage();
                }
                next = parsed;
            }

            if (next is { } candidate && candidate <= lastOffset)
                throw InvalidListPage();
            if (total is { } complete && profiles.Count == complete)
                break;
            if (next is not { } advancing)
                break;
            lastOffset = advancing;
            nextOffset = advancing;
        }

        var profileCount = total ?? profiles.Count;
        var truncated = total is { } known ? profiles.Count < known : anyTruncated;
        return new ShareListData(
            profiles,
            revision ?? string.Empty,
            targetReadFailed,
            recordReadFailed,
            adapterErrorCount,
            targetCount,
            profileCount,
            truncated);
    }

    /// <inheritdoc />
    public async Task<SharePreviewData> PreviewAsync(
        string reference, bool fromFile, bool feed, CancellationToken ct)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["source"] = fromFile ? "file" : feed ? "url" : "paste",
            ["replace"] = "false",
        };
        var root = await ExecuteAsync(
            feed ? "previewFeed" : "preview", null, reference, options, null, ct).ConfigureAwait(false);
        return ParsePreview(root);
    }

    /// <inheritdoc />
    public async Task<ShareImportData> ImportAsync(ShareImportRequest request, CancellationToken ct)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["planId"] = request.PlanId,
            ["expectedRevision"] = request.RevisionId,
            ["source"] = request.FromFile
                ? "file"
                : Uri.TryCreate(request.Reference, UriKind.Absolute, out var uri)
                    && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                        ? "url"
                        : "code",
            ["follow"] = BoolText(request.Follow),
            ["autoApply"] = BoolText(request.AutoApply),
            ["allowWrite"] = "true",
            ["allowUserData"] = BoolText(request.IncludeUserData),
            ["replace"] = "false",
            ["sources"] = request.SourcePrefixes.Count > 0 ? "all" : string.Empty,
        };
        if (request.PreserveLocalAdditions is { } preserve)
            options["preserveLocalAdditions"] = BoolText(preserve);
        var root = await ExecuteAsync(
            "import", null, request.Reference, options, request.PlanId, ct).ConfigureAwait(false);
        var profile = root.TryGetProperty("profile", out var profileElement)
            && profileElement.ValueKind == JsonValueKind.Object
                ? ParseProfile(profileElement)
                : null;
        return new ShareImportData(
            profile,
            Bool(root, "updated"),
            StringList(root, "applied"),
            StringList(root, "warnings"));
    }

    /// <inheritdoc />
    public async Task<string> CodeAsync(string itemId, string profileId, CancellationToken ct)
    {
        var root = await ExecuteAsync(
            "code", itemId, null, ProfileOptions(profileId), null, ct).ConfigureAwait(false);
        var code = String(root, "code");
        return string.IsNullOrEmpty(code)
            ? throw new ShareExchangeException(
                "share.code-missing", "The sharing service did not return a share code.")
            : code;
    }

    /// <inheritdoc />
    public async Task<SharePublishData> PublishAsync(
        string itemId,
        string profileId,
        string writeRevision,
        bool update,
        string? destination,
        CancellationToken ct)
    {
        var options = ProfileOptions(profileId);
        string? input = null;
        if (update)
            options["update"] = "true";
        else
            input = destination;
        var root = await ExecuteAsync(
            "publish", itemId, input, options, writeRevision, ct).ConfigureAwait(false);
        var profile = root.TryGetProperty("profile", out var profileElement)
            && profileElement.ValueKind == JsonValueKind.Object
                ? ParseProfile(profileElement)
                : null;
        return new SharePublishData(
            profile,
            String(root, "path") ?? destination ?? string.Empty,
            Bool(root, "refreshed"));
    }

    /// <inheritdoc />
    public async Task<ShareSyncData> SyncAsync(
        string itemId, string profileId, string writeRevision, CancellationToken ct)
    {
        var root = await ExecuteAsync(
            "sync", itemId, null, ProfileOptions(profileId), writeRevision, ct).ConfigureAwait(false);
        var profile = root.TryGetProperty("profile", out var profileElement)
            && profileElement.ValueKind == JsonValueKind.Object
                ? ParseProfile(profileElement)
                : null;
        return new ShareSyncData(
            profile,
            String(root, "status") ?? string.Empty,
            String(root, "detail"),
            Bool(root, "updated"),
            Bool(root, "blocked"),
            String(root, "errorCode"),
            StringList(root, "applied"),
            StringList(root, "warnings"));
    }

    /// <inheritdoc />
    public async Task<ShareProfileData?> SetAutoApplyAsync(
        string itemId, string profileId, string writeRevision, bool enabled, CancellationToken ct)
    {
        var options = ProfileOptions(profileId);
        options["enabled"] = BoolText(enabled);
        var root = await ExecuteAsync(
            "setAutoApply", itemId, null, options, writeRevision, ct).ConfigureAwait(false);
        return ProfileFromReply(root);
    }

    /// <inheritdoc />
    public async Task<ShareProfileData?> SetKeepLocalExtrasAsync(
        string itemId, string profileId, string writeRevision, bool enabled, CancellationToken ct)
    {
        var options = ProfileOptions(profileId);
        options["enabled"] = BoolText(enabled);
        var root = await ExecuteAsync(
            "setKeepLocalExtras", itemId, null, options, writeRevision, ct).ConfigureAwait(false);
        return ProfileFromReply(root);
    }

    /// <inheritdoc />
    public async Task RemoveAsync(
        string itemId, string profileId, string writeRevision, CancellationToken ct)
    {
        await ExecuteAsync(
            "remove", itemId, null, ProfileOptions(profileId), writeRevision, ct).ConfigureAwait(false);
    }

    private static Dictionary<string, string> ProfileOptions(string profileId) =>
        new(StringComparer.Ordinal) { ["profileId"] = profileId };

    private static ShareProfileData? ProfileFromReply(JsonElement root)
    {
        if (root.TryGetProperty("profile", out var profile) && profile.ValueKind == JsonValueKind.Object)
            return ParseProfile(profile);
        return null;
    }

    private async Task<JsonElement> ExecuteAsync(
        string action,
        string? itemId,
        string? input,
        IReadOnlyDictionary<string, string>? options,
        string? revision,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var exchange = _context.ExchangeAsync
            ?? throw new ShareExchangeException(
                "sharing.unavailable",
                "Sharing actions are not available for this surface right now.");
        var request = new SurfaceExchangeRequest(
            SurfaceId,
            action,
            string.IsNullOrEmpty(itemId) ? null : itemId,
            input,
            options,
            string.IsNullOrEmpty(revision) ? null : revision);
        SurfaceExchangeResult? result;
        try
        {
            result = await exchange(request, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ApiException exception)
        {
            throw MapRefusal(exception, action);
        }
        catch (ShareExchangeException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            var message = SharingErrors.Sanitize(exception.Message);
            throw new ShareExchangeException(
                "sharing.unavailable",
                message.Length > 0
                    ? message
                    : "The sharing service could not complete that action.");
        }

        var output = result?.Output;
        if (string.IsNullOrWhiteSpace(output))
        {
            throw new ShareExchangeException(
                "sharing.empty-response",
                "The sharing service returned no result. Try again, or refresh the list.");
        }
        try
        {
            using var document = JsonDocument.Parse(output);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new ShareExchangeException(
                    "sharing.invalid-response",
                    "The sharing service returned an unreadable result.");
            }
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new ShareExchangeException(
                "sharing.invalid-response",
                "The sharing service returned an unreadable result.");
        }
    }

    private static ShareExchangeException ListChanged() =>
        new(
            "sharing.list-changed",
            "The shared profile list changed while loading. Refresh to see the current list.");

    private static ShareExchangeException InvalidListPage() =>
        new(
            "sharing.list-invalid",
            "The shared profile list returned an invalid page. Refresh to try again.");

    private static ShareExchangeException MapRefusal(ApiException exception, string action)
    {
        var code = exception.Error.Code ?? string.Empty;
        var message = SharingErrors.Sanitize(exception.Error.Message);
        if (code is "surface.exchange-too-large" or "surface.exchange-invalid")
        {
            if (action == "code")
            {
                return new ShareExchangeException(
                    "sharing.code-too-large",
                    "This profile's share code is too large to copy through the desktop. "
                    + "Publish it to a .rlshare file instead.");
            }
            if (action is "preview" or "previewFeed")
            {
                return new ShareExchangeException(
                    "sharing.preview-too-large",
                    "This profile is too large to review here. Save it as a .rlshare file and "
                    + "use Browse file.");
            }
        }
        if (code == "surface.exchange-unsupported")
        {
            return new ShareExchangeException(
                code,
                "This build does not support Sharing actions here.");
        }
        if (code == "surface.item-not-found")
        {
            return new ShareExchangeException(
                code,
                "This shared profile changed or is no longer listed. Refresh and try again.");
        }
        if (code == "surface.stale-revision")
        {
            return new ShareExchangeException(
                code,
                message.Length > 0
                    ? message
                    : "The reviewed state changed. Refresh and review the action again.");
        }
        return new ShareExchangeException(
            code,
            message.Length > 0 ? message : ShareExchangeException.DefaultMessage(code));
    }

    private static SharePreviewData ParsePreview(JsonElement root)
    {
        var sources = new List<ShareSourceData>();
        if (root.TryGetProperty("sources", out var sourcesElement)
            && sourcesElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var source in sourcesElement.EnumerateArray())
            {
                if (source.ValueKind != JsonValueKind.Object)
                    continue;
                sources.Add(new ShareSourceData(
                    String(source, "kind") ?? string.Empty,
                    String(source, "prefix") ?? string.Empty,
                    String(source, "purpose") ?? string.Empty));
            }
        }
        var steps = StringList(root, "steps");
        var conflicts = StringList(root, "conflicts");
        var warnings = StringList(root, "warnings");
        var files = new List<ShareFileData>();
        if (root.TryGetProperty("files", out var filesElement)
            && filesElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var file in filesElement.EnumerateArray())
            {
                if (file.ValueKind != JsonValueKind.Object)
                    continue;
                files.Add(new ShareFileData(
                    String(file, "id") ?? string.Empty,
                    String(file, "change") ?? string.Empty,
                    String(file, "name") ?? string.Empty,
                    String(file, "version"),
                    Long(file, "size"),
                    Bool(file, "required"),
                    Bool(file, "trusted"),
                    String(file, "reason")));
            }
        }
        var providers = StringList(root, "requiredProviders");
        var planId = String(root, "planId") ?? String(root, "revision") ?? string.Empty;
        var stageText = string.Empty;
        if (root.TryGetProperty("stage", out var stage) && stage.ValueKind == JsonValueKind.Object)
        {
            var name = String(stage, "name");
            var kind = String(stage, "kind");
            stageText = string.IsNullOrWhiteSpace(name)
                ? "A new local target will be created for the import."
                : $"A new local target \"{SharingErrors.Sanitize(name)}\" will be created.";
            if (!string.IsNullOrWhiteSpace(kind))
                stageText += $" ({SharingErrors.Sanitize(kind)})";
        }
        return new SharePreviewData(
            Name: String(root, "name") ?? string.Empty,
            ProfileName: String(root, "profileName") ?? String(root, "name") ?? string.Empty,
            GameId: String(root, "gameId") ?? string.Empty,
            GameName: String(root, "gameName") ?? string.Empty,
            Author: String(root, "author") ?? string.Empty,
            Description: String(root, "description") ?? string.Empty,
            RevisionNumber: Int(root, "revisionNumber"),
            RevisionId: String(root, "revisionId") ?? string.Empty,
            CodeLength: Int(root, "codeLength"),
            SourceKind: String(root, "sourceKind") ?? string.Empty,
            FeedLabel: String(root, "feedLabel"),
            PlanId: planId,
            CanApply: Bool(root, "canApply"),
            Blocked: Bool(root, "blocked"),
            GameInstalled: Bool(root, "gameInstalled", fallback: true),
            RequiredGameId: String(root, "requiredGameId") ?? string.Empty,
            RequiredProviders: providers,
            ManageModules: Bool(root, "manageModules"),
            Summary: String(root, "summary") ?? string.Empty,
            Steps: steps,
            Sources: sources,
            DownloadBytes: Long(root, "downloadBytes"),
            Conflicts: conflicts,
            Warnings: warnings,
            Files: files,
            NeedsUserData: Bool(root, "needsUserData"),
            ApproximateBytes: Long(root, "approximateBytes"),
            StageText: stageText,
            PreserveLocalAdditionsSupported: Bool(root, "preserveLocalAdditionsSupported"),
            RefusalCode: String(root, "refusalCode") ?? string.Empty);
    }

    private static ShareProfileData? ParseProfile(JsonElement row)
    {
        var id = String(row, "id");
        if (string.IsNullOrWhiteSpace(id))
            return null;
        var itemId = String(row, "itemId") ?? string.Empty;
        var role = (String(row, "role") ?? string.Empty).Trim().ToLowerInvariant();
        if (role is not ("owned" or "followed"))
            role = Bool(row, "owned", fallback: false) ? "owned" : "followed";
        var policy = (String(row, "policy") ?? string.Empty).Trim().ToLowerInvariant();
        if (policy is not ("track" or "pinned"))
            policy = "pinned";
        var hasFeed = Bool(row, "hasFeed");
        var canToggleAutoApply = row.TryGetProperty("canToggleAutoApply", out _)
            ? Bool(row, "canToggleAutoApply")
            : role == "followed" && policy == "track" && hasFeed;
        return new ShareProfileData(
            Id: id,
            ItemId: itemId,
            Revision: String(row, "revision") ?? string.Empty,
            Name: String(row, "name") ?? string.Empty,
            ProfileName: String(row, "profileName") ?? String(row, "name") ?? string.Empty,
            GameId: String(row, "gameId") ?? string.Empty,
            GameName: String(row, "gameName") ?? string.Empty,
            Role: role,
            Policy: policy,
            AutoApply: Bool(row, "autoApply"),
            RevisionNumber: Int(row, "revisionNumber", Int(row, "revision")),
            RevisionId: String(row, "revisionId") ?? string.Empty,
            SourceKind: String(row, "sourceKind") ?? "code",
            HasFeed: hasFeed,
            FeedLabel: String(row, "feedLabel"),
            ApproximateBytes: Long(row, "approximateBytes"),
            Attachments: Int(row, "attachments"),
            Description: String(row, "description"),
            Author: String(row, "author"),
            LocalTarget: String(row, "localTarget"),
            LocalTargetName: String(row, "localTargetName"),
            Published: Bool(row, "published"),
            PublishedRevisionId: String(row, "publishedRevisionId"),
            PublishedName: String(row, "publishedName"),
            HasPublishedDestination: Bool(row, "hasPublishedDestination"),
            CaptureWarning: String(row, "captureWarning"),
            LastError: String(row, "lastError"),
            UpdatedAt: Time(row, "updatedAt"),
            LastCheckedAt: Time(row, "lastCheckedAt"),
            CanSync: Bool(row, "canSync", fallback: role == "followed" && policy == "track" && hasFeed),
            CanPublish: Bool(row, "canPublish", fallback: role == "owned"),
            CanPublishAgain: Bool(row, "canPublishAgain"),
            CanRefresh: Bool(row, "canRefresh", fallback: role == "owned"),
            CanRemove: Bool(row, "canRemove", fallback: true),
            CanToggleAutoApply: canToggleAutoApply,
            CanKeepLocalExtras: Bool(row, "canKeepLocalExtras"),
            KeepLocalExtras: Bool(row, "keepLocalExtras"),
            GameInstalled: Bool(row, "gameInstalled", fallback: true),
            OpenItemId: String(row, "openItemId") ?? (itemId.Length > 0 ? itemId : null));
    }

    private static string BoolText(bool value) => value ? "true" : "false";

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? NullableInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number)
            ? number
            : null;

    private static bool Bool(JsonElement element, string name, bool fallback = false) =>
        element.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => fallback,
            }
            : fallback;

    private static int Int(JsonElement element, string name, int fallback = 0) =>
        element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number)
            ? number
            : fallback;

    private static long Long(JsonElement element, string name, long fallback = 0) =>
        element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out var number)
            ? number
            : fallback;

    private static DateTimeOffset? Time(JsonElement element, string name)
    {
        var text = String(element, name);
        if (string.IsNullOrWhiteSpace(text))
            return null;
        return DateTimeOffset.TryParse(
            text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value)
            ? value
            : null;
    }

    private static IReadOnlyList<string> StringList(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array)
            return [];
        var list = new List<string>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } text)
                list.Add(text);
        }
        return list;
    }
}
