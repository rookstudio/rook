using FluentAssertions;
using System.Text.Json.Nodes;
using Re.Abi;
using Re.Testing;

namespace Re.Host.Tests;

/// <summary>Component version enforcement, enforced by <see cref="Re.Host.ComponentStore"/>.
/// A row must already carry the version the plugin declares; there is no migration chain.</summary>
public class ComponentStoreTests
{
    private sealed class Profile
    {
        public string? Name { get; set; }
    }

    private sealed class RenamedProfile
    {
        public string? FullName { get; set; }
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

        public bool Repair { get; init; }

        public bool SilentRepair { get; init; }

        public Func<JsonObject, JsonObject?>? Migrate { get; init; }
    }

    private static readonly EntityRef Entity = new("profile", "mine");

    private static JsonObject Json(string name) => new()
    {
        ["Name"] = name,
    };

    private static TestComponent Definition(int version) => new()
    {
        Id = "profile",
        CurrentVersion = version,
    };

    [Fact]
    public async Task CurrentVersionLoadsWithoutRewritingTheRow()
    {
        var inner = new InMemoryStore();
        var raw = new StoredComponent(1, Json("alice"));
        await inner.SetAsync(Entity, raw);
        var store = new ComponentStore(inner);
        store.Register(Definition(1));

        (await store.GetAsync<Profile>(Entity))!.Name.Should().Be("alice");
        (await inner.GetAsync<StoredComponent>(Entity)).Should().BeSameAs(raw);
    }

    [Fact]
    public async Task AMigrationIsJournalledBeforeItRewritesTheRow()
    {
        var inner = new InMemoryStore();
        await inner.SetAsync(Entity, new StoredComponent(1, Json("alice")));
        var store = new ComponentStore(inner);
        store.Register(new TestComponent
        {
            Id = "profile",
            ComponentType = typeof(RenamedProfile),
            CurrentVersion = 2,
            Migrate = old => new JsonObject { ["FullName"] = old["Name"]?.DeepClone() },
        });

        (await store.GetAsync<RenamedProfile>(Entity))!.FullName.Should().Be("alice");
        (await inner.GetAsync<StoredComponent>(Entity))!.Version.Should().Be(2);
        var journal = await inner.GetAsync<ComponentMigrationRecord>(
            new EntityRef("re.host.component-migration", "profile/mine"));
        journal!.State.Should().Be("done");
        journal.FromVersion.Should().Be(1);
        journal.ToVersion.Should().Be(2);
    }

    [Fact]
    public async Task AFailedMigrationLeavesTheOldRowAndAnIntentRecord()
    {
        var inner = new InMemoryStore();
        await inner.SetAsync(Entity, new StoredComponent(1, Json("alice")));
        var store = new ComponentStore(inner);
        store.Register(new TestComponent
        {
            Id = "profile",
            CurrentVersion = 2,
            Migrate = _ => throw new InvalidOperationException("migration refused"),
        });

        var act = () => store.GetAsync<Profile>(Entity);

        (await act.Should().ThrowAsync<ComponentStoreException>())
            .Which.Quarantine.Reason.Should().Be(ComponentQuarantineReason.DeserializationFailed);
        (await inner.GetAsync<StoredComponent>(Entity))!.Version.Should().Be(1);
        var journal = await inner.GetAsync<ComponentMigrationRecord>(
            new EntityRef("re.host.component-migration", "profile/mine"));
        journal!.State.Should().Be("failed");
        journal.Error.Should().Contain("migration refused");
    }

    [Fact]
    public async Task AnIntentLeftAfterTheRowWasMigratedIsClosedOnTheNextRead()
    {
        var inner = new InMemoryStore();
        await inner.SetAsync(Entity, new StoredComponent(2, Json("alice")));
        await inner.SetAsync(
            new EntityRef("re.host.component-migration", "profile/mine"),
            new ComponentMigrationRecord("op", "profile", "mine", 1, 2, "intent", null));
        var store = new ComponentStore(inner);
        store.Register(new TestComponent
        {
            Id = "profile",
            CurrentVersion = 2,
            Migrate = old => old,
        });

        (await store.GetAsync<Profile>(Entity))!.Name.Should().Be("alice");
        var journal = await inner.GetAsync<ComponentMigrationRecord>(
            new EntityRef("re.host.component-migration", "profile/mine"));
        journal!.State.Should().Be("done");
    }

