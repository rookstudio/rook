using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Launching;
using Re.Testing;

namespace Re.Application.Tests.Launching;

public sealed class AccountLaunchMaterialTests
{
    private const string Capability = "game-session";
    private const string AccessToken = "account-access-token";
    private const string Uuid = "00112233-4455-6677-8899-aabbccddeeff";

    [Fact]
    public async Task AcquireMapsSecretsAndExposesOnlyNonSecretFacts()
    {
        using var fixture = new MaterialFixture();
        var account = await fixture.AddAccountAsync();
        var request = new AccountLaunchMaterialRequest(
            account.Id,
            Capability,
            Placeholders: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["access-token"] = "${re_game_access_token}",
            });

        var lease = await AccountLaunchMaterials.AcquireAsync(fixture.Service, account, request);

        lease.Materials.Should().ContainSingle();
        lease.Materials[0].Placeholder.Should().Be("${re_game_access_token}");
        lease.Materials[0].Provider.Value.Should().Be("fixture");
        lease.VisibleValues.Should().Equal(
            new KeyValuePair<string, string>("username", "Player"),
            new KeyValuePair<string, string>("uuid", Uuid));
        lease.VisibleValues.Should().NotContainKey("access-token");
        lease.VisibleValues.Values.Should().NotContain(AccessToken);
        fixture.Vault.ActiveCount.Should().Be(4, "the account credential plus stored material values");

        var secret = await lease.Materials[0].Source.UseAsync(
            lease.Materials[0].Reference,
            static value => Task.FromResult(value));
        secret.Should().Be(AccessToken);

        await lease.DisposeAsync();
        fixture.Vault.ActiveCount.Should().Be(1, "disposing removes every derived material value");
        var disposed = () => lease.Materials[0].Source.UseAsync(
            lease.Materials[0].Reference,
            static value => Task.FromResult(value));
        await disposed.Should().ThrowAsync<ObjectDisposedException>();

