using FluentAssertions;
using Re.Module.Sdk;

namespace Re.Module.Sdk.Tests;

public sealed class ModuleOptionsTests
{
    [Fact]
    public void WithSettingsExposesOnlyDeclaredKeys()
    {
        var options = new ModuleOptions(
            false,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["RELIB_OWN"] = "owned",
                ["RELIB_OTHER"] = "foreign",
                ["RL_PATH"] = "/tmp",
            });

        var scoped = options.WithSettings(["RELIB_OWN"]);

        scoped.Setting("RELIB_OWN").Should().Be("owned");
        scoped.Setting("RELIB_OTHER").Should().BeNull();
        scoped.Setting("RL_PATH").Should().BeNull();
        scoped.Configuration.Should().ContainSingle();
    }

    [Fact]
    public void MissingSettingsExposeNothing()
    {
        var options = new ModuleOptions(
            false,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["RELIB_OWN"] = "owned",
            });

        options.WithSettings(null).Configuration.Should().BeEmpty();
        options.WithSettings([]).Configuration.Should().BeEmpty();
    }
}
