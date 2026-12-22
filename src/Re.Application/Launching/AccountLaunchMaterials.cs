using Re.Accounts;

namespace Re.Application.Launching;

/// <summary>Game-neutral request to bind an account's derived session material to one launch.
/// <see cref="AccountId"/> is the launcher-stable account id, <see cref="Capability"/> is the
/// provider capability that derives the values, and <see cref="Placeholders"/> maps each secret
/// material name to the process-boundary placeholder it should occupy. Materials the provider
/// explicitly marks non-secret may be read by the caller as visible facts instead of placeholders.
/// </summary>
public sealed record AccountLaunchMaterialRequest(
    string AccountId,
    string Capability,
    IReadOnlyDictionary<string, string>? Parameters = null,
    IReadOnlyDictionary<string, string>? Placeholders = null);

/// <summary>The result of one account-bound launch: the ordinary launch result plus only the
/// explicitly non-secret material facts. Secret values never appear here.</summary>
public sealed record AccountLaunchResult(
    ApplicationLaunchResult Launch,
    IReadOnlyDictionary<string, string> VisibleValues);

/// <summary>An account material lease adapted to the launch boundary. Secret materials are
/// projected to placeholder handles; visible facts contain only values the provider marked
/// non-secret. Disposing the lease removes every stored material value.</summary>
public sealed class AccountLaunchMaterialLease : IAsyncDisposable
{
    private AccountSessionLease? _lease;

    internal AccountLaunchMaterialLease(
        AccountSessionLease lease,
        IReadOnlyList<LaunchSecretMaterial> materials,
        IReadOnlyDictionary<string, string> visibleValues,
        DateTimeOffset? expiresUtc)
    {
        _lease = lease;
        Materials = materials;
        VisibleValues = visibleValues;
        ExpiresUtc = expiresUtc;
    }

    /// <summary>Provider-owned secret handles mapped to distinct launch placeholders. The values
    /// stay in the provider vault and are resolved only at the process boundary.</summary>
    public IReadOnlyList<LaunchSecretMaterial> Materials { get; }

    /// <summary>Only the materials the provider explicitly marked non-secret, keyed by material
    /// name. These values are safe to show to the requesting module.</summary>
    public IReadOnlyDictionary<string, string> VisibleValues { get; }

    /// <summary>Earliest expiry among the account credential and the provider result.</summary>
    public DateTimeOffset? ExpiresUtc { get; }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        var lease = Interlocked.Exchange(ref _lease, null);
        if (lease is not null)
            await lease.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>Shared game-neutral adapter from an account material lease to launch handles. Every
/// host placement and in-process module uses this mapping so provider material names, secret
/// flags and placeholder validation have one implementation.</summary>
public static class AccountLaunchMaterials
{
    private const int MaxAccountIdLength = 256;
    private const int MaxCapabilityLength = 128;
    private const int MaxParameters = 16;
    private const int MaxParameterKeyLength = 128;
    private const int MaxParameterValueLength = 1024;
    private const int MaxMaterials = 32;
    private const int MaxMaterialNameLength = 128;
    private const int MaxPlaceholderLength = 128;
    private const int MaxVisibleValueLength = 4096;

