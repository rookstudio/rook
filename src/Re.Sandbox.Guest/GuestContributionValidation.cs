using System.Text.Json;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Sharing;

namespace Re.Sandbox.Guest;

/// <summary>Bounded strict validation shared by the guest runtime and the host proxies for
/// share, server-browser, netplay and attachment contribution payloads.</summary>
internal static class GuestContributionValidation
{
    internal static bool TryDeserializeStrict<T>(
        JsonElement element,
        out T? value,
        out string? error)
        where T : class
    {
        value = null;
        error = null;
        try
        {
            value = element.Deserialize<T>(GuestJson.StrictOptions);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            error = exception.Message;
            return false;
        }

        if (value is null)
        {
            error = $"The {typeof(T).Name} value is empty.";
            return false;
        }

        return true;
    }

    internal static string? ValidateShareGameSummary(GuestShareGameSummary? summary)
    {
        if (summary is null)
            return "The share adapter descriptor is missing.";
        if (summary.Index < 0 || summary.Index >= GuestContributionLimits.MaxShareGames)
            return "The share adapter descriptor index is out of range.";
        if (ValidateIdentity(summary.GameId, "share adapter game id") is { } idError)
            return idError;
        if (ValidateDisplayName(summary.DisplayName, "share adapter display name") is { } nameError)
            return nameError;
        if (summary.PayloadContract is { } contract)
            return ValidateSharePayloadContract(contract);
        return null;
    }

    internal static string? ValidateSharePayloadContract(
        GuestSharePayloadContractSummary contract)
    {
        ArgumentNullException.ThrowIfNull(contract);
        return ValidateOptionalText(
            contract.AcceptedGap,
            "share payload accepted gap",
            GuestContributionLimits.MaxPayloadGapLength);
    }

    internal static string? ValidateServerBrowserSummary(GuestServerBrowserSummary? summary)
    {
        if (summary is null)
            return "The server browser descriptor is missing.";
        if (summary.Index < 0 || summary.Index >= GuestContributionLimits.MaxServerBrowsers)
            return "The server browser descriptor index is out of range.";
        return ValidateIdentity(summary.GameId, "server browser game id");
    }

    internal static string? ValidateNetplayGameSummary(GuestNetplayGameSummary? summary)
    {
        if (summary is null)
            return "The netplay adapter descriptor is missing.";
        if (summary.Index < 0 || summary.Index >= GuestContributionLimits.MaxNetplayGames)
            return "The netplay adapter descriptor index is out of range.";
        return ValidateIdentity(summary.GameId, "netplay adapter game id");
    }

    internal static string? ValidateAttachmentSummary(GuestAttachmentSummary? summary)
    {
        if (summary is null)
            return "The attachment descriptor is missing.";
        if (summary.Index < 0 || summary.Index >= GuestContributionLimits.MaxAttachments)
            return "The attachment descriptor index is out of range.";
        if (ValidateIdentity(summary.PluginId, "attachment owner plugin id") is { } pluginError)
            return pluginError;
        if (!GuestAttachmentKinds.IsKnown(summary.Kind))
            return $"The attachment kind '{summary.Kind}' is not supported.";
        if (summary.Kind == GuestAttachmentKinds.Custom)
        {
            if (summary.TargetId is not null)
                return "A custom attachment descriptor cannot name a contribution target.";
            return null;
        }

        return ValidateIdentity(summary.TargetId, "attachment contribution target id");
    }

    internal static string? ValidateShareCaptureRequest(ShareCaptureRequest? request)
    {
        if (request is null)
            return "The share capture request is missing.";
        if (ValidateShareLocalTarget(request.Target, "share capture target") is { } targetError)
            return targetError;
        if (ValidateRequiredText(request.Name, "share capture name", 256) is { } nameError)
            return nameError;
        if (ValidateOptionalText(
                request.Description,
                "share capture description",
                GuestContributionLimits.MaxShareTextLength) is { } descriptionError)
        {
            return descriptionError;
        }
        return ValidateOptionalText(request.Author, "share capture author", 256);
    }

