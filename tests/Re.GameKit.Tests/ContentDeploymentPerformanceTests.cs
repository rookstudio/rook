using System.Diagnostics;
using FluentAssertions;
using Re.Product;

namespace Re.GameKit.Tests;

/// <summary>Deliberately generous smoke ceilings. They catch an accidental O(n²) or an extra full
/// pass, not the exact P0 target on a loaded CI machine; a tighter number would be flaky rather
/// than informative.</summary>
public sealed class ContentDeploymentPerformanceTests
{
    [Fact]
    public async Task PlanningTenThousandFilesStaysLinearlyBounded()
    {
        using var fixture = new DeploymentFixture();
        var desired = new ContentDeploymentFile[10_000];
        var payload = new string('x', 32);
        for (var index = 0; index < desired.Length; index++)
        {
            var source = fixture.WriteSource($"source-{index}.bin", payload + index);
            desired[index] = fixture.Desired(
                $"mods/file-{index}.bin", source, entryId: $"entry-{index}");
        }

        var stopwatch = Stopwatch.StartNew();
        var plan = await fixture.Engine().PlanAsync(
            "instance", desired, ContentDeploymentMethods.Copy);
        stopwatch.Stop();

        plan.Operations.Should().HaveCount(desired.Length);
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10),
            "10k files must be a linear plan, not a repeated tree walk");
    }

    [Fact]
    public async Task MetadataScanningTwentyThousandFilesDoesNotHashThem()
    {
        using var fixture = new DeploymentFixture();
        var root = fixture.Root;
        Directory.CreateDirectory(root);
        for (var index = 0; index < 20_000; index++)
        {
            File.WriteAllBytes(Path.Combine(root, $"metadata-{index}.bin"), []);
        }

        var stopwatch = Stopwatch.StartNew();
        var tree = await ContentDeploymentScanner.ScanAsync(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["game"] = root },
            [],
            new ContentDeploymentLimits { MaxHashedFiles = 0 },
            requiredHashes: null,
            deep: false);
        stopwatch.Stop();

        tree.Files.Should().HaveCount(20_000);
        tree.Files.Values.All(file => file.Sha256 is null).Should().BeTrue();
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(15),
            "a metadata scan must not re-hash every file it lists");
    }

    [Fact]
    public async Task ShallowScanDoesNotHashUntrackedFilesUnderTheReadBudget()
    {
        using var fixture = new DeploymentFixture();
        Directory.CreateDirectory(fixture.Root);
        File.WriteAllText(Path.Combine(fixture.Root, "untracked.bin"), "person's bytes");

        var tree = await ContentDeploymentScanner.ScanAsync(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["game"] = fixture.Root },
            [],
            new ContentDeploymentLimits(),
            requiredHashes: null,
            deep: false,
            metadataProofs: new Dictionary<string, ContentLockedFile>(StringComparer.Ordinal));

        tree.Files.Values.Single().Sha256.Should().BeNull(
            "an untracked file never gains a proof, so hashing it on a shallow scan buys no decision");
    }

    [Fact]
    public async Task ApplyingOneThousandCopiesCompletesWithinTheGateBudget()
    {
        using var fixture = new DeploymentFixture();
        var desired = new ContentDeploymentFile[1_000];
        for (var index = 0; index < desired.Length; index++)
        {
            var source = fixture.WriteSource($"apply-{index}.bin", "payload-" + index);
            desired[index] = fixture.Desired(
                $"mods/file-{index}.bin", source, entryId: $"entry-{index}");
        }

        var engine = fixture.Engine(defaultMethod: ContentDeploymentMethods.Copy);
        var plan = await engine.PlanAsync("instance", desired, ContentDeploymentMethods.Copy);
        var stopwatch = Stopwatch.StartNew();
        var result = await engine.ApplyAsync(
            "instance", desired, DeploymentFixture.Confirmed(plan.PlanHash));
        stopwatch.Stop();

        result.Linked.Should().Be(desired.Length);
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(120),
            "the per-effect journal is fsynced; this ceiling catches an accidental quadratic pass");
    }
}
