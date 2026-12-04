using System.Runtime.CompilerServices;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Testing;

namespace Re.Cli.Tests;

public sealed class OfflineIdentitiesTests
{
    [Fact]
    public async Task EnsureStoresUuidPerConsumerWithoutOverwritingAnotherConsumer()
    {
        var store = new InMemoryStore();
        var accounts = new AccountRepository(store);
        var identities = new OfflineIdentities(accounts, store);

        var first = await identities.EnsureAsync("Steve", "uuid-hytale", "hytale");
        var second = await identities.EnsureAsync("Steve", "uuid-other", "other");

        first.AccountId.Should().Be("offline:steve");
        first.Name.Should().Be("Steve");
        first.Uuid.Should().Be("uuid-hytale");
        first.ConsumerId.Should().Be("hytale");
        first.Selected.Should().BeTrue();
        second.Uuid.Should().Be("uuid-other");

        var account = await accounts.GetAsync("offline:steve");
        account.Should().NotBeNull();
        account!.Profiles!["hytale"].Should().Be("uuid-hytale");
        account.Profiles!["other"].Should().Be("uuid-other");
    }

    [Fact]
    public async Task EnsureNeverRegeneratesAnExistingConsumerUuid()
    {
        var store = new InMemoryStore();
        var accounts = new AccountRepository(store);
        var identities = new OfflineIdentities(accounts, store);

        await identities.EnsureAsync("Alex", "uuid-first", "hytale");
        var replaced = await identities.EnsureAsync("Alex", "uuid-second", "hytale");
        var withoutUuid = await identities.EnsureAsync("Alex", null, "hytale");

        replaced.Uuid.Should().Be("uuid-first");
        withoutUuid.Uuid.Should().Be("uuid-first");
        (await accounts.GetAsync("offline:alex"))!.Profiles!["hytale"].Should().Be("uuid-first");
    }

    [Fact]
    public async Task ConcurrentEnsuresKeepBothConsumerUuids()
    {
        var store = new InMemoryStore();
        var accounts = new AccountRepository(store);
        var identities = new OfflineIdentities(accounts, store);

        await Task.WhenAll(
            identities.EnsureAsync("Steve", "uuid-first", "consumer-a"),
            identities.EnsureAsync("Steve", "uuid-second", "consumer-b"));

        var profiles = (await accounts.GetAsync("offline:steve"))!.Profiles!;
        profiles["consumer-a"].Should().Be("uuid-first");
        profiles["consumer-b"].Should().Be("uuid-second");
    }

    [Fact]
    public async Task ConsumerScopedListUsesThatConsumersUuidAndSelection()
    {
        var store = new InMemoryStore();
        var accounts = new AccountRepository(store);
        var identities = new OfflineIdentities(accounts, store);
        await identities.EnsureAsync("Alex", "uuid-alex", "hytale");
        await identities.EnsureAsync("Steve", "uuid-steve", "other");

        var forHytale = await identities.ListAsync("hytale");
        var unscoped = await identities.ListAsync();

        forHytale.Should().ContainSingle();
        forHytale[0].AccountId.Should().Be("offline:alex");
        forHytale[0].Uuid.Should().Be("uuid-alex");
        forHytale[0].Selected.Should().BeTrue();

        unscoped.Select(identity => identity.AccountId)
            .Should().Equal("offline:alex", "offline:steve");
        unscoped.Select(identity => identity.ConsumerId).Should().OnlyContain(id => id == "default");
        unscoped[0].Selected.Should().BeTrue();
        unscoped[0].Uuid.Should().BeEmpty();
        unscoped[1].Selected.Should().BeFalse();
    }

    [Fact]
    public async Task GetReadsOnlyOfflineIdentities()
    {
        var store = new InMemoryStore();
        var accounts = new AccountRepository(store);
        var identities = new OfflineIdentities(accounts, store);
        await identities.EnsureAsync("Steve", "uuid-steve", "default");
        await accounts.SaveAsync(new Account
        {
            Id = "microsoft:online",
            Provider = AccountProviders.Microsoft,
            Username = "Online",
        });

        var offline = await identities.GetAsync("offline:steve");
        var online = await identities.GetAsync("microsoft:online");
        var missing = await identities.GetAsync("offline:missing");

        offline.Should().NotBeNull();
        offline!.Uuid.Should().Be("uuid-steve");
        offline.Selected.Should().BeTrue();
        online.Should().BeNull();
        missing.Should().BeNull();
    }

