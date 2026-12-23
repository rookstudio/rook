using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Launching;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Platform.Local.Sandbox;
using Re.Sandbox.Guest;
using Re.Testing;

namespace Re.Cli.Tests;

public sealed class GuestAccountLaunchBridgeTests
{
    private const string Capability = "game-session";
    private const string Secret = "account-access-token-sentinel";
    private const string Uuid = "00112233-4455-6677-8899-aabbccddeeff";
    private const string Placeholder = "${re_game_access_token}";

    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web) { WriteIndented = false };

    [Fact]
    public async Task AccountLaunchAuthorizesCapabilityAcquiresHostSideAndDisposesLease()
    {
        using var fixture = new LaunchBridgeFixture();
        var account = await fixture.AddAccountAsync();
        await fixture.Accounts.SelectAsync(account.Id, "default");
        var consent = new GuestDispatchConsent();
        var arguments = LaunchJson(
            account.Id,
            Capability,
            allowLaunch: true,
            Placeholder);

        var outcome = await Call(fixture.Bridge, "launch.workflow.account-launch", arguments, consent);

        outcome.Succeeded.Should().BeTrue(outcome.Message);
        outcome.Value.Should().NotContain(Secret);
        outcome.Message.Should().NotContain(Secret);
        var reply = GuestHostReplyCodec.Parse(outcome.Value!);
        reply.Ok.Should().BeTrue();
        var value = reply.Value!.Value;
        value.GetProperty("visibleValues").GetProperty("username").GetString().Should().Be("Player");
        value.GetProperty("visibleValues").GetProperty("uuid").GetString().Should().Be(Uuid);
        value.GetProperty("visibleValues").TryGetProperty("access-token", out _).Should().BeFalse();
        value.GetProperty("launch").GetProperty("started").GetBoolean().Should().BeTrue();

        fixture.Workflow.CallCount.Should().Be(1);
        fixture.Workflow.LastRequest!.AllowLaunch.Should().BeTrue();
        fixture.Workflow.LastMaterials.Should().ContainSingle()
            .Which.Placeholder.Should().Be(Placeholder);
        fixture.Workflow.ObservedSecret.Should().Be(Secret);
        fixture.Vault.ActiveCount.Should().Be(1, "the material lease is disposed after launch");

        var replay = await Call(fixture.Bridge, "launch.workflow.account-launch", arguments, consent);
        replay.Succeeded.Should().BeFalse();
        replay.Code.Should().Be("host.grant-denied");
        fixture.Workflow.CallCount.Should().Be(1, "launch consent is one-shot");
        fixture.Vault.ActiveCount.Should().Be(1);
    }

    [Fact]
    public async Task AccountLaunchPreviewAndRefusalStillDisposeTheLease()
    {
        using var fixture = new LaunchBridgeFixture();
        var account = await fixture.AddAccountAsync();
        await fixture.Accounts.SelectAsync(account.Id, "default");

        var preview = await Call(
            fixture.Bridge,
            "launch.workflow.account-launch",
            LaunchJson(account.Id, Capability, allowLaunch: false, Placeholder));
        preview.Succeeded.Should().BeTrue(preview.Message);
        fixture.Workflow.CallCount.Should().Be(1);
        fixture.Vault.ActiveCount.Should().Be(1);

        fixture.Workflow.Refuse = true;
        var refused = await Call(
            fixture.Bridge,
            "launch.workflow.account-launch",
            LaunchJson(account.Id, Capability, allowLaunch: false, Placeholder));
        refused.Succeeded.Should().BeTrue(refused.Message);
        var reply = GuestHostReplyCodec.Parse(refused.Value!);
        reply.Value!.Value.GetProperty("launch").GetProperty("refusal").ValueKind
            .Should().Be(JsonValueKind.Object);
        fixture.Workflow.CallCount.Should().Be(2);
        fixture.Vault.ActiveCount.Should().Be(1, "a refused launch still disposes the lease");
    }

    [Fact]
    public async Task AccountLaunchFailsClosedForCapabilityAccountAndInvalidRequests()
    {
        using var fixture = new LaunchBridgeFixture(declaredCapabilities: ["other:cap"]);
        var account = await fixture.AddAccountAsync();
        await fixture.Accounts.SelectAsync(account.Id, "default");

        var undeclared = await Call(
            fixture.Bridge,
            "launch.workflow.account-launch",
            LaunchJson(account.Id, Capability, allowLaunch: false, Placeholder));
        AssertFailed(undeclared, "host.grant-denied", "capability");

        using var allowedFixture = new LaunchBridgeFixture();
        var allowed = await allowedFixture.AddAccountAsync();
        var unselected = await Call(
            allowedFixture.Bridge,
            "launch.workflow.account-launch",
            LaunchJson(allowed.Id, Capability, allowLaunch: false, Placeholder));
        AssertFailed(unselected, "host.grant-denied", "not selected");

        await allowedFixture.Accounts.SelectAsync(allowed.Id, "default");
        var notSelected = await allowedFixture.AddAccountAsync("unselected");
        var foreign = await Call(
            allowedFixture.Bridge,
            "launch.workflow.account-launch",
            LaunchJson(notSelected.Id, Capability, allowLaunch: false, Placeholder));
        AssertFailed(foreign, "host.grant-denied", "not selected");

        var missingMaterials = await Call(
            allowedFixture.Bridge,
            "launch.workflow.account-launch",
            JsonSerializer.Serialize(new
            {
                request = new ApplicationLaunchRequest(new LaunchTarget("eco:test@one", "eco:test")),
            }, Json));
        AssertFailed(missingMaterials, "host.invalid-request", "material");

        var extraField = await Call(
            allowedFixture.Bridge,
            "launch.workflow.account-launch",
            JsonSerializer.Serialize(new
            {
                request = new ApplicationLaunchRequest(new LaunchTarget("eco:test@one", "eco:test")),
                materials = new AccountLaunchMaterialRequest(
                    allowed.Id, Capability, Placeholders: new Dictionary<string, string>
                    {
                        ["access-token"] = Placeholder,
                    }),
                extra = true,
            }, Json));
        AssertFailed(extraField, "host.invalid-request");

        var duplicatePlaceholder = await Call(
            allowedFixture.Bridge,
            "launch.workflow.account-launch",
            LaunchJson(
                allowed.Id,
                Capability,
                allowLaunch: false,
                "${same}",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["username"] = "${same}",
                    ["uuid"] = "${same}",
                    ["access-token"] = "${same}",
                }));
        AssertFailed(duplicatePlaceholder, "host.invalid-request");
        allowedFixture.Workflow.CallCount.Should().Be(0);
        allowedFixture.Vault.ActiveCount.Should().Be(2, "only seeded account credentials exist");
    }

    [Fact]
    public async Task AccountLaunchMergesHostLaunchMaterialAndRejectsConflictingPlaceholders()
    {
        const string launchSecret = "launch-secret-sentinel";
        const string launchPlaceholder = "${launch_token}";
        const string grantsJson = """
            {"schemaVersion":1,"origins":[{"name":"api","host":"example.com"}],
             "credentials":[
               {"name":"launch-token","origins":["api"],"usage":"launch","setting":"RL_LAUNCH_TOKEN","placeholder":"${launch_token}"}
             ]}
            """;
        var launchCredentials = new[]
        {
            new GuestLaunchCredentialBinding(
                "launch-token",
                "launch",
                launchPlaceholder,
                launchSecret,
                Optional: false),
        };

        using var merged = new LaunchBridgeFixture(
            grantsJson: grantsJson,
            launchCredentials: launchCredentials);
        var mergedAccount = await merged.AddAccountAsync();
        await merged.Accounts.SelectAsync(mergedAccount.Id, "default");
        var outcome = await Call(
            merged.Bridge,
            "launch.workflow.account-launch",
            LaunchJson(mergedAccount.Id, Capability, allowLaunch: true, Placeholder),
            new GuestDispatchConsent());

        outcome.Succeeded.Should().BeTrue(outcome.Message);
        outcome.Value.Should().NotContain(launchSecret);
        outcome.Message.Should().NotContain(launchSecret);
        merged.Workflow.CallCount.Should().Be(1);
        merged.Workflow.LastMaterials.Should().HaveCount(2);
        merged.Workflow.LastMaterials!.Should().ContainSingle(
            material => material.Placeholder == launchPlaceholder);
        merged.Workflow.LastMaterials!.Should().ContainSingle(
            material => material.Placeholder == Placeholder);
        merged.Workflow.ObservedSecret.Should().Be(launchSecret);
        merged.Vault.ActiveCount.Should().Be(1, "the account lease is disposed after launch");

        using var conflict = new LaunchBridgeFixture(
            grantsJson: grantsJson,
            launchCredentials: launchCredentials);
        var conflictAccount = await conflict.AddAccountAsync();
        await conflict.Accounts.SelectAsync(conflictAccount.Id, "default");
        var rejected = await Call(
            conflict.Bridge,
            "launch.workflow.account-launch",
            LaunchJson(conflictAccount.Id, Capability, allowLaunch: true, launchPlaceholder),
            new GuestDispatchConsent());

        rejected.Succeeded.Should().BeFalse();
        rejected.Code.Should().Be("host.invalid-request");
        rejected.Message.Should().Contain("conflict");
        rejected.Message.Should().NotContain(launchSecret);
        conflict.Workflow.CallCount.Should().Be(0);
        conflict.Vault.ActiveCount.Should().Be(1, "the lease is disposed on placeholder conflict");
    }

    [Fact]
    public async Task AccountLaunchProviderFailureDoesNotLeakSecretOrProviderMessage()
    {
        using var fixture = new LaunchBridgeFixture();
        var account = await fixture.AddAccountAsync();
        await fixture.Accounts.SelectAsync(account.Id, "default");
        fixture.Provider.Failure = new InvalidOperationException($"boom {Secret}");

        var outcome = await Call(
            fixture.Bridge,
            "launch.workflow.account-launch",
            LaunchJson(account.Id, Capability, allowLaunch: false, Placeholder));

        AssertFailed(outcome, "host.operation-failed", "Account material acquisition failed");
        outcome.Message.Should().NotContain(Secret);
        outcome.Value.Should().BeNull();
        fixture.Workflow.CallCount.Should().Be(0);
        fixture.Vault.ActiveCount.Should().Be(1);
    }

    private static string LaunchJson(
        string accountId,
        string capability,
        bool allowLaunch,
        string placeholder,
        IReadOnlyDictionary<string, string>? placeholders = null)
    {
        var request = new ApplicationLaunchRequest(
            new LaunchTarget("eco:test@one", "eco:test"),
            AllowLaunch: allowLaunch);
        var materials = new AccountLaunchMaterialRequest(
            accountId,
            capability,
            Placeholders: placeholders ?? new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["access-token"] = placeholder,
            });
        return JsonSerializer.Serialize(new { request, materials }, Json);
    }

    private static Task<SandboxHostCallOutcome> Call(
        GuestHostServiceBridge bridge,
        string operation,
        string arguments,
        GuestDispatchConsent? consent = null) =>
        bridge.HandleAsync(
            new SandboxHostCallRequest(operation, null, arguments),
            CancellationToken.None,
            consent);

    private static void AssertFailed(
        SandboxHostCallOutcome outcome,
        string code,
        string? messagePart = null)
    {
        outcome.Succeeded.Should().BeFalse();
        outcome.Code.Should().Be(code);
        outcome.Message.Should().NotBeNullOrWhiteSpace();
        if (messagePart is not null)
            outcome.Message.Should().Contain(messagePart);
    }

    private sealed class LaunchBridgeFixture : IDisposable
    {
        private readonly InMemoryStore _store = new();

        public LaunchBridgeFixture(
            IReadOnlyCollection<string>? declaredCapabilities = null,
            string? grantsJson = null,
            IReadOnlyList<GuestLaunchCredentialBinding>? launchCredentials = null)
        {
            Repository = new AccountRepository(_store);
            Vault = new CountingVault(new InMemorySecretVault());
            Provider = new SessionProvider();
            var registry = new AccountProviderRegistry();
            registry.Register(Provider);
            Service = new AccountService(Repository, registry, () => Vault);
            Workflow = new RecordingLaunchWorkflow();
            var services = new ModuleServices();
            services.Provide<IAccountDirectory>(Repository);
            services.Provide<IAccountSessionBroker>(Service);
            services.Provide<ILaunchWorkflow>(Workflow);
            ModuleSandboxGrants.TryParse(
                    grantsJson ?? """{"schemaVersion":1}""", out var grants, out var error)
                .Should().BeTrue(error);
            Bridge = new GuestHostServiceBridge(
                services,
                grants!,
                new Dictionary<string, string>(StringComparer.Ordinal),
                new HashSet<string>(StringComparer.Ordinal) { "eco:test" },
                prompt: null,
                promptBridge: false,
                moduleId: "fixture-module",
                declaredCapabilities: declaredCapabilities ?? [Capability],
                launchCredentials: launchCredentials);
        }

        public AccountRepository Repository { get; }
        public AccountRepository Accounts => Repository;
        public CountingVault Vault { get; }
        public SessionProvider Provider { get; }
        public AccountService Service { get; }
        public RecordingLaunchWorkflow Workflow { get; }
        public GuestHostServiceBridge Bridge { get; }

        public async Task<Account> AddAccountAsync(string id = "fixture:one")
        {
            var reference = await Vault.StoreAsync(
                AccountCredentialCodec.Serialize(
                    new AccountCredential { AccessToken = Secret }));
            var account = new Account
            {
                Id = id,
                Provider = "fixture",
                Username = "Player",
                ProfileId = Uuid,
                CredentialHandle = reference.Value,
            };
            await Repository.SaveAsync(account);
            return account;
        }

        public void Dispose() => Bridge.Dispose();
    }

    private sealed class SessionProvider : IAccountProvider, IAccountSessionProvider
    {
        public Exception? Failure { get; set; }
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
            CancellationToken ct = default)
        {
            if (Failure is not null)
                throw Failure;
            return Task.FromResult(new AccountSessionResult(
            [
                new AccountSessionValue("username", account.Username, Secret: false),
                new AccountSessionValue("uuid", account.ProfileId!, Secret: false),
                new AccountSessionValue("access-token", accessToken),
            ]));
        }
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

    private sealed class RecordingLaunchWorkflow : ILaunchWorkflow
    {
        public bool Refuse { get; set; }
        public int CallCount { get; private set; }
        public ApplicationLaunchRequest? LastRequest { get; private set; }
        public IReadOnlyList<LaunchSecretMaterial>? LastMaterials { get; private set; }
        public string? ObservedSecret { get; private set; }

        public Task<ApplicationLaunchResult> LaunchAsync(
            ApplicationLaunchRequest input,
            CancellationToken ct = default) => LaunchAsync(input, [], ct);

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
            LastRequest = input;
            LastMaterials = materials;
            if (materials.Count > 0)
            {
                ObservedSecret = await materials[0].Source.UseAsync(
                    materials[0].Reference,
                    static value => Task.FromResult(value));
            }

            var started = input.AllowLaunch && !Refuse;
            return new ApplicationLaunchResult(
                new PluginId("fixture.plugin"),
                new EntityRef("eco:test", "subject"),
                Approved: true,
                Started: started,
                Successful: started,
                ExitCode: started ? 0 : null,
                Error: null,
                Consent: "fixture consent",
                Caveat: null,
                Recovered: [],
                Refusal: Refuse
                    ? new LaunchRefusal("launch.refused", "Refused by test.")
                    : null);
        }
    }
}
