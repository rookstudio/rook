using System.Collections.Concurrent;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Application.Accounts;

namespace Re.Application.Tests.Accounts;

public sealed class AccountApplicationServiceTests
{
    private const string AccessSentinel = "access-SENTINEL-9173";
    private const string RefreshSentinel = "refresh-SENTINEL-3187";

    [Fact]
    public async Task OfflineAccountIsExplicitAndContainsNoCredential()
    {
        var fixture = new Fixture();

        var result = await fixture.Service.CreateOfflineAsync(
            "account:create:local", "local", "Player_1");

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(new ProductAccount(
            "local", "offline", "914e9094-dd43-376a-a052-b63bf94389aa",
            "Player_1", null, true));
        fixture.Repository.Items["local"].CredentialHandle.Should().BeNull();
        AssertSurfaceIsSecretFree(result);
    }

    [Fact]
    public async Task MachineLoginReturnsChallengeWithoutPollingOrPersisting()
    {
        var fixture = new Fixture();

        var result = await fixture.Service.LoginMicrosoftAsync(
            "account:login:msa",
            new MicrosoftAccountLoginRequest("msa", AccountLoginMode.MachineReadable));

        result.Value!.State.Should().Be(AccountLoginState.ChallengeRequired);
        result.Value.Challenge.Should().NotBeNull();
        fixture.Provider.CompleteCalls.Should().Be(0);
        fixture.Repository.Items.Should().BeEmpty();
        fixture.Vault.Values.Should().BeEmpty();
        AssertSurfaceIsSecretFree(result);
    }

    [Fact]
    public async Task InteractiveLoginStoresBundleBeforeMetadataAndExposesNoToken()
    {
        var fixture = new Fixture();

        var result = await fixture.Service.LoginMicrosoftAsync(
            "account:login:msa",
            new MicrosoftAccountLoginRequest("msa", AccountLoginMode.Interactive));

        result.Value!.State.Should().Be(AccountLoginState.Completed);
        fixture.Events.Should().ContainInOrder("vault.store", "repository.save");
        fixture.Repository.Items["msa"].CredentialHandle.Should().NotBeNull();
        AssertSurfaceIsSecretFree(result);
    }

    [Fact]
    public async Task RefreshRotatesNewSecretThenMetadataThenDeletesOld()
    {
        var fixture = new Fixture();
        await fixture.Service.LoginMicrosoftAsync(
            "login", new MicrosoftAccountLoginRequest("msa", AccountLoginMode.Interactive));
        fixture.Events.Clear();

        var result = await fixture.Service.RefreshAsync("refresh", "msa");

        fixture.Events.Should().ContainInOrder(
            "vault.use", "vault.store", "repository.save", "vault.delete");
        result.Value!.Username.Should().Be("RefreshedPlayer");
        AssertSurfaceIsSecretFree(result);
    }

    [Fact]
    public async Task CancellationBeforeCompletionLeavesNoHalfAccount()
    {
        var fixture = new Fixture();
        fixture.Provider.CancelCompletion = true;

        var act = () => fixture.Service.LoginMicrosoftAsync(
            "login", new MicrosoftAccountLoginRequest("msa", AccountLoginMode.Interactive));

        await act.Should().ThrowAsync<OperationCanceledException>();
        fixture.Repository.Items.Should().BeEmpty();
        fixture.Vault.Values.Should().BeEmpty();
    }

    [Fact]
    public async Task FailedMetadataCommitCleansReplacementAndKeepsOldCredential()
    {
        var fixture = new Fixture();
        await fixture.Service.LoginMicrosoftAsync(
            "login", new MicrosoftAccountLoginRequest("msa", AccountLoginMode.Interactive));
        var old = fixture.Repository.Items["msa"].CredentialHandle!.Value;
        fixture.Repository.FailNextSave = true;

        var act = () => fixture.Service.RefreshAsync("refresh", "msa");

        await act.Should().ThrowAsync<InvalidOperationException>();
        fixture.Vault.Values.Should().ContainKey(old);
        fixture.Vault.Values.Should().HaveCount(1);
        fixture.Repository.Items["msa"].CredentialHandle.Should().Be(old);
    }

