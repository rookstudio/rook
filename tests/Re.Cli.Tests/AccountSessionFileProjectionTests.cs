using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Testing;

namespace Re.Cli.Tests;

public sealed class AccountSessionFileProjectionTests
{
    private const string Uuid = "12345678-1234-1234-1234-123456789abc";

    [Fact]
    public async Task MaterializesTypedJsonWithExactPropertiesAndDisposesFile()
    {
        using var fixture = new ProjectionFixture();
        var account = await fixture.AddAccountAsync();
        var request = new AccountSessionFileRequest("game-session",
        [
            new AccountSessionFileField("username", "username"),
            new AccountSessionFileField("uuid", "uuid", Kind: AccountSessionFieldKind.Uuid),
            new AccountSessionFileField("token", "accessToken", Kind: AccountSessionFieldKind.SafeToken),
            new AccountSessionFileField("optional", "note", Required: false),
            new AccountSessionFileField("username", "displayName"),
        ]);

        var reservation = await fixture.Projection.ReserveAsync(account, request);

        reservation.Path.Should().StartWith(Path.GetFullPath(fixture.SessionDirectory));
        Path.GetExtension(reservation.Path).Should().Be(".json");
        File.Exists(reservation.Path).Should().BeFalse("a reservation only names a future path");

        var lease = await fixture.Projection.MaterializeAsync(account, reservation);

        lease.Path.Should().Be(reservation.Path);
        lease.Id.Should().NotBeNullOrWhiteSpace();
        lease.Disposed.Should().BeFalse();
        File.Exists(lease.Path).Should().BeTrue();

        var bytes = await File.ReadAllBytesAsync(lease.Path);
        bytes[0].Should().Be((byte)'{', "the document is UTF-8 without a BOM");
        using var document = JsonDocument.Parse(bytes);
        var properties = document.RootElement.EnumerateObject().ToArray();
        properties.Select(property => property.Name).Should().Equal(
            "username", "uuid", "accessToken", "displayName");
        document.RootElement.GetProperty("username").GetString().Should().Be("Player");
        document.RootElement.GetProperty("uuid").GetString().Should().Be(Uuid);
        document.RootElement.GetProperty("accessToken").GetString().Should().Be("token_ABC-1.2");
        document.RootElement.GetProperty("displayName").GetString().Should().Be("Player");
        Encoding.UTF8.GetString(bytes).Should().Be(
            $"{{\"username\":\"Player\",\"uuid\":\"{Uuid}\",\"accessToken\":\"token_ABC-1.2\",\"displayName\":\"Player\"}}");

        if (!OperatingSystem.IsWindows())
        {
            var fileMode = File.GetUnixFileMode(lease.Path);
            fileMode.Should().HaveFlag(UnixFileMode.UserRead);
            fileMode.Should().HaveFlag(UnixFileMode.UserWrite);
            (fileMode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute))
                .Should().Be(0, "the session file is private to the current user");
            var directoryMode = File.GetUnixFileMode(fixture.SessionDirectory);
            directoryMode.Should().HaveFlag(UnixFileMode.UserRead);
            directoryMode.Should().HaveFlag(UnixFileMode.UserWrite);
            directoryMode.Should().HaveFlag(UnixFileMode.UserExecute);
            (directoryMode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute))
                .Should().Be(0, "the session directory is private to the current user");
        }

        fixture.Vault.ActiveCount.Should().Be(1, "the derived material lease is disposed after projection");

        await lease.DisposeAsync();
        lease.Disposed.Should().BeTrue();
        File.Exists(lease.Path).Should().BeFalse();
        await lease.DisposeAsync();
        lease.Disposed.Should().BeTrue();
    }

    [Fact]
    public async Task ReservationIsSingleUseBoundToAccountAndDiscardable()
    {
        using var fixture = new ProjectionFixture();
        var account = await fixture.AddAccountAsync();
        var other = await fixture.AddAccountAsync("other:player", "Other");
        var request = Request();

        var reservation = await fixture.Projection.ReserveAsync(account, request);
        var wrongAccount = () => fixture.Projection.MaterializeAsync(other, reservation);
        (await wrongAccount.Should().ThrowAsync<AccountProviderException>())
            .Which.Code.Should().Be("reservation-invalid");

        var lease = await fixture.Projection.MaterializeAsync(account, reservation);
        await lease.DisposeAsync();
        var replay = () => fixture.Projection.MaterializeAsync(account, reservation);
        (await replay.Should().ThrowAsync<AccountProviderException>())
            .Which.Code.Should().Be("reservation-invalid");

        var released = await fixture.Projection.ReserveAsync(account, request);
        await fixture.Projection.ReleaseAsync(released);
        await fixture.Projection.ReleaseAsync(released);
        File.Exists(released.Path).Should().BeFalse();
        var afterRelease = () => fixture.Projection.MaterializeAsync(account, released);
        (await afterRelease.Should().ThrowAsync<AccountProviderException>())
            .Which.Code.Should().Be("reservation-invalid");

        var forged = new AccountSessionFileReservation(Path.Combine(fixture.Root, "forged.json"));
        var unknown = () => fixture.Projection.MaterializeAsync(account, forged);
        (await unknown.Should().ThrowAsync<AccountProviderException>())
            .Which.Code.Should().Be("reservation-invalid");
    }

    [Fact]
    public async Task ExpiredReservationIsRefused()
    {
        using var fixture = new ProjectionFixture(
            reservationLifetime: TimeSpan.FromMilliseconds(10));
        var account = await fixture.AddAccountAsync();
        var reservation = await fixture.Projection.ReserveAsync(account, Request());

        await Task.Delay(60);

        var materialize = () => fixture.Projection.MaterializeAsync(account, reservation);
        (await materialize.Should().ThrowAsync<AccountProviderException>())
            .Which.Code.Should().Be("reservation-expired");
        File.Exists(reservation.Path).Should().BeFalse();
    }

    [Fact]
    public async Task ReleaseNeverDeletesAFileOutsideTheSessionDirectory()
    {
        using var fixture = new ProjectionFixture();
        var outside = Path.Combine(fixture.Root, "outside.txt");
        await File.WriteAllTextAsync(outside, "keep");

        await fixture.Projection.ReleaseAsync(new AccountSessionFileReservation(outside));

        File.Exists(outside).Should().BeTrue();
    }

    [Fact]
    public async Task InvalidValuesAreRefusedWithoutLeakingTheValueOrLeavingAFile()
    {
        const string sentinel = "secret-value-sentinel";
        using var fixture = new ProjectionFixture(create: (account, token, request) =>
            new AccountSessionResult(
            [
                new AccountSessionValue("username", "Player"),
                new AccountSessionValue("uuid", sentinel),
            ]));
        var account = await fixture.AddAccountAsync();
        var request = new AccountSessionFileRequest("game-session",
        [
            new AccountSessionFileField("username", "username"),
            new AccountSessionFileField("uuid", "uuid", Kind: AccountSessionFieldKind.Uuid),
        ]);

        var reservation = await fixture.Projection.ReserveAsync(account, request);
        var materialize = () => fixture.Projection.MaterializeAsync(account, reservation);
        var error = await materialize.Should().ThrowAsync<AccountProviderException>();

        error.Which.Code.Should().Be("session-field-invalid");
        error.Which.Message.Should().NotContain(sentinel);
        File.Exists(reservation.Path).Should().BeFalse();
        Directory.EnumerateFiles(fixture.SessionDirectory).Should().BeEmpty();
        fixture.Vault.ActiveCount.Should().Be(1);

        var replay = () => fixture.Projection.MaterializeAsync(account, reservation);
        (await replay.Should().ThrowAsync<AccountProviderException>())
            .Which.Code.Should().Be("reservation-invalid");
    }

    [Theory]
    [InlineData(AccountSessionFieldKind.Uuid, "not-a-uuid", "session-field-invalid")]
    [InlineData(AccountSessionFieldKind.SafeToken, "not a token", "session-field-invalid")]
    [InlineData(AccountSessionFieldKind.SafeToken, "token/with/slash", "session-field-invalid")]
    [InlineData(AccountSessionFieldKind.Text, "", "session-incomplete")]
    public async Task KindValidationRejectsMalformedValues(
        AccountSessionFieldKind kind,
        string value,
        string expectedCode)
    {
        using var fixture = new ProjectionFixture(create: (account, token, request) =>
            new AccountSessionResult([new AccountSessionValue("value", value)]));
        var account = await fixture.AddAccountAsync();
        var request = new AccountSessionFileRequest("game-session",
            [new AccountSessionFileField("value", "value", Kind: kind)]);

        var reservation = await fixture.Projection.ReserveAsync(account, request);
        var materialize = () => fixture.Projection.MaterializeAsync(account, reservation);

        var error = await materialize.Should().ThrowAsync<AccountProviderException>();
        error.Which.Code.Should().Be(expectedCode);
        error.Which.Message.Should().NotContain(value.Length > 0 ? value : "impossible");
        File.Exists(reservation.Path).Should().BeFalse();
    }

    [Fact]
    public void SharedValidatorRejectsAnEmptyTextValue()
    {
        var field = new AccountSessionFileField("value", "value", Kind: AccountSessionFieldKind.Text);

        Action validate = () => AccountSessionFileFormat.ValidateValue(field, string.Empty);

        validate.Should().Throw<AccountProviderException>()
            .Which.Code.Should().Be("session-field-invalid");
    }

    [Fact]
    public async Task ValueAndDocumentBoundsAreEnforced()
    {
        using var fixture = new ProjectionFixture(create: (account, token, request) =>
            new AccountSessionResult([new AccountSessionValue("value", new string('a', 4097))]));
        var account = await fixture.AddAccountAsync();
        var request = new AccountSessionFileRequest("game-session",
            [new AccountSessionFileField("value", "value")]);

        var reservation = await fixture.Projection.ReserveAsync(account, request);
        var materialize = () => fixture.Projection.MaterializeAsync(account, reservation);

        var error = await materialize.Should().ThrowAsync<AccountProviderException>();
        error.Which.Code.Should().Be("session-field-invalid");

        var fields = Enumerable.Range(0, 20)
            .Select(index => new AccountSessionFileField($"m{index}", $"p{index}"))
            .ToArray();
        var values = fields.ToDictionary(
            field => field.MaterialName,
            field => new string('b', 4096),
            StringComparer.Ordinal);
        Action serialize = () => AccountSessionFileFormat.Serialize(fields, values);
        var documentError = serialize.Should().Throw<AccountProviderException>();
        documentError.Which.Code.Should().Be("session-field-invalid");
    }

    [Fact]
    public async Task MissingRequiredAndUnknownMaterialsAreRefused()
    {
        using var missingFixture = new ProjectionFixture(create: (account, token, request) =>
            new AccountSessionResult([new AccountSessionValue("username", "Player")]));
        var account = await missingFixture.AddAccountAsync();
        var missingRequest = new AccountSessionFileRequest("game-session",
        [
            new AccountSessionFileField("username", "username"),
            new AccountSessionFileField("token", "accessToken", Kind: AccountSessionFieldKind.SafeToken),
        ]);
        var missingReservation = await missingFixture.Projection.ReserveAsync(account, missingRequest);
        var missing = () => missingFixture.Projection.MaterializeAsync(account, missingReservation);
        var missingError = await missing.Should().ThrowAsync<AccountProviderException>();
        missingError.Which.Code.Should().Be("session-material-missing");
        File.Exists(missingReservation.Path).Should().BeFalse();
        missingFixture.Vault.ActiveCount.Should().Be(1);

        using var unknownFixture = new ProjectionFixture(create: (account, token, request) =>
            new AccountSessionResult(
            [
                new AccountSessionValue("username", "Player"),
                new AccountSessionValue("extra", "unused"),
            ]));
        var unknownAccount = await unknownFixture.AddAccountAsync();
        var unknownRequest = new AccountSessionFileRequest("game-session",
            [new AccountSessionFileField("username", "username")]);
        var unknownReservation = await unknownFixture.Projection.ReserveAsync(
            unknownAccount, unknownRequest);
        var unknown = () => unknownFixture.Projection.MaterializeAsync(
            unknownAccount, unknownReservation);
        var unknownError = await unknown.Should().ThrowAsync<AccountProviderException>();
        unknownError.Which.Code.Should().Be("session-material-unknown");
        File.Exists(unknownReservation.Path).Should().BeFalse();

        using var duplicateFixture = new ProjectionFixture(create: (account, token, request) =>
            new AccountSessionResult(
            [
                new AccountSessionValue("username", "Player"),
                new AccountSessionValue("username", "Other"),
            ]));
        var duplicateAccount = await duplicateFixture.AddAccountAsync();
        var duplicateRequest = new AccountSessionFileRequest("game-session",
            [new AccountSessionFileField("username", "username")]);
        var duplicateReservation = await duplicateFixture.Projection.ReserveAsync(
            duplicateAccount, duplicateRequest);
        var duplicate = () => duplicateFixture.Projection.MaterializeAsync(
            duplicateAccount, duplicateReservation);
        var duplicateError = await duplicate.Should().ThrowAsync<AccountProviderException>();
        duplicateError.Which.Code.Should().Be("session-incomplete");
        File.Exists(duplicateReservation.Path).Should().BeFalse();
    }

    [Fact]
    public async Task OptionalMaterialMissingIsOmitted()
    {
        using var fixture = new ProjectionFixture(create: (account, token, request) =>
            new AccountSessionResult([new AccountSessionValue("username", "Player")]));
        var account = await fixture.AddAccountAsync();
        var request = new AccountSessionFileRequest("game-session",
        [
            new AccountSessionFileField("username", "username"),
            new AccountSessionFileField("optional", "note", Required: false),
        ]);

        var reservation = await fixture.Projection.ReserveAsync(account, request);
        await using var lease = await fixture.Projection.MaterializeAsync(account, reservation);

        var json = await File.ReadAllTextAsync(lease.Path);
        json.Should().Be("{\"username\":\"Player\"}");
    }

    [Fact]
    public async Task RequestValidationRejectsUnsafeDefinitions()
    {
        using var fixture = new ProjectionFixture();
        var account = await fixture.AddAccountAsync();

        var duplicate = () => fixture.Projection.ReserveAsync(account,
            new AccountSessionFileRequest("game-session",
            [
                new AccountSessionFileField("a", "same"),
                new AccountSessionFileField("b", "same"),
            ]));
        await duplicate.Should().ThrowAsync<ArgumentException>();

        var empty = () => fixture.Projection.ReserveAsync(account,
            new AccountSessionFileRequest("game-session", []));
        await empty.Should().ThrowAsync<ArgumentException>();

        var tooMany = () => fixture.Projection.ReserveAsync(account,
            new AccountSessionFileRequest("game-session",
                Enumerable.Range(0, AccountSessionFileFormat.MaxFields + 1)
                    .Select(index => new AccountSessionFileField($"m{index}", $"p{index}"))
                    .ToArray()));
        await tooMany.Should().ThrowAsync<ArgumentException>();

        var control = () => fixture.Projection.ReserveAsync(account,
            new AccountSessionFileRequest("game-session",
                [new AccountSessionFileField("username", "bad\nname")]));
        await control.Should().ThrowAsync<ArgumentException>();

        var badMaterial = () => fixture.Projection.ReserveAsync(account,
            new AccountSessionFileRequest("game-session",
                [new AccountSessionFileField("bad name", "username")]));
        await badMaterial.Should().ThrowAsync<ArgumentException>();

        var badKind = () => fixture.Projection.ReserveAsync(account,
            new AccountSessionFileRequest("game-session",
                [new AccountSessionFileField("username", "username", Kind: (AccountSessionFieldKind)99)]));
        await badKind.Should().ThrowAsync<ArgumentException>();

        var blankCapability = () => fixture.Projection.ReserveAsync(account,
            new AccountSessionFileRequest(" ", [new AccountSessionFileField("username", "username")]));
        await blankCapability.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public void ConstructorRequiresAnAbsoluteDirectoryAndRejectsSymlinks()
    {
        using var fixture = new ProjectionFixture();
        var relative = () => new AccountSessionFileProjection(
            fixture.Service, "relative/sessions");
        relative.Should().Throw<ArgumentException>();

        var blank = () => new AccountSessionFileProjection(fixture.Service, " ");
        blank.Should().Throw<ArgumentException>();

        if (OperatingSystem.IsWindows())
            return;

        var target = Path.Combine(fixture.Root, "target");
        Directory.CreateDirectory(target);
        var link = Path.Combine(fixture.Root, "linked-sessions");
        Directory.CreateSymbolicLink(link, target);
        var symlink = () => new AccountSessionFileProjection(fixture.Service, link);
        symlink.Should().Throw<InvalidOperationException>();
    }

    private static AccountSessionFileRequest Request(params AccountSessionFileField[] fields) =>
        new("game-session",
            fields.Length > 0
                ? fields
                :
                [
                    new AccountSessionFileField("username", "username"),
                    new AccountSessionFileField("uuid", "uuid", Kind: AccountSessionFieldKind.Uuid),
                    new AccountSessionFileField("token", "accessToken", Kind: AccountSessionFieldKind.SafeToken),
                ]);

    private sealed class ProjectionFixture : IDisposable
    {
        public ProjectionFixture(
            Func<Account, string, AccountSessionRequest, AccountSessionResult>? create = null,
            TimeSpan? reservationLifetime = null)
        {
            Root = Path.Combine(
                Path.GetTempPath(), "rook-account-projection-" + Guid.NewGuid().ToString("N"));
            SessionDirectory = Path.Combine(Root, "sessions");
            Directory.CreateDirectory(Root);

            Store = new InMemoryStore();
            Accounts = new AccountRepository(Store);
            Vault = new CountingVault();
            Provider = new TestProvider(
                "test",
                ["game-session"],
                create ?? ((account, token, request) => new AccountSessionResult(
                [
                    new AccountSessionValue("username", "Player"),
                    new AccountSessionValue("uuid", Uuid),
                    new AccountSessionValue("token", "token_ABC-1.2"),
                ])));
            var registry = new AccountProviderRegistry();
            registry.Register(Provider);
            Service = new AccountService(Accounts, registry, () => Vault);
            Projection = reservationLifetime is { } lifetime
                ? new AccountSessionFileProjection(Service, SessionDirectory, lifetime)
                : new AccountSessionFileProjection(Service, SessionDirectory);
        }

        public string Root { get; }
        public string SessionDirectory { get; }
        public InMemoryStore Store { get; }
        public AccountRepository Accounts { get; }
        public CountingVault Vault { get; }
        public TestProvider Provider { get; }
        public AccountService Service { get; }
        public AccountSessionFileProjection Projection { get; }

        public Task<Account> AddAccountAsync(
            string providerAccountId = "player",
            string username = "Player") =>
            Service.AddAsync(
                "test",
                new AccountLoginResult(
                    new AccountDraft(providerAccountId, username),
                    new AccountCredential { AccessToken = "access-token" }));

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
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

    private sealed class CountingVault : ISecretVault
    {
        private readonly InMemorySecretVault _inner = new();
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

        public async Task<SecretRef> StoreAsync(string value, CancellationToken ct = default)
        {
            var reference = await _inner.StoreAsync(value, ct);
            lock (_gate)
                _live.Add(reference);
            return reference;
        }

        public Task<T> UseAsync<T>(
            SecretRef reference,
            Func<string, Task<T>> use,
            CancellationToken ct = default) =>
            _inner.UseAsync(reference, use, ct);

        public async Task DeleteAsync(SecretRef reference, CancellationToken ct = default)
        {
            await _inner.DeleteAsync(reference, ct);
            lock (_gate)
                _live.Remove(reference);
        }
    }
}