    internal static string? ValidateSharePreviewRequest(SharePreviewRequest? request)
    {
        if (request is null)
            return "The share preview request is missing.";
        if (ValidateShareProfileDocument(request.Profile) is { } profileError)
            return profileError;
        if (ValidateOptionalIdentity(request.LocalTargetId, "share preview local target id")
            is { } targetError)
        {
            return targetError;
        }
        return ValidateSelection(request.Include, "share preview include selection")
            ?? ValidateSelection(request.Exclude, "share preview exclude selection");
    }

    internal static string? ValidateShareApplyRequest(ShareApplyRequest? request)
    {
        if (request is null)
            return "The share apply request is missing.";
        if (ValidateShareProfileDocument(request.Profile) is { } profileError)
            return profileError;
        if (ValidateOptionalIdentity(request.LocalTargetId, "share apply local target id")
            is { } targetError)
        {
            return targetError;
        }
        if (ValidateOptionalIdentity(request.LocalTargetName, "share apply local target name")
            is { } nameError)
        {
            return nameError;
        }
        if (request.Sources is null)
            return "The share apply request has no source consent.";
        if (request.Sources.Prefixes is null)
            return "The share apply source consent has no prefixes collection.";
        if (request.Sources.Prefixes.Count > GuestContributionLimits.MaxShareSources)
            return "The share apply source consent carries too many prefixes.";
        foreach (var prefix in request.Sources.Prefixes)
        {
            if (ValidateRequiredText(
                    prefix,
                    "share apply source prefix",
                    GuestContributionLimits.MaxShareSourcePrefixLength) is { } prefixError)
            {
                return prefixError;
            }
        }
        return ValidateSelection(request.Include, "share apply include selection")
            ?? ValidateSelection(request.Exclude, "share apply exclude selection");
    }

    internal static string? ValidateShareLocalTargets(IReadOnlyList<ShareLocalTarget>? targets)
    {
        if (targets is null)
            return "The share adapter returned no target list.";
        if (targets.Count > GuestContributionLimits.MaxShareTargets)
        {
            return $"The share adapter returned more than "
                + $"{GuestContributionLimits.MaxShareTargets} local targets.";
        }
        for (var index = 0; index < targets.Count; index++)
        {
            if (ValidateShareLocalTarget(targets[index], $"share target {index}")
                is { } error)
            {
                return error;
            }
        }
        return null;
    }

    internal static string? ValidateShareLocalTarget(ShareLocalTarget? target, string label)
    {
        if (target is null)
            return $"The {label} is missing.";
        return ValidateIdentity(target.GameId, $"{label} game id")
            ?? ValidateRequiredText(target.GameName, $"{label} game name", 256)
            ?? ValidateIdentity(target.Id, $"{label} id")
            ?? ValidateRequiredText(target.Name, $"{label} name", 256)
            ?? ValidateOptionalText(target.Version, $"{label} version", 256)
            ?? ValidateRequiredText(
                target.Detail,
                $"{label} detail",
                GuestContributionLimits.MaxShareTextLength,
                allowEmpty: true)
            ?? (target.ContentCount < 0 ? $"{label} content count is negative." : null);
    }

    internal static string? ValidateShareCapture(ShareCapture? capture)
    {
        if (capture is null)
            return "The share adapter returned no capture.";
        if (ValidateSharePayload(capture.Payload) is { } payloadError)
            return payloadError;
        if (ValidateShareAttachments(capture.Attachments) is { } attachmentError)
            return attachmentError;
        if (ValidateShareSources(capture.Sources) is { } sourceError)
            return sourceError;
        if (capture.ApproximateBytes < 0)
            return "The share capture approximate byte count is negative.";
        if (ValidateOptionalText(
                capture.Warning,
                "share capture warning",
                GuestContributionLimits.MaxShareTextLength) is { } warningError)
        {
            return warningError;
        }
        return ValidateShareManifest(capture.Manifest);
    }