    [Fact]
    public async Task SelectBindsAnExistingIdentityForAnotherConsumer()
    {
        var store = new InMemoryStore();
        var accounts = new AccountRepository(store);
        var identities = new OfflineIdentities(accounts, store);
        await identities.EnsureAsync("Alex", "uuid-alex", "hytale");

        var selected = await identities.SelectAsync("Alex", "other");

        selected.AccountId.Should().Be("offline:alex");
        selected.ConsumerId.Should().Be("other");
        selected.Uuid.Should().BeEmpty();
        selected.Selected.Should().BeTrue();
        (await accounts.GetBindingAsync("other"))!.AccountId.Should().Be("offline:alex");

        Func<Task> missing = () => identities.SelectAsync("Nobody", "other");
        await missing.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task LocalReloginPreservesStoredConsumerUuids()
    {
        var store = new InMemoryStore();
        var accounts = new AccountRepository(store);
        var service = new AccountService(
            accounts,
            new AccountProviderRegistry(),
            () => throw new InvalidOperationException("An offline login needs no vault."));
        await new OfflineIdentities(accounts, store)
            .EnsureAsync("Steve", "uuid-hytale", "hytale");

        await service.AddAsync(
            AccountProviders.Offline,
            new AccountLoginResult(new AccountDraft("Steve", "Steve")));

        (await accounts.GetAsync("offline:steve"))!.Profiles!["hytale"].Should().Be("uuid-hytale");
    }

    [Fact]
    public async Task DeleteRemovesAccountAndEveryBinding()
    {
        var store = new InMemoryStore();
        var accounts = new AccountRepository(store);
        var identities = new OfflineIdentities(accounts, store);
        await identities.EnsureAsync("Steve", "uuid-steve", "hytale");
        await identities.SelectAsync("Steve", "other");

        var deleted = await identities.DeleteAsync("offline:steve");
        var deletedAgain = await identities.DeleteAsync("offline:steve");

        deleted.Should().BeTrue();
        deletedAgain.Should().BeFalse();
        (await accounts.GetAsync("offline:steve")).Should().BeNull();
        (await accounts.ListBindingsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task InvalidOfflineNamesAreRefused()
    {
        var store = new InMemoryStore();
        var identities = new OfflineIdentities(new AccountRepository(store), store);

        foreach (var name in new[] { "ab", "bad name", "this-name-is-way-too-long" })
        {
            Func<Task> ensure = () => identities.EnsureAsync(name);
            (await ensure.Should().ThrowAsync<AccountProviderException>())
                .Which.Code.Should().Be("invalid-name");
        }
    }

    [Fact]
    public async Task ProviderLoginRacingConsumerUuidMergePreservesBoth()
    {
        var inner = new InMemoryStore();
        var store = new PausingStore(inner, inner);
        var accounts = new AccountRepository(store);
        var identities = new OfflineIdentities(accounts, store);
        var service = new AccountService(
            accounts,
            new AccountProviderRegistry(),
            () => throw new InvalidOperationException("An offline login needs no vault."));

        await identities.EnsureAsync("Steve", "uuid-a", "consumer-a");

        store.PauseNextAccountQuery();
        var login = service.AddAsync(
            AccountProviders.Offline,
            new AccountLoginResult(new AccountDraft(
                "Steve",
                "Steve",
                "fresh-profile",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["draft"] = "fresh" })));

        await store.AccountSnapshotTaken;
        await identities.EnsureAsync("Steve", "uuid-b", "consumer-b");
        store.ReleaseAccountQuery();
        var account = await login;

        account.ProfileId.Should().Be("fresh-profile");
        var stored = await accounts.GetAsync("offline:steve");
        stored.Should().NotBeNull();
        stored!.Username.Should().Be("Steve");
        stored.ProfileId.Should().Be("fresh-profile");
        stored.Profiles!["consumer-a"].Should().Be("uuid-a");
        stored.Profiles!["consumer-b"].Should().Be("uuid-b");
        stored.Profiles!["draft"].Should().Be("fresh");
    }

    [Fact]
    public async Task RefreshPreservesConsumerUuidAndAppliesFreshProfiles()
    {
        var store = new InMemoryStore();
        var accounts = new AccountRepository(store);
        var vault = new InMemorySecretVault();
        var providers = new AccountProviderRegistry();
        providers.Register(new RefreshProvider());
        var service = new AccountService(accounts, providers, () => vault);
        var oldReference = await vault.StoreAsync(AccountCredentialCodec.Serialize(
            new AccountCredential { AccessToken = "old-token" }));
        await accounts.SaveAsync(new Account
        {
            Id = "test:steve",
            Provider = "test",
            Username = "Steve",
            Profiles = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["consumer-a"] = "uuid-a",
            },
            CredentialHandle = oldReference.Value,
        });

        var result = await service.RefreshAsync("test:steve");

        result.CredentialsRotated.Should().BeTrue();
        var stored = await accounts.GetAsync("test:steve");
        stored.Should().NotBeNull();
        stored!.ProfileId.Should().Be("fresh-profile");
        stored.Profiles!["consumer-a"].Should().Be("uuid-a");
        stored.Profiles!["service"].Should().Be("fresh");
        stored.ExpiryUtc.Should().NotBeNull();
        stored.CredentialHandle.Should().NotBe(oldReference.Value);
    }

    private sealed class RefreshProvider : IAccountProvider
    {
        public string Id => "test";

        public string DisplayName => "Test";

        public IReadOnlyCollection<string> Capabilities => [];

        public Task<AccountLoginResult> LoginAsync(
            AccountLoginRequest request,
            CancellationToken ct = default) =>
            throw new NotSupportedException("this provider only refreshes");

        public Task<AccountLoginResult> RefreshAsync(
            Account account,
            AccountCredential current,
            CancellationToken ct = default) =>
            Task.FromResult(new AccountLoginResult(
                new AccountDraft(
                    "steve",
                    "Steve",
                    "fresh-profile",
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["service"] = "fresh" },
                    DateTimeOffset.UtcNow.AddHours(1)),
                new AccountCredential { AccessToken = "new-token" }));
    }

