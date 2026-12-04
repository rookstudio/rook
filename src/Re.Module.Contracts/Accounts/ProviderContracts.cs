namespace Re.Accounts;

/// <summary>Presents a provider's safe device-code challenge to the person signing in.</summary>
public delegate Task AccountChallengePresenter(
    string code,
    string uri,
    CancellationToken ct);

/// <summary>What a provider needs from the person signing in. The account surface owns the
/// prompts and the transport; a provider only names the fields it needs and never touches a
/// terminal or environment variable.</summary>
public sealed record AccountCredentialRequest(
    string ProviderId,
    string? DefaultUsername = null,
    bool RequiresUsername = true,
    bool RequiresPassword = true,
    bool RequiresTotp = false,
    string? Message = null);

/// <summary>The values a person supplied for one credential prompt. A provider validates them;
/// the account module does not interpret provider-specific rules.</summary>
public sealed record AccountCredentialInput(
    string Username,
    string Password,
    string? Totp = null);

/// <summary>Asks a person for provider credentials. Returning null means the person cancelled;
/// the provider must not fall back to an implicit identity.</summary>
public delegate Task<AccountCredentialInput?> AccountCredentialPrompt(
    AccountCredentialRequest request,
    CancellationToken ct);

/// <summary>Asks for one secret value a provider discovered it needs after a first attempt, such
/// as a one-time code returned by an authentication challenge. Returning null means cancellation.</summary>
public delegate Task<string?> AccountSecretPrompt(
    string label,
    string? hint,
    CancellationToken ct);

/// <summary>One login attempt. A provider may use <see cref="Name"/> only when its identity is
/// local; online providers reject it in the account surface. <see cref="AskCredentials"/> is the
/// provider-neutral interactive path for username/password/TFA providers.</summary>
public sealed record AccountLoginRequest(
    AccountChallengePresenter PresentChallenge,
    string? Name = null)
{
    /// <summary>Interactive credential prompt supplied by the account surface, or null when the
    /// caller has no prompt channel. A provider that needs credentials must refuse rather than
    /// read a process-wide environment variable when this is null.</summary>
    public AccountCredentialPrompt? AskCredentials { get; init; }

    /// <summary>Asks for a secret discovered during the login exchange (for example a TOTP code
    /// after the provider reports that one is required). Null when the caller has no channel.</summary>
    public AccountSecretPrompt? AskSecret { get; init; }
}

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
