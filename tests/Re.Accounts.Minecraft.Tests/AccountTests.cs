using System.Text.Json;
using FluentAssertions;
using Re.Abi;

namespace Re.Accounts.Minecraft.Tests;

public sealed class AccountTests
{
    [Fact]
    public async Task Repository_RetainsMetadataAndSelectionAcrossRecreation()
    {
        var store = new MemoryStore();
        var first = new MinecraftAccountRepository(store);
        var account = OfflineMinecraftIdentity.Create("Player");
        await first.SaveAsync(account);
        await first.SelectAsync(account.Id);

        var restarted = new MinecraftAccountRepository(store);

        (await restarted.GetSelectedAsync()).Should().Be(account);
        (await restarted.ListAsync()).Should().ContainSingle().Which.Should().Be(account);
    }

    [Fact]
    public void OfflineIdentity_UsesStandardDeterministicUuidAndNoCredential()
    {
        var account = OfflineMinecraftIdentity.Create("Notch");

        account.ProfileId.Should().Be("b50ad385-829d-3141-a216-7e7d7539ba7f");
        account.CredentialHandle.Should().BeNull();
        account.IsOffline.Should().BeTrue();
    }

    [Fact]
    public void AccountSerialization_DoesNotContainTokens()
    {
        const string access = "access-sentinel";
        const string refresh = "refresh-sentinel";
        var account = new MinecraftAccount
        {
            Id = "msa:one",
            Provider = MinecraftAccountProviders.Microsoft,
            ProfileId = "uuid",
            Username = "Player",
            CredentialHandle = "opaque-ref",
        };
        var result = new AccountRefreshResult(account, CredentialsRotated: true);

        JsonSerializer.Serialize(account).Should().NotContain(access).And.NotContain(refresh);
        JsonSerializer.Serialize(result).Should().NotContain(access).And.NotContain(refresh);
    }

    [Fact]
    public async Task MicrosoftLogin_StoresCredentialBeforePublishingMetadata()
    {
        var store = new MemoryStore();
        var repository = new MinecraftAccountRepository(store);
        var vault = new RecordingVault();
        var authentication = new ProviderRefreshResult(
            "550E8400-E29B-41D4-A716-446655440000",
            "OnlinePlayer",
            DateTimeOffset.Parse("2026-09-12T00:00:00Z"),
            Bundle("access-sentinel", "refresh-sentinel"));

        var account = await new MinecraftAccountService(repository, vault)
            .AddMicrosoftAsync(authentication);

        account.Id.Should().Be("microsoft:550e8400-e29b-41d4-a716-446655440000");
        account.CredentialHandle.Should().Be("credential-1");
        (await repository.GetAsync(account.Id)).Should().Be(account);
        vault.Contains(new SecretRef("credential-1")).Should().BeTrue();
    }

    [Fact]
    public async Task FailedMicrosoftMetadataWrite_RemovesNewCredential()
    {
        var store = new MemoryStore { FailSet = true };
        var repository = new MinecraftAccountRepository(store);
        var vault = new RecordingVault();
        var authentication = new ProviderRefreshResult(
            "uuid",
            "OnlinePlayer",
            null,
            Bundle("access-sentinel", "refresh-sentinel"));

        var action = () => new MinecraftAccountService(repository, vault)
            .AddMicrosoftAsync(authentication);

        await action.Should().ThrowAsync<IOException>();
        vault.Events.Should().ContainInOrder("store:credential-1", "delete:credential-1");
        vault.Contains(new SecretRef("credential-1")).Should().BeFalse();
    }

    [Fact]
    public async Task RepeatedMicrosoftLogin_StoresThenSwapsMetadataThenDeletesOldCredential()
    {
        var store = new MemoryStore();
        var repository = new MinecraftAccountRepository(store);
        var vault = new RecordingVault();
        var service = new MinecraftAccountService(repository, vault);
        var first = await service.AddMicrosoftAsync(MicrosoftAuthentication("First"));

        var second = await service.AddMicrosoftAsync(MicrosoftAuthentication("Second"));

        second.Id.Should().Be(first.Id);
        second.Username.Should().Be("Second");
        second.CredentialHandle.Should().Be("credential-2");
        (await repository.GetAsync(first.Id)).Should().Be(second);
        vault.Events.Should().ContainInOrder(
            "store:credential-1", "store:credential-2", "delete:credential-1");
        vault.Contains(new SecretRef("credential-1")).Should().BeFalse();
        vault.Contains(new SecretRef("credential-2")).Should().BeTrue();
    }

    [Fact]
    public async Task RepeatedMicrosoftLogin_MetadataFailureRemovesNewAndPreservesOldCredential()
    {
        var store = new MemoryStore();
        var repository = new MinecraftAccountRepository(store);
        var vault = new RecordingVault();
        var service = new MinecraftAccountService(repository, vault);
        var first = await service.AddMicrosoftAsync(MicrosoftAuthentication("First"));
        store.FailSet = true;

        var action = () => service.AddMicrosoftAsync(MicrosoftAuthentication("Second"));

        await action.Should().ThrowAsync<IOException>();
        (await repository.GetAsync(first.Id)).Should().Be(first);
        vault.Events.Should().ContainInOrder(
            "store:credential-1", "store:credential-2", "delete:credential-2");
        vault.Contains(new SecretRef("credential-1")).Should().BeTrue();
        vault.Contains(new SecretRef("credential-2")).Should().BeFalse();
    }

