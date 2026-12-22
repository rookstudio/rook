using Re.Application;
using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon.Client;

/// <summary>Decodes one non-generic <see cref="OperationOutcomeReply"/> into a typed
/// <see cref="OperationOutcome{T}"/> using the closed <see cref="OperationResultValue"/> union and
/// <see cref="OperationResultContracts"/> registry. Contract mismatches and unregistered types
/// fail closed as <c>operation.result-unsupported</c>; a value that does not match the contract
/// fails as <c>operation.result-unserializable</c>, matching in-process outcome behavior.</summary>
internal static class DaemonOperationResultCodec
{
    internal static OperationOutcome<T> Decode<T>(
        string requestedOperationId, OperationOutcomeReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var operationId = reply.OperationId ?? requestedOperationId;
        var diagnostics = reply.Diagnostics ?? [];
        if (!OperationResultContracts.TryGet(typeof(T), out var expected))
        {
            var error = new ApiError(
                ApiErrorCodes.OperationResultUnsupported,
                "The terminal result type is not a registered operation result contract.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["resultType"] = typeof(T).Name,
                    ["actualContract"] = reply.Contract?.Id ?? string.Empty,
                });
            return Failure<T>(operationId, reply.Status, error, diagnostics);
        }
        if (reply.Contract is null || !expected.Equals(reply.Contract))
        {
            var error = new ApiError(
                ApiErrorCodes.OperationResultUnsupported,
                "The terminal result contract is unknown to this consumer.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["expectedContract"] = expected.Id,
                    ["actualContract"] = reply.Contract?.Id ?? string.Empty,
                });
            return Failure<T>(operationId, reply.Status, error, diagnostics);
        }
        if (reply.Value is null)
        {
            return new OperationOutcome<T>(
                operationId,
                reply.Status,
                default,
                reply.Error is null ? null : ApiRedaction.Redact(reply.Error),
                ApiRedaction.RedactDiagnostics(diagnostics));
        }
        if (!TryDecodeValue<T>(reply.Value, out var value))
        {
            var error = new ApiError(
                ApiErrorCodes.OperationResultUnserializable,
                "The typed operation result value did not match the expected result contract.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["contract"] = expected.Id,
                    ["actualValueType"] = reply.Value.GetType().Name,
                });
            return Failure<T>(operationId, reply.Status, error, diagnostics);
        }
        return new OperationOutcome<T>(
            operationId,
            reply.Status,
            value,
            reply.Error is null ? null : ApiRedaction.Redact(reply.Error),
            ApiRedaction.RedactDiagnostics(diagnostics));
    }

    private static OperationOutcome<T> Failure<T>(
        string operationId,
        OperationStatus status,
        ApiError error,
        IReadOnlyList<ApiDiagnostic> diagnostics)
    {
        var redactedError = ApiRedaction.Redact(error);
        var redactedDiagnostics = ApiRedaction.RedactDiagnostics(diagnostics);
        var merged = new List<ApiDiagnostic>(redactedDiagnostics.Count + 1);
        merged.AddRange(redactedDiagnostics);
        merged.Add(new ApiDiagnostic(
            redactedError.Code,
            ApiSeverity.Error,
            redactedError.Message,
            Details: redactedError.Details));
        return new OperationOutcome<T>(
            operationId,
            status == OperationStatus.Succeeded ? OperationStatus.Failed : status,
            default,
            redactedError,
            merged);
    }

    private static bool TryDecodeValue<T>(OperationResultValue value, out T? result)
    {
        object? decoded = value switch
        {
            GameTargetValue typed => typed.Value,
            GameTargetCheckpointValue typed => typed.Value,
            GameTargetCheckpointRestoreValue typed => typed.Value,
            LaunchOutcomeValue typed => typed.Value,
            ContentApplyOutcomeValue typed => typed.Value,
            ContentDeploymentResultValue typed => typed.Value,
            ContentDeploymentIngestResultValue typed => typed.Value,
            ContentPackResultValue typed => typed.Value,
            ContentUpdateResultValue typed => typed.Value,
            ContentUpdateCheckOutcomeValue typed => typed.Value,
            AccountLoginOutcomeValue typed => typed.Value,
            AccountRefreshOutcomeValue typed => typed.Value,
            AccountRemoveOutcomeValue typed => typed.Value,
            ModuleInstallOutcomeValue typed => typed.Value,
            ModuleUnsandboxedOutcomeValue typed => typed.Value,
            Int32Value typed => typed.Value,
            Int64Value typed => typed.Value,
            BooleanValue typed => typed.Value,
            StringValue typed => typed.Value,
            _ => null,
        };
        if (decoded is T typedValue)
        {
            result = typedValue;
            return true;
        }
        result = default;
        return false;
    }
}
