namespace Re.Accounts;

/// <summary>The shape of an interactive account challenge. A challenge is a protocol fact, not a
/// pair of strings: the account surface decides how to present it and the provider never touches a
/// terminal.</summary>
public enum AccountChallengeKind
{
    /// <summary>Show a one-time code and a verification URI.</summary>
    DeviceCode,
    /// <summary>Open a browser URI and wait for the provider's callback.</summary>
    BrowserUri,
    /// <summary>Ask for username/password/TFA through <see cref="AccountLoginRequest.AskCredentials"/>.</summary>
    Credentials,
    /// <summary>Ask for an API key through <see cref="AccountLoginRequest.AskSecret"/>.</summary>
    ApiKey,
    /// <summary>The provider needs no interactive challenge.</summary>
    None,
}

/// <summary>One safe, provider-neutral sign-in challenge. It carries only what the account surface
/// must display; credentials and API-key values travel through the dedicated prompt delegates and
/// never through this record.</summary>
public sealed record AccountChallenge(
    AccountChallengeKind Kind,
    string? Code = null,
    string? Uri = null,
    string? Label = null,
    string? Hint = null)
{
    /// <summary>Shows a device code and its verification URI.</summary>
    public static AccountChallenge DeviceCode(string code, string uri, string? hint = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(uri);
        return new AccountChallenge(AccountChallengeKind.DeviceCode, code, uri, Hint: hint);
    }

    /// <summary>Opens a browser authorization URI. No code is shown to the person.</summary>
    public static AccountChallenge Browser(string uri, string? hint = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uri);
        return new AccountChallenge(AccountChallengeKind.BrowserUri, Uri: uri, Hint: hint);
    }

    /// <summary>Asks for provider credentials through <see cref="AccountLoginRequest.AskCredentials"/>.</summary>
    public static AccountChallenge Credentials(string? message = null) =>
        new(AccountChallengeKind.Credentials, Hint: message);

    /// <summary>Asks for an API key through <see cref="AccountLoginRequest.AskSecret"/>.</summary>
    public static AccountChallenge ApiKey(string label, string? hint = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        return new AccountChallenge(AccountChallengeKind.ApiKey, Label: label, Hint: hint);
    }

    /// <summary>No interactive challenge is needed.</summary>
    public static AccountChallenge None() => new(AccountChallengeKind.None);
}

/// <summary>Presents one typed challenge to the person signing in.</summary>
public delegate Task AccountChallengeHandler(
    AccountChallenge challenge,
    CancellationToken ct);

/// <summary>Legacy three-string challenge callback. New providers must use
/// <see cref="AccountChallengeHandler"/>; this overload keeps a pre-typed provider source-compatible
/// while the host maps it to <see cref="AccountChallenge.Browser"/> or
/// <see cref="AccountChallenge.DeviceCode"/>.</summary>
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
/// as a one-time code returned by an authentication challenge or an API key. Returning null means
/// cancellation.</summary>
public delegate Task<string?> AccountSecretPrompt(
    string label,
    string? hint,
    CancellationToken ct);

/// <summary>One login attempt. A provider may use <see cref="Name"/> only when its identity is
/// local; online providers reject it in the account surface. <see cref="AskCredentials"/> is the
/// provider-neutral interactive path for username/password/TFA providers.</summary>
public sealed record AccountLoginRequest(
    AccountChallengeHandler PresentChallenge,
    string? Name = null)
{
    /// <summary>Source-compatibility constructor for providers written against the old flat
    /// challenge callback. The literal code <c>browser</c> maps to
    /// <see cref="AccountChallenge.Browser"/>; every other code maps to
    /// <see cref="AccountChallenge.DeviceCode"/>.</summary>
    public AccountLoginRequest(
        AccountChallengePresenter PresentChallenge,
        string? Name = null)
        : this(
            (challenge, ct) => PresentChallenge(
                challenge.Kind == AccountChallengeKind.BrowserUri
                    ? "browser"
                    : challenge.Code ?? string.Empty,
                challenge.Uri ?? string.Empty,
                ct),
            Name)
    {
    }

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