    internal static string? ValidateSharePreview(SharePreview? preview)
    {
        if (preview is null)
            return "The share adapter returned no preview.";
        if (ValidateRequiredText(preview.Summary, "share preview summary", 4096, allowEmpty: true)
            is { } summaryError)
        {
            return summaryError;
        }
        if (ValidateTextList(preview.Steps, "share preview steps",
                GuestContributionLimits.MaxSharePreviewItems, 4096) is { } stepsError)
        {
            return stepsError;
        }
        if (ValidateShareSources(preview.Sources) is { } sourcesError)
            return sourcesError;
        if (preview.DownloadBytes < 0)
            return "The share preview download byte count is negative.";
        if (ValidateTextList(preview.Conflicts, "share preview conflicts",
                GuestContributionLimits.MaxSharePreviewItems, 4096) is { } conflictsError)
        {
            return conflictsError;
        }
        if (ValidateTextList(preview.Warnings, "share preview warnings",
                GuestContributionLimits.MaxSharePreviewItems, 4096) is { } warningsError)
        {
            return warningsError;
        }
        if (preview.Files is null)
            return "The share preview has no file change collection.";
        if (preview.Files.Count > GuestContributionLimits.MaxShareFiles)
            return "The share preview carries too many file changes.";
        foreach (var file in preview.Files)
        {
            if (file is null)
                return "The share preview contains a null file change.";
            if (ValidateIdentity(file.Id, "share preview file id") is { } idError)
                return idError;
            if (ValidateRequiredText(file.Change, "share preview file change", 32)
                is { } changeError)
            {
                return changeError;
            }
            if (ValidateRequiredText(file.Name, "share preview file name", 256)
                is { } nameError)
            {
                return nameError;
            }
            if (ValidateOptionalText(file.Version, "share preview file version", 128)
                is { } versionError)
            {
                return versionError;
            }
            if (file.Size < 0)
                return "The share preview contains a negative file size.";
            if (ValidateOptionalText(file.Reason, "share preview file reason", 1024)
                is { } reasonError)
            {
                return reasonError;
            }
        }
        if (preview.Stage is { } stage)
        {
            if (!Enum.IsDefined(stage.Kind))
                return "The share preview stage kind is not supported.";
            if (ValidateRequiredText(stage.Name, "share stage name", 256) is { } stageNameError)
                return stageNameError;
            if (stage.Options is not null)
            {
                if (stage.Options.Count > 32)
                    return "The share stage carries too many options.";
                foreach (var option in stage.Options)
                {
                    if (ValidateRequiredText(option.Key, "share stage option key", 128)
                        is { } keyError)
                    {
                        return keyError;
                    }
                    if (ValidateRequiredText(option.Value, "share stage option value",
                            GuestContributionLimits.MaxShareTextLength, allowEmpty: true)
                        is { } valueError)
                    {
                        return valueError;
                    }
                }
            }
        }
        return null;
    }

    internal static string? ValidateShareApplyResult(ShareApplyResult? result)
    {
        if (result is null)
            return "The share adapter returned no apply result.";
        if (ValidateOptionalIdentity(result.LocalTargetId, "share apply result target id")
            is { } targetError)
        {
            return targetError;
        }
        if (ValidateRequiredText(
                result.Detail,
                "share apply result detail",
                GuestContributionLimits.MaxShareTextLength,
                allowEmpty: true) is { } detailError)
        {
            return detailError;
        }
        return ValidateTextList(result.Applied, "share apply result applied entries",
                GuestContributionLimits.MaxShareManifestEntries, 256)
            ?? ValidateTextList(result.Warnings, "share apply result warnings",
                GuestContributionLimits.MaxSharePreviewItems, 4096);
    }

    internal static string? ValidateShareFingerprint(string? fingerprint) =>
        ValidateOptionalText(fingerprint, "share fingerprint", 512);

    internal static string? ValidateFingerprintTargetId(string? localTargetId) =>
        ValidateIdentity(localTargetId, "share fingerprint target id");

    internal static string? ValidateServerBrowserQuery(ServerBrowserQuery? query)
    {
        if (query is null)
            return "The server browser query is missing.";
        if (ValidateOptionalText(
                query.Search,
                "server browser query search",
                GuestContributionLimits.MaxServerBrowserTextLength) is { } searchError)
        {
            return searchError;
        }
        return query.Limit is < 1 or > GuestContributionLimits.MaxServerBrowserLimit
            ? $"The server browser query limit must be between 1 and "
                + $"{GuestContributionLimits.MaxServerBrowserLimit}."
            : null;
    }

