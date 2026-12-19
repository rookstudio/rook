using Re.Accounts;
using Re.Product.Api;

namespace Re.Application.Api;

public sealed partial class ApplicationApi
{
    /// <inheritdoc />
    public Task<AccountsState> QueryAccountsAsync(
        AccountsQuery? query = null,
        CancellationToken ct = default)
    {
        var request = query ?? new AccountsQuery();
        return GuardAsync(async token =>
        {
            AuthorizeDependency(_deps.Accounts, "accounts.query");
            AuthorizeDependency(_deps.AccountBroker ?? _deps.AccountService, "accounts.query");
            await EnsureAccountProvidersDispatchableAsync("accounts.query", token).ConfigureAwait(false);
            var accounts = Require(_deps.Accounts, "accounts");
            var snapshot = Snapshot();
            var (list, selected, diagnostics) = await ReadAccountsAsync(
                request.ConsumerId, token).ConfigureAwait(false);
            if (diagnostics.Any(item => item.Code == "account.unavailable"))
            {
                throw new ApiException(new ApiError(
                    "account.unavailable",
                    diagnostics.First(item => item.Code == "account.unavailable").Message,
                    Diagnostics: diagnostics));
            }
            IReadOnlyList<AccountBinding>? bindings = null;
            if (request.IncludeBindings)
            {
                bindings = await accounts.ListBindingsAsync(token).ConfigureAwait(false);
            }
            var providers = _deps.AccountProviders?.List()
                .Where(provider => !string.Equals(
                    provider.Id, AccountProviders.Offline, StringComparison.Ordinal))
                .OrderBy(provider => provider.Id, StringComparer.Ordinal)
                .Select(provider => new Re.Product.LauncherAccountProvider(
                    provider.Id, provider.DisplayName))
                .ToArray()
                ?? [];
            return new AccountsState(list, providers, selected, bindings)
            {
                CatalogGeneration = snapshot.CatalogGeneration,
                StateRevision = snapshot.Revision,
                DaemonEpoch = snapshot.DaemonEpoch,
            };
        }, ct);
    }

    /// <inheritdoc />
    public Task<Page<AccountBinding>> QueryAccountBindingsAsync(
        string? consumerId = null,
        PageRequest? page = null,
        CancellationToken ct = default)
    {
        return GuardAsync(async token =>
        {
            AuthorizeDependency(_deps.Accounts, "accounts.bindings.query");
            AuthorizeDependency(_deps.AccountBroker ?? _deps.AccountService, "accounts.bindings.query");
            await EnsureAccountProvidersDispatchableAsync("accounts.bindings.query", token)
                .ConfigureAwait(false);
            var accounts = Require(_deps.Accounts, "accounts");
            var state = Snapshot();
            var bindings = await accounts.ListBindingsAsync(token).ConfigureAwait(false);
            var filtered = string.IsNullOrWhiteSpace(consumerId)
                ? bindings
                : bindings.Where(binding => string.Equals(
                    binding.ConsumerId, consumerId.Trim(), StringComparison.Ordinal));
            var key = EffectPlanner.Fingerprint("account.bindings", consumerId);
            return ApiPaging.Slice(filtered, page, key, state);
        }, ct);
    }

