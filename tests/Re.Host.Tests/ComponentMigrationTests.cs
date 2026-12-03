using FluentAssertions;
using System.Text.Json.Nodes;
using Re.Abi;
using Re.Testing;

namespace Re.Host.Tests;

/// <summary>Component migration guarantees (design doc 4.7), enforced by
/// <see cref="Re.Host.ComponentStore"/>.</summary>
public class ComponentMigrationTests
{
    private sealed class Profile
    {
        public string? Name { get; set; }

        public string? Stage { get; set; }
    }

    private sealed class RequiredProfile
    {
        public required string Name { get; init; }
    }

    private sealed class TestComponent : IComponentRegistration
    {
        public required string Id { get; init; }

        public Type ComponentType { get; init; } = typeof(Profile);

        public required int CurrentVersion { get; init; }

        public IReadOnlyList<ComponentMigration> Migrations { get; init; } =
            Array.Empty<ComponentMigration>();
    }

    private static readonly EntityRef Entity = new("profile", "mine");

    private static JsonObject Json(string name) => new()
    {
        ["Name"] = name,
    };

    private static ComponentMigration Step(int from, int to, Action<JsonObject> mutate) =>
        new(from, to, node =>
        {
            mutate(node);
            return node;
        });

    private static TestComponent Definition(
        int version,
        params ComponentMigration[] migrations) =>
        new()
        {
            Id = "profile",
            CurrentVersion = version,
            Migrations = migrations,
        };

    [Fact]
    public async Task FullChain_WritesCurrentVersion_AndDoesNotRunAgainAfterRestart()
    {
        var inner = new InMemoryStore();
        var calls = 0;
        var definition = Definition(
            3,
            Step(1, 2, n =>
            {
                calls++;
                n["Stage"] = "step2";
            }),
            Step(2, 3, n =>
            {
                calls++;
                n["Stage"] = "step3";
            }));
        await inner.SetAsync(Entity, new StoredComponent(1, Json("alice")));

        var first = new ComponentStore(inner);
        first.Register(definition);
        (await first.GetAsync<Profile>(Entity))!.Stage.Should().Be("step3");

        var persisted = await inner.GetAsync<StoredComponent>(Entity);
        persisted!.Version.Should().Be(3);
        persisted.Data["Stage"]!.GetValue<string>().Should().Be("step3");

        var restarted = new ComponentStore(inner);
        restarted.Register(definition);
        (await restarted.GetAsync<Profile>(Entity))!.Stage.Should().Be("step3");
        calls.Should().Be(2);
    }

    [Fact]
    public async Task AtomicMutatorsFallBackWhenTheInnerStoreHasNoCapability()
    {
        var inner = new PlainStore(new InMemoryStore());
        var store = new ComponentStore(inner);
        var entity = new EntityRef("plain.profile", "one");

        var first = await store.TryAddAsync(entity, new Profile { Name = "first" });
        first.Status.Should().Be(StoreWriteStatus.Written);
        var duplicate = await store.TryAddAsync(entity, new Profile { Name = "second" });
        duplicate.Status.Should().Be(StoreWriteStatus.AlreadyExists);

        var updated = await store.UpdateAsync<Profile>(
            entity,
            profile =>
            {
                profile.Name = "updated";
                return profile;
            });
        updated.Status.Should().Be(StoreWriteStatus.Written);
        (await inner.GetAsync<Profile>(entity))!.Name.Should().Be("updated");

        var missing = await store.UpdateAsync<Profile>(
            new EntityRef("plain.profile", "missing"),
            profile => profile);
        missing.Status.Should().Be(StoreWriteStatus.Missing);
    }