    internal static string? ValidateServerBrowserList(LauncherServerBrowserList? list)
    {
        if (list is null)
            return "The server browser returned no list.";
        if (list.Servers is null)
            return "The server browser list has no servers collection.";
        if (list.Servers.Count > GuestContributionLimits.MaxServerBrowserServers)
        {
            return $"The server browser returned more than "
                + $"{GuestContributionLimits.MaxServerBrowserServers} servers.";
        }
        for (var index = 0; index < list.Servers.Count; index++)
        {
            if (ValidateServerBrowserView(list.Servers[index], $"server {index}") is { } error)
                return error;
        }
        if (ValidateOptionalText(
                list.Next,
                "server browser next command",
                GuestContributionLimits.MaxServerBrowserTextLength) is { } nextError)
        {
            return nextError;
        }
        return ValidateTextList(list.Warnings, "server browser warnings",
            GuestContributionLimits.MaxServerBrowserWarnings,
            GuestContributionLimits.MaxServerBrowserTextLength);
    }

    internal static string? ValidateServerBrowserView(
        LauncherServerBrowserView? view,
        string label)
    {
        if (view is null)
            return $"The {label} is missing.";
        if (ValidateIdentity(view.Id, $"{label} id") is { } idError)
            return idError;
        if (ValidateRequiredText(view.Name, $"{label} name",
                GuestContributionLimits.MaxServerBrowserTextLength, allowEmpty: true)
            is { } nameError)
        {
            return nameError;
        }
        if (ValidateRequiredText(view.Address, $"{label} address",
                GuestContributionLimits.MaxServerBrowserTextLength) is { } addressError)
        {
            return addressError;
        }
        if (ValidateIdentity(view.GameId, $"{label} game id") is { } gameError)
            return gameError;
        if (view.Players is < 0 || view.MaxPlayers is < 0 || view.PingMs is < 0)
            return $"The {label} has a negative count or ping.";
        if (ValidateRequiredText(view.Status, $"{label} status", 128, allowEmpty: true)
            is { } statusError)
        {
            return statusError;
        }
        if (ValidateOptionalText(view.Region, $"{label} region", 128) is { } regionError)
            return regionError;
        if (ValidateOptionalText(view.Map, $"{label} map", 256) is { } mapError)
            return mapError;
        if (view.Facts is null)
            return $"The {label} has no facts collection.";
        if (view.Facts.Count > GuestContributionLimits.MaxServerBrowserFacts)
            return $"The {label} carries too many facts.";
        foreach (var pair in view.Facts)
        {
            if (ValidateRequiredText(pair.Key, $"{label} fact key", 128) is { } keyError)
                return keyError;
            if (ValidateRequiredText(pair.Value, $"{label} fact value", 256, allowEmpty: true)
                is { } valueError)
            {
                return valueError;
            }
        }
        return null;
    }

    internal static string? ValidateServerBrowserJoinRequest(ServerBrowserJoinRequest? request)
    {
        if (request is null)
            return "The server browser join request is missing.";
        if (ValidateIdentity(request.GameId, "server join game id") is { } gameError)
            return gameError;
        if (request.ServerId is null
            || request.ServerId.Length > GuestContributionLimits.MaxServerBrowserTextLength
            || GuestJson.HasControl(request.ServerId))
        {
            return "The server join server id is missing, too long or contains control characters.";
        }
        return ValidateOptionalText(
            request.Address,
            "server join address",
            GuestContributionLimits.MaxServerBrowserTextLength);
    }