    /// <inheritdoc />
    public async Task<AccountBinding> SetAccountBindingAsync(
        string consumerId,
        string accountId,
        ConsentGrant consent,
        CancellationToken ct = default)
    {
        var consumer = RequireText(consumerId, nameof(consumerId));
        var account = RequireText(accountId, nameof(accountId));
        return await GuardAsync(async token =>
        {
            EffectPlanner.RequireSingleStep(consent, EffectKind.Write);
            AuthorizeDependency(_deps.Accounts, "accounts.binding.set");
            await EnsureAccountProvidersDispatchableAsync("accounts.binding.set", token)
                .ConfigureAwait(false);
            var accounts = Require(_deps.Accounts, "accounts");
            var existing = await accounts.GetAsync(account, token).ConfigureAwait(false)
                ?? throw new ApiException(new ApiError(
                    "account.not-found",
                    $"Account '{account}' does not exist."));
            await accounts.SelectAsync(existing.Id, consumer, token).ConfigureAwait(false);
            _state.PublishDomain("accounts", gameId: consumer);
            return new AccountBinding(consumer, existing.Id);
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<AccountLoginOutcome>> StartLoginAsync(
        AccountLoginCommand command,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var providerId = RequireText(command.Provider, nameof(command.Provider));
        EffectPlanner.RequireSingleStep(consent, EffectKind.Write, EffectKind.Network, EffectKind.Secret);
        AuthorizeDependency(_deps.AccountService, "account.login");
        AuthorizeDependency(_deps.Accounts, "account.login");
        AuthorizeDependency(_deps.AccountBroker ?? _deps.AccountService, "account.login");
        await EnsureAccountProvidersDispatchableAsync("account.login", ct).ConfigureAwait(false);
        var state = Snapshot();
        var input = EffectPlanner.Fingerprint(
            "account.login", providerId, command.Name, command.UsernameHint);
        var fingerprint = EffectPlanner.RequestFingerprint(
            "account.login", input, state, null, consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Sign in to {providerId}",
            "account.login",
            async (context, token) =>
            {
                try
                {
                    var service = Require(_deps.AccountService, "account-service");
                    var providers = Require(_deps.AccountProviders, "account-providers");
                    var provider = providers.Require(providerId);
                    if (command.Name is not null
                        && !string.Equals(
                            provider.Id, AccountProviders.Offline, StringComparison.Ordinal))
                    {
                        throw new ApiException(new ApiError(
                            "account.invalid-name",
                            "A display name is only valid for offline accounts."));
                    }
                    var login = await provider.LoginAsync(
                        new AccountLoginRequest(
                            async (challenge, promptToken) =>
                            {
                                await PresentChallengeAsync(
                                    context, provider, challenge, promptToken).ConfigureAwait(false);
                            },
                            command.Name)
                        {
                            AskCredentials = (request, promptToken) =>
                                AskCredentialsAsync(
                                    context, provider, request, command.UsernameHint, promptToken),
                            AskSecret = async (label, hint, promptToken) =>
                            {
                                var answer = await context.PromptAsync(
                                    new OperationPrompt(
                                        string.Empty,
                                        PromptKind.Secret,
                                        label,
                                        RequiresAnswer: true),
                                    promptToken).ConfigureAwait(false);
                                return answer.Text;
                            },
                        },
                        token).ConfigureAwait(false);
                    var account = await service.AddAsync(provider.Id, login, token)
                        .ConfigureAwait(false);
                    var accounts = _deps.Accounts;
                    var selected = accounts is not null
                        && await accounts.GetSelectedAsync("default", token).ConfigureAwait(false) is null;
                    if (selected && accounts is not null)
                    {
                        await accounts.SelectAsync(account.Id, "default", token)
                            .ConfigureAwait(false);
                    }
                    var summary = ToSummary(
                        account, selected, _deps.AccountBroker ?? service);
                    _state.PublishDomain("accounts", operationId: context.OperationId);
                    return OperationRunResult<AccountLoginOutcome>.Success(
                        new AccountLoginOutcome(summary, selected));
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    return OperationRunResult<AccountLoginOutcome>.Failure(
                        ApiErrorMapper.Map(exception));
                }
            });
    }

    private static async Task PresentChallengeAsync(
        OperationContext context,
        IAccountProvider provider,
        AccountChallenge challenge,
        CancellationToken ct)
    {
        var prompt = challenge.Kind switch
        {
            AccountChallengeKind.DeviceCode => new OperationPrompt(
                string.Empty,
                PromptKind.Show,
                $"{provider.DisplayName} sign-in",
                Lines:
                [
                    $"URI: {challenge.Uri}",
                    $"Code: {challenge.Code}",
                    challenge.Hint ?? $"Waiting for {provider.DisplayName} sign-in to complete...",
                ],
                RequiresAnswer: false),
            AccountChallengeKind.BrowserUri => new OperationPrompt(
                string.Empty,
                PromptKind.OpenUrl,
                $"{provider.DisplayName} sign-in",
                DefaultText: challenge.Uri,
                Lines:
                [
                    challenge.Uri ?? string.Empty,
                    challenge.Hint ?? "Complete sign-in in your browser.",
                ],
                RequiresAnswer: false),
            AccountChallengeKind.Credentials => new OperationPrompt(
                string.Empty,
                PromptKind.Show,
                $"{provider.DisplayName} sign-in",
                Lines: [challenge.Hint ?? "Enter your credentials in the prompt."],
                RequiresAnswer: false),
            AccountChallengeKind.ApiKey => new OperationPrompt(
                string.Empty,
                PromptKind.Show,
                $"{provider.DisplayName} sign-in",
                Lines: string.IsNullOrWhiteSpace(challenge.Hint)
                    ? [challenge.Label ?? "Enter an API key in the prompt."]
                    : [challenge.Label ?? "Enter an API key in the prompt.", challenge.Hint],
                RequiresAnswer: false),
            _ => null,
        };
        if (prompt is not null)
            await context.PromptAsync(prompt, ct).ConfigureAwait(false);
    }

    private static async Task<AccountCredentialInput?> AskCredentialsAsync(
        OperationContext context,
        IAccountProvider provider,
        AccountCredentialRequest request,
        string? usernameHint,
        CancellationToken ct)
    {
        var prefix = string.IsNullOrWhiteSpace(request.Message)
            ? provider.DisplayName
            : $"{provider.DisplayName}: {request.Message}";
        var username = request.DefaultUsername ?? usernameHint;
        if (request.RequiresUsername)
        {
            var answer = await context.PromptAsync(
                new OperationPrompt(
                    string.Empty,
                    PromptKind.Text,
                    $"{prefix} username",
                    DefaultText: username,
                    RequiresAnswer: true),
                ct).ConfigureAwait(false);
            username = answer.Text;
            if (string.IsNullOrWhiteSpace(username))
                return null;
        }
        username ??= string.Empty;
        var password = string.Empty;
        if (request.RequiresPassword)
        {
            var answer = await context.PromptAsync(
                new OperationPrompt(
                    string.Empty,
                    PromptKind.Secret,
                    $"{prefix} password",
                    RequiresAnswer: true),
                ct).ConfigureAwait(false);
            password = answer.Text ?? string.Empty;
            if (password.Length == 0)
                return null;
        }
        string? totp = null;
        if (request.RequiresTotp)
        {
            var answer = await context.PromptAsync(
                new OperationPrompt(
                    string.Empty,
                    PromptKind.Secret,
                    $"{prefix} one-time code",
                    RequiresAnswer: true),
                ct).ConfigureAwait(false);
            totp = answer.Text;
            if (string.IsNullOrWhiteSpace(totp))
                return null;
        }
        return new AccountCredentialInput(username, password, totp);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<AccountRefreshOutcome>> RefreshAccountAsync(
        string accountId,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        var id = RequireText(accountId, nameof(accountId));
        EffectPlanner.RequireSingleStep(consent, EffectKind.Write, EffectKind.Network, EffectKind.Secret);
        AuthorizeDependency(_deps.AccountService, "account.refresh");
        AuthorizeDependency(_deps.Accounts, "account.refresh");
        AuthorizeDependency(_deps.AccountBroker ?? _deps.AccountService, "account.refresh");
        await EnsureAccountProvidersDispatchableAsync("account.refresh", ct).ConfigureAwait(false);
        var state = Snapshot();
        var input = EffectPlanner.Fingerprint("account.refresh", id);
        var fingerprint = EffectPlanner.RequestFingerprint(
            "account.refresh", input, state, null, consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Refresh account {id}",
            "account.refresh",
            async (context, token) =>
            {
                try
                {
                    var service = Require(_deps.AccountService, "account-service");
                    var result = await service.RefreshAsync(id, token).ConfigureAwait(false);
                    var selected = _deps.Accounts is not null
                        && (await _deps.Accounts.GetSelectedAsync("default", token)
                            .ConfigureAwait(false))?.Id == result.Account.Id;
                    var summary = ToSummary(
                        result.Account,
                        selected,
                        _deps.AccountBroker ?? service);
                    _state.PublishDomain("accounts", operationId: context.OperationId);
                    return OperationRunResult<AccountRefreshOutcome>.Success(
                        new AccountRefreshOutcome(
                            summary,
                            result.CredentialsRotated,
                            result.OldCredentialCleanupPending));
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    return OperationRunResult<AccountRefreshOutcome>.Failure(
                        ApiErrorMapper.Map(exception));
                }
            });
    }

    /// <inheritdoc />
    public async Task<OperationHandle<AccountRemoveOutcome>> RemoveAccountAsync(
        string accountId,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        var id = RequireText(accountId, nameof(accountId));
        EffectPlanner.RequireSingleStep(consent, EffectKind.Delete);
        AuthorizeDependency(_deps.AccountService, "account.remove");
        AuthorizeDependency(_deps.Accounts, "account.remove");
        AuthorizeDependency(_deps.AccountBroker ?? _deps.AccountService, "account.remove");
        await EnsureAccountProvidersDispatchableAsync("account.remove", ct).ConfigureAwait(false);
        var state = Snapshot();
        var input = EffectPlanner.Fingerprint("account.remove", id);
        var fingerprint = EffectPlanner.RequestFingerprint(
            "account.remove", input, state, null, consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Remove account {id}",
            "account.remove",
            async (context, token) => await RunOperationAsync(async inner =>
            {
                var service = Require(_deps.AccountService, "account-service");
                var accounts = Require(_deps.Accounts, "accounts");
                var existing = await accounts.GetAsync(id, inner).ConfigureAwait(false)
                    ?? throw new ApiException(new ApiError(
                        "account.not-found",
                        $"Account '{id}' does not exist."));
                await service.LogoutAsync(existing.Id, inner).ConfigureAwait(false);
                _state.PublishDomain(
                    "accounts",
                    operationId: context.OperationId);
                return OperationRunResult<AccountRemoveOutcome>.Success(
                    new AccountRemoveOutcome(existing.Id, Removed: true));
            }, token).ConfigureAwait(false));
    }
}
