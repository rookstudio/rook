using FluentAssertions;
using Re.Module.Sdk;

namespace Re.Module.Sdk.Tests;

public sealed class ModuleOptionsTests
{
    private static ModuleOptions Options() => new(
        false,
        null,
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["RELIB_OWN"] = "owned",
            ["RELIB_OTHER"] = "foreign",
            ["RL_PATH"] = "/tmp",
        });

    [Fact]
    public void WithSettingsExposesOnlyDeclaredKeys()
    {
        var scoped = Options().WithSettings(["RELIB_OWN"]);

        scoped.DeclaredSettings.Should().Equal("RELIB_OWN");
        scoped.Setting("RELIB_OWN").Should().Be("owned");
        scoped.Configuration.Should().ContainSingle();
    }

    [Fact]
    public void DeclaredSettingThatIsAbsentReadsAsNull()
    {
        var scoped = Options().WithSettings(["RELIB_OWN", "RELIB_MISSING"]);

        scoped.Setting("RELIB_MISSING").Should().BeNull();
    }

    [Fact]
    public void UndeclaredSettingIsAModuleError()
    {
        var scoped = Options().WithSettings(["RELIB_OWN"]);

        var exception = Assert.Throws<InvalidOperationException>(
            () => scoped.Setting("RELIB_OTHER"));

        exception.Message.Should().Contain("RELIB_OTHER");
        exception.Message.Should().Contain("RELIB_OWN");
    }

    [Fact]
    public void UnscopedOptionsKeepTheLegacyReadBehavior()
    {
        var options = Options();

        options.SettingsScoped.Should().BeFalse();
        options.DeclaredSettings.Should().BeEmpty();
        options.Setting("RELIB_OTHER").Should().Be("foreign");
        options.Setting("RELIB_ABSENT").Should().BeNull();
    }

    [Fact]
    public void MissingSettingsExposeNothing()
    {
        var options = Options();

        var scoped = options.WithSettings(null);
        scoped.SettingsScoped.Should().BeTrue();
        scoped.DeclaredSettings.Should().BeEmpty();
        scoped.Configuration.Should().BeEmpty();
        Assert.Throws<InvalidOperationException>(() => scoped.Setting("RELIB_OTHER"));

        scoped = options.WithSettings([]);
        scoped.Configuration.Should().BeEmpty();
        Assert.Throws<InvalidOperationException>(() => scoped.Setting("RELIB_OTHER"));
    }
}
