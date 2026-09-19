using System.Collections.Concurrent;
using System.Security.Cryptography;
using Re.Abi;

namespace Re.Host;

/// <summary>Issues short-lived handles that let one operation consume a provider-owned secret
/// without transferring the provider's durable reference to the consumer.</summary>
internal sealed class SecretAliasBroker
{
    private const string Prefix = "secret-alias/";
    private readonly ConcurrentDictionary<string, AliasEntry> _aliases = new();
    private readonly TimeProvider _clock;

    internal SecretAliasBroker(TimeProvider? clock = null)
        => _clock = clock ?? TimeProvider.System;

    internal SecretAliasLease Mint(
        PluginId provider,
        PluginId consumer,
        string operationId,
        string placeholder,
        ISecretVault source,
        SecretRef sourceReference,
        TimeSpan lifetime)
    {
        ArgumentNullException.ThrowIfNull(source);
        Require(provider.Value, nameof(provider));
        Require(consumer.Value, nameof(consumer));
        Require(operationId, nameof(operationId));
        Require(placeholder, nameof(placeholder));
        Require(sourceReference.Value, nameof(sourceReference));
        if (lifetime <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(lifetime), "Alias lifetime must be positive.");

        var expiresAt = _clock.GetUtcNow().Add(lifetime);
        while (true)
        {
            var reference = NewReference();
            var entry = new AliasEntry(
                provider, consumer, operationId, placeholder, source, sourceReference, expiresAt);
            if (_aliases.TryAdd(reference.Value, entry))
            {
                return new SecretAliasLease(
                    this,
                    reference,
                    placeholder,
                    expiresAt,
                    new ConsumerSecretVault(this, consumer, operationId));
            }
        }
    }

    internal ISecretVault CreateConsumerView(PluginId consumer, string operationId)
    {
        Require(consumer.Value, nameof(consumer));
        Require(operationId, nameof(operationId));
        return new ConsumerSecretVault(this, consumer, operationId);
    }

    internal async Task<T> UseAsync<T>(
        PluginId consumer,
        string operationId,
        SecretRef reference,
        Func<string, Task<T>> use,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(use);
        ct.ThrowIfCancellationRequested();

        if (!_aliases.TryGetValue(reference.Value, out var candidate) ||
            candidate.Consumer != consumer ||
            !string.Equals(candidate.OperationId, operationId, StringComparison.Ordinal))
        {
            throw Refused();
        }

        if (_clock.GetUtcNow() >= candidate.ExpiresAt)
        {
            _aliases.TryRemove(reference.Value, out _);
            throw Refused();
        }

        if (!_aliases.TryRemove(
                new KeyValuePair<string, AliasEntry>(reference.Value, candidate)))
        {
            throw Refused();
        }

        return await candidate.Source
            .UseAsync(candidate.SourceReference, use, ct)
            .ConfigureAwait(false);
    }

    internal void Revoke(SecretRef reference) => _aliases.TryRemove(reference.Value, out _);

    private static SecretRef NewReference()
    {
        Span<byte> random = stackalloc byte[32];
        RandomNumberGenerator.Fill(random);
        return new SecretRef(Prefix + Convert.ToHexStringLower(random));
    }

    private static InvalidOperationException Refused()
        => new("The secret alias is unavailable for this operation.");

    private static void Require(string value, string parameter)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Value must not be empty.", parameter);
    }

    private sealed record AliasEntry(
        PluginId Provider,
        PluginId Consumer,
        string OperationId,
        string Placeholder,
        ISecretVault Source,
        SecretRef SourceReference,
        DateTimeOffset ExpiresAt);

    private sealed class ConsumerSecretVault(
        SecretAliasBroker broker,
        PluginId consumer,
        string operationId) : ISecretVault
    {
        public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default)
            => Task.FromException<SecretRef>(Refused());

        public Task<T> UseAsync<T>(
            SecretRef reference,
            Func<string, Task<T>> use,
            CancellationToken ct = default)
            => broker.UseAsync(consumer, operationId, reference, use, ct);

        public Task DeleteAsync(SecretRef reference, CancellationToken ct = default)
            => Task.FromException(Refused());

        public override string ToString() => nameof(ConsumerSecretVault);
    }
}

/// <summary>A revocable alias and its operation-bound consumer view.</summary>
internal sealed class SecretAliasLease(
    SecretAliasBroker broker,
    SecretRef alias,
    string placeholder,
    DateTimeOffset expiresAt,
    ISecretVault vault) : IDisposable
{
    public SecretRef Alias { get; } = alias;

    public string Placeholder { get; } = placeholder;

    public DateTimeOffset ExpiresAt { get; } = expiresAt;

    public ISecretVault Vault { get; } = vault;

    public void Dispose() => broker.Revoke(Alias);

    public override string ToString() => nameof(SecretAliasLease);
}
