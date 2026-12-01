using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Testing;

namespace Re.Acceptance.Tests.Product;

/// <summary>The credential projection is the only consumer-facing read path: it must expose the
/// access token for its own reference and refuse every other reference or write.</summary>
public sealed class CredentialProjectionTests
{
    [Fact]
    public async Task ProjectionReadsOnlyTheBoundAccessToken()
    {
        var source = new InMemorySecretVault();
        var reference = await source.StoreAsync(AccountCredentialCodec.Serialize(
            new AccountCredential { AccessToken = "access", RefreshToken = "refresh" }));
        var projection = AccountCredentialCodec.ProjectAccessToken(source, reference);

        var token = await projection.UseAsync(projection.Reference, value => Task.FromResult(value));
        token.Should().Be("access");

        var foreign = () => projection.UseAsync(new SecretRef("secret/foreign"), Task.FromResult);
        await foreign.Should().ThrowAsync<InvalidOperationException>();

        var store = () => projection.StoreAsync("another");
        await store.Should().ThrowAsync<InvalidOperationException>();
    }
}
