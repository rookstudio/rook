using System.Runtime.CompilerServices;
using FluentAssertions;
using Re.Abi;
using Re.Contracts.Games;
using Re.Testing;

namespace Re.Cli.Tests;

public sealed class GameContextResolverTests
{
    [Fact]
    public async Task DurableSelection_SurvivesResolverRecreation()
    {
        var store = new InMemoryStore();
        var dir = SurfaceFixture.ConfigDir();
        await new GameContextResolver(store, dir).SelectAsync(new GameId("minecraft"));

        var recreated = new GameContextResolver(store, dir);

        (await recreated.GetCurrentAsync()).Should().Be(new GameId("minecraft"));
    }

    [Fact]
    public async Task LegacySelection_IsImportedOnce_OnlyAfterDurableWrite()
    {
        var store = new InMemoryStore();
        var dir = SurfaceFixture.ConfigDir();
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "context.json");
        await File.WriteAllTextAsync(path, "{\"game\":\"minecraft\"}");

        var resolver = new GameContextResolver(store, dir);
        (await resolver.GetCurrentAsync()).Should().Be(new GameId("minecraft"));
        File.Exists(path).Should().BeFalse();

        await File.WriteAllTextAsync(path, "{\"game\":\"terraria\"}");
        var recreated = new GameContextResolver(store, dir);
        (await recreated.GetCurrentAsync()).Should().Be(new GameId("minecraft"));
        File.Exists(path).Should().BeTrue("durable state prevents a second legacy import");
    }

    [Fact]
    public async Task FailedImportWrite_PreservesLegacyFile()
    {
        var dir = SurfaceFixture.ConfigDir();
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "context.json");
        const string contents = "{\"game\":\"minecraft\"}";
        await File.WriteAllTextAsync(path, contents);
        var resolver = new GameContextResolver(new FailingWriteStore(), dir);

        var read = async () => await resolver.GetCurrentAsync();

        await read.Should().ThrowAsync<IOException>();
        (await File.ReadAllTextAsync(path)).Should().Be(contents);
    }

    [Fact]
    public async Task CorruptLegacyFile_IsPreservedAndReported()
    {
        var dir = SurfaceFixture.ConfigDir();
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "context.json");
        const string contents = "not-json{{";
        await File.WriteAllTextAsync(path, contents);
        var resolver = new GameContextResolver(new InMemoryStore(), dir);

        var read = async () => await resolver.GetCurrentAsync();

        var failure = await read.Should().ThrowAsync<GameContextException>();
        failure.Which.Path.Should().Be(path);
        failure.Which.Message.Should().Contain("corrupt").And.Contain("repair");
        (await File.ReadAllTextAsync(path)).Should().Be(contents);
    }

    [Fact]
    public async Task FlagOverride_IsTransient()
    {
        var store = new InMemoryStore();
        var resolver = new GameContextResolver(store, SurfaceFixture.ConfigDir());
        await resolver.SelectAsync(new GameId("minecraft"));

        (await resolver.ResolveAsync("terraria")).Should().Be(new GameId("terraria"));
        (await resolver.GetCurrentAsync()).Should().Be(new GameId("minecraft"));
    }

    [Fact]
    public async Task Clear_RemovesDurableAndLegacySelection()
    {
        var store = new InMemoryStore();
        var dir = SurfaceFixture.ConfigDir();
        var resolver = new GameContextResolver(store, dir);
        await resolver.SelectAsync(new GameId("minecraft"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "context.json");
        await File.WriteAllTextAsync(path, "{\"game\":\"stale\"}");

        await resolver.ClearAsync();

        File.Exists(path).Should().BeFalse();
        (await new GameContextResolver(store, dir).GetCurrentAsync()).Should().BeNull();
    }

    private sealed class FailingWriteStore : IStore
    {
        public Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class
            => Task.FromResult<T?>(null);

        public Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default) where T : class
            => Task.FromException(new IOException("simulated durable write failure"));

        public Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class
            => Task.FromResult(false);

        public async IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
            [EnumeratorCancellation] CancellationToken ct = default) where T : class
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