    [Fact]
    public async Task Query_WritesMigratedComponentBack()
    {
        var inner = new InMemoryStore();
        var store = new ComponentStore(inner);
        store.Register(Definition(2, Step(1, 2, n => n["Stage"] = "current")));
        await inner.SetAsync(Entity, new StoredComponent(1, Json("alice")));

        var found = new List<(EntityRef Entity, Profile Value)>();
        await foreach (var row in store.QueryAsync<Profile>())
            found.Add(row);

        found.Should().ContainSingle();
        found[0].Value.Stage.Should().Be("current");
        (await inner.GetAsync<StoredComponent>(Entity))!.Version.Should().Be(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidVersion_QuarantinesDurably_AndPreservesRawData(bool future)
    {
        var inner = new InMemoryStore();
        var raw = future
            ? new StoredComponent(3, Json("future"))
            : new StoredComponent(1, Json("alice"));
        var definition = future
            ? Definition(2, Step(1, 2, n => n["Stage"] = "step2"))
            : Definition(3, Step(1, 2, n => n["Stage"] = "step2"));
        await inner.SetAsync(Entity, raw);

        var first = new ComponentStore(inner);
        first.Register(definition);
        var failure = await Assert.ThrowsAsync<ComponentStoreException>(
            () => first.GetAsync<Profile>(Entity));
        failure.Quarantine.Reason.Should().Be(
            future
                ? ComponentQuarantineReason.FutureVersion
                : ComponentQuarantineReason.MigrationGap);

        var restarted = new ComponentStore(inner);
        restarted.Register(definition);
        await Assert.ThrowsAsync<ComponentStoreException>(
            () => restarted.GetAsync<Profile>(Entity));
        restarted.Quarantined.Should().Contain(Entity);
        restarted.QuarantineRecords.Should().ContainSingle(x => x.Entity == Entity);

        var preserved = await inner.GetAsync<StoredComponent>(Entity);
        preserved.Should().BeSameAs(raw);
    }

    [Fact]
    public async Task MigrationException_PreservesOriginalSnapshot()
    {
        var inner = new InMemoryStore();
        var store = new ComponentStore(inner);
        store.Register(Definition(
            3,
            Step(1, 2, n => n["Stage"] = "step2"),
            new ComponentMigration(2, 3, _ => throw new InvalidOperationException("boom"))));
        var raw = new StoredComponent(1, Json("alice"));
        await inner.SetAsync(Entity, raw);

        var failure = await Assert.ThrowsAsync<ComponentStoreException>(
            () => store.GetAsync<Profile>(Entity));

        failure.Quarantine.Reason.Should().Be(ComponentQuarantineReason.MigrationFailed);
        var preserved = await inner.GetAsync<StoredComponent>(Entity);
        preserved.Should().BeSameAs(raw);
        preserved!.Data.ContainsKey("Stage").Should().BeFalse();
    }

    [Fact]
    public async Task DeserializationFailure_PreservesCurrentRawData()
    {
        var inner = new InMemoryStore();
        var store = new ComponentStore(inner);
        store.Register(Definition(1));
        var raw = new StoredComponent(1, new JsonObject { ["Name"] = new JsonObject() });
        await inner.SetAsync(Entity, raw);

        var failure = await Assert.ThrowsAsync<ComponentStoreException>(
            () => store.GetAsync<RequiredProfile>(Entity));

        failure.Quarantine.Reason.Should().Be(
            ComponentQuarantineReason.DeserializationFailed);
        (await inner.GetAsync<StoredComponent>(Entity)).Should().BeSameAs(raw);
    }

    [Fact]
    public async Task SetAfterQuarantine_ReplacesPayload_AndClearsDurableRecord()
    {
        var inner = new InMemoryStore();
        var first = new ComponentStore(inner);
        first.Register(Definition(2));
        await inner.SetAsync(Entity, new StoredComponent(1, Json("old")));
        await Assert.ThrowsAsync<ComponentStoreException>(() => first.GetAsync<Profile>(Entity));

        await first.SetAsync(Entity, new Profile { Name = "recovered" });

        var restarted = new ComponentStore(inner);
        restarted.Register(Definition(2));
        (await restarted.GetAsync<Profile>(Entity))!.Name.Should().Be("recovered");
        restarted.Quarantined.Should().BeEmpty();
    }

    [Fact]
    public async Task QueryObject_DoesNotExposeHostQuarantineRecords()
    {
        var inner = new InMemoryStore();
        var store = new ComponentStore(inner);
        store.Register(Definition(2));
        await inner.SetAsync(Entity, new StoredComponent(1, Json("old")));
        await Assert.ThrowsAsync<ComponentStoreException>(() => store.GetAsync<Profile>(Entity));

        var objects = new List<(EntityRef Entity, object Value)>();
        await foreach (var row in store.QueryAsync<object>())
            objects.Add(row);

        objects.Should().BeEmpty();
    }

    [Fact]
    public async Task AtomicWritesForwardForPlainEntitiesAndRefuseMigratedKinds()
    {
        var store = new ComponentStore(new InMemoryStore());
        var plain = new EntityRef("library.game", "demo");
        var profile = new Profile { Name = "alpha" };

        var added = await store.TryAddAsync(plain, profile);
        added.Written.Should().BeTrue();
        (await store.TryAddAsync(plain, new Profile { Name = "other" }))
            .Status.Should().Be(StoreWriteStatus.AlreadyExists);

        var updated = await store.UpdateAsync<Profile>(
            plain,
            current => new Profile { Name = current.Name + "-next" });
        updated.Written.Should().BeTrue();
        (await store.GetAsync<Profile>(plain))!.Name.Should().Be("alpha-next");

        store.Register(Definition(1));
        await Assert.ThrowsAsync<NotSupportedException>(
            () => store.TryAddAsync(Entity, new Profile { Name = "migrated" }));
        await Assert.ThrowsAsync<NotSupportedException>(
            () => store.UpdateAsync<Profile>(Entity, current => current));
    }

    [Fact]
    public async Task ReservedHostKind_CannotBeRegisteredOrMutatedThroughWrapper()
    {
        const string reserved = "re.host.component-quarantine";
        var store = new ComponentStore(new InMemoryStore());
        var entity = new EntityRef(reserved, "external");

        var register = () => store.Register(new TestComponent
        {
            Id = reserved,
            CurrentVersion = 1,
        });
        register.Should().Throw<InvalidOperationException>();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.SetAsync(entity, new Profile()));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.GetAsync<Profile>(entity));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.DeleteAsync<Profile>(entity));
    }

    private sealed class PlainStore(IStore inner) : IStore
    {
        public Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class => inner.GetAsync<T>(entity, ct);

        public Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default)
            where T : class => inner.SetAsync(entity, value, ct);

        public Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class => inner.DeleteAsync<T>(entity, ct);

        public IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
            CancellationToken ct = default) where T : class => inner.QueryAsync<T>(ct);
    }
}