    internal static string? ValidateLauncherServerJoin(LauncherServerJoin? join)
    {
        if (join is null)
            return "The server browser returned no join plan.";
        if (ValidateIdentity(join.GameId, "server join plan game id") is { } gameError)
            return gameError;
        if (ValidateIdentity(join.ServerId, "server join plan server id") is { } serverError)
            return serverError;
        if (ValidateIdentity(join.SubjectKind, "server join plan subject kind") is { } kindError)
            return kindError;
        if (ValidateIdentity(join.SubjectId, "server join plan subject id") is { } subjectError)
            return subjectError;
        if (join.Command is null)
            return "The server join plan has no command.";
        if (ValidateRequiredText(
                join.Command.Route,
                "server join plan command route",
                GuestContributionLimits.MaxServerBrowserTextLength) is { } routeError)
        {
            return routeError;
        }
        if (join.Command.Arguments is null)
            return "The server join plan command has no arguments collection.";
        if (join.Command.Arguments.Count > 256)
            return "The server join plan command carries too many arguments.";
        foreach (var argument in join.Command.Arguments)
        {
            if (ValidateRequiredText(argument, "server join plan command argument",
                    GuestContributionLimits.MaxShareTextLength, allowEmpty: true)
                is { } argumentError)
            {
                return argumentError;
            }
        }
        return ValidateOptionalText(
            join.Summary,
            "server join plan summary",
            GuestContributionLimits.MaxShareTextLength);
    }

    internal static string? ValidateNetplayLaunchInputs(
        string? instance,
        string? host,
        int port)
    {
        if (instance is not null
            && ValidateRequiredText(
                instance,
                "netplay instance",
                GuestContributionLimits.MaxNetplayInstanceLength,
                allowEmpty: true) is { } instanceError)
        {
            return instanceError;
        }
        if (ValidateRequiredText(
                host,
                "netplay host",
                GuestContributionLimits.MaxNetplayHostLength) is { } hostError)
        {
            return hostError;
        }
        return port is < 1 or > 65535
            ? "The netplay port must be between 1 and 65535."
            : null;
    }

    internal static string? ValidateNetplayHostEndpoint(NetplayHostEndpoint? endpoint)
    {
        if (endpoint is null)
            return null;
        if (endpoint.Port is < 1 or > 65535)
            return "The netplay host endpoint port must be between 1 and 65535.";
        return ValidateOptionalText(
            endpoint.Version,
            "netplay host version",
            GuestContributionLimits.MaxNetplayResultTextLength);
    }

    internal static string? ValidateNetplayJoinResult(NetplayJoinResult? result)
    {
        if (result is null)
            return "The netplay adapter returned no join result.";
        if (ValidateOptionalText(
                result.Error,
                "netplay join error",
                GuestContributionLimits.MaxNetplayResultTextLength) is { } errorError)
        {
            return errorError;
        }
        return ValidateOptionalText(
            result.Next,
            "netplay join next command",
            GuestContributionLimits.MaxNetplayNextLength);
    }

    private static string? ValidateSharePayload(ShareGamePayload? payload)
    {
        if (payload is null)
            return "The share payload is missing.";
        if (ValidateRequiredText(payload.Kind, "share payload kind",
                GuestContributionLimits.MaxSharePayloadKindLength) is { } kindError)
        {
            return kindError;
        }
        if (payload.Json is null
            || payload.Json.Length > GuestContributionLimits.MaxSharePayloadJsonLength)
        {
            return "The share payload JSON is missing or exceeds the bounded length.";
        }
        if (payload.References is not null)
        {
            if (payload.References.Count > GuestContributionLimits.MaxShareManifestEntries)
                return "The share payload carries too many references.";
            foreach (var reference in payload.References)
            {
                if (ValidateContentEntry(reference, "share payload reference") is { } error)
                    return error;
            }
        }
        return null;
    }

