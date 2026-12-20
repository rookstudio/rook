using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Sandbox.Guest;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestBootstrapTests
{
    [Fact]
    public void Parse_RoundTrips_Configuration()
    {
        using var temp = new TempRoot();
        var config = TestSupport.Config(temp);
        var json = config.ToJson();

        var parsed = GuestBootstrapConfig.Parse(json);

        parsed.ModuleId.Should().Be("fixture");
        parsed.ModulePath.Should().Be(Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory)));
        parsed.Assembly.Should().Be("Re.Sandbox.Guest.Fixture.dll");
        parsed.StateRoot.Should().Be(Path.GetFullPath(temp.State));
        parsed.ModuleOptions.DeclaredSettings.Should().Equal("fixture.greeting");
        parsed.ModuleOptions.Configuration.Should().ContainKey("fixture.greeting");
        parsed.Platform.EnvironmentVariables.Should().ContainKey("FIXTURE_ENV");
        parsed.HostInfo.Executable.Should().Be("rl");
        parsed.Origin!.Verification.Should().Be("Signed");
    }

    [Fact]
    public void TryParse_RejectsMalformedUnknownAndDuplicateFields()
    {
        using var temp = new TempRoot();
        var json = TestSupport.Config(temp).ToJson();

        GuestBootstrapConfig.TryParse("{", out _, out var malformed).Should().BeFalse();
        malformed.Should().NotBeNullOrWhiteSpace();

        var node = JsonNode.Parse(json)!.AsObject();
        node["unexpected"] = true;
        GuestBootstrapConfig.TryParse(node.ToJsonString(), out _, out var unknown).Should().BeFalse();
        unknown.Should().Contain("unknown field");

        var duplicate = json.Replace(
            "\"moduleId\":\"fixture\"",
            "\"moduleId\":\"fixture\",\"moduleId\":\"fixture\"",
            StringComparison.Ordinal);
        duplicate.Should().NotBe(json);
        GuestBootstrapConfig.TryParse(duplicate, out _, out var duplicateError).Should().BeFalse();
        duplicateError.Should().Contain("duplicate");
    }

    [Fact]
    public void Parse_RejectsMissingFieldsAndBadTypes()
    {
        using var temp = new TempRoot();
        var node = JsonNode.Parse(TestSupport.Config(temp).ToJson())!.AsObject();

        var missing = JsonNode.Parse(node.ToJsonString())!.AsObject();
        missing.Remove("stateRoot");
        FluentActions.Invoking(() => GuestBootstrapConfig.Parse(missing.ToJsonString()))
            .Should().Throw<GuestBootstrapException>().WithMessage("*stateRoot*");

        var wrongType = JsonNode.Parse(node.ToJsonString())!.AsObject();
        wrongType["moduleOptions"]!["machineReadable"] = "yes";
        FluentActions.Invoking(() => GuestBootstrapConfig.Parse(wrongType.ToJsonString()))
            .Should().Throw<GuestBootstrapException>().WithMessage("*machineReadable*");
    }

    [Theory]
    [InlineData("relative/module")]
    [InlineData("/")]
    public void Parse_RejectsUnsafeModulePath(string modulePath)
    {
        using var temp = new TempRoot();
        var config = TestSupport.Config(temp, modulePath: modulePath);
        FluentActions.Invoking(() => GuestBootstrapConfig.Parse(config.ToJson()))
            .Should().Throw<GuestBootstrapException>();
    }

    [Theory]
    [InlineData("stateRoot", "relative/state")]
    [InlineData("stateRoot", "/")]
    [InlineData("stateRoot", "/tmp/../escape")]
    [InlineData("cacheRoot", "relative/cache")]
    public void Parse_RejectsUnsafeStateAndCacheRoots(string property, string value)
    {
        using var temp = new TempRoot();
        var config = TestSupport.Config(temp);
        var node = JsonNode.Parse(config.ToJson())!.AsObject();
        node[property] = value;
        FluentActions.Invoking(() => GuestBootstrapConfig.Parse(node.ToJsonString()))
            .Should().Throw<GuestBootstrapException>();
    }

    [Theory]
    [InlineData("../escape.dll")]
    [InlineData("/tmp/escape.dll")]
    [InlineData("escape.txt")]
    public void Parse_RejectsUnsafeAssemblyName(string assembly)
    {
        using var temp = new TempRoot();
        var config = TestSupport.Config(temp, assembly: assembly);
        FluentActions.Invoking(() => GuestBootstrapConfig.Parse(config.ToJson()))
            .Should().Throw<GuestBootstrapException>();
    }

    [Fact]
    public void Parse_RejectsMissingPathsAndAssembly()
    {
        using var temp = new TempRoot();
        var missingDir = TestSupport.Config(temp, modulePath: Path.Combine(temp.Root, "missing"));
        FluentActions.Invoking(() => GuestBootstrapConfig.Parse(missingDir.ToJson()))
            .Should().Throw<GuestBootstrapException>().WithMessage("*modulePath*");

        var missingAssembly = TestSupport.Config(temp, assembly: "Missing.dll");
        FluentActions.Invoking(() => GuestBootstrapConfig.Parse(missingAssembly.ToJson()))
            .Should().Throw<GuestBootstrapException>().WithMessage("*assembly*");
    }

    [Fact]
    public void Parse_RejectsInvalidPlatformSnapshot()
    {
        using var temp = new TempRoot();
        var config = TestSupport.Config(temp);
        var both = JsonNode.Parse(config.ToJson())!.AsObject();
        both["platform"]!["isWindows"] = true;
        FluentActions.Invoking(() => GuestBootstrapConfig.Parse(both.ToJsonString()))
            .Should().Throw<GuestBootstrapException>().WithMessage("*Windows and Linux*");

        var unknownFolder = JsonNode.Parse(config.ToJson())!.AsObject();
        unknownFolder["platform"]!["specialFolders"]!["NotAFolder"] = "/tmp";
        FluentActions.Invoking(() => GuestBootstrapConfig.Parse(unknownFolder.ToJsonString()))
            .Should().Throw<GuestBootstrapException>().WithMessage("*invalid key*");

        var unsafeEnv = JsonNode.Parse(config.ToJson())!.AsObject();
        unsafeEnv["platform"]!["environmentVariables"]!["BAD-NAME"] = "value";
        FluentActions.Invoking(() => GuestBootstrapConfig.Parse(unsafeEnv.ToJsonString()))
            .Should().Throw<GuestBootstrapException>();
    }

    [Fact]
    public void Parse_RejectsSameStateAndCacheRoot()
    {
        using var temp = new TempRoot();
        var node = JsonNode.Parse(TestSupport.Config(temp).ToJson())!.AsObject();
        node["cacheRoot"] = node["stateRoot"]!.GetValue<string>();
        FluentActions.Invoking(() => GuestBootstrapConfig.Parse(node.ToJsonString()))
            .Should().Throw<GuestBootstrapException>().WithMessage("*different*");
    }
}
