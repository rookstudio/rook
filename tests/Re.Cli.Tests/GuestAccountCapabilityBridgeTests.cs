using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Re.Accounts;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Platform.Local.Sandbox;
using Re.Sandbox.Guest;
using Re.Testing;

namespace Re.Cli.Tests;

public sealed class GuestAccountCapabilityBridgeTests
{
    private const string Uuid = "12345678-1234-1234-1234-123456789abc";
    private const string Token = "token_ABC-1.2";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    [Fact]
    public async Task CapabilitySelectedAccountBecomesAuthorizedAndInvalidRequestsAreRefused()
    {
        using var fixture = new BridgeFixture();
        var foreign = await fixture.AddAccountAsync("stranger", "Stranger");
        var unbound = await fixture.AddAccountAsync("player", "Player");
        await fixture.Accounts.SelectAsync(foreign.Id, "foreign-game");
        var bridge = fixture.Bridge;

        var rejectedPreferred = await Call(
            bridge,
            "account.session.selected",
            SelectedJson("game-session", "foreign-game"));
        AssertFailed(rejectedPreferred, "host.grant-denied", "preferred");

        var deniedBeforeSelection = await Call(
            bridge,
            "account.session-file.reserve",
            ReserveJson(foreign, Request()));
        AssertFailed(deniedBeforeSelection, "host.grant-denied", "not selected");

        var deniedUnbound = await Call(
            bridge,
            "account.session-file.reserve",
            ReserveJson(unbound, Request()));
        AssertFailed(deniedUnbound, "host.grant-denied", "not selected");

        var selectedOutcome = await Call(
            bridge,
            "account.session.selected",
            SelectedJson("game-session", "test"));
        var selected = ValueAs<Account>(selectedOutcome);
        selected.Id.Should().Be(foreign.Id, "the eco: stripped owned consumer is allowed");

        var selectedWithoutPreferred = await Call(
            bridge,
            "account.session.selected",
            SelectedJson("game-session"));
        ValueAs<Account>(selectedWithoutPreferred).Id.Should().Be(foreign.Id);

        var reservation = await ReserveAsync(bridge, foreign);
        File.Exists(reservation.Path).Should().BeFalse();
        var materialized = await MaterializeAsync(bridge, foreign, reservation);
        File.Exists(materialized.Path).Should().BeTrue();

        var deleted = await Call(bridge, "account.session-file.delete", DeleteJson(materialized.Id));
        Parsed(deleted).Value.Should().BeNull();
        File.Exists(materialized.Path).Should().BeFalse();

        await fixture.Accounts.SelectAsync(unbound.Id, "eco:test");
        var mismatchReservation = await ReserveAsync(bridge, foreign);
        var mismatch = await Call(
            bridge,
            "account.session-file.materialize",
            MaterializeJson(unbound, mismatchReservation));
        AssertFailed(mismatch, "host.operation-failed", "different account");
        File.Exists(mismatchReservation.Path).Should().BeFalse();

        var stillValid = await MaterializeAsync(bridge, foreign, mismatchReservation);
        File.Exists(stillValid.Path).Should().BeTrue();

        var ghost = new Account
        {
            Id = "test:ghost",
            Provider = "test",
            Username = "Ghost",
        };

        var missingAccount = await Call(
            bridge,
            "account.session-file.reserve",
            ReserveJson(null, Request()));
        AssertFailed(missingAccount, "host.invalid-request", "Account identity");

        var blankAccount = await Call(
            bridge,
            "account.session-file.reserve",
            ReserveJson(ghost with { Id = " " }, Request()));
        AssertFailed(blankAccount, "host.invalid-request", "Account identity");

        var unknownAccount = await Call(
            bridge,
            "account.session-file.reserve",
            ReserveJson(ghost, Request()));
        AssertFailed(unknownAccount, "host.grant-denied", "not available");

        var missingRequest = await Call(
            bridge,
            "account.session-file.reserve",
            ReserveJson(foreign, null));
        AssertFailed(missingRequest, "host.invalid-request", "request is missing");

        var invalidRequest = await Call(
            bridge,
            "account.session-file.reserve",
            ReserveJson(foreign, new AccountSessionFileRequest("game-session", [])));
        AssertFailed(invalidRequest, "host.invalid-request");

        var strictRequest = await Call(
            bridge,
            "account.session-file.reserve",
            $"{{\"account\":{JsonSerializer.Serialize(foreign, Json)},\"request\":"
            + $"{JsonSerializer.Serialize(Request(), Json)},\"extra\":1}}");
        AssertFailed(strictRequest, "host.invalid-request");

        var missingMaterializeAccount = await Call(
            bridge,
            "account.session-file.materialize",
            MaterializeJson(null, new AccountSessionFileReservation(mismatchReservation.Path)));
        AssertFailed(missingMaterializeAccount, "host.invalid-request", "Account identity");

        var unknownMaterializeAccount = await Call(
            bridge,
            "account.session-file.materialize",
            MaterializeJson(ghost, new AccountSessionFileReservation(mismatchReservation.Path)));
        AssertFailed(unknownMaterializeAccount, "host.grant-denied", "not available");

        var missingReservation = await Call(
            bridge,
            "account.session-file.materialize",
            MaterializeJson(foreign, null));
        AssertFailed(missingReservation, "host.invalid-request", "reservation is invalid");

        var relativeReservation = await Call(
            bridge,
            "account.session-file.materialize",
            MaterializeJson(foreign, new AccountSessionFileReservation("relative/forged.json")));
        AssertFailed(relativeReservation, "host.invalid-request", "reservation is invalid");

        var forgedPath = Path.Combine(fixture.Root, "forged.json");
        var forgedReservation = await Call(
            bridge,
            "account.session-file.materialize",
            MaterializeJson(foreign, new AccountSessionFileReservation(forgedPath)));
        AssertFailed(forgedReservation, "host.operation-failed", "reservation");
        (forgedReservation.Message ?? string.Empty).Should().NotContain(forgedPath);
        File.Exists(forgedPath).Should().BeFalse();

        var outside = Path.Combine(fixture.Root, "outside.txt");
        await File.WriteAllTextAsync(outside, "keep");
        var releaseOutside = await Call(
            bridge,
            "account.session-file.release",
            ReleaseJson(new AccountSessionFileReservation(outside)));
        Parsed(releaseOutside).Value.Should().BeNull();
        (await File.ReadAllTextAsync(outside)).Should().Be("keep");

        var missingRelease = await Call(
            bridge,
            "account.session-file.release",
            ReleaseJson(null));
        AssertFailed(missingRelease, "host.invalid-request", "reservation is invalid");

        var blankDelete = await Call(bridge, "account.session-file.delete", DeleteJson(" "));
        AssertFailed(blankDelete, "host.invalid-request");

        var unknownDelete = await Call(bridge, "account.session-file.delete", DeleteJson("unknown"));
        Parsed(unknownDelete).Value.Should().BeNull();

        var cleanup = await Call(
            bridge,
            "account.session-file.delete",
            DeleteJson(stillValid.Id));
        Parsed(cleanup).Value.Should().BeNull();
        File.Exists(stillValid.Path).Should().BeFalse();
    }