    private static string? ValidateShareAttachments(IReadOnlyList<ShareAttachment>? attachments)
    {
        if (attachments is null)
            return "The share attachment collection is missing.";
        if (attachments.Count > GuestContributionLimits.MaxShareAttachments)
            return "The share attachment collection is too large.";
        long total = 0;
        foreach (var attachment in attachments)
        {
            if (attachment is null)
                return "The share attachment collection contains a null entry.";
            if (ValidateRequiredText(attachment.Path, "share attachment path",
                    GuestContributionLimits.MaxShareTextLength) is { } pathError)
            {
                return pathError;
            }
            if (!TryNormalizeSha256(attachment.Sha256, out _))
                return "A share attachment sha256 is not a SHA-256 digest.";
            if (attachment.Size < 0 || attachment.Size > GuestContributionLimits.MaxShareAttachmentBytes)
                return "A share attachment declares a negative or oversized byte count.";
            try
            {
                total = checked(total + attachment.Size);
            }
            catch (OverflowException)
            {
                return "The share attachment sizes overflow the bounded total.";
            }
            if (total > GuestContributionLimits.MaxShareAttachmentsBytes)
                return "The share attachment collection exceeds the bounded total size.";
            if (attachment.Data is null)
                continue;
            if (attachment.Data.Length > GuestContributionLimits.MaxShareAttachmentBase64Length
                || GuestJson.HasControl(attachment.Data))
            {
                return "A share attachment payload exceeds the bounded size or contains control characters.";
            }
        }
        return null;
    }

