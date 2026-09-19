using ReLib.Auth.Abstractions;
using ReLib.Auth.Microsoft;
using ReLib.Auth.Microsoft.DeviceCodeFlow;

namespace Re.Accounts.Minecraft;

/// <summary>Runs Microsoft device-code login without exposing provider credentials to the caller.</summary>
public sealed class MicrosoftAccountLoginProvider
{
    private readonly Func<DeviceCodeCallback, IAuthenticator> _authenticator;

    /// <summary>Creates a provider over the shared application HTTP client.</summary>
    public MicrosoftAccountLoginProvider(HttpClient http, string clientId)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        _authenticator = callback => new MicrosoftAuthenticator(http, clientId, callback);
    }

    internal MicrosoftAccountLoginProvider(Func<DeviceCodeCallback, IAuthenticator> authenticator) =>
        _authenticator = authenticator ?? throw new ArgumentNullException(nameof(authenticator));

    /// <summary>Presents the safe challenge asynchronously and returns the completed profile session.</summary>
    public async Task<ProviderRefreshResult> AuthenticateAsync(
        Func<string, string, CancellationToken, Task> presentChallenge,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(presentChallenge);
        var challenge = new TaskCompletionSource<(string Code, string Uri)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var pollingCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var authenticator = _authenticator((code, uri) => challenge.TrySetResult((code, uri)));
        var authentication = authenticator.AuthenticateAsync(
            AuthenticateMode.Interactive,
            pollingCancellation.Token);

        await Task.WhenAny(challenge.Task, authentication);
        if (!challenge.Task.IsCompleted)
            return Session(await authentication);

        var (code, uri) = await challenge.Task;
        try
        {
            await presentChallenge(code, uri, pollingCancellation.Token);
        }
        catch
        {
            pollingCancellation.Cancel();
            await ObserveFailureAsync(authentication);
            throw;
        }

        return Session(await authentication);
    }

    private static async Task ObserveFailureAsync(Task authentication)
    {
        try
        {
            await authentication;
        }
        catch
        {
            // The presentation failure remains the operation's primary failure.
        }
    }

    private static ProviderRefreshResult Session(AuthSession session) => new(
        session.Uuid,
        session.Username,
        session.ExpiryUtc,
        new MinecraftCredentialBundle
        {
            AccessToken = session.AccessToken,
            RefreshToken = session.RefreshToken,
        });
}
