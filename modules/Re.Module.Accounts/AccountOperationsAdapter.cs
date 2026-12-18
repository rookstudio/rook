using Re.Abi;
using Re.Accounts;
using Re.Application;
using Re.Platform.Local.Secrets;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Accounts;

/// <summary>Per-account health the account list payload carries.</summary>
internal sealed record AccountHealthPayload(
    string AccountId,
    string State,
    bool CanRefresh,
    string? AccountNext);

/// <summary>One account row with its health and next step flattened for the machine contract.</summary>
internal sealed record AccountListEntry(
    string Id,
    string Provider,
    string Username,
    string? ProfileId,
    bool Offline,
    bool Selected,
    DateTimeOffset? ExpiresAt,
    string Health,
    bool CanRefresh,
    string? AccountNext);

/// <summary>Typed machine payload of <c>account list</c>: accounts plus their health and next step.</summary>
internal sealed record AccountListPayload(
    IReadOnlyList<AccountListEntry> Accounts,
    string? SelectedAccountId,
    IReadOnlyList<LauncherAccountProvider>? Providers,
    IReadOnlyList<AccountHealthPayload> Health);

/// <summary>Typed machine payload of <c>account show</c> and account mutations.</summary>
internal sealed record AccountDetailPayload(
    string Id,
    string Provider,
    string Username,
    string? ProfileId,
    bool Offline,
    bool Selected,
    DateTimeOffset? ExpiresAt,
    string Health,
    bool CanRefresh,
    string? AccountNext,
    bool? CredentialCleanupPending = null);

/// <summary>Typed machine payload of <c>account logout</c>.</summary>
internal sealed record AccountLogoutPayload(string AccountId);

