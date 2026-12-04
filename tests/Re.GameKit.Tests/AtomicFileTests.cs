using System.Text.Json;
using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class AtomicFileTests
{
    [Fact]
    public async Task WritesAndReplacesWithoutLeavingTemporaryFiles()
    {
        using var tree = new TempTree();
        var path = Path.Combine(tree.Root, "nested", "state.json");

        await AtomicFile.WriteAsync(path, "one"u8.ToArray());
        await AtomicFile.WriteAsync(path, "two"u8.ToArray());

        (await File.ReadAllTextAsync(path)).Should().Be("two");
        Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp").Should().BeEmpty();
    }

    [Fact]
    public async Task RoundTripsJsonAndReadsMissingAsDefault()
    {
        using var tree = new TempTree();
        var path = Path.Combine(tree.Root, "value.json");
        var value = new Payload("name", [1, 2, 3]);

        await AtomicFile.WriteJsonAsync(path, value);
        var read = await AtomicFile.ReadJsonAsync<Payload>(path);
        read.Should().NotBeNull();
        read!.Name.Should().Be(value.Name);
        read.Values.Should().Equal(value.Values);
        (await AtomicFile.ReadJsonAsync<Payload>(Path.Combine(tree.Root, "missing.json")))
            .Should().BeNull();
    }

    [Fact]
    public void Sha256IsLowerCaseHex()
    {
        AtomicFile.Sha256("hello"u8).Should()
            .Be("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824");
    }

    private sealed record Payload(string Name, int[] Values);
}
