using Re.Accounts;
using Re.Eco.Horizon;

namespace Re.Cli.App;

/// <summary>Projects a selected online account into the session shape Horizon accepts. The account
/// module owns authentication and refresh; this adapter only requests the Minecraft Java capability
/// and reads the resulting token.</summary>
internal sealed class HorizonPlatformSessions(
    IAccountDirectory accounts,
    IAccountSessionBroker sessions) : IHorizonSessionSource
{
    private const string Capability = "minecraft:java-session";

    public async Task<bool> CanProvideAsync(CancellationToken ct)
    {
        var account = await accounts.GetSelectedAsync("sunrise", ct).ConfigureAwait(false);
        return account is { IsOffline: false }
            && sessions.Supports(account, Capability);
    }

    public async Task<HorizonSession?> GetAsync(CancellationToken ct)
    {
        var account = await accounts.GetSelectedAsync("sunrise", ct).ConfigureAwait(false);
        if (account is null || account.IsOffline)
            return null;

        try
        {
            var session = await sessions.AcquireAsync(account, Capability, ct)
                .ConfigureAwait(false);
            var accessToken = await sessions.ReadAccessTokenAsync(session, ct)
                .ConfigureAwait(false);
            return new HorizonSession(
                account.Username,
                account.ProfileId ?? account.Username,
                accessToken);
        }
        catch (AccountProviderException exception)
        {
            throw new InvalidOperationException(
                "The selected account cannot be used for online Sunrise: " + exception.Message
                + " Refresh it with: rl account refresh "
                + account.Username);
        }
    }
}