/// <summary>Thin CLI adapter over the provider-neutral account service. Provider-specific behavior
/// stays behind <see cref="IAccountProvider"/>; this code only names generic outcomes.</summary>
internal sealed class AccountOperationsAdapter(
    AccountRepository accounts,
    AccountService service,
    AccountProviderRegistry providers,
    IAccountSessionBroker? broker = null) : IAccountOperations
{
    private readonly IAccountSessionBroker _broker = broker ?? service;

    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            return (operation, input) switch
            {
                ("account.login", AccountLoginInput value) => await LoginAsync(value, context, ct),
                ("account.login-capability", AccountLoginCapabilityInput value) =>
                    await LoginCapabilityAsync(value, context, ct),
                ("account.list", AccountListInput) => await ListAsync(ct),
                ("account.show", AccountShowInput value) => await ShowAsync(value.Account, ct),
                ("account.use", AccountUseInput value) => await UseAsync(value, ct),
                ("account.refresh", AccountRefreshInput value) =>
                    await RefreshAsync(value.Account, ct),
                ("account.logout", AccountLogoutInput value) =>
                    await LogoutAsync(value.Account, ct),
                ("account.bindings", AccountBindingsInput) => await BindingsAsync(ct),
                _ => Failure("account.unavailable", $"Account operation '{operation}' is unavailable."),
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Failure(
                "account.timeout",
                "The account operation did not finish in time. Try again.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AccountProviderException exception)
        {
            return Failure($"account.{exception.Code}", exception.Message);
        }
        catch (SecretVaultUnavailableException)
        {
            return Failure(
                "account.credential-store-unavailable",
                "The operating-system credential store is unavailable.");
        }
        catch (SecretVaultLockedException)
        {
            return Failure(
                "account.credential-store-locked",
                "The operating-system credential store is locked.");
        }
        catch (Exception exception)
        {
            return Failure("account.failed", exception.Message);
        }
    }

    private async Task<ProductCommandResult> LoginAsync(
        AccountLoginInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        var provider = FindProvider(input.Provider);
        if (provider is null)
        {
            return Failure(
                "account.provider-unavailable",
                $"Account provider '{input.Provider}' is not installed.");
        }

        return await LoginProviderAsync(provider, input.Name, input.Username, context, ct);
    }

    private async Task<ProductCommandResult> LoginCapabilityAsync(
        AccountLoginCapabilityInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        var provider = FindProviderByCapability(input.Capability);
        if (provider is null)
        {
            return Failure(
                "account.provider-unavailable",
                $"No installed account provider offers the capability '{input.Capability}'. "
                + "Install a provider module that provides it and try again.");
        }

        return await LoginProviderAsync(provider, name: null, input.Username, context, ct);
    }

    /// <summary>Runs the shared interactive provider login flow. Capability login passes no
    /// offline display name and resolves its provider by capability instead of id.</summary>
    private async Task<ProductCommandResult> LoginProviderAsync(
        IAccountProvider provider,
        string? name,
        string? usernameHint,
        IExecutionContext context,
        CancellationToken ct)
    {
        if (name is not null
            && !string.Equals(provider.Id, AccountProviders.Offline, StringComparison.Ordinal))
        {
            return Failure("account.invalid-name", "--name is only valid for offline accounts.");
        }

        if (!string.Equals(provider.Id, AccountProviders.Offline, StringComparison.Ordinal)
            && !context.CanPrompt)
        {
            // A device-code flow waits for a person. Starting it on a redirected or automated
            // surface would open a browser request and then fail on the missing prompt.
            return Failure(
                "account.interactive-required",
                $"Signing in to {provider.DisplayName} needs an interactive prompt. Run this "
                + "command in a terminal or from the launcher UI.");
        }

        var login = await provider.LoginAsync(
            new AccountLoginRequest(
                (challenge, token) => ShowChallengeAsync(provider, challenge, context, token),
                name)
            {
                AskCredentials = (request, token) => AskCredentialsAsync(
                    provider, request, usernameHint, context, token),
                AskSecret = (label, hint, token) => context.CanPrompt
                    ? context.Prompt.AskSecretAsync(label, null, token)
                    : Task.FromResult<string?>(null),
            },
            ct);
        var account = await service.AddAsync(provider.Id, login, ct);

        var selected = await accounts.GetSelectedAsync("default", ct) is null;
        if (selected)
            await accounts.SelectAsync(account.Id, "default", ct);
        var health = _broker.GetHealth(account);

        var fields = new List<ResultField>
        {
            new("Account", account.Id),
            new("Provider", account.Provider),
            new("Profile", account.ProfileId ?? "unknown"),
            new("Username", account.Username),
            new("Expiry", account.ExpiryUtc?.ToString("O") ?? "unknown"),
            new("Selected", selected ? "yes" : "no"),
            new("Health", health.State),
            new("CanRefresh", health.CanRefresh ? "yes" : "no"),
        };
        if (!string.IsNullOrWhiteSpace(health.Next))
            fields.Add(new ResultField("AccountNext", health.Next));
        return new RichProductResult(
            true,
            fields,
            AccountDetail(account, selected, health),
            DetailPayload(View(account, selected), health.State, health.CanRefresh, health.Next));
    }

    private static Task ShowChallengeAsync(
        IAccountProvider provider,
        AccountChallenge challenge,
        IExecutionContext context,
        CancellationToken ct)
    {
        var title = $"{provider.DisplayName} sign-in";
        return challenge.Kind switch
        {
            AccountChallengeKind.DeviceCode => context.Prompt.ShowAsync(
                title,
                [
                    $"Open: {challenge.Uri}",
                    $"Enter code: {challenge.Code}",
                    $"Waiting for {provider.DisplayName} sign-in to complete...",
                ],
                ct),
            AccountChallengeKind.BrowserUri => context.Prompt.ShowAsync(
                title,
                [
                    $"Open: {challenge.Uri}",
                    challenge.Hint ?? "Complete sign-in in your browser.",
                    $"Waiting for {provider.DisplayName} sign-in to complete...",
                ],
                ct),
            AccountChallengeKind.Credentials => context.Prompt.ShowAsync(
                title,
                [challenge.Hint ?? "Enter your credentials in the prompt."],
                ct),
            AccountChallengeKind.ApiKey => context.Prompt.ShowAsync(
                title,
                string.IsNullOrWhiteSpace(challenge.Hint)
                    ? new[] { challenge.Label ?? "Enter an API key in the prompt." }
                    : new[] { challenge.Label ?? "Enter an API key in the prompt.", challenge.Hint },
                ct),
            AccountChallengeKind.None => Task.CompletedTask,
            _ => throw new ArgumentOutOfRangeException(
                nameof(challenge), challenge.Kind, "Unknown account challenge kind."),
        };
    }

    private static async Task<AccountCredentialInput?> AskCredentialsAsync(
        IAccountProvider provider,
        AccountCredentialRequest request,
        string? usernameHint,
        IExecutionContext context,
        CancellationToken ct)
    {
        if (!context.CanPrompt)
            return null;

        var prefix = string.IsNullOrWhiteSpace(request.Message)
            ? provider.DisplayName
            : $"{provider.DisplayName}: {request.Message}";
        var username = request.DefaultUsername ?? usernameHint;
        if (request.RequiresUsername)
        {
            username = await context.Prompt.AskAsync(
                $"{prefix} username", username, ct);
            if (string.IsNullOrWhiteSpace(username))
                return null;
        }
        username ??= string.Empty;

        var password = request.RequiresPassword
            ? await context.Prompt.AskSecretAsync($"{prefix} password", null, ct)
            : string.Empty;
        if (request.RequiresPassword && string.IsNullOrEmpty(password))
            return null;

        var totp = request.RequiresTotp
            ? await context.Prompt.AskSecretAsync($"{prefix} one-time code", null, ct)
            : null;
        if (request.RequiresTotp && string.IsNullOrWhiteSpace(totp))
            return null;

        return new AccountCredentialInput(username, password!, totp);
    }

    private async Task<ProductCommandResult> ListAsync(CancellationToken ct)
    {
        var found = await accounts.ListAsync(ct);
        var selected = (await accounts.GetSelectedAsync("default", ct))?.Id;
        var onlineProviders = providers.List()
            .Where(candidate => !string.Equals(
                candidate.Id, AccountProviders.Offline, StringComparison.Ordinal))
            .OrderBy(candidate => candidate.Id, StringComparer.Ordinal)
            .Select(candidate => new LauncherAccountProvider(candidate.Id, candidate.DisplayName))
            .ToArray();
        var data = new LauncherAccountList(
            found.Select(account => View(account, account.Id == selected)).ToArray(),
            selected,
            onlineProviders);
        var healthById = found.ToDictionary(
            account => account.Id,
            account => _broker.GetHealth(account),
            StringComparer.Ordinal);
        const string offlineLogin = "rl account login offline --name <name>";
        var provider = onlineProviders.FirstOrDefault();
        var fields = new List<ResultField>();
        if (found.Count == 0)
        {
            fields.Add(new ResultField("Accounts", "none"));
            fields.Add(new ResultField("Next", offlineLogin));
            if (provider is not null)
            {
                fields.Add(new ResultField(
                    "Advice",
                    $"A provider account can sign in with 'rl account login {provider.Id}'."));
            }
        }
        else
        {
            foreach (var account in found)
            {
                var health = healthById[account.Id];
                fields.Add(new ResultField(
                    account.Id,
                    $"{account.Username} — {account.Provider}"
                    + (account.Id == selected ? " (selected)" : string.Empty)));
                fields.Add(new ResultField("Health", health.State));
                fields.Add(new ResultField("CanRefresh", health.CanRefresh ? "yes" : "no"));
                if (!string.IsNullOrWhiteSpace(health.Next))
                    fields.Add(new ResultField("AccountNext", health.Next));
            }
        }
        var view = found.Count == 0
            ? PresentationView.Detail("Accounts", [
                PresentedField.Of("", "No accounts yet."),
                PresentedField.Of("Next", offlineLogin),
                .. onlineProviders.Select(item =>
                    PresentedField.Of(item.DisplayName, $"rl account login {item.Id}", Emphasis.Accent)),
            ])
            : ProductPresentation.Table($"Accounts ({found.Count})", ["Name", "Provider", "Health", "Selection", "Account ID"],
                data.Accounts.OrderByDescending(account => account.Selected).Select(account => (IReadOnlyList<PresentedValue>)[
                    new(account.Username, Emphasis.Accent), new(account.Provider),
                    new(healthById[account.Id].State, Emphasis.Muted),
                    new(account.Selected ? "selected" : null, Emphasis.Positive),
                    new(account.Id, Emphasis.Muted),
                ]));
        return new RichProductResult(
            true,
            fields,
            view,
            new AccountListPayload(
                data.Accounts.Select(account =>
                {
                    var health = healthById[account.Id];
                    return new AccountListEntry(
                        account.Id, account.Provider, account.Username, account.ProfileId,
                        account.Offline, account.Selected, account.ExpiresAt,
                        health.State, health.CanRefresh, health.Next);
                }).ToArray(),
                data.SelectedAccountId,
                data.Providers,
                data.Accounts.Select(account => new AccountHealthPayload(
                    account.Id,
                    healthById[account.Id].State,
                    healthById[account.Id].CanRefresh,
                    healthById[account.Id].Next)).ToArray()));
    }

    private async Task<ProductCommandResult> ShowAsync(string reference, CancellationToken ct)
    {
        var account = await accounts.ResolveAsync(reference, ct);
        if (account is null)
            return Missing(reference);

        var selected = (await accounts.GetSelectedAsync("default", ct))?.Id == account.Id;
        return AccountResult(account, selected);
    }

    private async Task<ProductCommandResult> UseAsync(
        AccountUseInput input,
        CancellationToken ct)
    {
        var account = await accounts.ResolveAsync(input.Account, ct);
        if (account is null)
            return Missing(input.Account);

        var consumer = string.IsNullOrWhiteSpace(input.For) ? "default" : input.For;
        await accounts.SelectAsync(account.Id, consumer, ct);
        return new ProductCommandResult(
            true,
            [
                new ResultField("Selected account", account.Id),
                new ResultField("Consumer", consumer),
            ],
            new LauncherAccountSelection(account.Id, consumer));
    }

    private async Task<ProductCommandResult> RefreshAsync(
        string reference,
        CancellationToken ct)
    {
        var account = await accounts.ResolveAsync(reference, ct);
        if (account is null)
            return Missing(reference);
        if (account.IsOffline)
        {
            return Failure(
                "account.refresh-unavailable",
                "An offline account has no credential to refresh.");
        }
        if (providers.Find(account.Provider) is null)
        {
            return Failure(
                $"account.{account.Provider}.provider-unavailable",
                $"Account provider '{account.Provider}' is not installed.");
        }

        var refreshed = await service.RefreshAsync(account, ct);
        var selected = (await accounts.GetSelectedAsync("default", ct))?.Id
            == refreshed.Account.Id;
        var refreshedHealth = _broker.GetHealth(refreshed.Account);
        return new ProductCommandResult(
            true,
            [
                new ResultField("Account", refreshed.Account.Id),
                new ResultField("Provider", refreshed.Account.Provider),
                new ResultField("Profile", refreshed.Account.ProfileId ?? "unknown"),
                new ResultField("Username", refreshed.Account.Username),
                new ResultField("Expiry", refreshed.Account.ExpiryUtc?.ToString("O") ?? "unknown"),
                new ResultField(
                    "Credential cleanup",
                    refreshed.OldCredentialCleanupPending ? "pending" : "complete"),
            ],
            DetailPayload(
                View(refreshed.Account, selected),
                refreshedHealth.State,
                refreshedHealth.CanRefresh,
                refreshedHealth.Next,
                refreshed.OldCredentialCleanupPending));
    }

    private async Task<ProductCommandResult> LogoutAsync(
        string reference,
        CancellationToken ct)
    {
        var account = await accounts.ResolveAsync(reference, ct);
        if (account is null)
            return Missing(reference);

        await service.LogoutAsync(account.Id, ct);
        return new ProductCommandResult(
            true,
            [new ResultField("Logged out", account.Id)],
            new AccountLogoutPayload(account.Id));
    }

    private async Task<ProductCommandResult> BindingsAsync(CancellationToken ct)
    {
        var bindings = await accounts.ListBindingsAsync(ct);
        var payload = new LauncherAccountBindingsView(
            bindings.Select(binding => new LauncherAccountBindingView(
                binding.ConsumerId,
                binding.AccountId)).ToArray());
        if (bindings.Count == 0)
            return new RichProductResult(true, [new("Bindings", "none")],
                PresentationView.Detail("Account bindings", [
                    PresentedField.Of("", "No account has been selected for a game or the launcher."),
                    PresentedField.Of("Next", "rl account list"),
                ]), payload);

        return new RichProductResult(
            true,
            bindings.Select(binding => new ResultField(
                binding.ConsumerId,
                binding.AccountId ?? "none")).ToArray(),
            ProductPresentation.Table("Account bindings", ["Consumer", "Account ID"],
                bindings.Select(binding => new PresentedValue[] { new(binding.ConsumerId), new(binding.AccountId, Emphasis.Accent) })),
            payload);
    }

    private IAccountProvider? FindProvider(string id) =>
        providers.List().FirstOrDefault(provider => string.Equals(
            provider.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Picks the lowest stable provider id advertising <paramref name="capability"/>, so
    /// a capability login has deterministic behavior when several providers match.</summary>
    private IAccountProvider? FindProviderByCapability(string capability) =>
        providers.List()
            .Where(provider => provider.Capabilities.Contains(capability, StringComparer.Ordinal))
            .OrderBy(provider => provider.Id, StringComparer.Ordinal)
            .FirstOrDefault();

    private ProductCommandResult AccountResult(Account account, bool selected)
    {
        var health = _broker.GetHealth(account);
        var fields = new List<ResultField>
        {
            new("Account", account.Id),
            new("Provider", account.Provider),
            new("Profile", account.ProfileId ?? "unknown"),
            new("Username", account.Username),
            new("Selected", selected ? "yes" : "no"),
            new("Health", health.State),
            new("CanRefresh", health.CanRefresh ? "yes" : "no"),
        };
        if (!string.IsNullOrWhiteSpace(health.Next))
            fields.Add(new ResultField("AccountNext", health.Next));
        return new RichProductResult(
            true,
            fields,
            AccountDetail(account, selected, health),
            DetailPayload(View(account, selected), health.State, health.CanRefresh, health.Next));
    }

    private static PresentationView AccountDetail(
        Account account, bool selected, AccountHealth health) =>
        PresentationView.Detail(account.Username, [
            PresentedField.Of("Account", account.Id),
            PresentedField.Of("Provider", account.Provider, Emphasis.Accent),
            PresentedField.Of("Profile", account.ProfileId ?? "unknown"),
            PresentedField.Of("Selected", selected ? "yes" : "no", selected ? Emphasis.Positive : Emphasis.Muted),
            PresentedField.Of("Health", health.State,
                health.State == AccountHealthStates.Fresh ? Emphasis.Positive : Emphasis.Warning),
            PresentedField.Of("CanRefresh", health.CanRefresh ? "yes" : "no", Emphasis.Muted),
            .. string.IsNullOrWhiteSpace(health.Next)
                ? Array.Empty<PresentedField>()
                : [PresentedField.Of("AccountNext", health.Next, Emphasis.Accent)],
            .. account.IsOffline ? Array.Empty<PresentedField>() : [PresentedField.Of("Expiry", account.ExpiryUtc?.ToString("O") ?? "unknown")],
            PresentedField.Of("Next", selected ? "rl account bindings" : "rl account use --help"),
        ]);

    /// <summary>The account fields a picker or detail pane reads; credentials never enter this shape.</summary>
    private static LauncherAccountView View(Account account, bool selected) =>
        new(
            account.Id,
            account.Provider,
            account.Username,
            account.ProfileId,
            account.IsOffline,
            selected,
            account.ExpiryUtc);

    private static ProductCommandResult Missing(string reference) =>
        Failure("account.not-found", $"Account '{reference}' does not exist.");

    private static AccountDetailPayload DetailPayload(
        LauncherAccountView account,
        string health,
        bool canRefresh,
        string? next,
        bool? credentialCleanupPending = null) =>
        new(
            account.Id,
            account.Provider,
            account.Username,
            account.ProfileId,
            account.Offline,
            account.Selected,
            account.ExpiresAt,
            health,
            canRefresh,
            next,
            credentialCleanupPending);

    private static ProductCommandResult Failure(string code, string message) =>
        new(false,
        [
            new ResultField("Error code", code),
            new ResultField("Error", message),
        ])
        {
            Error = new ProductError(code, message),
        };
}
