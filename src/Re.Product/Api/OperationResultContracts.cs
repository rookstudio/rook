using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Re.Product.Api;

/// <summary>Stable identity of one typed terminal result contract. The ledger stores the canonical
/// result payload once beside this identity; transport layers serialize the typed value inline
/// through their closed source-generated codecs instead of carrying a JSON blob.</summary>
public sealed record OperationResultContract(string Id, string? SchemaDigest = null);

/// <summary>Closed registry of first-party terminal result contracts over
/// <see cref="ApplicationApiJsonContext"/>. Every lookup is source-generated metadata; an
/// unregistered or unserializable result fails closed with a typed error rather than a silent null.</summary>
public static class OperationResultContracts
{
    private const string Prefix = "re.application.result.";

    /// <summary>Maximum UTF-8 bytes of one canonical terminal result payload.</summary>
    internal const int MaxTerminalResultBytes = 1024 * 1024;

    private static readonly Dictionary<Type, OperationResultContract> ByType = new()
    {
        [typeof(GameTarget)] = new(Prefix + "game-target"),
        [typeof(GameTargetCheckpoint)] = new(Prefix + "game-target-checkpoint"),
        [typeof(GameTargetCheckpointRestore)] = new(Prefix + "game-target-checkpoint-restore"),
        [typeof(LaunchOutcome)] = new(Prefix + "launch-outcome"),
        [typeof(ContentApplyOutcome)] = new(Prefix + "content-apply-outcome"),
        [typeof(ContentDeploymentResult)] = new(Prefix + "content-deployment-result"),
        [typeof(ContentDeploymentIngestResult)] = new(Prefix + "content-deployment-ingest-result"),
        [typeof(ContentPackResult)] = new(Prefix + "content-pack-result"),
        [typeof(ContentUpdateResult)] = new(Prefix + "content-update-result"),
        [typeof(ContentUpdateCheckOutcome)] = new(Prefix + "content-update-check-outcome"),
        [typeof(AccountLoginOutcome)] = new(Prefix + "account-login-outcome"),
        [typeof(AccountRefreshOutcome)] = new(Prefix + "account-refresh-outcome"),
        [typeof(AccountRemoveOutcome)] = new(Prefix + "account-remove-outcome"),
        [typeof(ModuleInstallOutcome)] = new(Prefix + "module-install-outcome"),
        [typeof(ModuleUnsandboxedOutcome)] = new(Prefix + "module-unsandboxed-outcome"),
        [typeof(int)] = new(Prefix + "int32"),
        [typeof(long)] = new(Prefix + "int64"),
        [typeof(bool)] = new(Prefix + "boolean"),
        [typeof(string)] = new(Prefix + "string"),
    };

    private static readonly Dictionary<string, Type> ById = BuildById();

    /// <summary>Every first-party result contract known to this build.</summary>
    public static IReadOnlyCollection<OperationResultContract> All => ByType.Values;

    /// <summary>Looks up the stable contract for one registered terminal result type.</summary>
    public static bool TryGet(Type resultType, out OperationResultContract contract)
    {
        ArgumentNullException.ThrowIfNull(resultType);
        return ByType.TryGetValue(resultType, out contract!);
    }

    /// <summary>Returns the stable contract for one terminal result type. Only registry members
    /// have a contract; an unregistered type is a programming/API error and never gets a synthetic
    /// identity.</summary>
    public static OperationResultContract For(Type resultType)
    {
        ArgumentNullException.ThrowIfNull(resultType);
        if (ByType.TryGetValue(resultType, out var contract))
            return contract;
        throw new ArgumentException(
            $"Result type '{resultType.FullName ?? resultType.Name}' is not a registered "
            + "operation result contract.",
            nameof(resultType));
    }

    /// <summary>Resolves a contract identity back to its first-party CLR type only when the
    /// contract matches the registered identity exactly.</summary>
    public static bool TryResolveType(OperationResultContract contract, out Type resultType)
    {
        ArgumentNullException.ThrowIfNull(contract);
        if (ById.TryGetValue(contract.Id, out var found)
            && ByType.TryGetValue(found, out var expected)
            && expected == contract)
        {
            resultType = found;
            return true;
        }
        resultType = null!;
        return false;
    }

