using System.Text.Json;
using Re.Module.Sdk;
using Re.Platform.Local.Sandbox;
using Re.Product;
using Re.Product.Sharing;
using Re.Sandbox.Guest;

namespace Re.LauncherHost;

/// <summary>Contribution forwarding for one guest module session: share adapters, server
/// browsers, netplay adapters and plugin attachments each dispatch a fresh confined worker per
/// operation and validate the bounded JSON result before returning it to host consumers.</summary>
internal sealed partial class GuestModuleSession
{
    private static readonly JsonSerializerOptions ContributionSerializationOptions =
        CreateContributionSerializationOptions();

    private static JsonSerializerOptions CreateContributionSerializationOptions() =>
        CreateJsonOptions();

    internal async Task<IReadOnlyList<ShareLocalTarget>> ListShareTargetsAsync(
        GuestShareGameSummary game,
        CancellationToken ct)
    {
        EnsureValidShareDescriptor(game);
        var reply = await DispatchContributionAsync(
                "share-list-targets",
                new { index = game.Index, gameId = game.GameId },
                ct)
            .ConfigureAwait(false);
        var value = RequireContributionValue(reply, "share list-targets", ShareFailure);
        var targets = RequireStrictResult<List<ShareLocalTarget>>(value, "share list-targets");
        if (GuestContributionValidation.ValidateShareLocalTargets(targets) is { } error)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest share list-targets result is invalid: {error}");
        }
        return targets;
    }

    internal async Task<ShareCapture> CaptureShareAsync(
        GuestShareGameSummary game,
        ShareCaptureRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureValidShareDescriptor(game);
        EnsureValidRequest(
            GuestContributionValidation.ValidateShareCaptureRequest(request),
            "share capture");
        var reply = await DispatchContributionAsync(
                "share-capture",
                new { index = game.Index, gameId = game.GameId, request },
                ct)
            .ConfigureAwait(false);
        var value = RequireContributionValue(reply, "share capture", ShareFailure);
        var capture = RequireStrictResult<ShareCapture>(value, "share capture");
        if (GuestContributionValidation.ValidateShareCapture(capture) is { } error)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest share capture result is invalid: {error}");
        }
        return capture;
    }

    internal async Task<SharePreview> PreviewShareAsync(
        GuestShareGameSummary game,
        SharePreviewRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureValidShareDescriptor(game);
        EnsureValidRequest(
            GuestContributionValidation.ValidateSharePreviewRequest(request),
            "share preview");
        var reply = await DispatchContributionAsync(
                "share-preview",
                new { index = game.Index, gameId = game.GameId, request },
                ct)
            .ConfigureAwait(false);
        var value = RequireContributionValue(reply, "share preview", ShareFailure);
        var preview = RequireStrictResult<SharePreview>(value, "share preview");
        if (GuestContributionValidation.ValidateSharePreview(preview) is { } error)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest share preview result is invalid: {error}");
        }
        return preview;
    }

    internal async Task<ShareApplyResult> ApplyShareAsync(
        GuestShareGameSummary game,
        ShareApplyRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureValidShareDescriptor(game);
        EnsureValidRequest(
            GuestContributionValidation.ValidateShareApplyRequest(request),
            "share apply");
        var reply = await DispatchContributionAsync(
                "share-apply",
                new { index = game.Index, gameId = game.GameId, request },
                ct)
            .ConfigureAwait(false);
        var value = RequireContributionValue(reply, "share apply", ShareFailure);
        var result = RequireStrictResult<ShareApplyResult>(value, "share apply");
        if (GuestContributionValidation.ValidateShareApplyResult(result) is { } error)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest share apply result is invalid: {error}");
        }
        return result;
    }

    internal async Task<string?> FingerprintShareAsync(
        GuestShareGameSummary game,
        string localTargetId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(localTargetId);
        EnsureValidShareDescriptor(game);
        EnsureValidRequest(
            GuestContributionValidation.ValidateFingerprintTargetId(localTargetId),
            "share fingerprint");
        var reply = await DispatchContributionAsync(
                "share-fingerprint",
                new { index = game.Index, gameId = game.GameId, localTargetId },
                ct)
            .ConfigureAwait(false);
        var value = RequireContributionValue(reply, "share fingerprint", ShareFailure);
        string? fingerprint;
        if (value is null || value.Value.ValueKind == JsonValueKind.Null)
        {
            fingerprint = null;
        }
        else if (value.Value.ValueKind == JsonValueKind.String)
        {
            fingerprint = value.Value.GetString();
        }
        else
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest share fingerprint result is not a string or null.");
        }
        if (GuestContributionValidation.ValidateShareFingerprint(fingerprint) is { } error)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest share fingerprint result is invalid: {error}");
        }
        return fingerprint;
    }

    internal async Task<LauncherServerBrowserList> ListServerBrowserAsync(
        GuestServerBrowserSummary browser,
        ServerBrowserQuery query,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        EnsureValidServerBrowserDescriptor(browser);
        EnsureValidRequest(
            GuestContributionValidation.ValidateServerBrowserQuery(query),
            "server browser list");
        var reply = await DispatchContributionAsync(
                "server-browser-list",
                new { index = browser.Index, gameId = browser.GameId, query },
                ct)
            .ConfigureAwait(false);
        var value = RequireContributionValue(
            reply,
            "server browser list",
            ServerBrowserListFailure);
        var list = RequireStrictResult<LauncherServerBrowserList>(
            value,
            "server browser list");
        if (GuestContributionValidation.ValidateServerBrowserList(list) is { } error)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest server browser list result is invalid: {error}");
        }
        return list;
    }

    internal async Task<LauncherServerJoin> ResolveServerBrowserJoinAsync(
        GuestServerBrowserSummary browser,
        ServerBrowserJoinRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureValidServerBrowserDescriptor(browser);
        if (!browser.SupportsJoin)
        {
            throw new ServerBrowserException(
                ServerBrowserErrorCodes.JoinUnavailable,
                $"'{browser.GameId}' cannot resolve a server join command.");
        }
        EnsureValidRequest(
            GuestContributionValidation.ValidateServerBrowserJoinRequest(request),
            "server browser join");
        var reply = await DispatchContributionAsync(
                "server-browser-resolve-join",
                new { index = browser.Index, gameId = browser.GameId, request },
                ct)
            .ConfigureAwait(false);
        var value = RequireContributionValue(
            reply,
            "server browser resolve-join",
            ServerBrowserJoinFailure);
        var join = RequireStrictResult<LauncherServerJoin>(
            value,
            "server browser resolve-join");
        if (GuestContributionValidation.ValidateLauncherServerJoin(join) is { } error)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest server browser join result is invalid: {error}");
        }
        return join;
    }

    internal async Task<NetplayHostEndpoint?> DiscoverNetplayHostAsync(
        GuestNetplayGameSummary game,
        CancellationToken ct)
    {
        EnsureValidNetplayDescriptor(game);
        var reply = await DispatchContributionAsync(
                "netplay-discover-host",
                new { index = game.Index, gameId = game.GameId },
                ct)
            .ConfigureAwait(false);
        var value = RequireContributionValue(reply, "netplay discover-host", NetplayFailure);
        if (value is null || value.Value.ValueKind == JsonValueKind.Null)
            return null;
        var endpoint = RequireStrictResult<NetplayHostEndpoint>(value, "netplay discover-host");
        if (GuestContributionValidation.ValidateNetplayHostEndpoint(endpoint) is { } error)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest netplay discover-host result is invalid: {error}");
        }
        return endpoint;
    }

    internal async Task<NetplayJoinResult> LaunchNetplayJoinAsync(
        GuestNetplayGameSummary game,
        string? instance,
        string host,
        int port,
        CancellationToken ct)
    {
        EnsureValidNetplayDescriptor(game);
        EnsureValidRequest(
            GuestContributionValidation.ValidateNetplayLaunchInputs(instance, host, port),
            "netplay launch-join");
        var reply = await DispatchContributionAsync(
                "netplay-launch-join",
                new
                {
                    index = game.Index,
                    gameId = game.GameId,
                    instance,
                    host,
                    port,
                },
                ct,
                GuestDispatchConsent.ForHostNetplayLaunch())
            .ConfigureAwait(false);
        var value = RequireContributionValue(reply, "netplay launch-join", NetplayFailure);
        var result = RequireStrictResult<NetplayJoinResult>(value, "netplay launch-join");
        if (GuestContributionValidation.ValidateNetplayJoinResult(result) is { } error)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest netplay launch-join result is invalid: {error}");
        }
        return result;
    }

    internal async Task<bool> SetAttachmentSuspendedAsync(
        GuestAttachmentSummary attachment,
        bool suspend,
        CancellationToken ct)
    {
        EnsureValidAttachmentDescriptor(attachment);
        var kind = suspend ? "attachment-suspend" : "attachment-resume";
        var reply = await DispatchContributionAsync(
                kind,
                new { index = attachment.Index, pluginId = attachment.PluginId },
                ct)
            .ConfigureAwait(false);
        var value = RequireContributionValue(reply, kind, AttachmentFailure);
        if (value is null
            || value.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest {kind} result is not a boolean.");
        }
        return value.Value.GetBoolean();
    }

    private async Task<GuestHostCallReply> DispatchContributionAsync(
        string kind,
        object request,
        CancellationToken ct,
        GuestDispatchConsent? consent = null)
    {
        var requestElement = JsonSerializer.SerializeToElement(
            request,
            request.GetType(),
            ContributionSerializationOptions);
        var requestBytes = JsonSerializer.SerializeToUtf8Bytes(
            requestElement,
            ContributionSerializationOptions);
        if (requestBytes.Length > GuestContributionLimits.MaxContributionRequestBytes)
        {
            throw new GuestModuleFailure(
                "request.invalid",
                $"The guest {kind} request exceeds the bounded size.");
        }
        var invocation = JsonSerializer.SerializeToElement(
            new Dictionary<string, object?>
            {
                ["kind"] = kind,
                ["request"] = requestElement,
            },
            ContributionSerializationOptions);
        var terminal = await DispatchAsync(SandboxGuestOperations.Status, invocation, ct, consent)
            .ConfigureAwait(false);
        return ParseReply(terminal, kind);
    }

    private static JsonElement? RequireContributionValue(
        GuestHostCallReply reply,
        string subject,
        Func<GuestHostCallReply, Exception> failure)
    {
        if (!reply.Ok)
            throw failure(reply);
        return reply.Value;
    }

    private static T RequireStrictResult<T>(JsonElement? value, string subject)
        where T : class
    {
        if (value is not { } element)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest {subject} returned no result.");
        }
        if (!GuestContributionValidation.TryDeserializeStrict<T>(
                element,
                out var result,
                out var error)
            || result is null)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest {subject} result is invalid: {error}");
        }
        return result;
    }

    private static Exception ShareFailure(GuestHostCallReply reply)
    {
        var code = string.IsNullOrWhiteSpace(reply.ErrorCode) ? "share.failed" : reply.ErrorCode!;
        var message = string.IsNullOrWhiteSpace(reply.ErrorMessage)
            ? "The guest share adapter failed."
            : reply.ErrorMessage!;
        return code.StartsWith("share.", StringComparison.Ordinal)
            ? new ShareException(code, message)
            : new GuestModuleFailure(code, message);
    }

    private static Exception ServerBrowserListFailure(GuestHostCallReply reply)
    {
        var code = string.IsNullOrWhiteSpace(reply.ErrorCode) ? "servers.failed" : reply.ErrorCode!;
        var message = string.IsNullOrWhiteSpace(reply.ErrorMessage)
            ? "The guest server browser failed."
            : reply.ErrorMessage!;
        return new GuestModuleFailure(code, message);
    }

    private static Exception ServerBrowserJoinFailure(GuestHostCallReply reply)
    {
        var code = string.IsNullOrWhiteSpace(reply.ErrorCode)
            ? ServerBrowserErrorCodes.JoinRefused
            : reply.ErrorCode!;
        var message = string.IsNullOrWhiteSpace(reply.ErrorMessage)
            ? "The guest server browser join failed."
            : reply.ErrorMessage!;
        return code.StartsWith("servers.", StringComparison.Ordinal)
            ? new ServerBrowserException(code, message)
            : new GuestModuleFailure(code, message);
    }

    private static Exception NetplayFailure(GuestHostCallReply reply)
    {
        var code = string.IsNullOrWhiteSpace(reply.ErrorCode) ? "netplay.failed" : reply.ErrorCode!;
        var message = string.IsNullOrWhiteSpace(reply.ErrorMessage)
            ? "The guest netplay adapter failed."
            : reply.ErrorMessage!;
        return new GuestModuleFailure(code, message);
    }

    private static Exception AttachmentFailure(GuestHostCallReply reply)
    {
        var code = string.IsNullOrWhiteSpace(reply.ErrorCode)
            ? "attachment.failed"
            : reply.ErrorCode!;
        var message = string.IsNullOrWhiteSpace(reply.ErrorMessage)
            ? "The guest attachment lifecycle call failed."
            : reply.ErrorMessage!;
        return new GuestModuleFailure(code, message);
    }

    private static void EnsureValidRequest(string? error, string subject)
    {
        if (error is not null)
            throw new GuestModuleFailure("request.invalid", $"The {subject} request is invalid: {error}");
    }

    private static void EnsureValidShareDescriptor(GuestShareGameSummary game)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (GuestContributionValidation.ValidateShareGameSummary(game) is { } error)
        {
            throw new GuestModuleFailure(
                "request.invalid",
                $"The share adapter descriptor is invalid: {error}");
        }
    }

    private static void EnsureValidServerBrowserDescriptor(GuestServerBrowserSummary browser)
    {
        ArgumentNullException.ThrowIfNull(browser);
        if (GuestContributionValidation.ValidateServerBrowserSummary(browser) is { } error)
        {
            throw new GuestModuleFailure(
                "request.invalid",
                $"The server browser descriptor is invalid: {error}");
        }
    }

    private static void EnsureValidNetplayDescriptor(GuestNetplayGameSummary game)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (GuestContributionValidation.ValidateNetplayGameSummary(game) is { } error)
        {
            throw new GuestModuleFailure(
                "request.invalid",
                $"The netplay adapter descriptor is invalid: {error}");
        }
    }

    private static void EnsureValidAttachmentDescriptor(GuestAttachmentSummary attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        if (GuestContributionValidation.ValidateAttachmentSummary(attachment) is { } error)
        {
            throw new GuestModuleFailure(
                "request.invalid",
                $"The attachment descriptor is invalid: {error}");
        }
    }
}
