using System.Text.Json;
using Re.Abi;
using Re.Host;
using Re.Platform.Local.Sandbox;
using Re.Sandbox.Guest;

namespace Re.LauncherHost;

/// <summary>Contract extension-point bridge for one guest module session. Guest provider
/// contributions replay onto the host broker as host-owned proxies whose handler dispatches one
/// generic <c>extension-operation</c> worker invocation per call. Guest consumers resolve and
/// invoke through the two non-privileged host calls <c>extension.resolve</c> and
/// <c>extension.invoke</c>; module identity is bound by the session and only the current outer
/// dispatch consent is forwarded to a nested guest provider worker.</summary>
internal sealed partial class GuestModuleSession
{
    private PluginHost? _host;
    private readonly AsyncLocal<GuestDispatchConsent?> _activeExtensionConsent = new();

    /// <summary>Binds this session to the live host broker during the host plugin proxy's
    /// Configure pass. The session never asks guest code for the broker identity.</summary>
    internal void BindHost(PluginHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        Volatile.Write(ref _host, host);
    }

    /// <summary>Invokes one guest provider contribution for an operation already resolved by
    /// the host broker. The worker request is constructed solely from host-owned replay metadata:
    /// source plugin id, point id, stable local contribution key and the host-validated request.</summary>
    internal async ValueTask<ExtensionOperationReply> InvokeExtensionOperationAsync(
        string pluginId,
        ExtensionPointId point,
        string contributionKey,
        string operation,
        ReadOnlyMemory<byte> request,
        CancellationToken ct)
    {
        if (GuestExtensionPointJson.TryParseStrictElement(
                request, ExtensionContractRules.MaxRequestBytes, out var requestError) is not { } requestElement)
        {
            return ExtensionOperationReply.Failure("extension.request-invalid", requestError);
        }

        var workerRequest = new GuestExtensionOperationWorkerRequest(
            pluginId,
            point.Value,
            contributionKey,
            operation,
            requestElement);
        JsonElement invocation;
        try
        {
            invocation = GuestExtensionPointJson.ToElement(
                new GuestExtensionOperationInvocationSpec("extension-operation", workerRequest));
        }
        catch (Exception exception) when (
            exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            return ExtensionOperationReply.Failure(
                "extension.request-invalid", "The extension operation request cannot be serialized.");
        }

        string terminal;
        var consent = _activeExtensionConsent.Value;
        try
        {
            terminal = await DispatchAsync(SandboxGuestOperations.Status, invocation, ct, consent)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (ArgumentException)
        {
            return ExtensionOperationReply.Failure(
                "extension.request-too-large",
                "The extension operation dispatch exceeds the bounded request size.");
        }
        catch (GuestModuleFailure failure)
        {
            return ExtensionOperationReply.Failure(NormalizeExtensionCode(failure.Code), BoundExtensionMessage(failure.Message));
        }

        GuestHostCallReply reply;
        try
        {
            reply = GuestHostReplyCodec.Parse(terminal);
        }
        catch (GuestHostProtocolException exception)
        {
            return ExtensionOperationReply.Failure(
                "extension.reply-invalid", BoundExtensionMessage(exception.Message));
        }

        if (!reply.Ok)
        {
            return ExtensionOperationReply.Failure(
                NormalizeExtensionCode(reply.ErrorCode),
                BoundExtensionMessage(reply.ErrorMessage ?? "The guest contract contribution failed."));
        }
        if (reply.Value is not { } value || value.ValueKind == JsonValueKind.Undefined)
        {
            return ExtensionOperationReply.Failure(
                "extension.reply-invalid", "The guest contract contribution returned no value.");
        }
        if (!GuestExtensionPointJson.TryGetStrictBytes(
                value, ExtensionContractRules.MaxReplyBytes, out var replyBytes, out var replyError))
        {
            return ExtensionOperationReply.Failure(
                replyError is not null && replyError.Contains("exceeds", StringComparison.Ordinal)
                    ? "extension.reply-too-large"
                    : "extension.reply-invalid",
                replyError);
        }
        if (GuestExtensionPointJson.TryParseStrictElement(
                replyBytes, ExtensionContractRules.MaxReplyBytes, out var strictError) is null)
        {
            return ExtensionOperationReply.Failure("extension.reply-invalid", strictError);
        }
        return ExtensionOperationReply.Success(replyBytes);
    }

    private async Task<SandboxHostCallOutcome> HandleExtensionResolveAsync(
        string arguments,
        CancellationToken ct)
    {
        if (GuestExtensionPointJson.TryParse<GuestExtensionPointResolveRequest>(
                arguments, GuestHostReplyCodec.MaxRequestBytes, out var parseError) is not { } request
            || !ExtensionContractRules.IsValidPointId(new ExtensionPointId(request.Point ?? string.Empty)))
        {
            return ExtensionCallFailure(
                "extension.request-invalid",
                parseError ?? "The extension resolve request is invalid.");
        }
        if (Volatile.Read(ref _host) is not { } host)
        {
            return ExtensionCallFailure(
                "extension.unavailable", "The host broker is not bound to this guest session.");
        }

        IExtensionContractPoint resolved;
        try
        {
            resolved = host.Resolve(new ExtensionPointId(request.Point ?? string.Empty));
        }
        catch (KeyNotFoundException exception)
        {
            return ExtensionCallFailure("extension.point-unknown", BoundExtensionMessage(exception.Message));
        }
        catch (InvalidOperationException exception)
        {
            return ExtensionCallFailure("extension.not-contract", BoundExtensionMessage(exception.Message));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ExtensionCallFailure("extension.host-failed", BoundExtensionMessage(exception.Message));
        }

        var dto = ToGuestContractPointDto(resolved);
        return ExtensionCallSuccess(GuestExtensionPointJson.ToElement(dto));
    }

    private async Task<SandboxHostCallOutcome> HandleExtensionInvokeAsync(
        string arguments,
        GuestDispatchConsent? consent,
        CancellationToken ct)
    {
        if (GuestExtensionPointJson.TryParse<GuestExtensionOperationInvocationRequest>(
                arguments, GuestHostReplyCodec.MaxRequestBytes, out var parseError) is not { } request)
        {
            return ExtensionCallFailure(
                "extension.request-invalid", parseError ?? "The extension invoke request is invalid.");
        }
        if (!ExtensionContractRules.IsValidPointId(new ExtensionPointId(request.Point ?? string.Empty)))
            return ExtensionCallFailure("extension.request-invalid", "The extension point id is invalid.");
        if (!ExtensionContractRules.IsValidName(request.ContributionId))
            return ExtensionCallFailure("extension.request-invalid", "The contribution id is invalid.");
        if (!ExtensionContractRules.IsValidName(request.Operation))
            return ExtensionCallFailure("extension.operation-unknown", "The operation id is invalid.");
        if (request.Request.ValueKind == JsonValueKind.Undefined)
            return ExtensionCallFailure("extension.request-invalid", "The operation request is missing.");
        if (!GuestExtensionPointJson.TryGetStrictBytes(
                request.Request,
                ExtensionContractRules.MaxRequestBytes,
                out var requestBytes,
                out var requestError))
        {
            return ExtensionCallFailure(
                requestError is not null && requestError.Contains("exceeds", StringComparison.Ordinal)
                    ? "extension.request-too-large"
                    : "extension.request-invalid",
                requestError);
        }
        if (GuestExtensionPointJson.TryParseStrictElement(
                requestBytes, ExtensionContractRules.MaxRequestBytes, out var strictError) is null)
        {
            return ExtensionCallFailure("extension.request-invalid", strictError);
        }
        if (Volatile.Read(ref _host) is not { } host)
        {
            return ExtensionCallFailure(
                "extension.unavailable", "The host broker is not bound to this guest session.");
        }

        ExtensionOperationReply reply;
        var previous = _activeExtensionConsent.Value;
        _activeExtensionConsent.Value = consent;
        try
        {
            using (ExtensionOperationScope.Enter(
                       GuestExtensionOperationPathScope.FromLaunch(Launch)))
            {
                reply = await host.InvokeAsync(
                        new ExtensionPointId(request.Point ?? string.Empty),
                        request.ContributionId ?? string.Empty,
                        request.Operation ?? string.Empty,
                        requestBytes,
                        ct)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ExtensionCallFailure("extension.host-failed", BoundExtensionMessage(exception.Message));
        }
        finally
        {
            _activeExtensionConsent.Value = previous;
        }

        if (!reply.Ok)
        {
            return ExtensionCallFailure(
                NormalizeExtensionCode(reply.ErrorCode),
                BoundExtensionMessage(reply.ErrorMessage ?? "The extension operation failed."));
        }
        if (GuestExtensionPointJson.TryParseStrictElement(
                reply.Value, ExtensionContractRules.MaxReplyBytes, out var replyError) is not { } value)
        {
            return ExtensionCallFailure("extension.reply-invalid", replyError);
        }
        return ExtensionCallSuccess(value);
    }

    private static GuestExtensionPointDto ToGuestContractPointDto(IExtensionContractPoint point)
    {
        var contributions = new List<GuestExtensionPointContributionDto>(point.Contributions.Count);
        foreach (var contribution in point.Contributions)
        {
            contributions.Add(new GuestExtensionPointContributionDto(
                contribution.ContributionId,
                contribution.Source.Value,
                new GuestExtensionPointContributionMetaDto(
                    contribution.Meta.Id,
                    contribution.Meta.Priority,
                    contribution.Meta.Description is { Length: > 512 } description
                        ? description[..512]
                        : contribution.Meta.Description),
                contribution.Descriptor));
        }
        var verdicts = new List<GuestExtensionPointVerdictDto>(point.Verdicts.Count);
        foreach (var verdict in point.Verdicts)
        {
            verdicts.Add(new GuestExtensionPointVerdictDto(
                verdict.Point.Value,
                verdict.Source.Value,
                verdict.Verdict.ToString(),
                verdict.Reason is { Length: > 512 } reason ? reason[..512] : verdict.Reason,
                verdict.ContributionId,
                verdict.ReasonCode,
                verdict.ModuleId,
                verdict.ModuleVersion));
        }
        return new GuestExtensionPointDto(
            point.Id.Value,
            new GuestExtensionPointContractDto(
                point.Contract.Point.Value,
                point.Contract.Id,
                point.Contract.Version,
                point.Contract.Digest),
            [.. point.Operations],
            contributions,
            point.Status.ToString(),
            verdicts);
    }

    private static SandboxHostCallOutcome ExtensionCallSuccess(JsonElement value)
    {
        try
        {
            return SandboxHostCallOutcome.Success(
                GuestHostReplyCodec.Serialize(new GuestHostCallReply(true, value)));
        }
        catch (ArgumentException)
        {
            return SandboxHostCallOutcome.Success(
                GuestHostReplyCodec.Serialize(new GuestHostCallReply(
                    false,
                    null,
                    "extension.reply-too-large",
                    "The extension reply exceeds the bounded host-call size.")));
        }
    }

    private static SandboxHostCallOutcome ExtensionCallFailure(string code, string? message)
    {
        var boundedCode = NormalizeExtensionCode(code);
        var boundedMessage = BoundExtensionMessage(message);
        return SandboxHostCallOutcome.Success(
            GuestHostReplyCodec.Serialize(new GuestHostCallReply(
                false,
                null,
                boundedCode,
                string.IsNullOrEmpty(boundedMessage) ? "The extension operation was refused." : boundedMessage)));
    }

    private static string NormalizeExtensionCode(string? code) =>
        ExtensionContractRules.IsValidName(code) ? code! : "extension.failed";

    private static string BoundExtensionMessage(string? message)
    {
        if (string.IsNullOrEmpty(message))
            return string.Empty;
        return message.Length <= 512 ? message : message[..512];
    }
}