    [Fact]
    public async Task AnArbitraryMigrationExceptionStillLeavesTheOldRowAndAFailedRecord()
    {
        var inner = new InMemoryStore();
        await inner.SetAsync(Entity, new StoredComponent(1, Json("alice")));
        var store = new ComponentStore(inner);
        store.Register(new TestComponent
        {
            Id = "profile",
            CurrentVersion = 2,
            Migrate = _ => throw new Exception("unexpected"),
        });

        var act = () => store.GetAsync<Profile>(Entity);

        await act.Should().ThrowAsync<ComponentStoreException>();
        (await inner.GetAsync<StoredComponent>(Entity))!.Version.Should().Be(1);
        var journal = await inner.GetAsync<ComponentMigrationRecord>(
            new EntityRef("re.host.component-migration", "profile/mine"));
        journal!.State.Should().Be("failed");
    }

    [Fact]
    public async Task ADurableVersionQuarantineIsRetriedWhenAMigrationAppears()
    {
        var inner = new InMemoryStore();
        await inner.SetAsync(Entity, new StoredComponent(1, Json("alice")));
        var old = new ComponentStore(inner);
        old.Register(Definition(2));
        var refuse = () => old.GetAsync<Profile>(Entity);
        await refuse.Should().ThrowAsync<ComponentStoreException>();

        var upgraded = new ComponentStore(inner);
        upgraded.Register(new TestComponent
        {
            Id = "profile",
            ComponentType = typeof(RenamedProfile),
            CurrentVersion = 2,
            Migrate = payload => new JsonObject
            {
                ["FullName"] = payload["Name"]?.DeepClone(),
            },
        });

        (await upgraded.GetAsync<RenamedProfile>(Entity))!.FullName.Should().Be("alice");
        upgraded.QuarantineRecords.Should().BeEmpty();
        (await inner.GetAsync<StoredComponent>(Entity))!.Version.Should().Be(2);
    }

    [Fact]
    public async Task AConcurrentWriteMakesTheMigrationRetryAgainstTheNewValue()
    {
        var inner = new InMemoryStore();
        await inner.SetAsync(Entity, new StoredComponent(1, Json("old")));
        var first = true;
        var store = new ComponentStore(inner);
        store.Register(new TestComponent
        {
            Id = "profile",
            ComponentType = typeof(RenamedProfile),
            CurrentVersion = 2,
            Migrate = payload =>
            {
                if (first)
                {
                    first = false;
                    inner.SetAsync(Entity, new StoredComponent(1, Json("new")))
                        .GetAwaiter().GetResult();
                }
                return new JsonObject
                {
                    ["FullName"] = payload["Name"]?.DeepClone(),
                };
            },
        });

        (await store.GetAsync<RenamedProfile>(Entity))!.FullName.Should().Be("new");
        (await inner.GetAsync<StoredComponent>(Entity))!.Version.Should().Be(2);
    }

    [Fact]
    public async Task RepairRewritesAnOlderCompatibleRowAtTheCurrentVersion()
    {
        var inner = new InMemoryStore();
        await inner.SetAsync(Entity, new StoredComponent(1, Json("alice")));
        var store = new ComponentStore(inner);
        store.Register(new TestComponent
        {
            Id = "profile",
            CurrentVersion = 2,
            Repair = true,
        });

        (await store.GetAsync<Profile>(Entity))!.Name.Should().Be("alice");
        (await inner.GetAsync<StoredComponent>(Entity))!.Version.Should().Be(2);
        store.Repairs.Should().ContainSingle()
            .Which.Should().Be(new ComponentRepair(Entity, 1, 2));
    }

    [Fact]
    public async Task ASilentRepairDoesNotRecordAWarning()
    {
        var inner = new InMemoryStore();
        await inner.SetAsync(Entity, new StoredComponent(1, Json("alice")));
        var store = new ComponentStore(inner);
        store.Register(new TestComponent
        {
            Id = "profile",
            CurrentVersion = 2,
            SilentRepair = true,
        });

        (await store.GetAsync<Profile>(Entity))!.Name.Should().Be("alice");
        store.Repairs.Should().BeEmpty();
    }

