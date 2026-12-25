using Re.Accounts;
using Re.Application.Launching;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;

namespace Re.Application.Api;

public sealed partial class ApplicationApi
{
    // Only the resolved target supplies session metadata. The caller cannot select a different
    // executable, account or runner for a credential-bearing launch. Preflight reads no secrets.
    private sealed record GameLaunchSession(Account Account, IAccountSessionBroker Broker,
        string Capability, string Preview, string Fields, string Placeholder)
    {
        internal async Task<ApplicationLaunchResult> StartAsync(LaunchWorkflow workflow,
            ApplicationLaunchRequest request, CancellationToken ct)
        {
            var material = new AccountLaunchMaterialRequest(Account.Id, Capability,
                Placeholders: new Dictionary<string, string> { ["access-token"] = Placeholder });
            await using var lease = await AccountLaunchMaterials.AcquireAsync(Broker, Account, material, ct)
                .ConfigureAwait(false);
            var parts = Fields.Split('|');
            for (var i = 1; i < parts.Length; ++i)
            {
                if (!lease.VisibleValues.TryGetValue(parts[i], out var value) || string.IsNullOrWhiteSpace(value)
                    || value.Contains('|') || value.Any(char.IsControl))
                    throw new ApiException(new ApiError("launch.session-incomplete", "Sign in again to refresh the game profile."));
                parts[i] = value;
            }
            var identity = LaunchIdentity.Named(string.Join('|', parts));
            return await workflow.LaunchAsync(request with { Identity = identity }, lease.Materials, ct).ConfigureAwait(false);
        }
    }

    private async Task<GameLaunchSession?> LaunchSessionAsync(GameTarget target, LaunchCommand command,
        CancellationToken ct)
    {
        if (!target.Facts.TryGetValue("launch.session", out var capability)) return null;
        static ApiException Refuse() => new(new ApiError("launch.session-unavailable",
            "This game cannot use the selected account. Check the game integration and sign in again."));
        if (command.SubjectKind is not null || command.Executable is not null || command.Offline
            || command.IdentityId is null || command.IdentityId != target.Facts.GetValueOrDefault("launch.identity")
            || !target.Facts.TryGetValue("launch.preview", out var preview)
            || !target.Facts.TryGetValue("launch.fields", out var fields) || !fields.Contains('|')
            || !target.Facts.TryGetValue("launch.placeholder", out var placeholder)) throw Refuse();
        var catalog = await Require(_deps.Modules, "modules").ReadModulesAsync(false, ct).ConfigureAwait(false);
        var owners = catalog.Modules.Where(m => m.Games.Any(g => g.Id == target.GameId)).Take(2).ToArray();
        if (owners is not [var owner] || catalog.DuplicateIds.Contains(owner.Id, StringComparer.Ordinal)
            || !owner.Capabilities.Contains(capability, StringComparer.Ordinal)) throw Refuse();
        var accounts = Require(_deps.Accounts, "accounts");
        var broker = Require(_deps.AccountBroker ?? _deps.AccountService, "account-broker");
        AuthorizeDependency(accounts, "launch");
        AuthorizeDependency(broker, "launch");
        await EnsureAccountProvidersDispatchableAsync("launch", ct).ConfigureAwait(false);
        var selected = await accounts.GetSelectedAsync(owner.Id, ct).ConfigureAwait(false)
            ?? await accounts.GetSelectedAsync("default", ct).ConfigureAwait(false);
        if (selected is null || selected.Id != command.IdentityId || selected.IsOffline || !broker.Supports(selected, capability))
            throw Refuse();
        return new GameLaunchSession(selected, broker, capability, preview, fields, placeholder);
    }
}
