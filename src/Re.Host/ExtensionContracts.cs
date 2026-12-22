using System.Text;
using System.Text.Json;
using Re.Abi;

namespace Re.Host;

/// <summary>Strict validation shared by the broker for contract declarations, contribution
/// descriptors and bounded JSON operation payloads. The broker never interprets the payload
/// contents; it only enforces strict JSON shape and the declared byte bounds.</summary>
internal static class ExtensionContractValidation
{
    private const int MaxJsonDepth = 32;

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = MaxJsonDepth,
    };

    internal static bool ValidateDeclaration(
        ExtensionPointContractDeclaration? declaration, out string reason)
    {
        if (declaration?.Contract is not { } contract)
        {
            reason = "contract declaration is missing";
            return false;
        }
        if (!ExtensionContractRules.IsValidPointId(contract.Point))
        {
            reason = $"extension point id '{contract.Point.Value}' is not a bounded stable id";
            return false;
        }
        if (!ExtensionContractRules.IsValidName(contract.Id))
        {
            reason = $"contract id '{contract.Id}' is not a bounded stable name";
            return false;
        }
        if (contract.Version <= 0)
        {
            reason = $"contract '{contract.Id}' version must be positive";
            return false;
        }
        if (!ExtensionContractRules.IsValidDigest(contract.Digest))
        {
            reason = $"contract '{contract.Id}' digest is not a bounded token";
            return false;
        }
        if (declaration.Operations is null
            || declaration.Operations.Count == 0
            || declaration.Operations.Count > ExtensionContractRules.MaxOperations)
        {
            reason = $"contract point '{contract.Point.Value}' must declare between 1 and "
                + $"{ExtensionContractRules.MaxOperations} operations";
            return false;
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in declaration.Operations)
        {
            if (!ExtensionContractRules.IsValidName(operation))
            {
                reason = $"contract point '{contract.Point.Value}' declares an invalid operation id";
                return false;
            }
            if (!seen.Add(operation))
            {
                reason = $"contract point '{contract.Point.Value}' declares operation '{operation}' "
                    + "more than once";
                return false;
            }
        }
        reason = string.Empty;
        return true;
    }

    internal static bool TryValidateContribution(
        ExtensionContractContribution? contribution,
        ContributionMeta meta,
        PluginId source,
        out string contributionId,
        out string reasonCode,
        out string reason)
    {
        contributionId = string.Empty;
        if (contribution is null)
        {
            reasonCode = "contract-invalid";
            reason = "contract contribution is missing";
            return false;
        }
        if (!ExtensionContractRules.IsValidName(meta.Id))
        {
            reasonCode = "contract-id";
            reason = "contract contribution requires a bounded stable contribution key in metadata id";
            return false;
        }
        if (contribution.Handler is null)
        {
            reasonCode = "contract-handler";
            reason = $"contract contribution '{meta.Id}' has no operation handler";
            return false;
        }
        if (!IsStrictJsonObject(contribution.Descriptor, ExtensionContractRules.MaxDescriptorBytes,
                out var descriptorError))
        {
            reasonCode = "contract-descriptor";
            reason = $"contract contribution '{meta.Id}' descriptor is invalid: {descriptorError}";
            return false;
        }
        contributionId = ExtensionContractRules.ContributionId(source, meta.Id!);
        reasonCode = string.Empty;
        reason = string.Empty;
        return true;
    }

    internal static bool IsStrictJsonObject(string? text, int maxBytes, out string? error)
    {
        if (string.IsNullOrEmpty(text))
        {
            error = "JSON is empty";
            return false;
        }
        byte[] bytes;
        try
        {
            var count = Encoding.UTF8.GetByteCount(text);
            if (count > maxBytes)
            {
                error = $"JSON exceeds {maxBytes} bytes";
                return false;
            }
            bytes = Encoding.UTF8.GetBytes(text);
        }
        catch (EncoderFallbackException)
        {
            error = "JSON is not valid UTF-8";
            return false;
        }
        if (!IsStrictJson(bytes, maxBytes, out error))
            return false;
        try
        {
            using var document = JsonDocument.Parse(bytes, DocumentOptions);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "JSON must be an object";
                return false;
            }
        }
        catch (JsonException)
        {
            error = "JSON is invalid";
            return false;
        }
        error = null;
        return true;
    }

    internal static bool IsStrictJson(ReadOnlyMemory<byte> bytes, int maxBytes, out string? error)
    {
        if (bytes.IsEmpty)
        {
            error = "JSON is empty";
            return false;
        }
        if (bytes.Length > maxBytes)
        {
            error = $"JSON exceeds {maxBytes} bytes";
            return false;
        }
        try
        {
            using var document = JsonDocument.Parse(bytes, DocumentOptions);
            if (HasDuplicateProperty(document.RootElement))
            {
                error = "JSON contains a duplicate property";
                return false;
            }
        }
        catch (JsonException)
        {
            error = "JSON is not valid strict UTF-8 JSON";
            return false;
        }
        error = null;
        return true;
    }

    internal static bool IsStrictJsonReply(ReadOnlyMemory<byte> bytes, int maxBytes, out string? error)
    {
        if (!IsStrictJson(bytes, maxBytes, out error))
            return false;
        try
        {
            using var document = JsonDocument.Parse(bytes, DocumentOptions);
            if (document.RootElement.ValueKind == JsonValueKind.Null)
            {
                error = "JSON null is not a contract reply value";
                return false;
            }
        }
        catch (JsonException)
        {
            error = "JSON is not valid strict UTF-8 JSON";
            return false;
        }
        error = null;
        return true;
    }

    internal static bool HasDuplicateProperty(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!seen.Add(property.Name) || HasDuplicateProperty(property.Value))
                    return true;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                if (HasDuplicateProperty(item))
                    return true;
            }
        }
        return false;
    }
}

