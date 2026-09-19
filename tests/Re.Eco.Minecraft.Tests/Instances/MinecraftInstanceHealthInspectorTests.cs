using FluentAssertions;
using Re.Eco.Minecraft.Instances;

namespace Re.Eco.Minecraft.Tests.Instances;

public sealed class MinecraftInstanceHealthInspectorTests
{
    [Fact]
    public async Task EmptyStore_ProjectsNoInstances()
    {
        var health = await new MinecraftInstanceHealthInspector(new MemoryStore()).ReadAsync();

        health.Should().BeEmpty();
    }

    [Fact]
    public async Task FreshInstance_ProjectsAllHealthyFacts()
    {
        var store = new MemoryStore();
        await new MinecraftInstanceRegistry(store).CreateAsync(
            new CreateMinecraftInstance("main", "Main", "1.20.1"));

        var health = (await new MinecraftInstanceHealthInspector(store).ReadAsync())
            .Should().ContainSingle().Subject;

        health.InstanceId.Should().Be("main");
        health.LayoutOutdated.Should().BeFalse();
        health.InstallIncomplete.Should().BeFalse();
        health.ContentPending.Should().BeFalse();
        health.ExplicitJavaTargetMissing.Should().BeFalse();
    }

    [Fact]
    public async Task DesiredModRevisionAheadOfApplied_ProjectsContentPending()
    {
        var store = new MemoryStore();
        await new MinecraftInstanceRegistry(store).CreateAsync(
            new CreateMinecraftInstance("main", "Main", "1.20.1", DesiredModRevision: 4));

        var health = (await new MinecraftInstanceHealthInspector(store).ReadAsync())
            .Should().ContainSingle().Subject;

        // A created instance applies revision 0; a positive desired revision is pending until installed.
        health.ContentPending.Should().BeTrue();
    }

    [Fact]
    public async Task ExplicitJavaTargetThatDoesNotExist_ProjectsMissingTarget()
    {
        var store = new MemoryStore();
        var missing = Path.Combine(
            Path.GetTempPath(), $"re-doctor-missing-java-{Guid.NewGuid():N}", "bin", "java");
        await new MinecraftInstanceRegistry(store).CreateAsync(
            new CreateMinecraftInstance(
                "main", "Main", "1.20.1",
                Java: new MinecraftJavaPolicy(MinecraftJavaMode.Explicit, missing)));

        var health = (await new MinecraftInstanceHealthInspector(store).ReadAsync())
            .Should().ContainSingle().Subject;

        health.ExplicitJavaTargetMissing.Should().BeTrue();
    }

    [Fact]
    public async Task ExplicitJavaTargetThatExists_ProjectsPresentTarget()
    {
        var store = new MemoryStore();
        var present = Path.Combine(
            Path.GetTempPath(), $"re-doctor-present-java-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.GetDirectoryName(present)!);
        await File.WriteAllTextAsync(present, string.Empty);
        try
        {
            await new MinecraftInstanceRegistry(store).CreateAsync(
                new CreateMinecraftInstance(
                    "main", "Main", "1.20.1",
                    Java: new MinecraftJavaPolicy(MinecraftJavaMode.Explicit, present)));

            var health = (await new MinecraftInstanceHealthInspector(store).ReadAsync())
                .Should().ContainSingle().Subject;

            health.ExplicitJavaTargetMissing.Should().BeFalse();
        }
        finally
        {
            File.Delete(present);
        }
    }
}
