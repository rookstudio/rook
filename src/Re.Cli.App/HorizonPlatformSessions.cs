using Re.Abi;
using Re.Accounts.Minecraft;
using Re.Eco.Horizon;

namespace Re.Cli.App;

/// <summary>Projects the selected Microsoft account from <c>rl</c> into the session shape Horizon's
/// game accepts. This is the path that lets direct Play run without asking Horizon's launcher for
/// an account; Ely.by and offline accounts do not apply and leave the Horizon fallback in place.</summary>
internal sealed class HorizonPlatformSessions(
    MinecraftAccountRepository accounts,
    Func<ISecretVault> secrets,
    IMinecraftAccountProviderAdapter? refresh) : IHorizonSessionSource
{
    public async Task<bool> CanProvideAsync(CancellationToken ct)
    {
        var account = await accounts.GetSelectedAsync(ct).ConfigureAwait(false);
        return account is
        {
            Provider: MinecraftAccountProviders.Microsoft,
            CredentialHandle: not null,
        };
    }

    public async Task<HorizonSession?> GetAsync(CancellationToken ct)
    {
        var account = await accounts.GetSelectedAsync(ct).ConfigureAwait(false);
        if (account is null
            || !string.Equals(
                account.Provider, MinecraftAccountProviders.Microsoft, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(account.CredentialHandle))
        {
            return null;
        }

        if (account.ExpiryUtc is { } expiry && expiry <= DateTimeOffset.UtcNow.AddMinutes(2))
        {
            if (refresh is null)
            {
                throw new InvalidOperationException(
                    "The selected Microsoft account's credential has expired. Refresh it with: "
                    + "rl account refresh");
            }
            try
            {
                var service = new MinecraftAccountService(accounts, secrets());
                account = (await service.RefreshAsync(account.Id, refresh, ct)
                    .ConfigureAwait(false)).Account;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new InvalidOperationException(
                    "The selected Microsoft account could not be refreshed for Horizon: "
                    + exception.Message + " Sign in again with: rl account add microsoft");
            }
        }

        if (string.IsNullOrWhiteSpace(account.CredentialHandle))
        {
            throw new InvalidOperationException(
                "The selected Microsoft account has no credential. Sign in again with: "
                + "rl account add microsoft");
        }

        var reference = new SecretRef(account.CredentialHandle);
        var accessToken = await secrets().UseAsync(
            reference,
            serialized => Task.FromResult(
                MinecraftCredentialBundleCodec.Deserialize(serialized).AccessToken),
            ct).ConfigureAwait(false);
        return new HorizonSession(account.Username, account.ProfileId, accessToken);
    }
}
