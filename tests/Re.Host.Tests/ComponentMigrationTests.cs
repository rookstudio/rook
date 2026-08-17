using FluentAssertions;
using System.Text.Json.Nodes;
using Re.Abi;
using Re.Testing;

namespace Re.Host.Tests;

/// <summary>Component migration guarantees (design doc §4.7): full chain required, data newer than
/// code refused, snapshot taken before migration, and no data loss on failure — all enforced by
/// <see cref="Re.Host.ComponentStore"/> over an in-memory store.</summary>
public class ComponentMigrationTests
{
    private sealed class Profile
    {
        public string? Name { get; set; }

        public string? Stage { get; set; }
    }

    private sealed class TestComponent : IComponentRegistration
    {
        public required string Id { get; init; }

        public required int CurrentVersion { get; init; }

        public IReadOnlyList<ComponentMigration> Migrations { get; init; } = Array.Empty<ComponentMigration>();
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

    [Fact]
    public async Task FullChain_MigratesToCurrentVersion()
    {
        var inner = new InMemoryStore();
        var store = new ComponentStore(inner);
        store.Register(new TestComponent
        {
            Id = "profile",
            CurrentVersion = 3,
            Migrations = new[]
            {
                Step(1, 2, n => n["Stage"] = "step2"),
                Step(2, 3, n => n["Stage"] = "step3"),
            },
        });

        await inner.SetAsync<StoredComponent>(Entity, new StoredComponent(1, Json("alice")));

        var result = await store.GetAsync<Profile>(Entity);

        result.Should().NotBeNull();
        result!.Name.Should().Be("alice");
        result.Stage.Should().Be("step3"); // both steps applied, in order
    }

    [Fact]
    public async Task GapInChain_RefusesToLoad_AndPreservesRawData()
    {
        var inner = new InMemoryStore();
        var store = new ComponentStore(inner);
        store.Register(new TestComponent
        {
            Id = "profile",
            CurrentVersion = 3,
            Migrations = new[] { Step(1, 2, n => n["Stage"] = "step2") }, // 2 -> 3 missing
        });

        var raw = new StoredComponent(1, Json("alice"));
        await inner.SetAsync<StoredComponent>(Entity, raw);

        await Assert.ThrowsAsync<ComponentStoreException>(() => store.GetAsync<Profile>(Entity));

        store.Quarantined.Should().Contain(Entity);
        var preserved = await inner.GetAsync<StoredComponent>(Entity);
        preserved.Should().NotBeNull();
        preserved!.Version.Should().Be(1);
        preserved.Data["Name"]!.GetValue<string>().Should().Be("alice");
    }

    [Fact]
    public async Task DataNewerThanCode_RefusesToLoad()
    {
        var inner = new InMemoryStore();
        var store = new ComponentStore(inner);
        store.Register(new TestComponent
        {
            Id = "profile",
            CurrentVersion = 2,
            Migrations = new[] { Step(1, 2, n => n["Stage"] = "step2") },
        });

        await inner.SetAsync<StoredComponent>(Entity, new StoredComponent(3, Json("future")));

        await Assert.ThrowsAsync<ComponentStoreException>(() => store.GetAsync<Profile>(Entity));

        store.Quarantined.Should().Contain(Entity);
    }

    [Fact]
    public async Task SnapshotTakenBeforeMigration_NoDataLossOnFailure()
    {
        var inner = new InMemoryStore();
        var store = new ComponentStore(inner);
        var boom = new InvalidOperationException("migration boom");
        store.Register(new TestComponent
        {
            Id = "profile",
            CurrentVersion = 3,
            Migrations = new[]
            {
                Step(1, 2, n => n["Stage"] = "step2"),
                new ComponentMigration(2, 3, _ => throw boom),
            },
        });

        await inner.SetAsync<StoredComponent>(Entity, new StoredComponent(1, Json("alice")));

        await Assert.ThrowsAsync<ComponentStoreException>(() => store.GetAsync<Profile>(Entity));

        store.Quarantined.Should().Contain(Entity);
        // At-rest snapshot preserved: still version 1, original data, no corruption.
        var preserved = await inner.GetAsync<StoredComponent>(Entity);
        preserved.Should().NotBeNull();
        preserved!.Version.Should().Be(1);
        preserved.Data["Name"]!.GetValue<string>().Should().Be("alice");
        preserved.Data.ContainsKey("Stage").Should().BeFalse();
    }
}