    [Fact]
    public async Task ARepairThatCannotDeserializeStillQuarantines()
    {
        var inner = new InMemoryStore();
        await inner.SetAsync(Entity, new StoredComponent(1, new JsonObject { ["Name"] = 42 }));
        var store = new ComponentStore(inner);
        store.Register(new TestComponent
        {
            Id = "profile",
            ComponentType = typeof(RequiredProfile),
            CurrentVersion = 2,
            Repair = true,
        });

        var act = () => store.GetAsync<RequiredProfile>(Entity);

        (await act.Should().ThrowAsync<ComponentStoreException>())
            .Which.Quarantine.Reason.Should().Be(ComponentQuarantineReason.DeserializationFailed);
        (await inner.GetAsync<StoredComponent>(Entity))!.Version.Should().Be(1);
    }

    [Fact]
    public async Task AJournalWriteFailureAfterTheRowWriteDoesNotQuarantineTheRow()
    {
        var inner = new FailingJournalStore();
        await inner.SetAsync(Entity, new StoredComponent(1, Json("alice")));
        var store = new ComponentStore(inner);
        store.Register(new TestComponent
        {
            Id = "profile",
            ComponentType = typeof(RenamedProfile),
            CurrentVersion = 2,
            Migrate = payload => new JsonObject
            {
                ["FullName"] = payload["Name"]?.DeepClone(),
            },
        });

        (await store.GetAsync<RenamedProfile>(Entity))!.FullName.Should().Be("alice");
        (await inner.GetAsync<StoredComponent>(Entity))!.Version.Should().Be(2);
        store.QuarantineRecords.Should().BeEmpty();

        inner.FailDone = false;
        (await store.GetAsync<RenamedProfile>(Entity))!.FullName.Should().Be("alice");
        var journal = await inner.GetAsync<ComponentMigrationRecord>(
            new EntityRef("re.host.component-migration", "profile/mine"));
        journal!.State.Should().Be("done");
    }

    [Fact]
    public async Task QueryRetriesARecoverableQuarantineInsteadOfHidingTheRow()
    {
        var inner = new InMemoryStore();
        await inner.SetAsync(Entity, new StoredComponent(1, Json("alice")));
        var old = new ComponentStore(inner);
        old.Register(Definition(2));
        var refuse = () => old.GetAsync<Profile>(Entity);
        await refuse.Should().ThrowAsync<ComponentStoreException>();

        var upgraded = new ComponentStore(inner);
        upgraded.Register(new TestComponent
        {
            Id = "profile",
            CurrentVersion = 2,
            Repair = true,
        });

        var rows = new List<(EntityRef Entity, Profile Value)>();
        await foreach (var row in upgraded.QueryAsync<Profile>())
            rows.Add(row);

        rows.Should().ContainSingle().Which.Value.Name.Should().Be("alice");
        upgraded.QuarantineRecords.Should().BeEmpty();
    }

    [Fact]
    public async Task MigrationJournalKeysDoNotCollideAcrossEntityRefs()
    {
        var inner = new InMemoryStore();
        var first = new EntityRef("profile/one", "x");
        var second = new EntityRef("profile", "one/x");
        await inner.SetAsync(first, new StoredComponent(1, Json("first")));
        await inner.SetAsync(second, new StoredComponent(1, Json("second")));
        var store = new ComponentStore(inner);
        foreach (var kind in new[] { first.Kind, second.Kind })
        {
            store.Register(new TestComponent
            {
                Id = kind,
                ComponentType = typeof(RenamedProfile),
                CurrentVersion = 2,
                Migrate = payload => new JsonObject
                {
                    ["FullName"] = payload["Name"]?.DeepClone(),
                },
            });
        }

        (await store.GetAsync<RenamedProfile>(first))!.FullName.Should().Be("first");
        (await store.GetAsync<RenamedProfile>(second))!.FullName.Should().Be("second");

        var firstJournal = await inner.GetAsync<ComponentMigrationRecord>(
            MigrationKey(first));
        var secondJournal = await inner.GetAsync<ComponentMigrationRecord>(
            MigrationKey(second));
        firstJournal!.State.Should().Be("done");
        secondJournal!.State.Should().Be("done");
        firstJournal.Component.Should().Be(first.Kind);
        firstJournal.Entity.Should().Be(first.Id);
        secondJournal.Component.Should().Be(second.Kind);
        secondJournal.Entity.Should().Be(second.Id);
    }