    [Fact]
    public async Task RepeatedMicrosoftLogin_OldCleanupFailureKeepsPublishedMetadataAndCredentials()
    {
        var store = new MemoryStore();
        var repository = new MinecraftAccountRepository(store);
        var vault = new RecordingVault();
        var service = new MinecraftAccountService(repository, vault);
        var first = await service.AddMicrosoftAsync(MicrosoftAuthentication("First"));
        vault.FailDelete = true;

        var second = await service.AddMicrosoftAsync(MicrosoftAuthentication("Second"));

        (await repository.GetAsync(first.Id)).Should().Be(second);
        second.CredentialHandle.Should().Be("credential-2");
        vault.Events.Should().ContainInOrder(
            "store:credential-1", "store:credential-2", "delete:credential-1");
        vault.Contains(new SecretRef("credential-1")).Should().BeTrue();
        vault.Contains(new SecretRef("credential-2")).Should().BeTrue();
    }

    [Fact]
    public async Task AccessTokenProjectionNeverRevealsRefreshTokenOrAllowsMutation()
    {
        var vault = new RecordingVault();
        var reference = await vault.StoreAsync(MinecraftCredentialBundleCodec.Serialize(
            Bundle("access-sentinel", "refresh-sentinel")));
        var projected = MinecraftAccessTokenProjection.Create(vault, reference);
        string? received = null;

        await projected.UseAsync(reference, value =>
        {
            received = value;
            return Task.FromResult(true);
        });

        received.Should().Be("access-sentinel").And.NotContain("refresh-sentinel");
        await FluentActions.Invoking(() => projected.StoreAsync("replacement"))
            .Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Invoking(() => projected.DeleteAsync(reference))
            .Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Invoking(() => projected.UseAsync(
                new SecretRef("credential-other"), _ => Task.FromResult(true)))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task FailedRefresh_PreservesOldCredentialAndMetadata()
    {
        var store = new MemoryStore();
        var repository = new MinecraftAccountRepository(store);
        var vault = new RecordingVault();
        var oldReference = await vault.StoreAsync(MinecraftCredentialBundleCodec.Serialize(
            Bundle("old-access", "old-refresh")));
        var account = MicrosoftAccount(oldReference);
        await repository.SaveAsync(account);
        var provider = new StubProvider(_ => throw new IOException("exchange failed"));

        var action = () => new MinecraftAccountService(repository, vault)
            .RefreshAsync(account.Id, provider);

        await action.Should().ThrowAsync<IOException>();
        (await repository.GetAsync(account.Id)).Should().Be(account);
        vault.Contains(oldReference).Should().BeTrue();
        vault.Events.Should().NotContain(item => item.StartsWith("delete:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SuccessfulRefresh_StoresThenSwapsMetadataThenDeletesOldCredential()
    {
        var store = new MemoryStore();
        var repository = new MinecraftAccountRepository(store);
        var vault = new RecordingVault();
        var oldReference = await vault.StoreAsync(MinecraftCredentialBundleCodec.Serialize(
            Bundle("old-access", "old-refresh")));
        var account = MicrosoftAccount(oldReference);
        await repository.SaveAsync(account);
        var provider = new StubProvider(current => new ProviderRefreshResult(
            account.ProfileId,
            "Renamed",
            DateTimeOffset.Parse("2026-09-12T00:00:00Z"),
            Bundle("new-access", current.RefreshToken)));

        var result = await new MinecraftAccountService(repository, vault)
            .RefreshAsync(account.Id, provider);

        result.Account.Username.Should().Be("Renamed");
        result.Account.CredentialHandle.Should().Be("credential-2");
        vault.Events.Should().ContainInOrder(
            "use:credential-1", "store:credential-2", "delete:credential-1");
        vault.Contains(oldReference).Should().BeFalse();
        vault.Contains(new SecretRef("credential-2")).Should().BeTrue();
    }

    [Fact]
    public async Task Logout_DeletesCredentialAndAccountAndClearsSelection()
    {
        var store = new MemoryStore();
        var repository = new MinecraftAccountRepository(store);
        var vault = new RecordingVault();
        var reference = await vault.StoreAsync(MinecraftCredentialBundleCodec.Serialize(
            Bundle("access", "refresh")));
        var account = MicrosoftAccount(reference);
        await repository.SaveAsync(account);
        await repository.SelectAsync(account.Id);

        await new MinecraftAccountService(repository, vault).LogoutAsync(account.Id);

        vault.Contains(reference).Should().BeFalse();
        (await repository.GetAsync(account.Id)).Should().BeNull();
        (await repository.GetSelectedAsync()).Should().BeNull();
    }

    private static ProviderRefreshResult MicrosoftAuthentication(string username) => new(
        "550E8400-E29B-41D4-A716-446655440000",
        username,
        DateTimeOffset.Parse("2026-09-12T00:00:00Z"),
        Bundle($"{username}-access", $"{username}-refresh"));

    private static MinecraftAccount MicrosoftAccount(SecretRef reference) => new()
    {
        Id = "msa:one",
        Provider = MinecraftAccountProviders.Microsoft,
        ProfileId = "uuid",
        Username = "Player",
        CredentialHandle = reference.Value,
    };

    private static MinecraftCredentialBundle Bundle(string access, string? refresh) => new()
    {
        AccessToken = access,
        RefreshToken = refresh,
    };
}
