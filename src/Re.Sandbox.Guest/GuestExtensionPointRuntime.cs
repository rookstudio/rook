using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Re.Abi;
using Re.Host;

namespace Re.Sandbox.Guest;

/// <summary>One local provider contribution held inside a guest worker. The handler stays in
/// the worker; the host addresses it only through the host-owned contribution proxy.</summary>
internal sealed record GuestLocalContractContribution(
    string PluginId,
    string Point,
    string Key,
    ExtensionOperationHandler Handler);

/// <summary>Guest-side runtime for module-defined contract extension points. Consumer resolution
/// and invocation route through bounded <c>extension.resolve</c> / <c>extension.invoke</c> host
/// calls over the guest host-call transport; provider operations invoke local handlers from the
/// worker snapshot after validating the point's declared operation list and strict JSON bounds.</summary>
internal sealed class GuestExtensionPointRuntime : IExtensionContractRuntime
{
    private readonly GuestHostCaller _caller;
    private readonly object _initGate = new();
    private Dictionary<string, IReadOnlyList<string>> _localPoints =
        new(StringComparer.Ordinal);
    private Dictionary<string, ExtensionOperationHandler> _localContributions =
        new(StringComparer.Ordinal);
    private int _localContributionCount;
    private bool _initialized;

    internal GuestExtensionPointRuntime(GuestHostCaller caller)
    {
        _caller = caller ?? throw new ArgumentNullException(nameof(caller));
    }