    private static EntityRef MigrationKey(EntityRef entity) => new(
        "re.host.component-migration",
        $"{Uri.EscapeDataString(entity.Kind)}/{Uri.EscapeDataString(entity.Id)}");

    [Fact]
    public async Task AtomicMutatorsFallBackWhenTheInnerStoreHasNoCapability()
    {
        var inner = new InMemoryStore();
        var store = new ComponentStore(new PlainStore(inner));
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MismatchedVersionQuarantinesDurably_AndPreservesRawData(bool future)
    {
        var inner = new InMemoryStore();
        var raw = future
            ? new StoredComponent(3, Json("future"))
            : new StoredComponent(1, Json("alice"));
        await inner.SetAsync(Entity, raw);

        var store = new ComponentStore(inner);
        store.Register(Definition(2));
        var failure = await Assert.ThrowsAsync<ComponentStoreException>(
            () => store.GetAsync<Profile>(Entity));
        failure.Quarantine.Reason.Should().Be(
            future
                ? ComponentQuarantineReason.FutureVersion
                : ComponentQuarantineReason.VersionMismatch);

        var restarted = new ComponentStore(inner);
        restarted.Register(Definition(2));
        await Assert.ThrowsAsync<ComponentStoreException>(
            () => restarted.GetAsync<Profile>(Entity));
        restarted.Quarantined.Should().Contain(Entity);
        restarted.QuarantineRecords.Should().ContainSingle(x => x.Entity == Entity);

        (await inner.GetAsync<StoredComponent>(Entity)).Should().BeSameAs(raw);
    }

    [Fact]
    public async Task DeserializationFailure_PreservesCurrentRawData()
    {
        var inner = new InMemoryStore();
        var store = new ComponentStore(inner);
        store.Register(new TestComponent
        {
            Id = "profile",
            ComponentType = typeof(RequiredProfile),
            CurrentVersion = 1,
        });
        var raw = new StoredComponent(1, new JsonObject { ["Name"] = new JsonObject() });
        await inner.SetAsync(Entity, raw);

        var failure = await Assert.ThrowsAsync<ComponentStoreException>(
            () => store.GetAsync<RequiredProfile>(Entity));

        failure.Quarantine.Reason.Should().Be(
            ComponentQuarantineReason.DeserializationFailed);
        (await inner.GetAsync<StoredComponent>(Entity)).Should().BeSameAs(raw);
    }

    [Fact]
    public async Task OrdinarySetAfterQuarantineIsRefused_UntilExplicitRecovery()
    {
        var inner = new InMemoryStore();
        var first = new ComponentStore(inner);
        first.Register(Definition(2));
        var raw = new StoredComponent(1, Json("old"));
        await inner.SetAsync(Entity, raw);
        var failure = await Assert.ThrowsAsync<ComponentStoreException>(
            () => first.GetAsync<Profile>(Entity));

        await Assert.ThrowsAsync<ComponentStoreException>(
            () => first.SetAsync(Entity, new Profile { Name = "ordinary" }));
        await Assert.ThrowsAsync<ComponentStoreException>(
            () => first.DeleteAsync<Profile>(Entity));
        (await inner.GetAsync<StoredComponent>(Entity)).Should().BeSameAs(raw);

        await first.RecoverAsync(
            Entity, new Profile { Name = "recovered" }, failure.Quarantine);

        var restarted = new ComponentStore(inner);
        restarted.Register(Definition(2));
        (await restarted.GetAsync<Profile>(Entity))!.Name.Should().Be("recovered");
        restarted.Quarantined.Should().BeEmpty();

        var backups = new List<ComponentRecoveryRecord>();
        await foreach (var row in inner.QueryAsync<ComponentRecoveryRecord>())
            backups.Add(row.Value);
        backups.Should().ContainSingle();
        backups[0].Original.Should().BeSameAs(raw);
        backups[0].Reason.Should().Be(ComponentQuarantineReason.VersionMismatch);
    }

    [Fact]
    public async Task ADeserializationFailureIsRecoveredOnlyThroughTheExplicitPath()
    {
        var inner = new InMemoryStore();
        var store = new ComponentStore(inner);
        store.Register(new TestComponent
        {
            Id = "profile",
            ComponentType = typeof(RequiredProfile),
            CurrentVersion = 1,
        });
        var raw = new StoredComponent(1, new JsonObject { ["Name"] = new JsonObject() });
        await inner.SetAsync(Entity, raw);
        var failure = await Assert.ThrowsAsync<ComponentStoreException>(
            () => store.GetAsync<RequiredProfile>(Entity));

        await Assert.ThrowsAsync<ComponentStoreException>(
            () => store.SetAsync(Entity, new RequiredProfile { Name = "recovered" }));

        await store.RecoverAsync(
            Entity, new RequiredProfile { Name = "recovered" }, failure.Quarantine);
        (await store.GetAsync<RequiredProfile>(Entity))!.Name.Should().Be("recovered");
        (await inner.GetAsync<StoredComponent>(Entity)).Should().NotBeSameAs(raw);
    }

    [Fact]
    public async Task AStaleQuarantineDoesNotHideAValidRowWrittenByAnotherProcess()
    {
        var inner = new InMemoryStore();
        await inner.SetAsync(Entity, new StoredComponent(1, Json("old")));
        var old = new ComponentStore(inner);
        old.Register(Definition(2));
        await Assert.ThrowsAsync<ComponentStoreException>(() => old.GetAsync<Profile>(Entity));

        // Another process repaired the row while this one still had the old cache.
        await inner.SetAsync(Entity, new StoredComponent(2, Json("new")));

        var restarted = new ComponentStore(inner);
        restarted.Register(Definition(2));
        (await restarted.GetAsync<Profile>(Entity))!.Name.Should().Be("new");
        restarted.Quarantined.Should().BeEmpty();
    }

    [Fact]
    public async Task WrongComponentTypeIsRefusedWithoutQuarantiningHealthyData()
    {
        var inner = new InMemoryStore();
        var raw = new StoredComponent(1, Json("alice"));
        await inner.SetAsync(Entity, raw);
        var store = new ComponentStore(inner);
        store.Register(Definition(1));

        await Assert.ThrowsAsync<ComponentTypeMismatchException>(
            () => store.GetAsync<RenamedProfile>(Entity));
        await Assert.ThrowsAsync<ComponentTypeMismatchException>(
            () => store.SetAsync(Entity, new RenamedProfile { FullName = "wrong" }));
        (await inner.GetAsync<StoredComponent>(Entity)).Should().BeSameAs(raw);
        store.Quarantined.Should().BeEmpty();
    }

    [Fact]
    public async Task AnOrdinaryWriteCannotDowngradeANewerStoredVersion()
    {
        var inner = new InMemoryStore();
        var raw = new StoredComponent(2, Json("future"));
        await inner.SetAsync(Entity, raw);
        var store = new ComponentStore(inner);
        store.Register(Definition(1));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.SetAsync(Entity, new Profile { Name = "old client" }));
        (await inner.GetAsync<StoredComponent>(Entity)).Should().BeSameAs(raw);
    }

    [Fact]
    public void DuplicateComponentRegistrationIsRefused()
    {
        var store = new ComponentStore(new InMemoryStore());
        store.Register(Definition(1));
        var duplicate = () => store.Register(Definition(2));
        duplicate.Should().Throw<InvalidOperationException>();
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
    public async Task AtomicWritesForwardForPlainEntitiesAndRefuseComponentKinds()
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
            () => store.TryAddAsync(Entity, new Profile { Name = "component" }));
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

    private sealed class FailingJournalStore : IStore
    {
        private readonly InMemoryStore _inner = new();
        public bool FailDone { get; set; } = true;

        public Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class =>
            _inner.GetAsync<T>(entity, ct);

        public Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default) where T : class
        {
            if (FailDone && value is ComponentMigrationRecord { State: "done" })
                throw new IOException("journal unavailable");
            return _inner.SetAsync(entity, value, ct);
        }

        public Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class =>
            _inner.DeleteAsync<T>(entity, ct);

        public IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
            CancellationToken ct = default) where T : class => _inner.QueryAsync<T>(ct);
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
