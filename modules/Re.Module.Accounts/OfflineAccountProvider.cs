using Re.Accounts;

namespace Re.Module.Accounts;

/// <summary>The always-present local identity. It carries no credential, and each game derives its
/// own local profile from the display name.</summary>
internal sealed class OfflineAccountProvider : IAccountProvider
{
    /// <inheritdoc />
    public string Id => AccountProviders.Offline;

    /// <inheritdoc />
    public string DisplayName => "Offline";

    /// <inheritdoc />
    public IReadOnlyCollection<string> Capabilities => [];

    /// <inheritdoc />
    public Task<AccountLoginResult> LoginAsync(
        AccountLoginRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsValidName(request.Name))
        {
            throw new AccountProviderException(
                "invalid-name",
                "Offline name must contain 3-16 ASCII letters, digits, or underscores.");
        }

        return Task.FromResult(new AccountLoginResult(
            new AccountDraft(request.Name!, request.Name!)));
    }

    /// <inheritdoc />
    public Task<AccountLoginResult> RefreshAsync(
        Account account,
        AccountCredential current,
        CancellationToken ct = default) =>
        Task.FromException<AccountLoginResult>(
            new AccountProviderException(
                "refresh-unavailable", "An offline account has no credential to refresh."));

    /// <summary>The single offline-name rule, shared with the neutral provisioner so validation
    /// cannot drift from what the provider accepts.</summary>
    internal static bool IsValidName(string? name) =>
        name is { Length: >= 3 and <= 16 }
        && name.All(character => character is >= 'A' and <= 'Z'
            or >= 'a' and <= 'z'
            or >= '0' and <= '9'
            or '_');
}
