using FluentAssertions;
using Re.Cli.App;
using Re.Platform.Local;
using Re.Product;

namespace Re.Cli.Tests;

/// <summary>Settings are a durable product seam: a stored value survives a new service instance,
/// the environment still wins, and an invalid or unknown key is refused with a stable code.</summary>
public sealed class SettingsTests
{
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
            Directory.Delete(directory, recursive: true);
        }
    }
}