    [Fact]
    public async Task SessionFileLifecycleWritesPrivateJsonDeletesAndIsolatesModules()
    {
        using var fixture = new BridgeFixture();
        var account = await fixture.AddAccountAsync("player", "Player");
        await fixture.Accounts.SelectAsync(account.Id, "default");
        var bridge = fixture.Bridge;

        var reserveOutcome = await Call(
            bridge,
            "account.session-file.reserve",
            ReserveJson(account, Request()));
        (reserveOutcome.Value ?? string.Empty).Should().NotContain(Token);
        var reservation = ValueAs<AccountSessionFileReservation>(reserveOutcome);
        reservation.Path.Should().StartWith(Path.GetFullPath(Path.GetTempPath()));
        reservation.Path.Should().NotStartWith(fixture.StateRoot);
        reservation.Path.Should().NotStartWith(fixture.Root);
        Path.GetExtension(reservation.Path).Should().Be(".json");
        File.Exists(reservation.Path).Should().BeFalse();
        Path.GetDirectoryName(reservation.Path).Should().NotBe(fixture.StateRoot);

        var materializeOutcome = await Call(
            bridge,
            "account.session-file.materialize",
            MaterializeJson(account, reservation));
        (materializeOutcome.Value ?? string.Empty).Should().NotContain(Token);
        var materialized = ValueAs<MaterializedOutput>(materializeOutcome);
        materialized.Path.Should().Be(reservation.Path);
        materialized.Id.Should().NotBeNullOrWhiteSpace();
        File.Exists(materialized.Path).Should().BeTrue();

        var bytes = await File.ReadAllBytesAsync(materialized.Path);
        bytes[0].Should().Be((byte)'{');
        using (var document = JsonDocument.Parse(bytes))
        {
            var root = document.RootElement;
            root.EnumerateObject().Select(property => property.Name).Should().Equal(
                "username", "uuid", "accessToken");
            root.GetProperty("username").GetString().Should().Be("Player");
            root.GetProperty("uuid").GetString().Should().Be(Uuid);
            root.GetProperty("accessToken").GetString().Should().Be(Token);
        }
        Encoding.UTF8.GetString(bytes).Should().Be(
            $"{{\"username\":\"Player\",\"uuid\":\"{Uuid}\",\"accessToken\":\"{Token}\"}}");

        if (!OperatingSystem.IsWindows())
        {
            var fileMode = File.GetUnixFileMode(materialized.Path);
            (fileMode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite
                | UnixFileMode.GroupExecute | UnixFileMode.OtherRead
                | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute))
                .Should().Be(0, "the session file is private to the current user");
            fileMode.Should().HaveFlag(UnixFileMode.UserRead);
            fileMode.Should().HaveFlag(UnixFileMode.UserWrite);
            var directoryMode = File.GetUnixFileMode(Path.GetDirectoryName(materialized.Path)!);
            (directoryMode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite
                | UnixFileMode.GroupExecute | UnixFileMode.OtherRead
                | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute))
                .Should().Be(0, "the session directory is private to the current user");
        }

        var replay = await Call(
            bridge,
            "account.session-file.materialize",
            MaterializeJson(account, reservation));
        AssertFailed(replay, "host.operation-failed", "reservation");
        File.Exists(materialized.Path).Should().BeTrue("a rejected replay leaves the lease intact");

        var delete = await Call(bridge, "account.session-file.delete", DeleteJson(materialized.Id));
        Parsed(delete).Value.Should().BeNull();
        File.Exists(materialized.Path).Should().BeFalse();

        var idempotentDelete = await Call(
            bridge,
            "account.session-file.delete",
            DeleteJson(materialized.Id));
        Parsed(idempotentDelete).Value.Should().BeNull();
        File.Exists(materialized.Path).Should().BeFalse();

        var released = await ReserveAsync(bridge, account);
        var release = await Call(bridge, "account.session-file.release", ReleaseJson(released));
        Parsed(release).Value.Should().BeNull();
        File.Exists(released.Path).Should().BeFalse();
        var releaseAgain = await Call(bridge, "account.session-file.release", ReleaseJson(released));
        Parsed(releaseAgain).Value.Should().BeNull();
        var afterRelease = await Call(
            bridge,
            "account.session-file.materialize",
            MaterializeJson(account, released));
        AssertFailed(afterRelease, "host.operation-failed", "reservation");

        var otherBridge = fixture.AddBridge();
        var isolatedReservation = await ReserveAsync(bridge, account);
        var crossModuleRelease = await Call(
            otherBridge,
            "account.session-file.release",
            ReleaseJson(isolatedReservation));
        Parsed(crossModuleRelease).Value.Should().BeNull();
        var isolatedMaterialized = await MaterializeAsync(bridge, account, isolatedReservation);
        File.Exists(isolatedMaterialized.Path).Should().BeTrue();

        var foreignDelete = await Call(
            otherBridge,
            "account.session-file.delete",
            DeleteJson(isolatedMaterialized.Id));
        Parsed(foreignDelete).Value.Should().BeNull();
        File.Exists(isolatedMaterialized.Path).Should().BeTrue(
            "a lease id is scoped to the module bridge that created it");

        var deletedByOwner = await Call(
            bridge,
            "account.session-file.delete",
            DeleteJson(isolatedMaterialized.Id));
        Parsed(deletedByOwner).Value.Should().BeNull();
        File.Exists(isolatedMaterialized.Path).Should().BeFalse();
    }

    [Fact]
    public async Task HostSessionLeaseEvictionAndDisposeRemoveFiles()
    {
        using var fixture = new BridgeFixture();
        var account = await fixture.AddAccountAsync("player", "Player");
        await fixture.Accounts.SelectAsync(account.Id, "default");
        var bridge = fixture.AddBridge();

        var leases = new List<(string Id, string Path)>();
        for (var index = 0; index < GuestHostServiceBridge.MaxHttpContinuations + 1; index++)
        {
            var reservation = await ReserveAsync(bridge, account);
            var materialized = await MaterializeAsync(bridge, account, reservation);
            leases.Add((materialized.Id, materialized.Path));
        }

        File.Exists(leases[0].Path).Should().BeFalse(
            "the oldest host lease is evicted when the lease bound is exceeded");
        foreach (var lease in leases.Skip(1))
            File.Exists(lease.Path).Should().BeTrue();

        var deleteEvicted = await Call(
            bridge,
            "account.session-file.delete",
            DeleteJson(leases[0].Id));
        Parsed(deleteEvicted).Value.Should().BeNull();
        File.Exists(leases[0].Path).Should().BeFalse();

        var disposeBridge = fixture.AddBridge();
        var disposeReservation = await ReserveAsync(disposeBridge, account);
        var disposeLease = await MaterializeAsync(disposeBridge, account, disposeReservation);
        File.Exists(disposeLease.Path).Should().BeTrue();
        disposeBridge.Dispose();
        File.Exists(disposeLease.Path).Should().BeFalse(
            "disposing the bridge cleans up every owned session file lease");
    }

    [Fact]
    public async Task ProjectionFailuresAreMappedWithoutLeakingSecretValues()
    {
        const string sentinel = "secret-value-sentinel-123";
        using (var invalidFixture = new BridgeFixture((account, token, request) =>
            new AccountSessionResult(
            [
                new AccountSessionValue("username", "Player"),
                new AccountSessionValue("uuid", sentinel),
                new AccountSessionValue("token", Token),
            ])))
        {
            var account = await invalidFixture.AddAccountAsync("player", "Player");
            await invalidFixture.Accounts.SelectAsync(account.Id, "default");
            var reservation = await ReserveAsync(invalidFixture.Bridge, account);
            var outcome = await Call(
                invalidFixture.Bridge,
                "account.session-file.materialize",
                MaterializeJson(account, reservation));
            AssertFailed(outcome, "host.operation-failed", "uuid");
            (outcome.Message ?? string.Empty).Should().NotContain(sentinel);
            (outcome.Message ?? string.Empty).Should().NotContain(Token);
            File.Exists(reservation.Path).Should().BeFalse();
            Directory.EnumerateFiles(Path.GetDirectoryName(reservation.Path)!).Should().BeEmpty();
        }

        using (var throwingFixture = new BridgeFixture((account, token, request) =>
            throw new InvalidOperationException($"provider failed with {sentinel}")))
        {
            var account = await throwingFixture.AddAccountAsync("player", "Player");
            await throwingFixture.Accounts.SelectAsync(account.Id, "default");
            var reservation = await ReserveAsync(throwingFixture.Bridge, account);
            var outcome = await Call(
                throwingFixture.Bridge,
                "account.session-file.materialize",
                MaterializeJson(account, reservation));
            AssertFailed(outcome, "host.operation-failed", "could not derive");
            (outcome.Message ?? string.Empty).Should().NotContain(sentinel);
            File.Exists(reservation.Path).Should().BeFalse();
        }
    }

    private static AccountSessionFileRequest Request() =>
        new("game-session",
        [
            new AccountSessionFileField("username", "username"),
            new AccountSessionFileField("uuid", "uuid", Kind: AccountSessionFieldKind.Uuid),
            new AccountSessionFileField(
                "token", "accessToken", Kind: AccountSessionFieldKind.SafeToken),
        ]);

    private static string SelectedJson(string capability, string? preferredConsumerId = null) =>
        JsonSerializer.Serialize(new { capability, preferredConsumerId }, Json);

    private static string ReserveJson(Account? account, AccountSessionFileRequest? request) =>
        JsonSerializer.Serialize(new { account, request }, Json);

    private static string MaterializeJson(
        Account? account,
        AccountSessionFileReservation? reservation) =>
        JsonSerializer.Serialize(new { account, reservation }, Json);

    private static string ReleaseJson(AccountSessionFileReservation? reservation) =>
        JsonSerializer.Serialize(new { reservation }, Json);

    private static string DeleteJson(string? id) =>
        JsonSerializer.Serialize(new { id }, Json);

    private static Task<SandboxHostCallOutcome> Call(
        GuestHostServiceBridge bridge,
        string operation,
        string arguments) =>
        bridge.HandleAsync(
            new SandboxHostCallRequest(operation, null, arguments),
            CancellationToken.None);

    private static async Task<AccountSessionFileReservation> ReserveAsync(
        GuestHostServiceBridge bridge,
        Account account)
    {
        var outcome = await Call(
            bridge,
            "account.session-file.reserve",
            ReserveJson(account, Request()));
        return ValueAs<AccountSessionFileReservation>(outcome);
    }

    private static async Task<MaterializedOutput> MaterializeAsync(
        GuestHostServiceBridge bridge,
        Account account,
        AccountSessionFileReservation reservation)
    {
        var outcome = await Call(
            bridge,
            "account.session-file.materialize",
            MaterializeJson(account, reservation));
        return ValueAs<MaterializedOutput>(outcome);
    }

    private static GuestHostCallReply Parsed(SandboxHostCallOutcome outcome)
    {
        outcome.Succeeded.Should().BeTrue(outcome.Message);
        var reply = GuestHostReplyCodec.Parse(outcome.Value!);
        reply.Ok.Should().BeTrue();
        return reply;
    }

    private static T ValueAs<T>(SandboxHostCallOutcome outcome) where T : class
    {
        var reply = Parsed(outcome);
        var element = reply.Value
            ?? throw new InvalidOperationException("The host reply value is missing.");
        return element.Deserialize<T>(Json)
            ?? throw new InvalidOperationException("The host reply value could not be read.");
    }

    private static void AssertFailed(
        SandboxHostCallOutcome outcome,
        string code,
        string? messagePart = null)
    {
        outcome.Succeeded.Should().BeFalse();
        outcome.Code.Should().Be(code);
        outcome.Message.Should().NotBeNullOrWhiteSpace();
        outcome.Value.Should().BeNull();
        if (messagePart is not null)
            outcome.Message.Should().Contain(messagePart);
    }

    private sealed record MaterializedOutput(string Id, string Path);

    private sealed class BridgeFixture : IDisposable
    {
        private readonly List<GuestHostServiceBridge> _bridges = [];
        private readonly List<string> _moduleIds = [];

        public BridgeFixture(
            Func<Account, string, AccountSessionRequest, AccountSessionResult>? create = null)
        {
            Root = Directory.CreateTempSubdirectory("rook-account-bridge-").FullName;
            StateRoot = Path.Combine(Root, "state");
            Directory.CreateDirectory(StateRoot);
            Store = new InMemoryStore();
            Accounts = new AccountRepository(Store);
            Vault = new InMemorySecretVault();
            Provider = new TestProvider(
                "test",
                ["game-session"],
                create ?? ((account, token, request) => new AccountSessionResult(
                [
                    new AccountSessionValue("username", account.Username),
                    new AccountSessionValue("uuid", Uuid),
                    new AccountSessionValue("token", Token),
                ])));
            var registry = new AccountProviderRegistry();
            registry.Register(Provider);
            Service = new AccountService(Accounts, registry, () => Vault);
            Services = new ModuleServices();
            Services.Provide<IAccountDirectory>(Accounts);
            Services.Provide<IAccountSessionBroker>(Service);
            Bridge = AddBridge();
        }

        public string Root { get; }
        public string StateRoot { get; }
        public InMemoryStore Store { get; }
        public AccountRepository Accounts { get; }
        public InMemorySecretVault Vault { get; }
        public TestProvider Provider { get; }
        public AccountService Service { get; }
        public ModuleServices Services { get; }
        public GuestHostServiceBridge Bridge { get; }

        public Task<Account> AddAccountAsync(string providerAccountId, string username) =>
            Service.AddAsync(
                "test",
                new AccountLoginResult(
                    new AccountDraft(providerAccountId, username),
                    new AccountCredential { AccessToken = "access-token" }));

        public GuestHostServiceBridge AddBridge(params string[] ownedGames)
        {
            var moduleId = "account-bridge-" + Guid.NewGuid().ToString("N");
            _moduleIds.Add(moduleId);
            ModuleSandboxGrants.TryParse(
                    """{"schemaVersion":1,"state":[{"name":"state","maxBytes":1048576}]}""",
                    out var grants,
                    out var error)
                .Should().BeTrue(error);
            var bridge = new GuestHostServiceBridge(
                Services,
                grants!,
                new Dictionary<string, string>(StringComparer.Ordinal),
                (ownedGames.Length == 0 ? ["eco:test"] : ownedGames)
                    .ToHashSet(StringComparer.Ordinal),
                prompt: null,
                promptBridge: false,
                moduleId: moduleId,
                resolvedWritableRoots: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["state"] = StateRoot,
                },
                writableRoots: [StateRoot],
                confineProcessSession: spec => spec);
            _bridges.Add(bridge);
            return bridge;
        }

        public void Dispose()
        {
            foreach (var bridge in _bridges)
                bridge.Dispose();
            foreach (var moduleId in _moduleIds)
            {
                var key = Convert.ToHexStringLower(
                    SHA256.HashData(Encoding.UTF8.GetBytes(moduleId)));
                var directory = Path.Combine(
                    Path.GetTempPath(),
                    "rl-guest-sessions",
                    key[..24]);
                TryDeleteDirectory(directory);
            }
            TryDeleteDirectory(Root);
        }

        private static void TryDeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed class TestProvider(
        string id,
        IReadOnlyCollection<string> capabilities,
        Func<Account, string, AccountSessionRequest, AccountSessionResult> create)
        : IAccountProvider, IAccountSessionProvider
    {
        public string Id => id;
        public string DisplayName => id;
        public IReadOnlyCollection<string> Capabilities => capabilities;

        public Task<AccountLoginResult> LoginAsync(
            AccountLoginRequest request,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AccountLoginResult> RefreshAsync(
            Account account,
            AccountCredential current,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AccountSessionResult> CreateSessionAsync(
            Account account,
            string accessToken,
            AccountSessionRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(create(account, accessToken, request));
    }
}
