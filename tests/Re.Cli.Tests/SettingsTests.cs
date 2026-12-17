using Re.LauncherHost;
using FluentAssertions;
using Re.Cli.App;
using Re.Platform.Local;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

/// <summary>Settings are a durable product seam: a stored value survives a new service instance,
/// the environment still wins, and an invalid or unknown key is refused with a stable code.</summary>
public sealed class SettingsTests
{
    [Fact]
    public void SavedSettingExplainsAnEnvironmentOverrideWithoutChangingTheWireFields()
    {
        var item = new LauncherSettingView("channel", "beta", "environment", "stable",
            "Update channel.", ["stable", "beta"]);
        var result = SettingDisplay.Detail(item, saved: true);
        result.Fields.Select(field => field.Value).Should().Equal("beta", "environment");
        result.Payload.Should().BeSameAs(item);
        var section = ((IRichlyPresentable)result).Present().Sections.Single().Should().BeOfType<FieldsSection>().Subject;
        section.Fields.Select(field => field.Value.Text).Should().Contain("stable, beta")
            .And.Contain("Saved. The environment still takes precedence.");
    }

    [Fact]
    public async Task Settings_round_trip_and_report_their_source()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"re-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var store = new SqliteAppStore(Path.Combine(directory, "product.db"));
            var settings = new ProductSettingsService(store);

            var defaults = await settings.ListAsync(CancellationToken.None);
            defaults.Settings.Should().Contain(item =>
                item.Key == ProductSettingKeys.UpdateChannel
                && item.Value == "stable"
                && item.Source == "default");
            defaults.Settings.Should().Contain(item =>
                item.Key == ProductSettingKeys.UpdateManifest
                && item.Value == OfficialTrust.UpdateManifestUrl
                && item.Source == "default");

            var stored = await settings.SetAsync(
                ProductSettingKeys.UpdateChannel, "beta", CancellationToken.None);
            stored.Value.Should().Be("beta");
            stored.Source.Should().Be("store");

            var reopened = new ProductSettingsService(store);
            var read = await reopened.GetAsync(
                ProductSettingKeys.UpdateChannel, CancellationToken.None);
            read.Value.Should().Be("beta");
            read.Source.Should().Be("store");
        }
        finally
        {
            TestDirectory.Delete(directory);
        }
    }

    [Fact]
    public async Task Internal_update_settings_round_trip_without_appearing_in_the_user_list()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"re-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var store = new SqliteAppStore(Path.Combine(directory, "product.db"));
            var settings = new ProductSettingsService(store);

            var cache = await settings.GetAsync(
                ContentUpdateSettingKeys.CheckCache, CancellationToken.None);
            cache.Value.Should().Be("{}");
            cache.Source.Should().Be("default");

            await settings.SetAsync(
                ContentUpdateSettingKeys.CheckCache,
                "{\"game:one\":{\"available\":true}}",
                CancellationToken.None);
            await settings.SetAsync(
                GameUpdateSettingKeys.Strict, "true", CancellationToken.None);

            var reopened = new ProductSettingsService(store);
            (await reopened.GetAsync(
                ContentUpdateSettingKeys.CheckCache, CancellationToken.None))
                .Value.Should().Contain("game:one");
            (await reopened.GetAsync(
                GameUpdateSettingKeys.Strict, CancellationToken.None))
                .Value.Should().Be("true");

            var listed = await reopened.ListAsync(CancellationToken.None);
            listed.Settings.Select(item => item.Key).Should().NotContain(
                new[]
                {
                    ContentUpdateSettingKeys.CheckCache,
                    GameUpdateSettingKeys.Strict,
                });
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task An_unknown_key_or_invalid_value_is_refused_with_a_code()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"re-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var settings = new ProductSettingsService(
                new SqliteAppStore(Path.Combine(directory, "product.db")));

            var unknown = await Assert.ThrowsAsync<ProductSettingException>(
                () => settings.GetAsync("no.such.setting", CancellationToken.None));
            unknown.Code.Should().Be("SETTINGS_UNKNOWN_KEY");

            var invalid = await Assert.ThrowsAsync<ProductSettingException>(
                () => settings.SetAsync(
                    ProductSettingKeys.UpdateChannel, "nightly", CancellationToken.None));
            invalid.Code.Should().Be("SETTINGS_INVALID_VALUE");

            var insecure = await Assert.ThrowsAsync<ProductSettingException>(
                () => settings.SetAsync(
                    ProductSettingKeys.RegistryUrl,
                    "http://example.invalid/index.json",
                    CancellationToken.None));
            insecure.Code.Should().Be("SETTINGS_INVALID_VALUE");
        }
        finally
        {
            TestDirectory.Delete(directory);
        }
    }
}
