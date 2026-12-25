using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Host.Sandbox;
using Re.Platform.Local.Sandbox;
using Re.Sandbox.Guest;

namespace Re.Sandbox.ModuleWorker;

/// <summary>Executes one guest module invocation over the framed worker channel. The host
/// supplies the bootstrap document and the invocation spec as bounded reply envelopes on the
/// <c>guest.bootstrap</c> and <c>guest.invoke</c> host calls; every other guest host call is
/// forwarded over the same channel. Invocation spec shapes are
/// <c>{"kind":"register"}</c>, <c>{"kind":"command","request":{...}}</c>,
/// <c>{"kind":"status","request":{"gameId":"...","providerIndex":0}}</c>,
/// <c>{"kind":"game-capability","request":{...}}</c>,
/// <c>{"kind":"status-provider-list","request":{"providerIndex":0}}</c>,
/// <c>{"kind":"doctor","request":{"probeIndex":0}}</c>,
/// <c>{"kind":"content-sort-provider-plan","request":{"providerIndex":0,"request":{...}}}</c>,
/// <c>{"kind":"launch-extension","request":{"index":0,"method":"extend|prepare","context":{...},"description":{...}}}</c>,
/// <c>{"kind":"plugin-export","request":{"pluginId":"...","capability":"...","method":"...","subject":{...}}}</c>,
/// <c>{"kind":"share-list-targets","request":{"index":0,"gameId":"..."}}</c> (with siblings
/// <c>share-capture</c>, <c>share-preview</c>, <c>share-apply</c>, <c>share-fingerprint</c>),
/// <c>{"kind":"server-browser-list","request":{"index":0,"gameId":"...","query":{...}}}</c>,
/// <c>{"kind":"server-browser-resolve-join","request":{"index":0,"gameId":"...","request":{...}}}</c>,
/// <c>{"kind":"netplay-discover-host","request":{"index":0,"gameId":"..."}}</c>,
/// <c>{"kind":"netplay-launch-join","request":{"index":0,"gameId":"...","instance":"...","host":"...","port":25565}}</c>,
/// <c>{"kind":"attachment-suspend","request":{"index":0,"pluginId":"..."}}</c> and its
/// <c>attachment-resume</c> sibling.
/// All terminal results are <see cref="GuestHostReplyCodec"/> envelopes and failures stay
/// bounded so the channel never crashes on malformed or oversized guest input.</summary>
internal static class ModuleWorkerHandler
{
    private const string BootstrapOperation = "guest.bootstrap";
    private const string InvokeOperation = "guest.invoke";

    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    private static readonly JsonDocumentOptions StrictDocumentOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 64,
    };

    internal static async ValueTask<string> HandleAsync(
        string operation,
        ISandboxHostCallClient client,
        CancellationToken ct)
    {
        _ = operation;
        GuestModuleRuntime? runtime = null;
        try
        {
            var bootstrapReply = await CallControlAsync(client, BootstrapOperation, "bootstrap.failed", ct)
                .ConfigureAwait(false);
            if (!bootstrapReply.Ok)
            {
                return ErrorReply(
                    bootstrapReply.ErrorCode ?? "bootstrap.failed",
                    bootstrapReply.ErrorMessage ?? "Bootstrap was refused.");
            }

            if (bootstrapReply.Value is not { } bootstrapElement
                || bootstrapElement.ValueKind != JsonValueKind.Object)
            {
                return ErrorReply("bootstrap.failed", "Bootstrap document must be a JSON object.");
            }

            var hostTransport = new ChannelGuestHostTransport(client);
            try
            {
                runtime = await GuestModuleRuntime.StartAsync(
                        bootstrapElement.GetRawText(),
                        hostTransport,
                        ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return ErrorReply("bootstrap.failed", exception.Message);
            }

            var invokeReply = await CallControlAsync(client, InvokeOperation, "request.invalid", ct)
                .ConfigureAwait(false);
            if (!invokeReply.Ok)
            {
                return ErrorReply(
                    invokeReply.ErrorCode ?? "request.invalid",
                    invokeReply.ErrorMessage ?? "The invocation was refused.");
            }

            if (invokeReply.Value is not { } specElement
                || specElement.ValueKind != JsonValueKind.Object)
            {
                return ErrorReply("request.invalid", "Invocation spec must be a JSON object.");
            }

            if (!specElement.TryGetProperty("kind", out var kindElement)
                || kindElement.ValueKind != JsonValueKind.String)
            {
                return ErrorReply("request.invalid", "Invocation spec requires a string 'kind'.");
            }

            switch (kindElement.GetString())
            {
                case "register":
                    return await RegisterAsync(runtime, hostTransport, ct).ConfigureAwait(false);
                case "command":
                    if (!specElement.TryGetProperty("request", out var commandRequest)
                        || commandRequest.ValueKind != JsonValueKind.Object)
                    {
                        return ErrorReply(
                            "request.invalid",
                            "Command invocation requires a 'request' object.");
                    }

                    return await InvokeCommandAsync(runtime, commandRequest.GetRawText(), ct)
                        .ConfigureAwait(false);
                case "status":
                    if (!specElement.TryGetProperty("request", out var statusRequest)
                        || statusRequest.ValueKind != JsonValueKind.Object)
                    {
                        return ErrorReply(
                            "request.invalid",
                            "Status invocation requires a 'request' object.");
                    }

                    return await InvokeStatusAsync(runtime, statusRequest.GetRawText(), ct)
                        .ConfigureAwait(false);
                case "game-capability":
                    if (!specElement.TryGetProperty("request", out var capabilityRequest)
                        || capabilityRequest.ValueKind != JsonValueKind.Object)
                    {
                        return ErrorReply(
                            "request.invalid",
                            "Game capability invocation requires a 'request' object.");
                    }

                    return await InvokeGameCapabilityAsync(
                            runtime,
                            capabilityRequest.GetRawText(),
                            ct)
                        .ConfigureAwait(false);
                case "status-provider-list":
                    if (!specElement.TryGetProperty("request", out var providerRequest)
                        || providerRequest.ValueKind != JsonValueKind.Object)
                    {
                        return ErrorReply(
                            "request.invalid",
                            "Status provider invocation requires a 'request' object.");
                    }

                    return await InvokeStatusProviderListAsync(
                            runtime,
                            providerRequest.GetRawText(),
                            ct)
                        .ConfigureAwait(false);
                case "doctor":
                    if (!specElement.TryGetProperty("request", out var doctorRequest)
                        || doctorRequest.ValueKind != JsonValueKind.Object)
                    {
                        return ErrorReply(
                            "request.invalid",
                            "Doctor probe invocation requires a 'request' object.");
                    }

                    return await InvokeDoctorProbeAsync(
                            runtime,
                            doctorRequest.GetRawText(),
                            ct)
                        .ConfigureAwait(false);
                case "content-sort-provider-plan":
                    if (!specElement.TryGetProperty("request", out var sortRequest)
                        || sortRequest.ValueKind != JsonValueKind.Object)
                    {
                        return ErrorReply(
                            "request.invalid",
                            "Content-sort provider invocation requires a 'request' object.");
                    }

                    return await InvokeContentSortProviderPlanAsync(
                            runtime,
                            sortRequest.GetRawText(),
                            ct)
                        .ConfigureAwait(false);
                case "launch-extension":
                    if (!specElement.TryGetProperty("request", out var launchExtensionRequest)
                        || launchExtensionRequest.ValueKind != JsonValueKind.Object)
                    {
                        return ErrorReply(
                            "request.invalid",
                            "Launch extension invocation requires a 'request' object.");
                    }

                    return await InvokeLaunchExtensionAsync(
                            runtime,
                            launchExtensionRequest.GetRawText(),
                            ct)
                        .ConfigureAwait(false);
                case "plugin-export":
                    if (!specElement.TryGetProperty("request", out var exportRequest)
                        || exportRequest.ValueKind != JsonValueKind.Object)
                    {
                        return ErrorReply(
                            "request.invalid",
                            "Plugin export invocation requires a 'request' object.");
                    }

                    return await InvokePluginExportAsync(
                            runtime,
                            exportRequest.GetRawText(),
                            ct)
                        .ConfigureAwait(false);
                case "extension-operation":
                    if (!specElement.TryGetProperty("request", out var extensionRequest)
                        || extensionRequest.ValueKind != JsonValueKind.Object)
                    {
                        return ErrorReply(
                            "request.invalid",
                            "Extension operation invocation requires a 'request' object.");
                    }

                    return await InvokeExtensionOperationAsync(
                            runtime,
                            extensionRequest.GetRawText(),
                            ct)
                        .ConfigureAwait(false);
                case "share-list-targets":
                case "share-capture":
                case "share-preview":
                case "share-apply":
                case "share-fingerprint":
                case "server-browser-list":
                case "server-browser-resolve-join":
                case "netplay-discover-host":
                case "netplay-launch-join":
                case "attachment-suspend":
                case "attachment-resume":
                    if (!specElement.TryGetProperty("request", out var contributionRequest)
                        || contributionRequest.ValueKind != JsonValueKind.Object)
                    {
                        return ErrorReply(
                            "request.invalid",
                            "Contribution invocation requires a 'request' object.");
                    }

                    return await InvokeContributionAsync(
                            runtime,
                            kindElement.GetString()!,
                            contributionRequest.GetRawText(),
                            ct)
                        .ConfigureAwait(false);
                default:
                    return ErrorReply("request.invalid", "Invocation kind is not supported.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("operation.failed", exception.Message);
        }
        finally
        {
            if (runtime is not null)
            {
                try
                {
                    await runtime.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                }
            }
        }
    }

    private static async ValueTask<string> RegisterAsync(
        GuestModuleRuntime runtime,
        IGuestHostTransport transport,
        CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var snapshotJson = runtime.GetRegistrationSnapshotJson();
            using var snapshotDocument = JsonDocument.Parse(snapshotJson, StrictDocumentOptions);
            var snapshot = snapshotDocument.RootElement;
            if (snapshot.ValueKind != JsonValueKind.Object)
                return ErrorReply("registration.failed", "Registration snapshot must be a JSON object.");
            if (!snapshot.TryGetProperty("games", out var gamesElement)
                || gamesElement.ValueKind != JsonValueKind.Array)
            {
                return ErrorReply(
                    "registration.failed",
                    "Registration snapshot has no games array.");
            }

            var gameIds = new List<string>();
            // These points are not resolvable until the host admits this registration
            // and composes its providers. Inspect their games on the first status read.
            var deferredOwners = snapshot.GetProperty("plugins").EnumerateArray()
                .Where(plugin => plugin.TryGetProperty("contractPoints", out var points) && points.GetArrayLength() > 0)
                .Select(plugin => plugin.GetProperty("id").GetString())
                .ToHashSet(StringComparer.Ordinal);
            foreach (var game in gamesElement.EnumerateArray())
            {
                if (game.ValueKind != JsonValueKind.Object
                    || !game.TryGetProperty("id", out var idElement)
                    || idElement.ValueKind != JsonValueKind.String
                    || idElement.GetString() is not { Length: > 0 } gameId)
                {
                    return ErrorReply(
                        "registration.failed",
                        "Registration snapshot contains an invalid game entry.");
                }

                if (game.TryGetProperty("ownerPluginId", out var owner) && deferredOwners.Contains(owner.GetString()))
                    continue;
                gameIds.Add(gameId);
            }

            var statuses = new List<JsonElement>(gameIds.Count);
            foreach (var gameId in gameIds)
            {
                ct.ThrowIfCancellationRequested();
                var status = await runtime.InspectGameAsync(gameId, ct).ConfigureAwait(false);
                statuses.Add(JsonSerializer.SerializeToElement(status, JsonOptions));
            }

            var value = JsonSerializer.SerializeToElement(
                new { registration = snapshot, statuses },
                JsonOptions);
            if (GuestRegistrationTransport.TryEncodeInline(
                    value,
                    out var inlineReply,
                    out var bytes))
            {
                return inlineReply;
            }
            if (bytes is null)
            {
                return ErrorReply(
                    "result.too-large",
                    "Registration result exceeds the bounded reply size.");
            }

            var staged = await GuestRegistrationTransport.StageAsync(transport, bytes, ct)
                .ConfigureAwait(false);
            var marker = JsonSerializer.SerializeToElement(staged, JsonOptions);
            return GuestHostReplyCodec.Serialize(new GuestHostCallReply(true, marker));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (GuestHostCallException exception)
        {
            return ErrorReply(exception.ErrorCode, exception.ErrorMessage);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("registration.failed", exception.Message);
        }
    }

    private static async ValueTask<string> InvokeCommandAsync(
        GuestModuleRuntime runtime,
        string requestJson,
        CancellationToken ct)
    {
        try
        {
            return await runtime.InvokeCommandJsonAsync(requestJson, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("command.failed", exception.Message);
        }
    }

    private static async ValueTask<string> InvokeStatusAsync(
        GuestModuleRuntime runtime,
        string requestJson,
        CancellationToken ct)
    {
        try
        {
            return await runtime.InvokeGameStatusJsonAsync(requestJson, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("game.inspect-failed", exception.Message);
        }
    }

    private static async ValueTask<string> InvokeGameCapabilityAsync(
        GuestModuleRuntime runtime,
        string requestJson,
        CancellationToken ct)
    {
        try
        {
            return await runtime.InvokeGameCapabilityJsonAsync(requestJson, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("game.capability-failed", exception.Message);
        }
    }

    private static async ValueTask<string> InvokeStatusProviderListAsync(
        GuestModuleRuntime runtime,
        string requestJson,
        CancellationToken ct)
    {
        try
        {
            return await runtime.InvokeStatusProviderListJsonAsync(requestJson, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("status-provider.failed", exception.Message);
        }
    }

    private static async ValueTask<string> InvokeDoctorProbeAsync(
        GuestModuleRuntime runtime,
        string requestJson,
        CancellationToken ct)
    {
        try
        {
            return await runtime.InvokeDoctorProbeJsonAsync(requestJson, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("doctor.failed", exception.Message);
        }
    }

    private static async ValueTask<string> InvokeContentSortProviderPlanAsync(
        GuestModuleRuntime runtime,
        string requestJson,
        CancellationToken ct)
    {
        try
        {
            return await runtime.InvokeContentSortProviderPlanJsonAsync(requestJson, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("content-sort.failed", exception.Message);
        }
    }

    private static async ValueTask<string> InvokeLaunchExtensionAsync(
        GuestModuleRuntime runtime,
        string requestJson,
        CancellationToken ct)
    {
        try
        {
            return await runtime.InvokeLaunchExtensionJsonAsync(requestJson, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("launch-extension.failed", exception.Message);
        }
    }

    private static async ValueTask<string> InvokePluginExportAsync(
        GuestModuleRuntime runtime,
        string requestJson,
        CancellationToken ct)
    {
        try
        {
            return await runtime.InvokePluginExportJsonAsync(requestJson, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("plugin-export.failed", exception.Message);
        }
    }

    private static async ValueTask<string> InvokeExtensionOperationAsync(
        GuestModuleRuntime runtime,
        string requestJson,
        CancellationToken ct)
    {
        try
        {
            return await runtime.InvokeExtensionOperationJsonAsync(requestJson, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("extension.failed", exception.Message);
        }
    }

    private static async ValueTask<string> InvokeContributionAsync(
        GuestModuleRuntime runtime,
        string kind,
        string requestJson,
        CancellationToken ct)
    {
        try
        {
            return kind switch
            {
                "share-list-targets" => await runtime
                    .InvokeShareListTargetsJsonAsync(requestJson, ct)
                    .ConfigureAwait(false),
                "share-capture" => await runtime
                    .InvokeShareCaptureJsonAsync(requestJson, ct)
                    .ConfigureAwait(false),
                "share-preview" => await runtime
                    .InvokeSharePreviewJsonAsync(requestJson, ct)
                    .ConfigureAwait(false),
                "share-apply" => await runtime
                    .InvokeShareApplyJsonAsync(requestJson, ct)
                    .ConfigureAwait(false),
                "share-fingerprint" => await runtime
                    .InvokeShareFingerprintJsonAsync(requestJson, ct)
                    .ConfigureAwait(false),
                "server-browser-list" => await runtime
                    .InvokeServerBrowserListJsonAsync(requestJson, ct)
                    .ConfigureAwait(false),
                "server-browser-resolve-join" => await runtime
                    .InvokeServerBrowserResolveJoinJsonAsync(requestJson, ct)
                    .ConfigureAwait(false),
                "netplay-discover-host" => await runtime
                    .InvokeNetplayDiscoverHostJsonAsync(requestJson, ct)
                    .ConfigureAwait(false),
                "netplay-launch-join" => await runtime
                    .InvokeNetplayLaunchJoinJsonAsync(requestJson, ct)
                    .ConfigureAwait(false),
                "attachment-suspend" => await runtime
                    .InvokeAttachmentSuspendJsonAsync(requestJson, ct)
                    .ConfigureAwait(false),
                "attachment-resume" => await runtime
                    .InvokeAttachmentResumeJsonAsync(requestJson, ct)
                    .ConfigureAwait(false),
                _ => ErrorReply("request.invalid", "Invocation kind is not supported."),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply(ContributionFailureCode(kind), exception.Message);
        }
    }

    private static string ContributionFailureCode(string kind) => kind switch
    {
        "share-list-targets" or "share-capture" or "share-preview"
            or "share-apply" or "share-fingerprint" => "share.failed",
        "server-browser-list" => "servers.failed",
        "server-browser-resolve-join" => "servers.join-refused",
        "netplay-discover-host" or "netplay-launch-join" => "netplay.failed",
        _ => "attachment.failed",
    };

    private static async ValueTask<GuestHostCallReply> CallControlAsync(
        ISandboxHostCallClient client,
        string operation,
        string failureCode,
        CancellationToken ct)
    {
        SandboxHostCallReply reply;
        try
        {
            reply = await client.CallAsync(operation, null, "{}", ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new GuestHostCallReply(false, null, failureCode, exception.Message);
        }

        if (!reply.Succeeded)
        {
            return new GuestHostCallReply(
                false,
                null,
                reply.Code ?? failureCode,
                reply.Message ?? "Host call failed.");
        }

        if (reply.Value is null)
            return new GuestHostCallReply(false, null, failureCode, "Host returned no reply envelope.");

        try
        {
            return GuestHostReplyCodec.Parse(reply.Value);
        }
        catch (GuestHostProtocolException exception)
        {
            return new GuestHostCallReply(false, null, failureCode, exception.Message);
        }
    }

    private static string ErrorReply(string? code, string? message)
    {
        try
        {
            return GuestHostReplyCodec.Serialize(new GuestHostCallReply(
                false,
                null,
                BoundCode(code),
                BoundMessage(message)));
        }
        catch (ArgumentException)
        {
            return "{\"ok\":false,\"errorCode\":\"operation.failed\",\"errorMessage\":\"The operation failed.\"}";
        }
    }

    private static string BoundCode(string? value)
    {
        const string fallback = "operation.failed";
        if (string.IsNullOrWhiteSpace(value))
            return fallback;
        var bounded = TruncateUtf8(value, GuestHostReplyCodec.MaxErrorCodeBytes);
        if (bounded.Length == 0)
            return fallback;
        foreach (var character in bounded)
        {
            if (character <= ' ' || character == '\u007f' || char.IsControl(character))
                return fallback;
        }

        return bounded;
    }

    private static string BoundMessage(string? value) =>
        string.IsNullOrEmpty(value)
            ? string.Empty
            : TruncateUtf8(value, GuestHostReplyCodec.MaxErrorMessageBytes);

    private static string TruncateUtf8(string value, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(value) <= maxBytes)
            return value;
        var builder = new StringBuilder(value.Length);
        var used = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            var runeBytes = rune.Utf8SequenceLength;
            if (used + runeBytes > maxBytes)
                break;
            builder.Append(rune.ToString());
            used += runeBytes;
        }

        return builder.ToString();
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            MaxDepth = 64,
            WriteIndented = false,
            AllowTrailingCommas = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private sealed class ChannelGuestHostTransport(ISandboxHostCallClient client) : IGuestHostTransport
    {
        private readonly ISandboxHostCallClient _client =
            client ?? throw new ArgumentNullException(nameof(client));

        public async ValueTask<string> CallAsync(
            string operation,
            string? resourceId,
            string arguments,
            CancellationToken ct = default)
        {
            var reply = await _client.CallAsync(operation, resourceId, arguments, ct).ConfigureAwait(false);
            if (reply.Succeeded)
                return reply.Value ?? "{\"ok\":true}";
            return ErrorReply(
                reply.Code ?? "host.call-failed",
                reply.Message ?? "Host call failed.");
        }
    }
}
