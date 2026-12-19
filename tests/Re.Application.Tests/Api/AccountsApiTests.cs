using System.Text.Json;
using FluentAssertions;
using Re.Accounts;
using Re.Application.Api;
using Re.Product;
using Re.Product.Api;
using Re.Testing;

namespace Re.Application.Tests.Api;

public sealed class AccountsApiTests
{
    private static ConsentGrant WriteGrant => new(Granted: [EffectKind.Write]);
    private static ConsentGrant LoginGrant =>
        new(Granted: [EffectKind.Write, EffectKind.Network, EffectKind.Secret]);

    private sealed class Rig
    {
        public required ApplicationRuntime Runtime { get; init; }
        public required AccountRepository Accounts { get; init; }
        public required AccountService Service { get; init; }
        public required AccountProviderRegistry Providers { get; init; }
    }

    private static Rig Create(params IAccountProvider[] providers)
    {
        var store = new InMemoryStore();
        var repository = new AccountRepository(store);
        var registry = new AccountProviderRegistry();
        foreach (var provider in providers)
            registry.Register(provider);
        var vault = new InMemorySecretVault();
        var service = new AccountService(repository, registry, () => vault);
        var game = new ApiFakeGame(ApiFixtures.Status());
        var games = new GameStatusRegistry();
        games.Add(game);
        var runtime = ApplicationRuntime.Create(new ApplicationApiDependencies
        {
            Games = games,
            Targets = new GameTargetRegistry(games),
            Accounts = repository,
            AccountService = service,
            AccountProviders = registry,
            AccountBroker = service,
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
        });
        return new Rig
        {
            Runtime = runtime,
            Accounts = repository,
            Service = service,
            Providers = registry,
        };
    }

    [Fact]
    public async Task QueryAccounts_exposes_non_secret_summaries_providers_and_bindings()
    {
        var provider = new ApiFakeAccountProvider("test-provider", "Test Provider");
        var rig = Create(provider);
        await rig.Accounts.SaveAsync(new Account
        {
            Id = "offline:player",
            Provider = AccountProviders.Offline,
            Username = "Player",
        });
        await rig.Accounts.SaveAsync(new Account
        {
            Id = "test-provider:stored",
            Provider = provider.Id,
            Username = "Stored",
            CredentialHandle = "vault-handle-must-not-leak",
        });
        await rig.Accounts.SelectAsync("offline:player");

        var state = await rig.Runtime.Api.QueryAccountsAsync(new AccountsQuery(IncludeBindings: true));

        state.Accounts.Should().HaveCount(2);
        state.SelectedAccountId.Should().Be("offline:player");
        state.Providers.Should().ContainSingle(entry => entry.Id == provider.Id);
        state.Bindings.Should().ContainSingle(binding => binding.AccountId == "offline:player");
        state.DaemonEpoch.Should().Be(rig.Runtime.State.Snapshot().DaemonEpoch);
        var json = JsonSerializer.Serialize(state, ApplicationApiJsonContext.Default.AccountsState);
        json.Should().NotContain("vault-handle-must-not-leak")
            .And.NotContain("credentialHandle")
            .And.NotContain("super-secret-token");
    }

