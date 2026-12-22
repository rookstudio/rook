using System.Text.Json;
using Re.Abi;

namespace Re.Sample.ExternalModule;

/// <summary>The sample's generic contract extension point. It uses only the public contracts
/// carried by <c>Re.Module.Contracts</c>: an opaque point declaration plus a bounded strict JSON
/// operation handler, with no host or CLI reference.</summary>
public static class ExternalContract
{
    /// <summary>Stable point id; the version suffix is part of the contract.</summary>
    public static readonly ExtensionPointId Id = new("external/example@1");

    /// <summary>The versioned contract this point serves.</summary>
    public static readonly ExtensionPointContract Contract = new(
        Id,
        "external/example-contract@1",
        Version: 1,
        Digest: null);

    /// <summary>The example operation that echoes one strict JSON object back.</summary>
    public const string EchoOperation = "echo";

    /// <summary>The bounded operation set this point exposes.</summary>
    public static readonly IReadOnlyList<string> Operations = [EchoOperation];

    /// <summary>The declaration the plugin registers for this point.</summary>
    public static ExtensionPointContractDeclaration Declaration => new(Contract, Operations);

    /// <summary>Multiple providers in priority order; unsigned so third-party packages can
    /// contribute. Every operation crosses as bounded strict JSON.</summary>
    public static readonly ExtensionPointPolicy Policy = new(
        Cardinality.Many,
        Ordering.Priority,
        OnConflict.AllHonored,
        MinimumTrust: TrustLevel.Unsigned,
        Wire: WireMode.Serializable);

    /// <summary>The strict JSON object descriptor this contribution advertises.</summary>
    public const string Descriptor = "{\"name\":\"re.sample.external\",\"kind\":\"example\"}";

    private static readonly JsonDocumentOptions StrictJson = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 32,
    };

    /// <summary>Handles one declared operation with bounded strict JSON.</summary>
    public static ValueTask<ExtensionOperationReply> HandleAsync(
        string operation,
        ReadOnlyMemory<byte> request,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!string.Equals(operation, EchoOperation, StringComparison.Ordinal))
        {
            return ValueTask.FromResult(ExtensionOperationReply.Failure(
                "external.operation-unknown",
                "The operation is not declared by this contract."));
        }
        if (request.Length > ExtensionContractRules.MaxRequestBytes)
        {
            return ValueTask.FromResult(ExtensionOperationReply.Failure(
                "external.request-too-large",
                "The request exceeds the contract byte budget."));
        }
        try
        {
            using var document = JsonDocument.Parse(request, StrictJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return ValueTask.FromResult(ExtensionOperationReply.Failure(
                    "external.request-invalid",
                    "The request must be a JSON object."));
            }
        }
        catch (JsonException)
        {
            return ValueTask.FromResult(ExtensionOperationReply.Failure(
                "external.request-invalid",
                "The request is not valid strict JSON."));
        }
        return ValueTask.FromResult(ExtensionOperationReply.Success(request));
    }
}