        await lease.DisposeAsync();
        fixture.Vault.ActiveCount.Should().Be(1);
    }

    [Fact]
    public async Task AcquireRefusesInvalidRequestsAndDisposesTheBrokerLeaseOnMappingFailure()
    {
        using var fixture = new MaterialFixture();
        var account = await fixture.AddAccountAsync();

        var duplicatePlaceholders = new AccountLaunchMaterialRequest(
            account.Id,
            Capability,
            Placeholders: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["username"] = "${same}",
                ["uuid"] = "${same}",
            });
        var duplicate = () => AccountLaunchMaterials.AcquireAsync(
            fixture.Service, account, duplicatePlaceholders);
        await duplicate.Should().ThrowAsync<ArgumentException>();
        fixture.Vault.ActiveCount.Should().Be(1);

        var missingMapping = new AccountLaunchMaterialRequest(account.Id, Capability);
        var unmapped = () => AccountLaunchMaterials.AcquireAsync(
            fixture.Service, account, missingMapping);
        var unmappedError = await unmapped.Should().ThrowAsync<AccountProviderException>();
        unmappedError.Which.Code.Should().Be("session-material-unmapped");
        fixture.Vault.ActiveCount.Should().Be(1, "the acquired lease is disposed when mapping fails");

        var unknownMaterial = new AccountLaunchMaterialRequest(
            account.Id,
            Capability,
            Placeholders: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["access-token"] = "${re_game_access_token}",
                ["missing"] = "${re_missing}",
            });
        var missingError = await FluentActions.Awaiting(
                () => AccountLaunchMaterials.AcquireAsync(fixture.Service, account, unknownMaterial))
            .Should().ThrowAsync<AccountProviderException>();
        missingError.Which.Code.Should().Be("session-material-missing");
        fixture.Vault.ActiveCount.Should().Be(1);

        var nonSecretPlaceholder = new AccountLaunchMaterialRequest(
            account.Id,
            Capability,
            Placeholders: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["username"] = "${re_username}",
                ["access-token"] = "${re_game_access_token}",
            });
        var visible = await AccountLaunchMaterials.AcquireAsync(
            fixture.Service, account, nonSecretPlaceholder);
        visible.Materials.Should().ContainSingle()
            .Which.Placeholder.Should().Be("${re_game_access_token}");
        visible.VisibleValues.Should().Contain("username", "Player");
        await visible.DisposeAsync();
    }

    [Fact]
    public async Task AccountLaunchWorkflowReturnsVisibleFactsAndDisposesAfterEveryOutcome()
    {
        using var fixture = new MaterialFixture();
        var account = await fixture.AddAccountAsync();
        var launch = new RecordingLaunch();
        var workflow = new AccountLaunchWorkflow(fixture.Repository, fixture.Service, launch);
        var request = new AccountLaunchMaterialRequest(
            account.Id,
            Capability,
            Placeholders: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["access-token"] = "${re_game_access_token}",
            });
        var input = new ApplicationLaunchRequest(new LaunchTarget("instance", "eco:fixture"));

        var result = await workflow.LaunchAsync(input, request);

        result.VisibleValues.Should().Contain("username", "Player");
        result.VisibleValues.Should().Contain("uuid", Uuid);
        result.VisibleValues.Should().NotContainKey("access-token");
        launch.LastMaterials.Should().ContainSingle()
            .Which.Placeholder.Should().Be("${re_game_access_token}");
        fixture.Vault.ActiveCount.Should().Be(1, "the material lease is disposed after launch");
        launch.ObservedSecret.Should().Be(AccessToken);
        await FluentActions.Awaiting(
                () => launch.LastMaterials![0].Source.UseAsync(
                    launch.LastMaterials[0].Reference,
                    static value => Task.FromResult(value)))
            .Should().ThrowAsync<ObjectDisposedException>();

        launch.Failure = new InvalidOperationException("launch boom");
        await FluentActions.Awaiting(() => workflow.LaunchAsync(input, request))
            .Should().ThrowAsync<InvalidOperationException>();
        fixture.Vault.ActiveCount.Should().Be(1, "the material lease is disposed when launch throws");

        launch.Failure = null;
        launch.Refuse = true;
        var refused = await workflow.LaunchAsync(input, request);
        refused.Launch.Refusal.Should().NotBeNull();
        fixture.Vault.ActiveCount.Should().Be(1, "the material lease is disposed on a launch refusal");

        var missing = await FluentActions.Awaiting(() => workflow.LaunchAsync(
                input,
                request with { AccountId = "fixture:missing" }))
            .Should().ThrowAsync<AccountProviderException>();
        missing.Which.Code.Should().Be("account-missing");
        launch.CallCount.Should().Be(3);
    }

    private sealed class MaterialFixture : IDisposable
    {
        private readonly InMemoryStore _store = new();
        private readonly InMemorySecretVault _inner = new();

        public MaterialFixture()
        {
            Repository = new AccountRepository(_store);
            Vault = new CountingVault(_inner);
            Provider = new SessionProvider();
            var registry = new AccountProviderRegistry();
            registry.Register(Provider);
            Service = new AccountService(Repository, registry, () => Vault);
        }

        public AccountRepository Repository { get; }
        public CountingVault Vault { get; }
        public SessionProvider Provider { get; }
        public AccountService Service { get; }

        public async Task<Account> AddAccountAsync()
        {
            var reference = await Vault.StoreAsync(
                AccountCredentialCodec.Serialize(
                    new AccountCredential { AccessToken = AccessToken }));
            var account = new Account
            {
                Id = "fixture:one",
                Provider = "fixture",
                Username = "Player",
                ProfileId = Uuid,
                CredentialHandle = reference.Value,
            };
            await Repository.SaveAsync(account);
            return account;
        }

        public void Dispose()
        {
        }
    }

    private sealed class SessionProvider : IAccountProvider, IAccountSessionProvider
    {
        public string Id => "fixture";
        public string DisplayName => "Fixture";
        public IReadOnlyCollection<string> Capabilities => [Capability];

        public Task<AccountLoginResult> LoginAsync(
            AccountLoginRequest request,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AccountLoginResult> RefreshAsync(
            Account account,
            AccountCredential current,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AccountSessionResult> CreateSessionAsync(
            Account account,
            string accessToken,
            AccountSessionRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(new AccountSessionResult(
            [
                new AccountSessionValue("username", account.Username, Secret: false),
                new AccountSessionValue("uuid", account.ProfileId!, Secret: false),
                new AccountSessionValue("access-token", accessToken),
            ]));
    }

    private sealed class CountingVault(InMemorySecretVault inner) : ISecretVault
    {
        private readonly InMemorySecretVault _inner = inner;
        private readonly HashSet<SecretRef> _live = [];
        private readonly Lock _gate = new();

        public int ActiveCount
        {
            get
            {
                lock (_gate)
                    return _live.Count;
            }
        }

        public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default)
        {
            var reference = _inner.StoreAsync(value, ct).GetAwaiter().GetResult();
            lock (_gate)
                _live.Add(reference);
            return Task.FromResult(reference);
        }

        public Task<T> UseAsync<T>(
            SecretRef reference,
            Func<string, Task<T>> use,
            CancellationToken ct = default) =>
            _inner.UseAsync(reference, use, ct);

        public Task DeleteAsync(SecretRef reference, CancellationToken ct = default)
        {
            lock (_gate)
                _live.Remove(reference);
            return _inner.DeleteAsync(reference, ct);
        }
    }

    private sealed class RecordingLaunch : ILaunchWorkflow
    {
        public Exception? Failure { get; set; }
        public bool Refuse { get; set; }
        public int CallCount { get; private set; }
        public IReadOnlyList<LaunchSecretMaterial>? LastMaterials { get; private set; }
        public string? ObservedSecret { get; private set; }

        public async Task<ApplicationLaunchResult> LaunchAsync(
            ApplicationLaunchRequest input,
            CancellationToken ct = default) => await LaunchAsync(input, [], ct);

        public Task<ApplicationLaunchResult> LaunchAsync(
            ApplicationLaunchRequest input,
            LaunchSecretMaterial secret,
            CancellationToken ct = default) => LaunchAsync(input, [secret], ct);

        public async Task<ApplicationLaunchResult> LaunchAsync(
            ApplicationLaunchRequest input,
            IReadOnlyList<LaunchSecretMaterial> materials,
            CancellationToken ct = default)
        {
            CallCount++;
            LastMaterials = materials;
            if (Failure is not null)
                throw Failure;
            if (materials.Count > 0)
            {
                ObservedSecret = await materials[0].Source.UseAsync(
                    materials[0].Reference,
                    static value => Task.FromResult(value));
            }

            var refusal = Refuse
                ? new LaunchRefusal("launch.refused", "Refused by test.")
                : null;
            return new ApplicationLaunchResult(
                new PluginId("fixture.plugin"),
                new EntityRef("eco:fixture", "subject"),
                Approved: true,
                Started: refusal is null,
                Successful: refusal is null,
                ExitCode: 0,
                Error: null,
                Consent: "fixture consent",
                Caveat: null,
                Recovered: [],
                Refusal: refusal);
        }
    }
}