    [Fact]
    public async Task UseListShowAndLogoutReturnOnlySafeProjection()
    {
        var fixture = new Fixture();
        await fixture.Service.LoginMicrosoftAsync(
            "login", new MicrosoftAccountLoginRequest("msa", AccountLoginMode.Interactive));

        var selected = await fixture.Service.UseAsync("use", "msa");
        var shown = await fixture.Service.ShowAsync("show", "msa");
        var listed = await fixture.Service.ListAsync("list");
        var loggedOut = await fixture.Service.LogoutAsync("logout", "msa");

        fixture.Repository.Selected.Should().Be("msa");
        fixture.Repository.Items.Should().BeEmpty();
        fixture.Vault.Values.Should().BeEmpty();
        AssertSurfaceIsSecretFree(selected);
        AssertSurfaceIsSecretFree(shown);
        AssertSurfaceIsSecretFree(listed);
        AssertSurfaceIsSecretFree(loggedOut);
    }

    private static void AssertSurfaceIsSecretFree<T>(OperationResult<T> result)
    {
        var json = JsonSerializer.Serialize(result);
        json.Should().NotContain(AccessSentinel);
        json.Should().NotContain(RefreshSentinel);
        json.Should().NotContain("CredentialHandle");
        json.Should().NotContain("SecretRef");
    }

    private sealed class Fixture
    {
        public List<string> Events { get; } = [];
        public FakeRepository Repository { get; }
        public FakeVault Vault { get; }
        public FakeProvider Provider { get; } = new();
        public AccountApplicationService Service { get; }

        public Fixture()
        {
            Repository = new FakeRepository(Events);
            Vault = new FakeVault(Events);
            Service = new AccountApplicationService(Repository, Vault, Provider);
        }
    }

    private sealed class FakeRepository(List<string> events) : IProductAccountRepository
    {
        public Dictionary<string, StoredProductAccount> Items { get; } = [];
        public string? Selected { get; private set; }
        public bool FailNextSave { get; set; }

        public Task<StoredProductAccount?> GetAsync(string id, CancellationToken ct = default) =>
            Task.FromResult(Items.GetValueOrDefault(id));

        public Task<IReadOnlyList<StoredProductAccount>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StoredProductAccount>>(Items.Values.ToArray());

        public Task SaveAsync(StoredProductAccount account, CancellationToken ct = default)
        {
            events.Add("repository.save");
            if (FailNextSave)
            {
                FailNextSave = false;
                throw new InvalidOperationException("simulated commit failure");
            }
            Items[account.Account.Id] = account;
            return Task.CompletedTask;
        }

        public Task<bool> DeleteAsync(string id, CancellationToken ct = default) =>
            Task.FromResult(Items.Remove(id));

        public Task SelectAsync(string id, CancellationToken ct = default)
        {
            Selected = id;
            return Task.CompletedTask;
        }

        public Task<StoredProductAccount?> GetSelectedAsync(CancellationToken ct = default) =>
            Task.FromResult(Selected is null ? null : Items.GetValueOrDefault(Selected));
    }

    private sealed class FakeVault(List<string> events) : ISecretVault
    {
        private int _next;
        public ConcurrentDictionary<SecretRef, string> Values { get; } = new();

        public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default)
        {
            events.Add("vault.store");
            var reference = new SecretRef($"private/{++_next}");
            Values[reference] = value;
            return Task.FromResult(reference);
        }

        public Task<T> UseAsync<T>(
            SecretRef reference,
            Func<string, Task<T>> use,
            CancellationToken ct = default)
        {
            events.Add("vault.use");
            return use(Values[reference]);
        }

        public Task DeleteAsync(SecretRef reference, CancellationToken ct = default)
        {
            events.Add("vault.delete");
            Values.TryRemove(reference, out _);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeProvider : IMicrosoftAccountProvider
    {
        public int CompleteCalls { get; private set; }
        public bool CancelCompletion { get; set; }

        public Task<AccountLoginChallenge> BeginAsync(CancellationToken ct = default) =>
            Task.FromResult(new AccountLoginChallenge(
                "attempt-1",
                new Uri("https://microsoft.com/link"),
                "ABCD-EFGH",
                DateTimeOffset.UtcNow.AddMinutes(10),
                TimeSpan.FromSeconds(5)));

        public Task<ProviderAuthentication> CompleteAsync(
            AccountLoginChallenge challenge,
            CancellationToken ct = default)
        {
            CompleteCalls++;
            if (CancelCompletion)
                throw new OperationCanceledException(ct);
            return Task.FromResult(Authentication("Player"));
        }

        public Task<ProviderAuthentication> RefreshAsync(
            ProviderCredential credential,
            CancellationToken ct = default) =>
            Task.FromResult(Authentication("RefreshedPlayer"));

        private static ProviderAuthentication Authentication(string name) => new(
            "profile-uuid",
            name,
            new ProviderCredential(
                AccessSentinel,
                RefreshSentinel,
                DateTimeOffset.UtcNow.AddHours(1)));
    }
}