    internal void InitializeLocal(
        IReadOnlyDictionary<string, IReadOnlyList<string>> localPoints,
        IReadOnlyList<GuestLocalContractContribution> localContributions)
    {
        ArgumentNullException.ThrowIfNull(localPoints);
        ArgumentNullException.ThrowIfNull(localContributions);
        lock (_initGate)
        {
            if (_initialized)
                throw new InvalidOperationException("The guest contract runtime is already initialized.");
            _initialized = true;

            if (localPoints.Count > ExtensionContractRules.MaxPointsPerModule)
            {
                throw new GuestModuleLoadException(
                    $"Module declares more than {ExtensionContractRules.MaxPointsPerModule} "
                    + "contract extension points.");
            }
            if (localContributions.Count > ExtensionContractRules.MaxContributionsPerModule)
            {
                throw new GuestModuleLoadException(
                    $"Module declares more than {ExtensionContractRules.MaxContributionsPerModule} "
                    + "contract contributions.");
            }

            var points = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (var (rawPoint, operations) in localPoints)
            {
                var point = rawPoint ?? string.Empty;
                if (!ExtensionContractRules.IsValidPointId(new ExtensionPointId(point)))
                {
                    throw new GuestModuleLoadException(
                        $"Module declares an invalid contract point id '{rawPoint}'.");
                }
                if (operations is null
                    || operations.Count == 0
                    || operations.Count > ExtensionContractRules.MaxOperations)
                {
                    throw new GuestModuleLoadException(
                        $"Contract point '{point}' declares an invalid operation list.");
                }
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var operation in operations)
                {
                    if (!ExtensionContractRules.IsValidName(operation) || !seen.Add(operation))
                    {
                        throw new GuestModuleLoadException(
                            $"Contract point '{point}' declares an invalid or duplicate operation id.");
                    }
                }
                if (!points.TryAdd(point, operations.ToArray()))
                {
                    throw new GuestModuleLoadException(
                        $"Contract point '{point}' is declared more than once.");
                }
            }

            var contributions = new Dictionary<string, ExtensionOperationHandler>(StringComparer.Ordinal);
            foreach (var contribution in localContributions)
            {
                if (contribution is null)
                    throw new GuestModuleLoadException("A local contract contribution is missing.");
                var sourcePlugin = new PluginId(contribution.PluginId ?? string.Empty);
                if (!ExtensionContractValidation.IsValidPluginId(sourcePlugin))
                {
                    throw new GuestModuleLoadException(
                        "A local contract contribution has an invalid plugin id.");
                }
                var contributionPoint = contribution.Point ?? string.Empty;
                if (!ExtensionContractRules.IsValidPointId(new ExtensionPointId(contributionPoint)))
                    throw new GuestModuleLoadException("A local contract contribution has an invalid point id.");
                if (!ExtensionContractValidation.IsValidContributionKey(contribution.Key))
                    throw new GuestModuleLoadException("A local contract contribution has an invalid key.");
                if (!ExtensionContractValidation.TryDeriveContributionId(
                        sourcePlugin, contribution.Key, out _, out _))
                {
                    throw new GuestModuleLoadException(
                        "A local contract contribution has an invalid derived contribution id.");
                }
                if (contribution.Handler is null)
                    throw new GuestModuleLoadException("A local contract contribution has no handler.");
                var key = ContributionKey(sourcePlugin.Value, contributionPoint, contribution.Key);
                if (!contributions.TryAdd(key, contribution.Handler))
                {
                    throw new GuestModuleLoadException(
                        $"Contract contribution '{contribution.Key}' on point '{contributionPoint}' "
                        + "is declared more than once by plugin '" + contribution.PluginId + "'.");
                }
                _localContributionCount++;
            }

            _localPoints = points;
            _localContributions = contributions;
        }
    }

    /// <summary>Invokes one local provider contribution handler from the host worker snapshot.</summary>
    internal async ValueTask<ExtensionOperationReply> InvokeLocalOperationAsync(
        GuestExtensionOperationWorkerRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var requestPluginId = new PluginId(request.PluginId ?? string.Empty);
        if (!ExtensionContractValidation.IsValidPluginId(requestPluginId))
        {
            return ExtensionOperationReply.Failure(
                "extension.request-invalid", "The provider plugin id is invalid.");
        }
        var requestPoint = request.Point ?? string.Empty;
        if (!ExtensionContractRules.IsValidPointId(new ExtensionPointId(requestPoint)))
            return ExtensionOperationReply.Failure(
                "extension.request-invalid", "The provider point id is invalid.");
        if (!ExtensionContractValidation.IsValidContributionKey(request.ContributionKey))
            return ExtensionOperationReply.Failure(
                "extension.request-invalid", "The provider contribution key is invalid.");
        if (!ExtensionContractValidation.TryDeriveContributionId(
                requestPluginId, request.ContributionKey, out _, out _))
        {
            return ExtensionOperationReply.Failure(
                "extension.request-invalid", "The provider contribution id is invalid.");
        }
        if (!ExtensionContractRules.IsValidName(request.Operation))
            return ExtensionOperationReply.Failure(
                "extension.operation-unknown", "The operation id is invalid.");

        if (!GuestExtensionPointJson.TryGetStrictBytes(
                request.Request,
                ExtensionContractRules.MaxRequestBytes,
                out var requestBytes,
                out var requestError))
        {
            return ExtensionOperationReply.Failure(
                requestError is not null && requestError.Contains("exceeds", StringComparison.Ordinal)
                    ? "extension.request-too-large"
                    : "extension.request-invalid",
                requestError);
        }
        if (GuestExtensionPointJson.TryParseStrictElement(
                requestBytes, ExtensionContractRules.MaxRequestBytes, out var strictError) is null)
        {
            return ExtensionOperationReply.Failure("extension.request-invalid", strictError);
        }

        Dictionary<string, ExtensionOperationHandler> contributions;
        Dictionary<string, IReadOnlyList<string>> points;
        lock (_initGate)
        {
            contributions = _localContributions;
            points = _localPoints;
        }

        var key = ContributionKey(requestPluginId.Value, requestPoint, request.ContributionKey);
        if (!contributions.TryGetValue(key, out var handler) || handler is null)
        {
            return ExtensionOperationReply.Failure(
                "extension.contribution-unknown",
                $"The module declares no local contribution '{request.ContributionKey}' on point "
                + $"'{requestPoint}' for plugin '{requestPluginId.Value}'.");
        }
        if (points.TryGetValue(requestPoint, out var operations)
            && !operations.Contains(request.Operation, StringComparer.Ordinal))
        {
            return ExtensionOperationReply.Failure(
                "extension.operation-unknown",
                $"Contract point '{requestPoint}' does not declare operation '{request.Operation}'.");
        }

        ExtensionOperationReply? reply;
        try
        {
            reply = await handler(request.Operation, requestBytes, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ExtensionOperationReply.Failure(
                "extension.handler-failed", BoundText(exception.Message));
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
            return ExtensionOperationReply.Failure(code, BoundText(reply.ErrorMessage));
        }
        if (reply.Value.Length > ExtensionContractRules.MaxReplyBytes)
        {
            return ExtensionOperationReply.Failure(
                "extension.reply-too-large",
                $"Operation reply exceeds {ExtensionContractRules.MaxReplyBytes} bytes.");
        }
        if (GuestExtensionPointJson.TryParseStrictElement(
                reply.Value, ExtensionContractRules.MaxReplyBytes, out var replyError) is not { } replyElement
            || replyElement.ValueKind == JsonValueKind.Null)
        {
            return ExtensionOperationReply.Failure(
                "extension.reply-invalid",
                replyError ?? "The operation handler returned a null JSON reply.");
        }
        return ExtensionOperationReply.Success(reply.Value);
    }

    public IExtensionContractPoint Resolve(ExtensionPointId point)
    {
        try
        {
            return Task.Run(() => ResolveCoreAsync(point, CancellationToken.None))
                .GetAwaiter()
                .GetResult();
        }
        catch (GuestHostCallException exception)
        {
            if (exception.ErrorCode == "extension.point-unknown")
                throw new KeyNotFoundException(
                    $"Extension point '{point.Value}' is not declared.", exception);
            throw new GuestRuntimeException(exception.Message, exception);
        }
    }

    public bool TryResolve(
        ExtensionPointId point, [NotNullWhen(true)] out IExtensionContractPoint? resolved)
    {
        try
        {
            resolved = Resolve(point);
            return true;
        }
        catch (KeyNotFoundException)
        {
            resolved = null;
            return false;
        }
    }

    public async ValueTask<ExtensionOperationReply> InvokeAsync(
        ExtensionPointId point,
        string contributionId,
        string operation,
        ReadOnlyMemory<byte> request,
        CancellationToken ct = default)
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
        if (GuestExtensionPointJson.TryParseStrictElement(
                request, ExtensionContractRules.MaxRequestBytes, out var requestError) is not { } requestElement)
        {
            return ExtensionOperationReply.Failure("extension.request-invalid", requestError);
        }
        if (requestElement.ValueKind != JsonValueKind.Object
            && requestElement.ValueKind != JsonValueKind.Array
            && requestElement.ValueKind != JsonValueKind.String
            && requestElement.ValueKind != JsonValueKind.Number
            && requestElement.ValueKind != JsonValueKind.True
            && requestElement.ValueKind != JsonValueKind.False
            && requestElement.ValueKind != JsonValueKind.Null)
        {
            return ExtensionOperationReply.Failure(
                "extension.request-invalid", "Operation request JSON is invalid.");
        }

        var arguments = new GuestExtensionOperationInvocationRequest(
            point.Value,
            contributionId,
            operation,
            requestElement);
        JsonElement? value;
        try
        {
            value = await _caller.CallAsync("extension.invoke", null, arguments, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (GuestHostCallException exception)
        {
            return ExtensionOperationReply.Failure(
                ExtensionContractRules.IsValidName(exception.ErrorCode)
                    ? exception.ErrorCode
                    : "extension.host-failed",
                BoundText(exception.ErrorMessage));
        }
        catch (GuestRuntimeException exception)
        {
            return ExtensionOperationReply.Failure("extension.host-failed", BoundText(exception.Message));
        }

        if (value is null)
        {
            return ExtensionOperationReply.Failure(
                "extension.reply-invalid", "The host returned no operation reply value.");
        }
        if (!GuestExtensionPointJson.TryGetStrictBytes(
                value.Value,
                ExtensionContractRules.MaxReplyBytes,
                out var replyBytes,
                out var replyError))
        {
            return ExtensionOperationReply.Failure(
                replyError is not null && replyError.Contains("exceeds", StringComparison.Ordinal)
                    ? "extension.reply-too-large"
                    : "extension.reply-invalid",
                replyError);
        }
        var resolvedReply = GuestExtensionPointJson.TryParseStrictElement(
            replyBytes, ExtensionContractRules.MaxReplyBytes, out var strictError);
        if (resolvedReply is null || resolvedReply.Value.ValueKind == JsonValueKind.Null)
        {
            return ExtensionOperationReply.Failure(
                "extension.reply-invalid",
                strictError ?? "The host returned a null JSON reply.");
        }
        return ExtensionOperationReply.Success(replyBytes);
    }

    private async Task<IExtensionContractPoint> ResolveCoreAsync(
        ExtensionPointId point, CancellationToken ct)
    {
        if (!ExtensionContractRules.IsValidPointId(point))
        {
            throw new GuestHostCallException(
                "extension.resolve", "extension.request-invalid",
                "The extension point id is not a bounded stable id.");
        }
        var arguments = new GuestExtensionPointResolveRequest(point.Value);
        JsonElement? value;
        value = await _caller.CallAsync("extension.resolve", null, arguments, ct)
            .ConfigureAwait(false);
        if (value is null)
        {
            throw new GuestHostCallException(
                "extension.resolve", "host.invalid-reply", "The host returned no point view.");
        }

        var dto = GuestExtensionPointJson.TryParse<GuestExtensionPointDto>(
            value.Value.GetRawText(),
            GuestHostReplyCodec.MaxReplyBytes,
            out var error);
        if (dto is null)
        {
            throw new GuestHostCallException(
                "extension.resolve", "host.invalid-reply", error ?? "The point view is invalid.");
        }
        return BuildPoint(dto, point);
    }

    private static IExtensionContractPoint BuildPoint(
        GuestExtensionPointDto dto, ExtensionPointId requested)
    {
        if (!string.Equals(dto.Id, requested.Value, StringComparison.Ordinal))
            throw new GuestHostCallException(
                "extension.resolve", "host.invalid-reply",
                "The host point view identity does not match the request.");
        if (dto.Contract is null)
            throw new GuestHostCallException(
                "extension.resolve", "host.invalid-reply", "The host point view has no contract.");
        var contractError = GuestExtensionPointValidation.ValidatePointDescriptor(
            dto.Contract.Point,
            dto.Contract.Id,
            dto.Contract.Version,
            dto.Contract.Digest,
            dto.Operations,
            new ExtensionPointPolicy());
        if (contractError is not null)
        {
            throw new GuestHostCallException(
                "extension.resolve", "host.invalid-reply", contractError);
        }
        if (!string.Equals(dto.Contract.Point, dto.Id, StringComparison.Ordinal))
            throw new GuestHostCallException(
                "extension.resolve", "host.invalid-reply",
                "The host contract point does not match the resolved point.");
        if (!Enum.TryParse<ExtensionPointStatus>(dto.Status, ignoreCase: false, out var status)
            || !Enum.IsDefined(status))
        {
            throw new GuestHostCallException(
                "extension.resolve", "host.invalid-reply", "The host point status is invalid.");
        }
        if (dto.Contributions is null || dto.Verdicts is null)
            throw new GuestHostCallException(
                "extension.resolve", "host.invalid-reply",
                "The host point view is missing a collection.");
        if (dto.Contributions.Count > ExtensionContractRules.MaxContributionsPerPoint)
            throw new GuestHostCallException(
                "extension.resolve", "host.invalid-reply",
                "The host point view declares too many contributions.");
        if (dto.Verdicts.Count > 512)
            throw new GuestHostCallException(
                "extension.resolve", "host.invalid-reply",
                "The host point view declares too many verdicts.");

        var contract = new ExtensionPointContract(
            new ExtensionPointId(dto.Contract.Point),
            dto.Contract.Id,
            dto.Contract.Version,
            dto.Contract.Digest);
        var operations = dto.Operations.ToArray();
        var contributions = new List<ExtensionContractContributionView>(dto.Contributions.Count);
        foreach (var contribution in dto.Contributions)
        {
            if (contribution is null || contribution.Meta is null)
            {
                throw new GuestHostCallException(
                    "extension.resolve", "host.invalid-reply",
                    "The host contribution view is missing fields.");
            }
            var sourcePlugin = new PluginId(contribution.Source ?? string.Empty);
            if (!ExtensionContractValidation.IsValidPluginId(sourcePlugin)
                || !ExtensionContractRules.IsValidName(contribution.ContributionId)
                || !ExtensionContractValidation.IsValidContributionKey(contribution.Meta.Id))
            {
                throw new GuestHostCallException(
                    "extension.resolve", "host.invalid-reply",
                    "The host contribution view has an invalid identity.");
            }
            if (!ExtensionContractValidation.TryDeriveContributionId(
                    sourcePlugin,
                    contribution.Meta.Id!,
                    out var derivedContributionId,
                    out _)
                || !string.Equals(
                    derivedContributionId,
                    contribution.ContributionId,
                    StringComparison.Ordinal))
            {
                throw new GuestHostCallException(
                    "extension.resolve", "host.invalid-reply",
                    "The host contribution view has an invalid identity.");
            }
            if (!ExtensionContractValidation.IsValidDescription(contribution.Meta.Description))
            {
                throw new GuestHostCallException(
                    "extension.resolve", "host.invalid-reply",
                    "The host contribution view has an invalid description.");
            }
            if (!GuestExtensionPointValidation.ValidateDescriptor(
                    contribution.Descriptor, out var descriptorError))
            {
                throw new GuestHostCallException(
                    "extension.resolve", "host.invalid-reply",
                    $"The host contribution view is invalid: {descriptorError}");
            }
            var meta = new ContributionMeta(contribution.Meta.Priority, contribution.Meta.Description)
            {
                Id = contribution.Meta.Id,
            };
            contributions.Add(new ExtensionContractContributionView(
                contribution.ContributionId,
                sourcePlugin,
                meta,
                contribution.Descriptor));
        }

        var verdicts = new List<ContributionStatus>(dto.Verdicts.Count);
        foreach (var verdict in dto.Verdicts)
        {
            if (verdict is null
                || !ExtensionContractRules.IsValidPointId(
                    new ExtensionPointId(verdict.Point ?? string.Empty))
                || !ExtensionContractValidation.IsValidPluginId(
                    new PluginId(verdict.Source ?? string.Empty))
                || (verdict.ContributionId is { } contributionId
                    && !ExtensionContractRules.IsValidName(contributionId))
                || !Enum.TryParse<ContributionVerdict>(
                    verdict.Verdict, ignoreCase: false, out var parsed)
                || !Enum.IsDefined(parsed))
            {
                throw new GuestHostCallException(
                    "extension.resolve", "host.invalid-reply",
                    "The host point verdict view is invalid.");
            }
            verdicts.Add(new ContributionStatus(
                new ExtensionPointId(verdict.Point ?? string.Empty),
                new PluginId(verdict.Source ?? string.Empty),
                parsed,
                verdict.Reason)
            {
                ContributionId = verdict.ContributionId,
                ReasonCode = verdict.ReasonCode,
                ModuleId = verdict.ModuleId,
                ModuleVersion = verdict.ModuleVersion,
            });
        }

        return new GuestContractPoint(dto.Id, contract, operations, contributions, status, verdicts);
    }

    private static string ContributionKey(string pluginId, string point, string key) =>
        string.Concat(pluginId, "\0", point, "\0", key);

    private static string BoundText(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        return value.Length <= 512 ? value : value[..512];
    }

    private sealed class GuestContractPoint : IExtensionContractPoint
    {
        private readonly IReadOnlyList<ExtensionContractContributionView> _contributions;

        internal GuestContractPoint(
            string id,
            ExtensionPointContract contract,
            IReadOnlyList<string> operations,
            IReadOnlyList<ExtensionContractContributionView> contributions,
            ExtensionPointStatus status,
            IReadOnlyList<ContributionStatus> verdicts)
        {
            Id = new ExtensionPointId(id);
            Contract = contract;
            Operations = operations;
            _contributions = contributions;
            Status = status;
            Verdicts = verdicts;
        }

        public ExtensionPointId Id { get; }

        public ExtensionPointContract Contract { get; }

        public IReadOnlyList<string> Operations { get; }

        public IReadOnlyList<ExtensionContractContributionView> Contributions => _contributions;

        public ExtensionPointStatus Status { get; }

        public IReadOnlyList<ContributionStatus> Verdicts { get; }

        public bool TryGetSingle(out ExtensionContractContributionView? only)
        {
            if (_contributions.Count == 1)
            {
                only = _contributions[0];
                return true;
            }
            only = null;
            return false;
        }
    }
}