    /// <summary>Validates request bounds and placeholder uniqueness without touching the broker.
    /// Throws <see cref="ArgumentException"/> for an invalid request.</summary>
    public static void ValidateRequest(AccountLaunchMaterialRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireText(request.AccountId, MaxAccountIdLength, nameof(request.AccountId));
        RequireText(request.Capability, MaxCapabilityLength, nameof(request.Capability));

        if (request.Parameters is { Count: > MaxParameters })
        {
            throw new ArgumentException(
                $"At most {MaxParameters} material parameters are allowed.",
                nameof(request));
        }
        if (request.Parameters is not null)
        {
            foreach (var (key, value) in request.Parameters)
            {
                RequireText(key, MaxParameterKeyLength, "parameter name");
                if (value is null
                    || value.Length > MaxParameterValueLength
                    || HasControl(value))
                {
                    throw new ArgumentException("A material parameter value is invalid.", nameof(request));
                }
            }
        }

        if (request.Placeholders is { Count: > MaxMaterials })
        {
            throw new ArgumentException(
                $"At most {MaxMaterials} material placeholders are allowed.",
                nameof(request));
        }
        if (request.Placeholders is null)
            return;

        var placeholders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, placeholder) in request.Placeholders)
        {
            RequireText(name, MaxMaterialNameLength, "material name");
            if (string.IsNullOrEmpty(placeholder)
                || placeholder.Length > MaxPlaceholderLength
                || HasControl(placeholder)
                || placeholder.Any(char.IsWhiteSpace))
            {
                throw new ArgumentException("A launch placeholder is invalid.", nameof(request));
            }
            if (!placeholders.Add(placeholder))
            {
                throw new ArgumentException(
                    "Launch placeholders must be distinct.",
                    nameof(request));
            }
        }
    }

    /// <summary>Acquires the provider material lease and maps it to launch handles. Secret
    /// materials must each have a placeholder; non-secret materials become visible facts and are
    /// never projected as launch secrets. The returned lease owns the provider lease and
    /// disposes it when the caller disposes the lease or mapping fails.</summary>
    public static async Task<AccountLaunchMaterialLease> AcquireAsync(
        IAccountSessionBroker broker,
        Account account,
        AccountLaunchMaterialRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(broker);
        ArgumentNullException.ThrowIfNull(account);
        ValidateRequest(request);
        if (!string.Equals(account.Id, request.AccountId, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "The account does not match the launch material request.",
                nameof(account));
        }

        var lease = await broker
            .AcquireMaterialAsync(account, request.Capability, request.Parameters, ct)
            .ConfigureAwait(false);
        if (lease is null)
        {
            throw new AccountProviderException(
                "session-incomplete", "The account broker returned no session material.");
        }

        try
        {
            var sourceMaterials = lease.Materials
                ?? throw new AccountProviderException(
                    "session-incomplete", "The account broker returned no session material.");
            if (sourceMaterials.Count > MaxMaterials)
            {
                throw new AccountProviderException(
                    "session-incomplete", "The account broker returned too much session material.");
            }

            var byName = new Dictionary<string, AccountSecretMaterial>(StringComparer.Ordinal);
            foreach (var material in sourceMaterials)
            {
                if (material is null
                    || string.IsNullOrWhiteSpace(material.Name)
                    || material.Name.Length > MaxMaterialNameLength
                    || HasControl(material.Name)
                    || material.Source is null
                    || string.IsNullOrWhiteSpace(material.Reference.Value)
                    || !byName.TryAdd(material.Name, material))
                {
                    throw new AccountProviderException(
                        "session-incomplete",
                        "The account broker returned invalid or duplicate session material.");
                }
            }

            var placeholders = request.Placeholders
                ?? new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var name in placeholders.Keys)
            {
                if (!byName.ContainsKey(name))
                {
                    throw new AccountProviderException(
                        "session-material-missing",
                        $"Session material '{name}' is unavailable.");
                }
            }

            var secrets = new List<LaunchSecretMaterial>();
            var visible = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var material in sourceMaterials)
            {
                if (material.Secret)
                {
                    if (!placeholders.TryGetValue(material.Name, out var placeholder))
                    {
                        throw new AccountProviderException(
                            "session-material-unmapped",
                            $"Session material '{material.Name}' has no launch placeholder.");
                    }
                    secrets.Add(new LaunchSecretMaterial(
                        material.Provider,
                        material.Source,
                        material.Reference,
                        placeholder,
                        material.ExpiryUtc));
                    continue;
                }

                var value = await material.Source.UseAsync(
                        material.Reference,
                        static raw => Task.FromResult(raw),
                        ct)
                    .ConfigureAwait(false);
                if (value is null
                    || value.Length > MaxVisibleValueLength
                    || HasControl(value))
                {
                    throw new AccountProviderException(
                        "session-incomplete",
                        $"Visible session material '{material.Name}' is invalid.");
                }
                visible[material.Name] = value;
            }

            return new AccountLaunchMaterialLease(
                lease,
                secrets,
                visible,
                lease.ExpiresUtc);
        }
        catch
        {
            await lease.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static void RequireText(string? value, int maximum, string label)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > maximum
            || HasControl(value))
        {
            throw new ArgumentException($"The {label} is invalid.", label);
        }
    }

    private static bool HasControl(string value)
    {
        foreach (var character in value)
        {
            if (char.IsControl(character))
                return true;
        }
        return false;
    }
}

/// <summary>Host-owned launch boundary that binds an account's derived material to one launch
/// and disposes the material lease after the launch completes, refuses or throws.</summary>
public interface IAccountLaunchWorkflow
{
    /// <summary>Resolves the account, acquires the requested material lease, launches with the
    /// mapped secret handles and returns only explicitly non-secret visible facts.</summary>
    Task<AccountLaunchResult> LaunchAsync(
        ApplicationLaunchRequest input,
        AccountLaunchMaterialRequest materials,
        CancellationToken ct = default);
}

/// <summary>In-process implementation of <see cref="IAccountLaunchWorkflow"/> over the host
/// account directory, session broker and launch workflow. Guest modules reach the same contract
/// through the host-call proxy; both paths share <see cref="AccountLaunchMaterials"/>.</summary>
public sealed class AccountLaunchWorkflow(
    IAccountDirectory directory,
    IAccountSessionBroker broker,
    ILaunchWorkflow launch) : IAccountLaunchWorkflow
{
    private readonly IAccountDirectory _directory =
        directory ?? throw new ArgumentNullException(nameof(directory));
    private readonly IAccountSessionBroker _broker =
        broker ?? throw new ArgumentNullException(nameof(broker));
    private readonly ILaunchWorkflow _launch =
        launch ?? throw new ArgumentNullException(nameof(launch));

    /// <inheritdoc />
    public async Task<AccountLaunchResult> LaunchAsync(
        ApplicationLaunchRequest input,
        AccountLaunchMaterialRequest materials,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(materials);
        AccountLaunchMaterials.ValidateRequest(materials);
        var account = await _directory.GetAsync(materials.AccountId, ct).ConfigureAwait(false)
            ?? throw new AccountProviderException(
                "account-missing",
                $"Account '{materials.AccountId}' is not available.");
        if (!_broker.Supports(account, materials.Capability))
        {
            throw new AccountProviderException(
                "capability-unavailable",
                $"The account provider does not derive '{materials.Capability}' material.");
        }

        await using var lease = await AccountLaunchMaterials
            .AcquireAsync(_broker, account, materials, ct)
            .ConfigureAwait(false);
        var result = await _launch.LaunchAsync(input, lease.Materials, ct).ConfigureAwait(false);
        return new AccountLaunchResult(result, lease.VisibleValues);
    }
}
