using FluentAssertions;

namespace Re.Eco.Horizon.Tests;

/// <summary>Local state is the launcher: the default instance, named instances and installed
/// builds survive without any horizon-launcher file or process.</summary>
public sealed class HorizonLocalTests
{
    [Fact]
    public async Task CreatesTheDefaultInstanceAndSwitchesBetweenNamedOnes()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-horizon-local-{Guid.NewGuid():n}");
        try
        {
            var layout = new HorizonLayout(root);
            var state = new HorizonState(layout);

            var initial = await state.ListAsync(CancellationToken.None);
            initial.Should().ContainSingle();
            initial[0].Id.Should().Be("horizon");
            initial[0].Selected.Should().BeTrue();
            Directory.Exists(initial[0].Home).Should().BeTrue();

            var created = await state.CreateAsync("Survival", CancellationToken.None);
            created.Selected.Should().BeTrue();
            var afterCreate = await state.ListAsync(CancellationToken.None);
            afterCreate.Should().HaveCount(2);
            afterCreate.Single(item => item.Selected).Id.Should().Be("survival");

            var selected = await state.SelectAsync("Horizon", CancellationToken.None);
            selected.Id.Should().Be("horizon");
            (await state.ListAsync(CancellationToken.None))
                .Single(item => item.Selected).Id.Should().Be("horizon");

            await state.RemoveAsync("survival", CancellationToken.None);
            (await state.ListAsync(CancellationToken.None)).Should().ContainSingle()
                .Which.Id.Should().Be("horizon");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ReadsInstalledBuildsWithoutALauncher()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-horizon-local-{Guid.NewGuid():n}");
        try
        {
            var layout = new HorizonLayout(root);
            var version = Path.Combine(layout.Versions, "nightly");
            Directory.CreateDirectory(version);
            File.WriteAllText(Path.Combine(version, ".installed"), string.Empty);
            File.WriteAllText(Path.Combine(layout.Versions, "selected"), "nightly");
            using var http = new HttpClient();
            var launcher = new HorizonLocalLauncher(
                layout,
                new HorizonState(layout),
                new HorizonInstaller(layout, http));

            var versions = await launcher.VersionsAsync(includeAvailable: false, CancellationToken.None);
            versions.Selected.Should().Be("nightly");
            versions.Entries.Should().ContainSingle().Which.Tag.Should().Be("nightly");

            var status = await launcher.StatusAsync(CancellationToken.None);
            status.LauncherVersion.Should().Be("rl built-in");
            status.SelectedInstance.Should().NotBeNull();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
