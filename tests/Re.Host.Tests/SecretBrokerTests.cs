using FluentAssertions;
using Re.Abi;
using Re.Testing;

namespace Re.Host.Tests;

public sealed class SecretBrokerTests
{
    private static readonly PluginId Provider = new("test.provider");
    private static readonly PluginId Consumer = new("test.consumer");
    private const string Operation = "launch-42";
    private const string Placeholder = "${minecraft_access_token}";
    private const string Plaintext = "private-token-value";

    [Fact]
    public async Task MintedAlias_DelegatesOnceWithoutExposingSourceReference()
    {
        var source = new InMemorySecretVault();
        var sourceReference = await source.StoreAsync(Plaintext);
        var lease = new SecretAliasBroker().Mint(
            Provider, Consumer, Operation, Placeholder, source, sourceReference,
            TimeSpan.FromMinutes(1));

        var observed = await lease.Vault.UseAsync(lease.Alias, value => Task.FromResult(value));

        observed.Should().Be(Plaintext);
        lease.Alias.Should().NotBe(sourceReference);
        lease.Alias.Value.Should().NotContain(sourceReference.Value);
        lease.Placeholder.Should().Be(Placeholder);
        var replay = () => lease.Vault.UseAsync(lease.Alias, Task.FromResult);
        await replay.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("The secret alias is unavailable for this operation.");
    }

    [Fact]
    public async Task Alias_RejectsForeignConsumerAndOperationWithoutConsumingIt()
    {
        var broker = new SecretAliasBroker();
        var source = new InMemorySecretVault();
        var sourceReference = await source.StoreAsync(Plaintext);
        using var lease = broker.Mint(
            Provider, Consumer, Operation, Placeholder, source, sourceReference,
            TimeSpan.FromMinutes(1));

        var foreignConsumer = broker.CreateConsumerView(new PluginId("test.other"), Operation);
        var foreignOperation = broker.CreateConsumerView(Consumer, "launch-43");

        await AssertRefused(foreignConsumer, lease.Alias);
        await AssertRefused(foreignOperation, lease.Alias);
        var observed = await lease.Vault.UseAsync(lease.Alias, Task.FromResult);
        observed.Should().Be(Plaintext);
    }

    [Fact]
    public async Task ExpiredAlias_IsRefusedAndRemoved()
    {
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 9, 11, 12, 0, 0, TimeSpan.Zero));
        var broker = new SecretAliasBroker(clock);
        var source = new InMemorySecretVault();
        var sourceReference = await source.StoreAsync(Plaintext);
        using var lease = broker.Mint(
            Provider, Consumer, Operation, Placeholder, source, sourceReference,
            TimeSpan.FromSeconds(30));

        clock.Advance(TimeSpan.FromSeconds(30));

        await AssertRefused(lease.Vault, lease.Alias);
        await AssertRefused(lease.Vault, lease.Alias);
    }

    [Fact]
    public async Task DisposingLease_RevokesUnusedAlias()
    {
        var source = new InMemorySecretVault();
        var sourceReference = await source.StoreAsync(Plaintext);
        var lease = new SecretAliasBroker().Mint(
            Provider, Consumer, Operation, Placeholder, source, sourceReference,
            TimeSpan.FromMinutes(1));

        lease.Dispose();

        await AssertRefused(lease.Vault, lease.Alias);
    }

    [Fact]
    public async Task LaunchLeaseIsSingleUseAndRevokedAfterCancellation()
    {
        var source = new CountingVault();
        var broker = new LaunchSecretBroker();
        var reference = new SecretRef("provider/token");
        using var consumed = broker.Mint(
            Provider, source, reference, Placeholder, Consumer, Operation, TimeSpan.FromMinutes(1));

        (await consumed.Vault.UseAsync(consumed.Alias, Task.FromResult)).Should().Be(Plaintext);
        await AssertRefused(consumed.Vault, consumed.Alias);

        var cancelled = broker.Mint(
            Provider, source, reference, Placeholder, Consumer, "launch-cancelled",
            TimeSpan.FromMinutes(1));
        cancelled.Dispose();
        await AssertRefused(cancelled.Vault, cancelled.Alias);
        source.Uses.Should().Be(1);
    }

    [Fact]
    public async Task ExpiredAliasFailsBeforeSourceVaultRead()
    {
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 9, 12, 12, 0, 0, TimeSpan.Zero));
        var source = new CountingVault();
        using var lease = new LaunchSecretBroker(clock).Mint(
            Provider,
            source,
            new SecretRef("provider/token"),
            Placeholder,
            Consumer,
            Operation,
            TimeSpan.FromSeconds(1));
        clock.Advance(TimeSpan.FromSeconds(1));

        await AssertRefused(lease.Vault, lease.Alias);

        source.Uses.Should().Be(0);
    }

    [Fact]
    public async Task ConsumerView_RefusesStoreAndDelete()
    {
        var source = new InMemorySecretVault();
        var sourceReference = await source.StoreAsync(Plaintext);
        using var lease = new SecretAliasBroker().Mint(
            Provider, Consumer, Operation, Placeholder, source, sourceReference,
            TimeSpan.FromMinutes(1));

        var store = () => lease.Vault.StoreAsync("another-secret");
        var delete = () => lease.Vault.DeleteAsync(lease.Alias);

        await store.Should().ThrowAsync<InvalidOperationException>();
        await delete.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task ConcurrentUses_AllowExactlyOneCallback()
    {
        var source = new InMemorySecretVault();
        var sourceReference = await source.StoreAsync(Plaintext);
        using var lease = new SecretAliasBroker().Mint(
            Provider, Consumer, Operation, Placeholder, source, sourceReference,
            TimeSpan.FromMinutes(1));
        var callbacks = 0;

        var attempts = Enumerable.Range(0, 16).Select(async _ =>
        {
            try
            {
                await lease.Vault.UseAsync(lease.Alias, value =>
                {
                    Interlocked.Increment(ref callbacks);
                    return Task.FromResult(value.Length);
                });
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        });

        (await Task.WhenAll(attempts)).Should().ContainSingle(success => success);
        callbacks.Should().Be(1);
    }

    [Fact]
    public async Task DiagnosticsAndObjectText_DoNotRevealSecrets()
    {
        var source = new InMemorySecretVault();
        var sourceReference = await source.StoreAsync(Plaintext);
        using var lease = new SecretAliasBroker().Mint(
            Provider, Consumer, Operation, Placeholder, source, sourceReference,
            TimeSpan.FromMinutes(1));
        var foreign = new SecretRef("not-an-alias");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => lease.Vault.UseAsync(foreign, Task.FromResult));

        error.ToString().Should().NotContain(Plaintext).And.NotContain(sourceReference.Value);
        lease.ToString().Should().NotContain(Plaintext).And.NotContain(sourceReference.Value);
        lease.Vault.ToString().Should().NotContain(Plaintext).And.NotContain(sourceReference.Value);
    }

    private static async Task AssertRefused(ISecretVault vault, SecretRef alias)
    {
        var action = () => vault.UseAsync(alias, Task.FromResult);
        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("The secret alias is unavailable for this operation.");
    }

    private sealed class CountingVault : ISecretVault
    {
        public int Uses { get; private set; }

        public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<T> UseAsync<T>(
            SecretRef reference,
            Func<string, Task<T>> use,
            CancellationToken ct = default)
        {
            Uses++;
            return use(Plaintext);
        }

        public Task DeleteAsync(SecretRef reference, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class TestTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan amount) => now = now.Add(amount);
    }
}
