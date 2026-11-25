namespace Re.Accounts;

/// <summary>Provisions a local offline identity without exposing a provider registry or a
/// provider-specific account type. A game asks this when a player wants to start with a local
/// name; it never creates an online account.</summary>
public interface IOfflineAccounts
{
    /// <summary>Whether <paramref name="name"/> is a valid offline display name: 3-16 ASCII
    /// letters, digits or underscores.</summary>
    bool IsValidName(string name);

    /// <summary>Creates the named offline account when it does not already exist, selects it for
    /// <paramref name="consumerId"/>, and returns it. The account carries no credential and this
    /// operation never reaches the network.</summary>
    Task<Account> EnsureAsync(
        string name,
        string consumerId = "default",
        CancellationToken ct = default);
}
