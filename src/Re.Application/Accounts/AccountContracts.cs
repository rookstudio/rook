using Re.Abi;

namespace Re.Application.Accounts;

/// <summary>A non-secret Minecraft account projection safe for every product surface.</summary>
public sealed record ProductAccount(
    string Id,
    string Provider,
    string ProfileId,
    string Username,
    DateTimeOffset? ExpiresAt,
    bool IsOffline);

/// <summary>Output policy for a login challenge.</summary>
public enum AccountLoginMode
{
    /// <summary>Present the challenge and wait for the provider to complete it.</summary>
    Interactive,
    /// <summary>Return a typed challenge without waiting on an invisible prompt.</summary>
    MachineReadable,
}

/// <summary>Current state of a login request.</summary>
public enum AccountLoginState
{
    /// <summary>The caller must present or continue a provider challenge.</summary>
    ChallengeRequired,
    /// <summary>The account was stored successfully.</summary>
    Completed,
}

/// <summary>A typed device-code challenge containing no access or refresh token.</summary>
public sealed record AccountLoginChallenge(
    string AttemptId,
    Uri VerificationUri,
    string UserCode,
    DateTimeOffset ExpiresAt,
    TimeSpan PollInterval);

/// <summary>Safe login output for terminal, JSON, and future GUI surfaces.</summary>
public sealed record AccountLoginResult(
    AccountLoginState State,
    AccountLoginChallenge? Challenge,
    ProductAccount? Account);

/// <summary>Parameters for Microsoft device-code login.</summary>
public sealed record MicrosoftAccountLoginRequest(
    string AccountId,
    AccountLoginMode Mode);

/// <summary>Provider credential material scoped to vault callbacks.</summary>
internal sealed record ProviderCredential(
    string AccessToken,
    string? RefreshToken,
    DateTimeOffset? ExpiresAt);

/// <summary>Completed provider identity and its credential material.</summary>
internal sealed record ProviderAuthentication(
    string ProfileId,
    string Username,
    ProviderCredential Credential);

/// <summary>Microsoft device-code provider boundary.</summary>
internal interface IMicrosoftAccountProvider
{
    /// <summary>Starts a device-code attempt without storing credentials.</summary>
    Task<AccountLoginChallenge> BeginAsync(CancellationToken ct = default);

    /// <summary>Completes one device-code attempt.</summary>
    Task<ProviderAuthentication> CompleteAsync(
        AccountLoginChallenge challenge,
        CancellationToken ct = default);

    /// <summary>Refreshes credentials supplied only inside the caller's vault callback.</summary>
    Task<ProviderAuthentication> RefreshAsync(
        ProviderCredential credential,
        CancellationToken ct = default);
}