    [Fact]
    public async Task Account_bindings_select_and_page_with_consumer_filter()
    {
        var rig = Create(new ApiFakeAccountProvider("test-provider", "Test Provider"));
        await rig.Accounts.SaveAsync(new Account
        {
            Id = "offline:one",
            Provider = AccountProviders.Offline,
            Username = "One",
        });
        await rig.Accounts.SaveAsync(new Account
        {
            Id = "offline:two",
            Provider = AccountProviders.Offline,
            Username = "Two",
        });

        var bound = await rig.Runtime.Api.SetAccountBindingAsync(
            "game:alpha", "offline:one", WriteGrant);
        bound.ConsumerId.Should().Be("game:alpha");
        bound.AccountId.Should().Be("offline:one");
        await rig.Runtime.Api.SetAccountBindingAsync("game:beta", "offline:two", WriteGrant);

        var page = await rig.Runtime.Api.QueryAccountBindingsAsync("game:alpha");
        page.Items.Should().ContainSingle(binding => binding.AccountId == "offline:one");

        var missing = () => rig.Runtime.Api.SetAccountBindingAsync(
            "game:alpha", "offline:missing", WriteGrant);
        (await missing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("account.not-found");

        var noAccounts = ApplicationRuntime.Create(new ApplicationApiDependencies
        {
            Games = new GameStatusRegistry(),
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
        });
        var unavailable = () => noAccounts.Api.QueryAccountBindingsAsync();
        (await unavailable.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
    }

    [Fact]
    public async Task Offline_login_creates_selects_and_returns_a_safe_summary()
    {
        var provider = new ApiFakeAccountProvider(AccountProviders.Offline, "Offline");
        var rig = Create(provider);
        var handle = await rig.Runtime.Api.StartLoginAsync(
            new AccountLoginCommand(AccountProviders.Offline, Name: "LocalPlayer"), LoginGrant);

        var outcome = await handle.WaitAsync();

        outcome.IsSuccess.Should().BeTrue();
        outcome.Value!.Selected.Should().BeTrue();
        outcome.Value.Account.Username.Should().Be("LocalPlayer");
        outcome.Value.Account.Offline.Should().BeTrue();
        var selected = await rig.Accounts.GetSelectedAsync("default");
        selected!.Username.Should().Be("LocalPlayer");
    }

    [Fact]
    public async Task Online_login_prompts_for_credentials_and_secret_answers_never_leak()
    {
        var provider = new ApiFakeAccountProvider("test-provider", "Test Provider")
        {
            Challenge = AccountChallenge.Browser("https://example.invalid/sign-in"),
            RequireCredentials = true,
            RequireSecret = true,
        };
        var rig = Create(provider);
        var handle = await rig.Runtime.Api.StartLoginAsync(
            new AccountLoginCommand("test-provider", UsernameHint: "hinted"), LoginGrant);
        var events = new List<OperationEvent>();
        await using var watcher = rig.Runtime.Api
            .WatchOperationAsync(handle.OperationId, 0)
            .GetAsyncEnumerator();

        async Task<OperationPromptEvent> NextAnswerablePromptAsync()
        {
            while (await watcher.MoveNextAsync())
            {
                if (watcher.Current is OperationPromptEvent prompt && prompt.Prompt.RequiresAnswer)
                    return prompt;
            }
            throw new InvalidOperationException("No answerable prompt was emitted.");
        }

        async Task CollectUntilFinishedAsync()
        {
            while (await watcher.MoveNextAsync())
            {
                events.Add(watcher.Current);
                if (watcher.Current is OperationFinishedEvent)
                    return;
            }
            throw new InvalidOperationException("No finished event was emitted.");
        }

        // The first event is the informational browser challenge.
        (await watcher.MoveNextAsync()).Should().BeTrue();
        var show = watcher.Current.Should().BeOfType<OperationPromptEvent>().Subject;
        show.Prompt.Kind.Should().Be(PromptKind.OpenUrl);
        show.Prompt.RequiresAnswer.Should().BeFalse();
        events.Add(show);

        var usernamePrompt = await NextAnswerablePromptAsync();
        events.Add(usernamePrompt);
        usernamePrompt.Prompt.Kind.Should().Be(PromptKind.Text);
        var invalid = () => rig.Runtime.Api.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(usernamePrompt.Prompt.PromptId, Confirmed: true));
        (await invalid.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.PromptInvalidAnswer);

        var wrong = () => rig.Runtime.Api.AnswerPromptAsync(
            handle.OperationId, new PromptAnswer("wrong-prompt", Text: "x"));
        (await wrong.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.PromptNotFound);

        await rig.Runtime.Api.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(usernamePrompt.Prompt.PromptId, Text: "alice"));
        var stale = () => rig.Runtime.Api.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(usernamePrompt.Prompt.PromptId, Text: "again"));
        (await stale.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.PromptStale);

