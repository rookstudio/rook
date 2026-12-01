namespace Re.Accounts;

/// <summary>Presents a provider's safe device-code challenge to the person signing in.</summary>
public delegate Task AccountChallengePresenter(
    string code,
    string uri,
    CancellationToken ct);

/// <summary>One login attempt. A provider may use <see cref="Name"/> only when its identity is
/// local; online providers reject it in the account surface.</summary>
public sealed record AccountLoginRequest(
    AccountChallengePresenter PresentChallenge,
    string? Name = null);

/// <summary>The provider-neutral result of a login or refresh. The launcher derives the account id
/// from <see cref="ProviderAccountId"/> unless an existing account has the same provider and
/// display name.</summary>
public sealed record AccountDraft(
    string ProviderAccountId,
    string DisplayName,
    string? ProfileId = null,
    IReadOnlyDictionary<string, string>? Profiles = null,
    DateTimeOffset? ExpiryUtc = null);

/// <summary>A provider login result before the account module stores any credential.</summary>
public sealed record AccountLoginResult(
    AccountDraft Draft,
    AccountCredential? Credential = null);

/// <summary>A provider refusal with a stable, non-secret diagnostic code. The account surface
/// namespaces the code by provider and exposes the message; it never inspects provider types.</summary>
public sealed class AccountProviderException(string code, string message, Exception? inner = null)
    : Exception(message, inner)
{
    /// <summary>Stable provider-local diagnostic code, for example <c>authentication-failed</c>.</summary>
    public string Code { get; } = code;
}

/// <summary>Implemented by an optional startup module that can authenticate one provider.</summary>
public interface IAccountProvider
{
    /// <summary>Stable provider identifier persisted in account records.</summary>
    string Id { get; }

    /// <summary>Human name shown in account selection and diagnostics.</summary>
    string DisplayName { get; }

    /// <summary>Capabilities this provider can issue, such as a game session kind.</summary>
    IReadOnlyCollection<string> Capabilities { get; }

    /// <summary>Runs a login flow. The provider may present a device-code challenge through the
    /// request callback and must not return partial credentials on failure.</summary>
    Task<AccountLoginResult> LoginAsync(
        AccountLoginRequest request,
        CancellationToken ct = default);

    /// <summary>Exchanges the stored credential for a fresh account and credential.</summary>
    Task<AccountLoginResult> RefreshAsync(
        Account account,
        AccountCredential current,
        CancellationToken ct = default);
}
