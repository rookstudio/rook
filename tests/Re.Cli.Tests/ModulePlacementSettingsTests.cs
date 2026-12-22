using FluentAssertions;
using Re.LauncherHost;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;

namespace Re.Cli.Tests;

public sealed class ModulePlacementSettingsTests
{
    [Fact]
    public async Task ModulePlacementSettingDefaultsToOfficialGuestWithClosedAllowedValues()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"re-placement-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var previous = Environment.GetEnvironmentVariable("RL_MODULE_PLACEMENT");
        try
        {
            Environment.SetEnvironmentVariable("RL_MODULE_PLACEMENT", null);
            var settings = new ProductSettingsService(
                new SqliteAppStore(Path.Combine(directory, "product.db")));

            var listed = await settings.ListAsync(CancellationToken.None);
            var item = listed.Settings.Should().ContainSingle(
                setting => setting.Key == ProductSettingKeys.ModulePlacement).Subject;
            item.Value.Should().Be("official-guest");
            item.Source.Should().Be("default");
            item.Default.Should().Be("official-guest");
            item.Allowed.Should().Equal(
                "official-guest",
                "official-in-process",
                "in-process",
                "force-guest");
            item.Description.Should().NotBeNullOrWhiteSpace();
            item.Description!.Should().Contain("Host-owned");
            item.Description.Should().Contain("official-guest");
            item.Description.Should().Contain("in-process");
            item.Description.Should().Contain("guest sandbox is disabled");
            item.Description.Should().Contain("force-guest");
            item.Description.Should().Contain("startup");
            item.Description.Should().Contain("next daemon generation");

            var read = await settings.GetAsync(
                ProductSettingKeys.ModulePlacement,
                CancellationToken.None);
            read.Value.Should().Be("official-guest");
        }
        finally
        {
            Environment.SetEnvironmentVariable("RL_MODULE_PLACEMENT", previous);
            TestDirectory.Delete(directory);
        }
    }

    [Fact]
    public async Task ModulePlacementSettingValidatesValuesAndEnvironmentWinsOverStoredValue()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"re-placement-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var previous = Environment.GetEnvironmentVariable("RL_MODULE_PLACEMENT");
        try
        {
            Environment.SetEnvironmentVariable("RL_MODULE_PLACEMENT", null);
            var settings = new ProductSettingsService(
                new SqliteAppStore(Path.Combine(directory, "product.db")));

            foreach (var value in new[] { "official-in-process", "in-process", "force-guest", "official-guest" })
            {
                var saved = await settings.SetAsync(
                    ProductSettingKeys.ModulePlacement,
                    value,
                    CancellationToken.None);
                saved.Value.Should().Be(value);
                saved.Source.Should().Be("store");
            }

            var invalid = await Assert.ThrowsAsync<ProductSettingException>(
                () => settings.SetAsync(
                    ProductSettingKeys.ModulePlacement,
                    "official-only",
                    CancellationToken.None));
            invalid.Code.Should().Be("SETTINGS_INVALID_VALUE");
            invalid.Message.Should().Contain("official-guest")
                .And.Contain("official-in-process")
                .And.Contain("in-process")
                .And.Contain("force-guest");

            await settings.SetAsync(
                ProductSettingKeys.ModulePlacement,
                "official-in-process",
                CancellationToken.None);
            Environment.SetEnvironmentVariable("RL_MODULE_PLACEMENT", "force-guest");
            var overridden = await settings.GetAsync(
                ProductSettingKeys.ModulePlacement,
                CancellationToken.None);
            overridden.Value.Should().Be("force-guest");
            overridden.Source.Should().Be("environment");
            var parsed = await settings.ReadModulePlacementAsync(CancellationToken.None);
            parsed.Should().Be(ModulePlacementPolicy.ForceGuest);

            Environment.SetEnvironmentVariable("RL_MODULE_PLACEMENT", "unknown-policy");
            var malformed = () => settings.ReadModulePlacementAsync(CancellationToken.None);
            await malformed.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*unknown-policy*");
        }
        finally
        {
            Environment.SetEnvironmentVariable("RL_MODULE_PLACEMENT", previous);
            TestDirectory.Delete(directory);
        }
    }

    [Fact]
    public void PolicyTextParsesExactlyFourValues()
    {
        ModulePlacementPolicyText.Parse("official-guest")
            .Should().Be(ModulePlacementPolicy.OfficialGuest);
        ModulePlacementPolicyText.Parse("official-in-process")
            .Should().Be(ModulePlacementPolicy.OfficialInProcess);
        ModulePlacementPolicyText.Parse("in-process")
            .Should().Be(ModulePlacementPolicy.InProcess);
        ModulePlacementPolicyText.Parse("force-guest")
            .Should().Be(ModulePlacementPolicy.ForceGuest);
        var invalid = () => ModulePlacementPolicyText.Parse("Official-Guest");
        invalid.Should().Throw<InvalidOperationException>()
            .WithMessage("*official-guest*");
    }
}
