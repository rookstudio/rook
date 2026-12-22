using System.Diagnostics.CodeAnalysis;
using Re.Abi;

namespace Re.Host;

public sealed partial class PluginHost
{
    /// <summary>Resolve/invoke runtime exposed on activation contexts: the injected external
    /// runtime for a guest worker, otherwise this broker's local contract lane.</summary>
    internal IExtensionContractRuntime ExtensionContracts => _contractRuntime ?? this;

    /// <summary>Resolves a live view of a declared contract extension point.</summary>
    public IExtensionContractPoint Resolve(ExtensionPointId point) =>
        _contractRuntime is { } runtime
            ? runtime.Resolve(point)
            : ResolveLocalContract(point);

    /// <summary>Resolves a live view of a contract point when declared.</summary>
    public bool TryResolve(
        ExtensionPointId point, [NotNullWhen(true)] out IExtensionContractPoint? resolved)
    {
        if (_contractRuntime is { } runtime)
            return runtime.TryResolve(point, out resolved);
        if (!_extensionPoints.ContainsKey(point))
        {
            resolved = null;
            return false;
        }
        resolved = ResolveLocalContract(point);
        return true;
    }

    /// <summary>Invokes one operation on one honored contract contribution, validating the
    /// point, policy-resolved contribution, declared operation and strict JSON bounds.</summary>
    public ValueTask<ExtensionOperationReply> InvokeAsync(
        ExtensionPointId point,
        string contributionId,
        string operation,
        ReadOnlyMemory<byte> request,
        CancellationToken ct = default) =>
        _contractRuntime is { } runtime
            ? runtime.InvokeAsync(point, contributionId, operation, request, ct)
            : InvokeLocalContractAsync(point, contributionId, operation, request, ct);

    private IExtensionContractPoint ResolveLocalContract(ExtensionPointId point)
    {
        if (!_extensionPoints.TryGetValue(point, out var state))
            throw new KeyNotFoundException($"Extension point '{point.Value}' is not declared.");
        if (!state.IsContract)
            throw new InvalidOperationException(
                $"Extension point '{point.Value}' is declared for {state.ContributionType.Name}, "
                + "not a contract extension point.");
        return new LiveContractExtensionPoint(state);
    }

    private async ValueTask<ExtensionOperationReply> InvokeLocalContractAsync(
        ExtensionPointId point,
        string contributionId,
        string operation,
        ReadOnlyMemory<byte> request,
        CancellationToken ct)
    {
        if (!ExtensionContractRules.IsValidPointId(point))
            return ExtensionOperationReply.Failure(
                "extension.request-invalid", "The extension point id is not a bounded stable id.");
        if (!ExtensionContractRules.IsValidName(contributionId))
            return ExtensionOperationReply.Failure(
                "extension.request-invalid", "The contribution id is not a bounded stable id.");
        if (!ExtensionContractRules.IsValidName(operation))
            return ExtensionOperationReply.Failure(
                "extension.operation-unknown", "The operation id is not a bounded stable name.");
        if (request.Length > ExtensionContractRules.MaxRequestBytes)
            return ExtensionOperationReply.Failure(
                "extension.request-too-large",
                $"Operation request exceeds {ExtensionContractRules.MaxRequestBytes} bytes.");
        if (!ExtensionContractValidation.IsStrictJson(
                request, ExtensionContractRules.MaxRequestBytes, out var requestError))
        {
            return ExtensionOperationReply.Failure("extension.request-invalid", requestError);
        }

        if (!_extensionPoints.TryGetValue(point, out var state) || !state.IsContract)
        {
            return ExtensionOperationReply.Failure(
                "extension.point-unknown",
                $"Extension point '{point.Value}' is not a declared contract extension point.");
        }
        if (!state.Operations.Contains(operation, StringComparer.Ordinal))
        {
            return ExtensionOperationReply.Failure(
                "extension.operation-unknown",
                $"Contract point '{point.Value}' does not declare operation '{operation}'.");
        }

        ContributionEntry? entry = null;
        foreach (var candidate in state.StaticEntries.Concat(state.DynamicEntries))
        {
            if (string.Equals(candidate.ContributionId, contributionId, StringComparison.Ordinal))
            {
                entry = candidate;
                break;
            }
        }
        if (entry is null
            || entry.Boxed is not Contribution<ExtensionContractContribution> contribution
            || contribution.Value.Handler is null)
        {
            return ExtensionOperationReply.Failure(
                "extension.contribution-unknown",
                $"Contract point '{point.Value}' has no honored contribution '{contributionId}'.");
        }

        if (!_enabled.Contains(entry.Source)
            || !_pluginsById.TryGetValue(entry.Source, out var sourcePlugin)
            || !IsActivationLive(sourcePlugin))
        {
            return ExtensionOperationReply.Failure(
                "extension.contribution-inactive",
                $"The source plugin for contribution '{contributionId}' is not active.");
        }

        ExtensionOperationReply? reply;
        try
        {
            reply = await contribution.Value.Handler(operation, request, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ExtensionOperationReply.Failure(
                "extension.handler-failed", BoundContractText(exception.Message));
        }

        if (reply is null)
        {
            return ExtensionOperationReply.Failure(
                "extension.reply-invalid", "The operation handler returned no reply.");
        }
        if (!reply.Ok)
        {
            var code = ExtensionContractRules.IsValidName(reply.ErrorCode)
                ? reply.ErrorCode!
                : "extension.handler-failed";
            return ExtensionOperationReply.Failure(code, BoundContractText(reply.ErrorMessage));
        }
        if (reply.Value.Length > ExtensionContractRules.MaxReplyBytes)
        {
            return ExtensionOperationReply.Failure(
                "extension.reply-too-large",
                $"Operation reply exceeds {ExtensionContractRules.MaxReplyBytes} bytes.");
        }
        if (!ExtensionContractValidation.IsStrictJsonReply(
                reply.Value, ExtensionContractRules.MaxReplyBytes, out var replyError))
        {
            return ExtensionOperationReply.Failure(
                "extension.reply-invalid", replyError);
        }
        return ExtensionOperationReply.Success(reply.Value);
    }

    private static bool ValidateContractDeclaration(
        ExtensionPointContractDeclaration declaration,
        ExtensionPointPolicy policy,
        out string reason)
    {
        if (!ExtensionContractRules.IsValidPointId(declaration.Contract.Point))
        {
            reason = $"extension point id '{declaration.Contract.Point.Value}' is not a bounded "
                + "stable id";
            return false;
        }
        if (!Enum.IsDefined(policy.Cardinality)
            || !Enum.IsDefined(policy.Ordering)
            || !Enum.IsDefined(policy.Conflict)
            || !Enum.IsDefined(policy.MinimumTrust)
            || !Enum.IsDefined(policy.Wire))
        {
            reason = $"contract point '{declaration.Contract.Point.Value}' has an invalid policy";
            return false;
        }
        return ExtensionContractValidation.ValidateDeclaration(declaration, out reason);
    }

    private void RefuseStaticContract(
        ExtensionPointState state,
        PluginId source,
        ExtensionPointId point,
        string reason,
        string reasonCode)
    {
        var status = Status(source, point, ContributionVerdict.Misconfigured, reason, reasonCode);
        state.StaticVerdicts.Add(status);
        _diagnostics[source].Add(status);
        _dirtyPoints.Add(point);
    }

    private static string BoundContractText(string? message)
    {
        if (string.IsNullOrEmpty(message))
            return "The operation handler failed.";
        return message.Length <= 512 ? message : message[..512];
    }
}