    internal static bool TryNormalizeSha256(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (value is null || value.Length != 64)
            return false;
        foreach (var character in value)
        {
            if (character is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')
                or (>= 'A' and <= 'F')))
            {
                return false;
            }
        }
        normalized = value.ToLowerInvariant();
        return true;
    }

    internal static string? ValidateShareRequestStaging(GuestShareRequestStaging? staging)
    {
        if (staging is null)
            return "The share request staging metadata is missing.";
        if (ValidateStagedBlob(
                staging.Document,
                "share request document",
                GuestContributionLimits.MaxShareStagedDocumentBytes) is { } documentError)
        {
            return documentError;
        }
        if (staging.Attachments is null)
            return "The share request staging carries no attachment collection.";
        if (staging.Attachments.Count > GuestContributionLimits.MaxShareAttachments)
            return "The share request staging carries too many attachments.";
        var indexes = new HashSet<int>();
        foreach (var attachment in staging.Attachments)
        {
            if (attachment is null)
                return "The share request staging contains a null attachment descriptor.";
            if (attachment.Index < 0 || !indexes.Add(attachment.Index))
                return "The share request staging contains an invalid attachment index.";
            if (!TryNormalizeSha256(attachment.Sha256, out _))
                return "The share request staging contains an invalid attachment digest.";
            if (attachment.Size < 0
                || attachment.Size > GuestContributionLimits.MaxShareAttachmentBytes)
            {
                return "The share request staging contains an invalid attachment size.";
            }
        }
        return null;
    }

    internal static string? ValidateStagedBlob(
        GuestShareStageBlob? blob,
        string label,
        long maxBytes)
    {
        if (blob is null)
            return $"The {label} descriptor is missing.";
        if (!TryNormalizeSha256(blob.Sha256, out _))
            return $"The {label} digest is not a SHA-256 digest.";
        if (blob.Size < 0 || blob.Size > maxBytes)
            return $"The {label} size is outside the bounded staging size.";
        return null;
    }

    internal static string? ValidateStagedResult(
        GuestShareStagedResult? result,
        out string normalizedSha)
    {
        normalizedSha = string.Empty;
        if (result is null)
            return "The staged share result marker is missing.";
        if (result.SchemaVersion != GuestShareStagingProtocol.SchemaVersion)
            return "The staged share result schema version is not supported.";
        if (!TryNormalizeSha256(result.Sha256, out normalizedSha))
            return "The staged share result digest is not a SHA-256 digest.";
        if (result.Size < 0
            || result.Size > GuestContributionLimits.MaxShareStagedDocumentBytes)
        {
            return "The staged share result size is outside the bounded staging size.";
        }
        return null;
    }

    private static string? ValidateShareSources(IReadOnlyList<ShareSource>? sources)
    {
        if (sources is null)
            return "The share source collection is missing.";
        if (sources.Count > GuestContributionLimits.MaxShareSources)
            return "The share source collection is too large.";
        foreach (var source in sources)
        {
            if (source is null)
                return "The share source collection contains a null entry.";
            if (ValidateRequiredText(source.Kind, "share source kind", 64) is { } kindError)
                return kindError;
            if (ValidateRequiredText(source.Prefix, "share source prefix",
                    GuestContributionLimits.MaxShareSourcePrefixLength) is { } prefixError)
            {
                return prefixError;
            }
            if (ValidateRequiredText(source.Purpose, "share source purpose",
                    GuestContributionLimits.MaxShareTextLength, allowEmpty: true)
                is { } purposeError)
            {
                return purposeError;
            }
        }
        return null;
    }

    private static string? ValidateShareProfileDocument(ShareProfileDocument? document)
    {
        if (document is null)
            return "The share profile document is missing.";
        if (document.SchemaVersion < 1)
            return "The share profile schema version is invalid.";
        if (ValidateIdentity(document.ProfileId, "share profile id") is { } profileError)
            return profileError;
        if (ValidateRequiredText(document.Name, "share profile name", 256) is { } nameError)
            return nameError;
        if (ValidateOptionalText(document.Description, "share profile description",
                GuestContributionLimits.MaxShareTextLength) is { } descriptionError)
        {
            return descriptionError;
        }
        if (ValidateOptionalText(document.Author, "share profile author", 256)
            is { } authorError)
        {
            return authorError;
        }
        if (ValidateIdentity(document.GameId, "share profile game id") is { } gameError)
            return gameError;
        if (ValidateRequiredText(document.GameName, "share profile game name", 256)
            is { } gameNameError)
        {
            return gameNameError;
        }
        if (document.Revision < 1)
            return "The share profile revision is invalid.";
        if (document.RevisionId is null
            || document.RevisionId.Length > 256
            || GuestJson.HasControl(document.RevisionId))
        {
            return "The share profile revision id is missing or invalid.";
        }
        if (ValidateSharePayload(document.Payload) is { } payloadError)
            return payloadError;
        if (ValidateShareAttachments(document.Attachments) is { } attachmentError)
            return attachmentError;
        if (ValidateShareSources(document.Sources) is { } sourceError)
            return sourceError;
        if (document.ApproximateBytes < 0)
            return "The share profile approximate byte count is negative.";
        return ValidateShareManifest(document.Manifest);
    }

    private static string? ValidateShareManifest(ShareContentManifest? manifest)
    {
        if (manifest is null)
            return null;
        if (manifest.Entries is null)
            return "The share manifest has no entries collection.";
        if (manifest.Entries.Count > GuestContributionLimits.MaxShareManifestEntries)
            return "The share manifest carries too many entries.";
        if (ValidateRequiredText(manifest.Policy, "share manifest policy", 64) is { } policyError)
            return policyError;
        if (ValidateOptionalText(manifest.GameVersion, "share manifest game version", 128)
            is { } gameError)
        {
            return gameError;
        }
        if (ValidateOptionalText(manifest.Loader, "share manifest loader", 128)
            is { } loaderError)
        {
            return loaderError;
        }
        foreach (var entry in manifest.Entries)
        {
            if (ValidateContentEntry(entry, "share manifest entry") is { } entryError)
                return entryError;
        }
        return null;
    }

    private static string? ValidateContentEntry(ShareContentEntry? entry, string label)
    {
        if (entry is null)
            return $"The {label} is missing.";
        return ValidateIdentity(entry.Id, $"{label} id")
            ?? ValidateRequiredText(entry.Name, $"{label} name", 256)
            ?? ValidateRequiredText(entry.Kind, $"{label} kind", 128)
            ?? ValidateOptionalText(entry.Version, $"{label} version", 256)
            ?? ValidateOptionalText(entry.Provider, $"{label} provider", 256)
            ?? ValidateOptionalText(entry.ProjectId, $"{label} project id", 256)
            ?? ValidateOptionalText(entry.FileId, $"{label} file id", 256)
            ?? ValidateOptionalText(entry.Sha256, $"{label} sha256", 128)
            ?? (entry.Size < 0 ? $"The {label} size is negative." : null)
            ?? ValidateOptionalText(entry.Side, $"{label} side", 128)
            ?? ValidateOptionalText(entry.Source, $"{label} source", GuestContributionLimits.MaxShareTextLength)
            ?? ValidateOptionalText(entry.InstallHint, $"{label} install hint",
                GuestContributionLimits.MaxShareTextLength);
    }

    private static string? ValidateSelection(IReadOnlyList<string>? selection, string label)
    {
        if (selection is null)
            return null;
        if (selection.Count > GuestContributionLimits.MaxShareSelection)
            return $"The {label} carries too many entry ids.";
        foreach (var id in selection)
        {
            if (ValidateIdentity(id, $"{label} entry id") is { } error)
                return error;
        }
        return null;
    }

    private static string? ValidateTextList(
        IReadOnlyList<string>? values,
        string label,
        int maxCount,
        int maxLength)
    {
        if (values is null)
            return $"The {label} collection is missing.";
        if (values.Count > maxCount)
            return $"The {label} carries more than {maxCount} entries.";
        foreach (var value in values)
        {
            if (ValidateRequiredText(value, label, maxLength, allowEmpty: true) is { } error)
                return error;
        }
        return null;
    }

    private static string? ValidateIdentity(string? value, string label) =>
        ValidateRequiredText(
            value,
            label,
            GuestContributionLimits.MaxIdentityLength,
            allowEmpty: false);

    private static string? ValidateOptionalIdentity(string? value, string label) =>
        value is null
            ? null
            : ValidateIdentity(value, label);

    private static string? ValidateDisplayName(string? value, string label) =>
        ValidateRequiredText(
            value,
            label,
            GuestContributionLimits.MaxDisplayNameLength,
            allowEmpty: false);

    private static string? ValidateOptionalText(string? value, string label, int maxLength)
    {
        if (value is null)
            return null;
        return ValidateRequiredText(value, label, maxLength, allowEmpty: true);
    }

    private static string? ValidateRequiredText(
        string? value,
        string label,
        int maxLength,
        bool allowEmpty = false)
    {
        if (value is null)
            return $"The {label} is missing.";
        if (!allowEmpty && string.IsNullOrWhiteSpace(value))
            return $"The {label} is empty.";
        if (value.Length > maxLength)
            return $"The {label} exceeds {maxLength} characters.";
        if (GuestJson.HasControl(value))
            return $"The {label} contains control characters.";
        return null;
    }
}