    /// <summary>Delegates to an atomic in-memory store and can hold one account snapshot after it
    /// was taken but before the caller sees it, forcing the lost-update interleaving.</summary>
    private sealed class PausingStore(IStore inner, IStoreAtomic atomic) : IStore, IStoreAtomic
    {
        private readonly TaskCompletionSource _snapshot =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _pause;

        public Task AccountSnapshotTaken => _snapshot.Task;

        public void PauseNextAccountQuery()
        {
            _release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _pause, 1);
        }

        public void ReleaseAccountQuery() => _release.TrySetResult();

        public Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class =>
            inner.GetAsync<T>(entity, ct);

        public Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default)
            where T : class =>
            inner.SetAsync(entity, value, ct);

        public Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class =>
            inner.DeleteAsync<T>(entity, ct);

        public async IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
            [EnumeratorCancellation] CancellationToken ct = default) where T : class
        {
            var rows = new List<(EntityRef Entity, T Value)>();
            await foreach (var row in inner.QueryAsync<T>(ct).ConfigureAwait(false))
                rows.Add(row);

            if (typeof(T) == typeof(Account) && Interlocked.Exchange(ref _pause, 0) == 1)
            {
                _snapshot.TrySetResult();
                await _release.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            foreach (var row in rows)
                yield return row;
        }

        public Task<StoreWriteResult<T>> TryAddAsync<T>(
            EntityRef entity,
            T value,
            CancellationToken ct = default) where T : class =>
            atomic.TryAddAsync(entity, value, ct);

        public Task<StoreWriteResult<T>> UpdateAsync<T>(
            EntityRef entity,
            Func<T, T> update,
            CancellationToken ct = default) where T : class =>
            atomic.UpdateAsync(entity, update, ct);
    }
}
