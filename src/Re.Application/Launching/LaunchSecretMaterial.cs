using Re.Abi;

namespace Re.Application.Launching;

/// <summary>Provider-owned credential material projected into one operation-scoped launch alias.
/// The source vault stays with the provider; only the alias and placeholder cross the launch
/// boundary.</summary>
public sealed record LaunchSecretMaterial(
    PluginId Provider,
    ISecretVault Source,
    SecretRef Reference,
    string Placeholder,
    DateTimeOffset? ExpiryUtc = null);