    /// <summary>Serializes a terminal result once through the source-generated JSON metadata. A
    /// type that is not in the closed registry, lacks metadata or fails serialization returns a
    /// typed error and no payload.</summary>
    public static bool TrySerialize(
        object? value,
        Type declaredType,
        out string? payload,
        out ApiError? error)
    {
        ArgumentNullException.ThrowIfNull(declaredType);
        payload = null;
        error = null;
        if (!ByType.ContainsKey(declaredType))
        {
            error = Unserializable(
                declaredType, "The result type is not a registered operation result contract.");
            return false;
        }
        if (value is null)
            return true;
        // Known product results are redacted once more before the canonical ledger copy, so a
        // workflow that forgot to redact one field can never persist a secret-shaped value.
        value = value switch
        {
            LaunchOutcome launch => ApiRedaction.Redact(launch),
            _ => value,
        };
        var info = ApplicationApiJsonContext.Default.GetTypeInfo(declaredType);
        if (info is null)
        {
            error = Unserializable(declaredType, "The result type has no source-generated JSON metadata.");
            return false;
        }
        try
        {
            var serialized = JsonSerializer.Serialize(value, info);
            if (System.Text.Encoding.UTF8.GetByteCount(serialized) > MaxTerminalResultBytes)
            {
                error = Unserializable(
                    declaredType,
                    $"The terminal result payload exceeds the {MaxTerminalResultBytes} byte bound.");
                return false;
            }
            payload = serialized;
            return true;
        }
        catch (Exception exception)
            when (exception is NotSupportedException or InvalidOperationException or JsonException)
        {
            error = Unserializable(declaredType, exception.Message);
            return false;
        }
    }

    /// <summary>Deserializes a stored terminal payload directly to <typeparamref name="T"/>.
    /// Contract membership and identity are validated before the null-payload shortcut: an
    /// unknown, unregistered or mismatched contract yields <c>operation.result-unsupported</c>
    /// even when the payload is null; a malformed payload yields
    /// <c>operation.result-unserializable</c>.</summary>
    public static bool TryDeserialize<T>(
        string? payload,
        OperationResultContract? contract,
        out T? value,
        out ApiError? error)
    {
        value = default;
        error = null;
        if (!ByType.TryGetValue(typeof(T), out var expected))
        {
            error = new ApiError(
                ApiErrorCodes.OperationResultUnsupported,
                "The terminal result type is not a registered operation result contract.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["resultType"] = typeof(T).Name,
                    ["actualContract"] = contract?.Id ?? string.Empty,
                });
            return false;
        }
        if (contract is null || !expected.Equals(contract))
        {
            error = new ApiError(
                ApiErrorCodes.OperationResultUnsupported,
                "The terminal result contract is unknown to this consumer.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["expectedContract"] = expected.Id,
                    ["actualContract"] = contract?.Id ?? string.Empty,
                });
            return false;
        }
        var info = ApplicationApiJsonContext.Default.GetTypeInfo(typeof(T));
        if (info is null)
        {
            error = new ApiError(
                ApiErrorCodes.OperationResultUnsupported,
                "The terminal result type has no source-generated JSON metadata.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["contract"] = expected.Id,
                });
            return false;
        }
        if (payload is null)
            return true;
        try
        {
            value = (T?)JsonSerializer.Deserialize(payload, info);
            return true;
        }
        catch (Exception exception)
            when (exception is NotSupportedException or InvalidOperationException or JsonException)
        {
            error = new ApiError(
                ApiErrorCodes.OperationResultUnserializable,
                "The stored terminal result payload could not be decoded.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["contract"] = expected.Id,
                    ["reason"] = ApiRedaction.RedactText(exception.Message),
                });
            return false;
        }
    }

    private static ApiError Unserializable(Type declaredType, string reason) =>
        new(
            ApiErrorCodes.OperationResultUnserializable,
            "The typed operation result could not be serialized for terminal-event replay.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["resultType"] = declaredType.Name,
                ["reason"] = ApiRedaction.RedactText(reason),
            });

    private static Dictionary<string, Type> BuildById()
    {
        var map = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach (var pair in ByType)
            map[pair.Value.Id] = pair.Key;
        return map;
    }
}