        var passwordPrompt = await NextAnswerablePromptAsync();
        events.Add(passwordPrompt);
        passwordPrompt.Prompt.Kind.Should().Be(PromptKind.Secret);
        await rig.Runtime.Api.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(passwordPrompt.Prompt.PromptId, Text: "very-secret-password"));

        var secretPrompt = await NextAnswerablePromptAsync();
        events.Add(secretPrompt);
        await rig.Runtime.Api.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(secretPrompt.Prompt.PromptId, Text: "very-secret-api-key"));

        await CollectUntilFinishedAsync();
        var outcome = await handle.WaitAsync();

        outcome.IsSuccess.Should().BeTrue();
        outcome.Value!.Account.Username.Should().Be("alice");
        outcome.Value.Account.Health.Should().NotBeNull();
        var serialized = string.Join("\n", events.Select(evt => evt switch
        {
            OperationPromptEvent prompt => JsonSerializer.Serialize(
                prompt, ApplicationApiJsonContext.Default.OperationPromptEvent),
            OperationFinishedEvent finished => JsonSerializer.Serialize(
                finished, ApplicationApiJsonContext.Default.OperationFinishedEvent),
            OperationProgressEvent progress => JsonSerializer.Serialize(
                progress, ApplicationApiJsonContext.Default.OperationProgressEvent),
            OperationLogEvent log => JsonSerializer.Serialize(
                log, ApplicationApiJsonContext.Default.OperationLogEvent),
            _ => evt.ToString(),
        }));
        serialized.Should().NotContain("very-secret-password")
            .And.NotContain("very-secret-api-key")
            .And.NotContain("super-secret-token");
    }

    [Fact]
    public async Task Refresh_and_remove_account_run_as_hosted_operations_with_consent()
    {
        var provider = new ApiFakeAccountProvider("test-provider", "Test Provider");
        var rig = Create(provider);
        var login = await rig.Runtime.Api.StartLoginAsync(
            new AccountLoginCommand("test-provider"), LoginGrant);
        var loggedIn = await login.WaitAsync();
        loggedIn.IsSuccess.Should().BeTrue(
            $"status={loggedIn.Status}, error={loggedIn.Error?.Code}: {loggedIn.Error?.Message}");
        var accountId = loggedIn.Value!.Account.Id;

        var refresh = await rig.Runtime.Api.RefreshAccountAsync(accountId, LoginGrant);
        var refreshed = await refresh.WaitAsync();
        refreshed.IsSuccess.Should().BeTrue();
        refreshed.Value!.CredentialsRotated.Should().BeTrue();
        refreshed.Value.Account.Id.Should().Be(accountId);

        var missingConsent = () => rig.Runtime.Api.RemoveAccountAsync(
            accountId, new ConsentGrant());
        (await missingConsent.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var remove = await rig.Runtime.Api.RemoveAccountAsync(
            accountId, new ConsentGrant(Granted: [EffectKind.Delete]));
        var removed = await remove.WaitAsync();
        removed.IsSuccess.Should().BeTrue();
        removed.Value!.Removed.Should().BeTrue();
        (await rig.Accounts.GetAsync(accountId)).Should().BeNull();
    }

    [Fact]
    public async Task Login_and_refresh_failures_keep_stable_account_codes()
    {
        var provider = new ApiFakeAccountProvider("test-provider", "Test Provider");
        var rig = Create(provider);
        var unavailable = await rig.Runtime.Api.StartLoginAsync(
            new AccountLoginCommand("missing-provider"), LoginGrant);
        var unavailableOutcome = await unavailable.WaitAsync();
        unavailableOutcome.IsSuccess.Should().BeFalse();
        unavailableOutcome.Error!.Code.Should().Be("account.provider-unavailable");

        provider.LoginFailure = new AccountProviderException("authentication-failed", "bad credentials");
        var failed = await rig.Runtime.Api.StartLoginAsync(
            new AccountLoginCommand("test-provider"), LoginGrant);
        var failedOutcome = await failed.WaitAsync();
        failedOutcome.IsSuccess.Should().BeFalse();
        failedOutcome.Error!.Code.Should().Be("account.authentication-failed");

        var refresh = await rig.Runtime.Api.RefreshAccountAsync("absent-account", LoginGrant);
        var refreshOutcome = await refresh.WaitAsync();
        refreshOutcome.IsSuccess.Should().BeFalse();
        refreshOutcome.Error!.Code.Should().Be("account.not-found");
    }

    [Fact]
    public async Task Refresh_repeats_without_key_and_reused_key_detects_state_and_catalog_changes()
    {
        var provider = new ApiFakeAccountProvider("test-provider", "Test Provider");
        var rig = Create(provider);
        var login = await rig.Runtime.Api.StartLoginAsync(
            new AccountLoginCommand("test-provider"), LoginGrant);
        var accountId = (await login.WaitAsync()).Value!.Account.Id;

        var first = await rig.Runtime.Api.RefreshAccountAsync(accountId, LoginGrant);
        (await first.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).IsSuccess.Should().BeTrue();
        var second = await rig.Runtime.Api.RefreshAccountAsync(accountId, LoginGrant);
        second.AlreadyRunning.Should().BeFalse();
        second.OperationId.Should().NotBe(first.OperationId);
        (await second.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).IsSuccess.Should().BeTrue();
        provider.Calls.Count(call => call == "refresh").Should().Be(2);

        var failing = await rig.Runtime.Api.RefreshAccountAsync(
            "missing-explicit", LoginGrant, idempotencyKey: "key-refresh-retry");
        var failed = await failing.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        failed.IsSuccess.Should().BeFalse();
        failed.Error!.Code.Should().Be("account.not-found");
        var retry = await rig.Runtime.Api.RefreshAccountAsync(
            "missing-explicit", LoginGrant, idempotencyKey: "key-refresh-retry");
        retry.AlreadyRunning.Should().BeTrue();
        retry.OperationId.Should().Be(failing.OperationId);

        rig.Runtime.NotifyCatalogChanged("gen-2", "digest-2", "permissive", "4");
        var catalogConflict = () => rig.Runtime.Api.RefreshAccountAsync(
            "missing-explicit", LoginGrant, idempotencyKey: "key-refresh-retry");
        (await catalogConflict.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationIdConflict);

        var stateFirst = await rig.Runtime.Api.RefreshAccountAsync(
            "missing-state", LoginGrant, idempotencyKey: "key-state-retry");
        await stateFirst.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        rig.Runtime.State.PublishDomain("accounts");
        var stateConflict = () => rig.Runtime.Api.RefreshAccountAsync(
            "missing-state", LoginGrant, idempotencyKey: "key-state-retry");
        (await stateConflict.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationIdConflict);
    }

    [Fact]
    public async Task Binding_mutations_require_planless_write_consent_without_side_effects()
    {
        var rig = Create(new ApiFakeAccountProvider("test-provider", "Test Provider"));
        await rig.Accounts.SaveAsync(new Account
        {
            Id = "offline:one",
            Provider = AccountProviders.Offline,
            Username = "One",
        });
        var before = rig.Runtime.State.Snapshot();

        var missing = () => rig.Runtime.Api.SetAccountBindingAsync(
            "game:alpha", "offline:one", new ConsentGrant());
        (await missing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var incomplete = () => rig.Runtime.Api.SetAccountBindingAsync(
            "game:alpha", "offline:one", new ConsentGrant(Granted: [EffectKind.Delete]));
        (await incomplete.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var stale = () => rig.Runtime.Api.SetAccountBindingAsync(
            "game:alpha",
            "offline:one",
            new ConsentGrant("stale-plan", "stale-hash", [EffectKind.Write]));
        (await stale.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        (await rig.Accounts.ListBindingsAsync()).Should().BeEmpty();
        rig.Runtime.State.Snapshot().Should().Be(before);

        var bound = await rig.Runtime.Api.SetAccountBindingAsync(
            "game:alpha", "offline:one", WriteGrant);
        bound.ConsumerId.Should().Be("game:alpha");
        bound.AccountId.Should().Be("offline:one");
        (await rig.Accounts.ListBindingsAsync()).Should().ContainSingle(binding =>
            binding.ConsumerId == "game:alpha" && binding.AccountId == "offline:one");
    }

    [Fact]
    public async Task Login_and_refresh_require_planless_write_network_secret_consent_without_side_effects()
    {
        var provider = new ApiFakeAccountProvider("test-provider", "Test Provider");
        var rig = Create(provider);
        var before = rig.Runtime.State.Snapshot();

        var missing = () => rig.Runtime.Api.StartLoginAsync(
            new AccountLoginCommand("test-provider"), new ConsentGrant());
        (await missing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var incomplete = () => rig.Runtime.Api.StartLoginAsync(
            new AccountLoginCommand("test-provider"),
            new ConsentGrant(Granted: [EffectKind.Write, EffectKind.Network]));
        (await incomplete.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var stale = () => rig.Runtime.Api.StartLoginAsync(
            new AccountLoginCommand("test-provider"),
            new ConsentGrant(
                "stale-plan",
                "stale-hash",
                [EffectKind.Write, EffectKind.Network, EffectKind.Secret]));
        (await stale.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        provider.Calls.Should().BeEmpty();
        (await rig.Accounts.ListAsync()).Should().BeEmpty();
        rig.Runtime.State.Snapshot().Should().Be(before);

        var login = await rig.Runtime.Api.StartLoginAsync(
            new AccountLoginCommand("test-provider"), LoginGrant);
        var loggedIn = await login.WaitAsync();
        loggedIn.IsSuccess.Should().BeTrue();
        var accountId = loggedIn.Value!.Account.Id;
        var accountBefore = await rig.Accounts.GetAsync(accountId);
        var revisionBeforeRefresh = rig.Runtime.State.Snapshot().Revision;
        provider.Calls.Count(call => call == "refresh").Should().Be(0);

        var refreshMissing = () => rig.Runtime.Api.RefreshAccountAsync(
            accountId, new ConsentGrant());
        (await refreshMissing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var refreshIncomplete = () => rig.Runtime.Api.RefreshAccountAsync(
            accountId, new ConsentGrant(Granted: [EffectKind.Write]));
        (await refreshIncomplete.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var refreshStale = () => rig.Runtime.Api.RefreshAccountAsync(
            accountId,
            new ConsentGrant(
                "stale-plan",
                "stale-hash",
                [EffectKind.Write, EffectKind.Network, EffectKind.Secret]));
        (await refreshStale.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        provider.Calls.Count(call => call == "refresh").Should().Be(0);
        (await rig.Accounts.GetAsync(accountId)).Should().BeEquivalentTo(accountBefore);
        rig.Runtime.State.Snapshot().Revision.Should().Be(revisionBeforeRefresh);

        var refresh = await rig.Runtime.Api.RefreshAccountAsync(accountId, LoginGrant);
        (await refresh.WaitAsync()).IsSuccess.Should().BeTrue();
        provider.Calls.Count(call => call == "refresh").Should().Be(1);
    }

    [Fact]
    public async Task Login_and_refresh_idempotency_fingerprints_include_consent_effects()
    {
        var provider = new ApiFakeAccountProvider("test-provider", "Test Provider")
        {
            LoginFailure = new AccountProviderException("authentication-failed", "bad credentials"),
        };
        var rig = Create(provider);
        var differentLoginConsent = new ConsentGrant(Granted:
        [
            EffectKind.Write,
            EffectKind.Network,
            EffectKind.Secret,
            EffectKind.Process,
        ]);

        var login = await rig.Runtime.Api.StartLoginAsync(
            new AccountLoginCommand("test-provider"),
            LoginGrant,
            idempotencyKey: "login-consent-fingerprint");
        var failedLogin = await login.WaitAsync();
        failedLogin.IsSuccess.Should().BeFalse();
        var loginConflict = () => rig.Runtime.Api.StartLoginAsync(
            new AccountLoginCommand("test-provider"),
            differentLoginConsent,
            idempotencyKey: "login-consent-fingerprint");
        (await loginConflict.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationIdConflict);

        var refresh = await rig.Runtime.Api.RefreshAccountAsync(
            "missing-explicit",
            LoginGrant,
            idempotencyKey: "refresh-consent-fingerprint");
        var failedRefresh = await refresh.WaitAsync();
        failedRefresh.IsSuccess.Should().BeFalse();
        var refreshConflict = () => rig.Runtime.Api.RefreshAccountAsync(
            "missing-explicit",
            differentLoginConsent,
            idempotencyKey: "refresh-consent-fingerprint");
        (await refreshConflict.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationIdConflict);
    }
}
