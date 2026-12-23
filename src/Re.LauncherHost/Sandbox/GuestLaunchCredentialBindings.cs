using Re.Abi;
using Re.Module.Sdk;

namespace Re.LauncherHost;

/// <summary>Host-resolved launch or tool credential binding for one admitted guest module. The
/// secret value is resolved from host configuration only and never enters the guest bootstrap,
/// configuration, environment, request JSON, logs or replies.</summary>
internal sealed record GuestLaunchCredentialBinding(
    string Name,
    string Usage,
    string Placeholder,
    string? Value,
    bool Optional)
{
    /// <summary>Omits the resolved secret value from diagnostics.</summary>
    public override string ToString() =>
        $"{nameof(GuestLaunchCredentialBinding)} {{ Name = {Name}, Usage = {Usage}, Placeholder = {Placeholder}, Optional = {Optional} }}";
}

/// <summary>Resolves declared <c>sandbox.grants.json</c> <c>usage: launch</c> and
/// <c>usage: tool</c> credential grants into host-held bindings using only the module manifest's
/// declared setting names and host configuration. Missing required settings, non-secret-looking
/// setting names, invalid or repeated placeholders and unknown origins fail closed at module
/// session creation.</summary>
internal static class GuestLaunchCredentialBindings
{
    private const int MaxSecretValueLength = 4096;

    internal static IReadOnlyList<GuestLaunchCredentialBinding> Resolve(
        ModuleSandboxGrants grants,
        IReadOnlySet<string> declaredSettings,
        IReadOnlyDictionary<string, string> configuration)
    {
        ArgumentNullException.ThrowIfNull(grants);
        ArgumentNullException.ThrowIfNull(declaredSettings);
        ArgumentNullException.ThrowIfNull(configuration);

        List<GuestLaunchCredentialBinding>? resolved = null;
        HashSet<string>? placeholders = null;
        var origins = grants.Origins
            .Where(origin => !string.IsNullOrWhiteSpace(origin.Name))
            .Select(origin => origin.Name)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var grant in grants.Credentials)
        {
            if (!string.Equals(grant.Usage, "launch", StringComparison.Ordinal)
                && !string.Equals(grant.Usage, "tool", StringComparison.Ordinal))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(grant.Setting)
                || !declaredSettings.Contains(grant.Setting))
            {
                throw new InvalidOperationException(
                    $"Credential grant '{grant.Name}' references a host setting its manifest does not declare.");
            }

            var setting = grant.Setting;
            if (!SandboxCredentialGrant.IsValidSettingName(setting))
            {
                throw new InvalidOperationException(
                    $"Credential grant '{grant.Name}' references an invalid host setting name.");
            }
            if (!SandboxCredentialGrant.IsSecretSettingName(setting))
            {
                throw new InvalidOperationException(
                    $"Credential grant '{grant.Name}' must bind a secret-looking host setting.");
            }
            if (!SandboxCredentialGrant.IsValidPlaceholder(grant.Placeholder))
            {
                throw new InvalidOperationException(
                    $"Credential grant '{grant.Name}' has an invalid launch placeholder.");
            }
            if (grant.Origins is null
                || grant.Origins.Count is < 1 or > 8
                || grant.Origins.Any(origin => !origins.Contains(origin)))
            {
                throw new InvalidOperationException(
                    $"Credential grant '{grant.Name}' references an unknown origin.");
            }

            placeholders ??= new HashSet<string>(StringComparer.Ordinal);
            if (!placeholders.Add(grant.Placeholder!))
            {
                throw new InvalidOperationException(
                    "Credential grants must declare distinct placeholders.");
            }

            if (!configuration.TryGetValue(setting, out var value)
                || string.IsNullOrWhiteSpace(value))
            {
                if (grant.Optional)
                    continue;
                throw new InvalidOperationException(
                    $"Credential grant '{grant.Name}' requires the host setting '{setting}'.");
            }
            if (value.Length > MaxSecretValueLength || value.Any(char.IsControl))
            {
                throw new InvalidOperationException(
                    $"The host value for credential grant '{grant.Name}' is invalid.");
            }

            resolved ??= [];
            resolved.Add(new GuestLaunchCredentialBinding(
                grant.Name,
                grant.Usage,
                grant.Placeholder!,
                value,
                grant.Optional));
        }

        return resolved ?? [];
    }

    internal static SecretRef ReferenceFor(GuestLaunchCredentialBinding binding) =>
        new($"sandbox-credential/{binding.Usage}/{binding.Name}");
}

/// <summary>Read-only host-held vault over resolved guest credential values. Launch materials
/// mint operation aliases over these references; values never cross into the guest process.</summary>
internal sealed class GuestCredentialVault : ISecretVault
{
    private readonly IReadOnlyDictionary<SecretRef, string> _values;

    internal GuestCredentialVault(IReadOnlyDictionary<SecretRef, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        _values = new Dictionary<SecretRef, string>(values);
    }

    public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default) =>
        Task.FromException<SecretRef>(ReadOnly());

    public Task<T> UseAsync<T>(
        SecretRef reference,
        Func<string, Task<T>> use,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(use);
        ct.ThrowIfCancellationRequested();
        if (!_values.TryGetValue(reference, out var value))
        {
            return Task.FromException<T>(
                new InvalidOperationException(
                    "The host credential value is unavailable for this operation."));
        }
        return use(value);
    }

    public Task DeleteAsync(SecretRef reference, CancellationToken ct = default) =>
        Task.FromException(ReadOnly());

    private static InvalidOperationException ReadOnly() =>
        new("The host credential vault is read-only.");
}
