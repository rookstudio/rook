using FluentAssertions;
using Re.Cli.App;

namespace Re.Acceptance.Tests.Product;

/// <summary>A snapshot manifest is durable data, not authority: a target outside the instance's
/// sealed roots is refused before a restore can write anything.</summary>
public sealed class SnapshotRestoreConfinementTests
{
    [Fact]
    public void ConfineAcceptsASealedTargetAndRefusesAForbiddenSibling()
    {
        var root = Path.Combine(Path.GetTempPath(), "rl-confine-root");
        var sealedRoot = Path.Combine(root, "eco.minecraft", "instance", "main", "saves");
        var roots = new[] { ("saves", sealedRoot) };

        SnapshotOperationsAdapter.Confine(Path.Combine(sealedRoot, "world", "level.dat"), roots)
            .Should().Be(Path.Combine(sealedRoot, "world", "level.dat"));
        var outside = Path.Combine(root, "eco.minecraft", "instance", "main", "mods", "mod.tmod");
        var act = () => SnapshotOperationsAdapter.Confine(outside, roots);
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*outside the instance's user-owned storage*");
    }

    [Fact]
    public void ConfineRefusesAParentTraversalSpelling()
    {
        var root = Path.Combine(Path.GetTempPath(), "rl-confine-root");
        var sealedRoot = Path.Combine(root, "saves");
        var roots = new[] { ("saves", sealedRoot) };
        var escape = Path.Combine(sealedRoot, "..", "mods", "mod.tmod");

        var act = () => SnapshotOperationsAdapter.Confine(escape, roots);
        act.Should().Throw<InvalidOperationException>();
    }
}
