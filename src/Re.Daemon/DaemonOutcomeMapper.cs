using System.Text.Json;
using Re.Application;
using Re.Application.Operations;
using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon;

/// <summary>Maps one canonical durable <see cref="OperationRecord"/> to the closed non-generic
/// <see cref="OperationOutcomeReply"/>: the canonical stored payload is decoded once through the
/// source-generated Product metadata and projected into the typed <see cref="OperationResultValue"/>
/// union inline. Unknown contracts keep the stored contract with a null value so the client fails
/// closed with <c>operation.result-unsupported</c>; oversized outcome envelopes degrade to a typed
/// <c>operation.result-unserializable</c> error instead of breaking the frame budget.</summary>
internal static class DaemonOutcomeMapper
{
    internal static OperationOutcomeReply NotFound() =>
        new(false, null, OperationStatus.Pending, null, null, null, []);

    internal static OperationOutcomeReply ToReply(OperationRecord? record)
    {
        if (record is null)
            return NotFound();
        var diagnostics = DaemonServerErrors.BoundDiagnosticsList(record.Diagnostics);
        var error = record.Error is null ? null : DaemonServerErrors.Bound(record.Error);
        OperationResultValue? value = null;
        var decodeError = default(ApiError?);
        if (record.ResultPayload is not null
            && OperationResultContracts.TryResolveType(record.ResultContract, out var resultType))
        {
            if (ApplicationApiJsonContext.Default.GetTypeInfo(resultType) is { } typeInfo)
            {
                try
                {
                    var decoded = JsonSerializer.Deserialize(record.ResultPayload, typeInfo);
                    value = MapValue(decoded);
                    if (value is null && decoded is not null)
                    {
                        decodeError = DaemonServerErrors.Bound(new ApiError(
                            ApiErrorCodes.OperationResultUnserializable,
                            "The stored terminal result type is not represented by the wire value union.",
                            new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["contract"] = record.ResultContract.Id,
                                ["resultType"] = resultType.Name,
                            }));
                    }
                }
                catch (Exception exception) when (
                    exception is JsonException
                        or NotSupportedException
                        or InvalidOperationException)
                {
                    decodeError = DaemonServerErrors.Bound(new ApiError(
                        ApiErrorCodes.OperationResultUnserializable,
                        "The stored terminal result payload could not be decoded.",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["contract"] = record.ResultContract.Id,
                            ["reason"] = ApiRedaction.RedactText(exception.Message),
                        }));
                }
            }
        }
        if (error is null && decodeError is not null)
            error = decodeError;
        var reply = new OperationOutcomeReply(
            true,
            record.OperationId,
            record.Status,
            record.ResultContract,
            value,
            error,
            diagnostics);
        if (EnvelopeBytes(reply) > DaemonLimits.MaxOperationOutcomeReplyBytes)
        {
            var envelopeError = error ?? DaemonServerErrors.Bound(new ApiError(
                ApiErrorCodes.OperationResultUnserializable,
                "The typed outcome reply exceeds the protocol envelope bound.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["contract"] = record.ResultContract.Id,
                }));
            return new OperationOutcomeReply(
                true,
                record.OperationId,
                record.Status,
                record.ResultContract,
                null,
                envelopeError,
                diagnostics);
        }
        return reply;
    }

    internal static OperationResultValue? MapValue(object? decoded) => decoded switch
    {
        GameTarget target => new GameTargetValue(target),
        GameTargetCheckpoint checkpoint => new GameTargetCheckpointValue(checkpoint),
        GameTargetCheckpointRestore restore => new GameTargetCheckpointRestoreValue(restore),
        LaunchOutcome launch => new LaunchOutcomeValue(launch),
        ContentApplyOutcome apply => new ContentApplyOutcomeValue(apply),
        ContentDeploymentResult deployment => new ContentDeploymentResultValue(deployment),
        ContentDeploymentIngestResult ingest => new ContentDeploymentIngestResultValue(ingest),
        ContentPackResult pack => new ContentPackResultValue(pack),
        ContentUpdateResult update => new ContentUpdateResultValue(update),
        ContentUpdateCheckOutcome check => new ContentUpdateCheckOutcomeValue(check),
        AccountLoginOutcome login => new AccountLoginOutcomeValue(login),
        AccountRefreshOutcome refresh => new AccountRefreshOutcomeValue(refresh),
        AccountRemoveOutcome remove => new AccountRemoveOutcomeValue(remove),
        ModuleInstallOutcome moduleInstall => new ModuleInstallOutcomeValue(moduleInstall),
        ModuleUnsandboxedOutcome moduleUnsandboxed =>
            new ModuleUnsandboxedOutcomeValue(moduleUnsandboxed),
        int number => new Int32Value(number),
        long number => new Int64Value(number),
        bool flag => new BooleanValue(flag),
        string text => new StringValue(text),
        _ => null,
    };

    private static int EnvelopeBytes(OperationOutcomeReply reply) =>
        JsonSerializer.SerializeToUtf8Bytes(
            reply, DaemonProtocolJsonContext.Default.DaemonReply).Length;
}