/// <summary>Closed wire names and limits for host-owned share blob staging. Chunks stay well
/// below the 48 KiB inner request and 64 KiB host-call envelope bounds.</summary>
internal static class GuestShareStagingProtocol
{
    internal const string ReadOperation = "share.stage.read";
    internal const string BeginOperation = "share.stage.begin";
    internal const string ChunkOperation = "share.stage.chunk";
    internal const string CommitOperation = "share.stage.commit";
    internal const string StagedResultProperty = "stagedShareResult";
    internal const int SchemaVersion = 1;
}

/// <summary>Descriptor of one host-staged blob identified only by its SHA-256 and byte count.
/// No host path or staging token crosses the guest seam.</summary>
internal sealed record GuestShareStageBlob(string Sha256, long Size);

/// <summary>One attachment in a staged share request document whose bytes the guest must
/// rehydrate from the host staging store before the adapter sees the profile.</summary>
internal sealed record GuestShareStagedAttachment(int Index, string Sha256, long Size);

/// <summary>Staging metadata for one large share preview/apply request: the compact request
/// document and the attachment bytes omitted from it.</summary>
internal sealed record GuestShareRequestStaging(
    GuestShareStageBlob Document,
    IReadOnlyList<GuestShareStagedAttachment> Attachments);

internal sealed record GuestShareStageReadRequest(string Sha256, long Offset);

internal sealed record GuestShareStageReadReply(string Data, bool More);

internal sealed record GuestShareStageBeginRequest(string Sha256, long Size);

internal sealed record GuestShareStageChunkRequest(string Sha256, long Offset, string Data);

internal sealed record GuestShareStageCommitRequest(string Sha256);

internal sealed record GuestShareStageCommitReply(long Size);

/// <summary>Marker a guest returns in place of an oversized share result; the host resolves
/// the verified uploaded blob into the original result DTO before validation.</summary>
internal sealed record GuestShareStagedResult(int SchemaVersion, string Sha256, long Size);