/// <summary>Live, resolved view of a contract extension point.</summary>
internal sealed class LiveContractExtensionPoint : IExtensionContractPoint
{
    private readonly ExtensionPointState _state;

    public LiveContractExtensionPoint(ExtensionPointState state) => _state = state;

    public ExtensionPointId Id => _state.Id;

    public ExtensionPointContract Contract =>
        _state.Contract
        ?? throw new InvalidOperationException(
            $"Extension point '{_state.Id.Value}' is not a contract extension point.");

    public IReadOnlyList<string> Operations => _state.Operations;

    public IReadOnlyList<ExtensionContractContributionView> Contributions
    {
        get
        {
            var result = new List<ExtensionContractContributionView>(
                _state.StaticEntries.Count + _state.DynamicEntries.Count);
            foreach (var entry in _state.StaticEntries.Concat(_state.DynamicEntries))
            {
                if (TryToView(entry) is { } view)
                    result.Add(view);
            }
            return result;
        }
    }

    public ExtensionPointStatus Status => _state.Status;

    public IReadOnlyList<ContributionStatus> Verdicts => _state.Verdicts;

    public bool TryGetSingle(out ExtensionContractContributionView? only)
    {
        var all = _state.StaticEntries.Concat(_state.DynamicEntries)
            .Select(TryToView)
            .Where(view => view is not null)
            .ToList();
        if (all.Count == 1)
        {
            only = all[0];
            return true;
        }
        only = null;
        return false;
    }

    internal static ExtensionContractContributionView? TryToView(ContributionEntry entry)
    {
        if (entry.Boxed is not Contribution<ExtensionContractContribution> contribution)
            return null;
        var key = contribution.Meta.Id;
        var contributionId = entry.ContributionId
            ?? (string.IsNullOrEmpty(key)
                ? string.Empty
                : ExtensionContractRules.ContributionId(contribution.Source, key));
        return new ExtensionContractContributionView(
            contributionId,
            contribution.Source,
            contribution.Meta,
            contribution.Value.Descriptor);
    }
}
