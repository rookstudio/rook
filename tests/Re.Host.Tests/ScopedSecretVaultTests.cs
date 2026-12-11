using FluentAssertions;
using Re.Abi;
using Re.Testing;

namespace Re.Host.Tests;

/// <summary>The activation context's vault view is the only secret seam a module gets. A reference
/// minted by one plugin must be unusable by another even when both share one root vault.</summary>
public sealed class ScopedSecretVaultTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OwnershipIsBoundToStoredSecretAcrossViews(bool stub)
    {
        var root = new InMemorySecretVault();
        ISecretVault View(string id) => stub
            ? new Re.Testing.ScopedSecretVault(root, new PluginId(id))
            : new ScopedSecretVault(root, new PluginId(id));

        const string value = "owner-only-canary";
        var reference = await View("test.owner").StoreAsync(value);
        var foreign = View("test.foreign");
        var changedPrefix = new SecretRef(reference.Value.Replace("test.owner/", "test.foreign/",
            StringComparison.Ordinal));

        var callbackInvoked = false;
        var consume = () => foreign.UseAsync(changedPrefix, clear =>
        {
            callbackInvoked = true;
            return Task.FromResult(clear);
        });
        await consume.Should().ThrowAsync<InvalidOperationException>();
        callbackInvoked.Should().BeFalse();
        var delete = () => foreign.DeleteAsync(changedPrefix);
        await delete.Should().ThrowAsync<InvalidOperationException>();

        var reopened = View("test.owner");
        (await reopened.UseAsync(reference, Task.FromResult)).Should().Be(value);
        await reopened.DeleteAsync(reference);
        var readDeleted = () => reopened.UseAsync(reference, Task.FromResult);
        await readDeleted.Should().ThrowAsync<KeyNotFoundException>();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyReferencesMustBeReissuedRatherThanTrustedByPrefix(bool stub)
    {
        var root = new InMemorySecretVault();
        var id = new PluginId("test.owner");
        ISecretVault owner = stub ? new Re.Testing.ScopedSecretVault(root, id) : new ScopedSecretVault(root, id);
        var raw = await root.StoreAsync("legacy-value");
        var legacy = new SecretRef($"{id.Value}/{raw.Value}");

        var consume = () => owner.UseAsync(legacy, Task.FromResult);
        await consume.Should().ThrowAsync<InvalidOperationException>();
        var delete = () => owner.DeleteAsync(legacy);
        await delete.Should().ThrowAsync<InvalidOperationException>();
        (await root.UseAsync(raw, Task.FromResult)).Should().Be("legacy-value");
    }

    [Fact]
    public async Task ForeignPluginCannotConsumeAnotherPluginsReference()
    {
        var root = new InMemorySecretVault();
        var owner = new ScopedSecretVault(root, new PluginId("test.owner"));
        var foreign = new ScopedSecretVault(root, new PluginId("test.foreign"));
        var reference = await owner.StoreAsync("owner-only-value");

        var refused = () => foreign.UseAsync(reference, Task.FromResult);
        await refused.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*not owned by test.foreign*another plugin*");
        (await owner.UseAsync(reference, Task.FromResult)).Should().Be("owner-only-value");
    }
}
