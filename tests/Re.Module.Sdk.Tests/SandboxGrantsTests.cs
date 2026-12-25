using System.Text.Json;
using FluentAssertions;
using Re.Module.Sdk;

namespace Re.Module.Sdk.Tests;

public sealed class SandboxGrantsTests
{
    [Theory]
    [InlineData("\"store\":\"shop\"")]
    [InlineData("\"appId\":\"123\"")]
    [InlineData("\"store\":\"shop\",\"appId\":\"../bin\"")]
    [InlineData("\"store\":\"shop\",\"appId\":\"123\",\"gameRoot\":\"unbound\"")]
    [InlineData("\"store\":\"shop\",\"appId\":\"123\",\"arguments\":[\"*\"]")]
    public void RejectsIncompleteOrUnboundedStoreCommands(string fields)
    {
        Reject(Doc("\"launchables\":[{\"name\":\"play\",\"target\":\"store-app\"," + fields + "}]"));
    }

    private static string Doc(string properties = "") =>
        properties.Length == 0
            ? "{\"schemaVersion\":1}"
            : $"{{\"schemaVersion\":1,{properties}}}";

    private static ModuleSandboxGrants Parse(string json)
    {
        var ok = ModuleSandboxGrants.TryParse(json, out var grants, out var error);
        ok.Should().BeTrue(error);
        grants.Should().NotBeNull();
        return grants!;
    }

    private static string Reject(string json)
    {
        var ok = ModuleSandboxGrants.TryParse(json, out var grants, out var error);
        ok.Should().BeFalse();
        grants.Should().BeNull();
        error.Should().NotBeNullOrWhiteSpace();
        return error!;
    }

    [Fact]
    public void EmptyDocumentHasNoGrants()
    {
        var grants = Parse("{\"schemaVersion\":1}");

        grants.IsEmpty.Should().BeTrue();
        grants.Count.Should().Be(0);
        grants.State.Should().BeEmpty();
        grants.Cache.Should().BeEmpty();
        grants.Roots.Should().BeEmpty();
        grants.Origins.Should().BeEmpty();
        grants.Credentials.Should().BeEmpty();
        grants.Launchables.Should().BeEmpty();
        grants.Endpoints.Should().BeEmpty();
        grants.Exports.Should().BeEmpty();
        grants.Summarize().Should().BeEmpty();

        ModuleSandboxGrants.Empty.IsEmpty.Should().BeTrue();
        ModuleSandboxGrants.Empty.Count.Should().Be(0);
        ModuleSandboxGrants.Empty.Summarize().Should().BeEmpty();
    }

    [Fact]
    public void FullDocumentParsesAndSummarizesDeterministically()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "state": [{"name":"settings","maxBytes":1048576}],
              "cache": [{"name":"content","maxBytes":1073741824}],
              "roots": [
                {"name":"game","role":"game","access":"read"},
                {"name":"stage","role":"library","access":"stage","optional":true}
              ],
              "origins": [
                {"name":"api","host":"example.com","pathPrefix":"/v1"},
                {"name":"cdn","host":"cdn.example.com","port":8443,"pathPrefix":"/assets","optional":true},
                {"name":"plain","host":"example.org"}
              ],
              "credentials": [{"name":"token","origins":["api","cdn"],"usage":"http","header":"Authorization","prefix":"Bearer ","setting":"RL_FIXTURE_TOKEN"}],
              "launchables": [
                {"name":"game","target":"game"},
                {"name":"store","target":"external-uri","schemes":["steam","discord"],"optional":true}
              ],
              "endpoints": [{"name":"steam","access":"read"}],
              "exports": [
                {"name":"install-root","kind":"root"},
                {"name":"save-data","kind":"data","maxBytes":4096,"optional":true}
              ]
            }
            """;

        var grants = Parse(json);

        grants.IsEmpty.Should().BeFalse();
        grants.Count.Should().Be(13);
        grants.State.Should().Equal(new SandboxStorageGrant("settings", 1048576));
        grants.Cache.Should().Equal(new SandboxStorageGrant("content", 1073741824));
        grants.Roots[0].Should().Be(new SandboxRootGrant("game", "game", "read"));
        grants.Roots[1].Should().Be(new SandboxRootGrant("stage", "library", "stage", true));
        grants.Origins[0].Should().Be(new SandboxOriginGrant("api", "example.com", 443, "/v1"));
        grants.Origins[1].Should().Be(new SandboxOriginGrant("cdn", "cdn.example.com", 8443, "/assets", true));
        grants.Origins[2].Should().Be(new SandboxOriginGrant("plain", "example.org"));
        grants.Credentials[0].Name.Should().Be("token");
        grants.Credentials[0].Origins.Should().Equal("api", "cdn");
        grants.Credentials[0].Usage.Should().Be("http");
        grants.Credentials[0].Optional.Should().BeFalse();
        grants.Credentials[0].Header.Should().Be("Authorization");
        grants.Credentials[0].Prefix.Should().Be("Bearer ");
        grants.Credentials[0].Setting.Should().Be("RL_FIXTURE_TOKEN");
        grants.Launchables[0].Should().Be(new SandboxLaunchableGrant("game", "game"));
        grants.Launchables[1].Name.Should().Be("store");
        grants.Launchables[1].Target.Should().Be("external-uri");
        grants.Launchables[1].Schemes.Should().Equal("steam", "discord");
        grants.Launchables[1].Optional.Should().BeTrue();
        grants.Endpoints[0].Should().Be(new SandboxEndpointGrant("steam", "read"));
        grants.Exports[0].Should().Be(new SandboxExportGrant("install-root", "root"));
        grants.Exports[1].Should().Be(new SandboxExportGrant("save-data", "data", 4096, true));

        var expected = new[]
        {
            "state settings (1048576 bytes)",
            "cache content (1073741824 bytes)",
            "root game read -> game",
            "root stage stage -> library (optional)",
            "origin api -> https://example.com:443/v1",
            "origin cdn -> https://cdn.example.com:8443/assets (optional)",
            "origin plain -> https://example.org:443/",
            "credential token -> http via api, cdn",
            "launchable game -> game",
            "launchable store -> external-uri with steam, discord (optional)",
            "endpoint steam -> read",
            "export install-root -> root",
            "export save-data -> data (4096 bytes) (optional)",
        };
        grants.Summarize().Should().Equal(expected);
        grants.Summarize().Should().Equal(grants.Summarize());
    }

    [Theory]
    [InlineData("""{"schemaVersion":1,"bogus":[]}""")]
    [InlineData("""{"schemaVersion":1,"state":[{"name":"s","maxBytes":1}],"extra":true}""")]
    public void RejectsUnknownTopLevelField(string json)
    {
        Reject(json).Should().Contain("unknown field");
    }

    [Theory]
    [InlineData("""{"schemaVersion":1,"schemaVersion":1}""")]
    [InlineData("""{"schemaVersion":1,"state":[{"name":"a","name":"b","maxBytes":1}]}""")]
    [InlineData("""{"schemaVersion":1,"origins":[{"name":"api","host":"example.com","host":"example.org"}]}""")]
    public void RejectsDuplicateJsonPropertyAnywhere(string json)
    {
        Reject(json).Should().Contain("duplicate property");
    }

    [Theory]
    [InlineData("""{"schemaVersion":1,"state":[{"name":"s","maxBytes":1,"extra":true}]}""")]
    [InlineData("""{"schemaVersion":1,"roots":[{"name":"r","role":"game","access":"read","extra":1}]}""")]
    [InlineData("""{"schemaVersion":1,"origins":[{"name":"api","host":"example.com","scheme":"https"}]}""")]
    [InlineData("""{"schemaVersion":1,"credentials":[],"credential":[]}""")]
    public void RejectsUnknownNestedField(string json)
    {
        Reject(json).Should().Contain("unknown field");
    }

    [Theory]
    [InlineData("")]
    [InlineData("Upper")]
    [InlineData("1start")]
    [InlineData("with_underscore")]
    [InlineData("with.dot")]
    [InlineData("with space")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void RejectsBadGrantName(string name)
    {
        var json = Doc($"\"state\":[{{\"name\":{JsonSerializer.Serialize(name)},\"maxBytes\":1}}]");
        Reject(json).Should().Contain("name");
    }

    [Fact]
    public void RejectsDuplicateGrantNameWithinOneListButAllowsAcrossLists()
    {
        Reject(Doc("\"state\":[{\"name\":\"dup\",\"maxBytes\":1},{\"name\":\"dup\",\"maxBytes\":2}]"))
            .Should().Contain("duplicate name");
        Reject(Doc("\"origins\":[{\"name\":\"dup\",\"host\":\"example.com\"},{\"name\":\"dup\",\"host\":\"example.org\"}]"))
            .Should().Contain("duplicate name");

        var grants = Parse(Doc(
            "\"state\":[{\"name\":\"shared\",\"maxBytes\":1}],"
            + "\"cache\":[{\"name\":\"shared\",\"maxBytes\":1}]"));
        grants.Count.Should().Be(2);
    }

    [Theory]
    [InlineData("""{"schemaVersion":1,"roots":[{"name":"r","role":"other","access":"read"}]}""")]
    [InlineData("""{"schemaVersion":1,"roots":[{"name":"r","role":"game","access":"read-write"}]}""")]
    [InlineData("""{"schemaVersion":1,"origins":[{"name":"api","host":"example.com"}],"credentials":[{"name":"c","origins":["api"],"usage":"browser"}]}""")]
    [InlineData("""{"schemaVersion":1,"launchables":[{"name":"l","target":"url"}]}""")]
    [InlineData("""{"schemaVersion":1,"endpoints":[{"name":"e","access":"write"}]}""")]
    [InlineData("""{"schemaVersion":1,"exports":[{"name":"x","kind":"file"}]}""")]
    public void RejectsEveryUnknownEnumValue(string json)
    {
        Reject(json).Should().Contain("not a supported value");
    }

    [Fact]
    public void AcceptsEveryDeclaredEnumValue()
    {
        var grants = Parse(Doc(
            "\"roots\":["
            + "{\"name\":\"r1\",\"role\":\"game\",\"access\":\"read\"},"
            + "{\"name\":\"r2\",\"role\":\"instance\",\"access\":\"stage\"},"
            + "{\"name\":\"r3\",\"role\":\"library\",\"access\":\"read\"},"
            + "{\"name\":\"r4\",\"role\":\"runtime\",\"access\":\"read\"},"
            + "{\"name\":\"r5\",\"role\":\"user-config\",\"access\":\"stage\"},"
            + "{\"name\":\"r6\",\"role\":\"content-store\",\"access\":\"read\"},"
            + "{\"name\":\"r7\",\"role\":\"instance\",\"access\":\"write\"}],"
            + "\"origins\":[{\"name\":\"api\",\"host\":\"example.com\"}],"
            + "\"credentials\":["
            + "{\"name\":\"c1\",\"origins\":[\"api\"],\"usage\":\"http\",\"header\":\"Authorization\",\"setting\":\"RL_FIXTURE_TOKEN\"},"
            + "{\"name\":\"c2\",\"origins\":[\"api\"],\"usage\":\"launch\",\"setting\":\"RL_LAUNCH_TOKEN\",\"placeholder\":\"${launch_token}\"},"
            + "{\"name\":\"c3\",\"origins\":[\"api\"],\"usage\":\"tool\",\"setting\":\"RL_TOOL_TOKEN\",\"placeholder\":\"${tool_token}\"}],"
            + "\"launchables\":["
            + "{\"name\":\"l1\",\"target\":\"game\"},"
            + "{\"name\":\"l2\",\"target\":\"tool\"},"
            + "{\"name\":\"l3\",\"target\":\"store-app\"},"
            + "{\"name\":\"l4\",\"target\":\"external-uri\",\"schemes\":[\"steam\"]}],"
            + "\"endpoints\":["
            + "{\"name\":\"e1\",\"access\":\"read\"},"
            + "{\"name\":\"e2\",\"access\":\"invoke\"}],"
            + "\"exports\":["
            + "{\"name\":\"x1\",\"kind\":\"data\",\"maxBytes\":1},"
            + "{\"name\":\"x2\",\"kind\":\"blob\",\"maxBytes\":1},"
            + "{\"name\":\"x3\",\"kind\":\"root\"}]"));

        grants.Roots.Should().HaveCount(7);
        grants.Credentials.Should().HaveCount(3);
        grants.Launchables.Should().HaveCount(4);
        grants.Endpoints.Should().HaveCount(2);
        grants.Exports.Should().HaveCount(3);
    }

    [Theory]
    [InlineData("example.com")]
    [InlineData("api.example.com")]
    [InlineData("a.b")]
    [InlineData("123.example.com")]
    [InlineData("example.co.uk")]
    [InlineData("x--y.example.com")]
    public void AcceptsValidOriginHosts(string host)
    {
        var grants = Parse(Doc(
            $"\"origins\":[{{\"name\":\"api\",\"host\":{JsonSerializer.Serialize(host)}}}]"));
        grants.Origins.Should().ContainSingle().Which.Host.Should().Be(host);
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("localhost.localdomain")]
    [InlineData("api.localhost")]
    [InlineData("localhost.example.com")]
    [InlineData("127.0.0.1")]
    [InlineData("1.2.3.4")]
    [InlineData("::1")]
    [InlineData("*.example.com")]
    [InlineData("EXAMPLE.COM")]
    [InlineData("example")]
    [InlineData("example.com.")]
    [InlineData("-example.com")]
    [InlineData("example-.com")]
    [InlineData("exa_mple.com")]
    [InlineData("a..b")]
    [InlineData(".example.com")]
    [InlineData("exa mple.com")]
    [InlineData("ü.example.com")]
    [InlineData("example.123")]
    [InlineData("example.1a")]
    [InlineData("home.99aaa")]
    public void RejectsInvalidOriginHosts(string host)
    {
        var json = Doc(
            $"\"origins\":[{{\"name\":\"api\",\"host\":{JsonSerializer.Serialize(host)}}}]");
        Reject(json).Should().Contain("invalid hostname");
    }

    [Fact]
    public void RejectsOverlongOriginHostAndLabel()
    {
        var longLabel = new string('a', 64) + ".com";
        Reject(Doc($"\"origins\":[{{\"name\":\"api\",\"host\":\"{longLabel}\"}}]"))
            .Should().Contain("invalid hostname");

        var longHost = string.Join('.', Enumerable.Repeat(new string('a', 60), 5));
        longHost.Length.Should().BeGreaterThan(253);
        Reject(Doc($"\"origins\":[{{\"name\":\"api\",\"host\":\"{longHost}\"}}]"))
            .Should().Contain("invalid hostname");
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/v1")]
    [InlineData("/v1/assets")]
    [InlineData("/a-b._~")]
    public void AcceptsValidOriginPathPrefixes(string pathPrefix)
    {
        var json = Doc(
            $"\"origins\":[{{\"name\":\"api\",\"host\":\"example.com\",\"pathPrefix\":{JsonSerializer.Serialize(pathPrefix)}}}]");
        var grants = Parse(json);
        grants.Origins[0].PathPrefix.Should().Be(pathPrefix);
    }

    [Theory]
    [InlineData("")]
    [InlineData("v1")]
    [InlineData("/a..b")]
    [InlineData("/..")]
    [InlineData("/a?b")]
    [InlineData("/a#b")]
    [InlineData("/a*b")]
    [InlineData("/a\\b")]
    [InlineData("/a b")]
    [InlineData("/a\tb")]
    [InlineData("/a\u0001b")]
    [InlineData("/a\u007Fb")]
    public void RejectsInvalidOriginPathPrefixes(string pathPrefix)
    {
        var json = Doc(
            $"\"origins\":[{{\"name\":\"api\",\"host\":\"example.com\",\"pathPrefix\":{JsonSerializer.Serialize(pathPrefix)}}}]");
        Reject(json).Should().Contain("pathPrefix");
    }

    [Fact]
    public void RejectsOverlongOriginPathPrefix()
    {
        var pathPrefix = "/" + new string('a', 256);
        Reject(Doc(
            $"\"origins\":[{{\"name\":\"api\",\"host\":\"example.com\",\"pathPrefix\":{JsonSerializer.Serialize(pathPrefix)}}}]"))
            .Should().Contain("invalid pathPrefix");
    }

    [Fact]
    public void OriginDefaultsAndPortBounds()
    {
        var grants = Parse(Doc("\"origins\":[{\"name\":\"api\",\"host\":\"example.com\"}]"));
        grants.Origins[0].Should().Be(new SandboxOriginGrant("api", "example.com", 443, "/", false));

        Parse(Doc("\"origins\":[{\"name\":\"api\",\"host\":\"example.com\",\"port\":1}]"))
            .Origins[0].Port.Should().Be(1);
        Parse(Doc("\"origins\":[{\"name\":\"api\",\"host\":\"example.com\",\"port\":65535}]"))
            .Origins[0].Port.Should().Be(65535);

        foreach (var raw in new[] { "0", "65536", "-1", "1.5", "1.0", "true", "\"443\"", "null" })
        {
            var json = Doc($"\"origins\":[{{\"name\":\"api\",\"host\":\"example.com\",\"port\":{raw}}}]");
            Reject(json).Should().Contain("port");
        }
    }

    [Fact]
    public void CredentialOriginsMustBeUniqueAndExist()
    {
        Reject(Doc(
            "\"origins\":[{\"name\":\"api\",\"host\":\"example.com\"}],"
            + "\"credentials\":[{\"name\":\"c\",\"origins\":[\"api\",\"api\"],\"usage\":\"http\"}]"))
            .Should().Contain("repeats origin");
        Reject(Doc(
            "\"credentials\":[{\"name\":\"c\",\"origins\":[\"api\"],\"usage\":\"http\"}]"))
            .Should().Contain("unknown origin");
        Reject(Doc(
            "\"origins\":[{\"name\":\"api\",\"host\":\"example.com\"}],"
            + "\"credentials\":[{\"name\":\"c\",\"origins\":[\"api\",\"missing\"],\"usage\":\"http\"}]"))
            .Should().Contain("unknown origin");
        Reject(Doc(
            "\"origins\":[{\"name\":\"api\",\"host\":\"example.com\"}],"
            + "\"credentials\":[{\"name\":\"c\",\"origins\":[],\"usage\":\"http\"}]"))
            .Should().Contain("1 to 8");
        Reject(Doc(
            "\"origins\":[{\"name\":\"api\",\"host\":\"example.com\"}],"
            + "\"credentials\":[{\"name\":\"c\",\"usage\":\"http\"}]"))
            .Should().Contain("origins");
        Reject(Doc(
            "\"origins\":[{\"name\":\"api\",\"host\":\"example.com\"}],"
            + "\"credentials\":[{\"name\":\"c\",\"origins\":\"api\",\"usage\":\"http\"}]"))
            .Should().Contain("must be an array");
    }

    [Fact]
    public void HttpCredentialsRequireValidBindingFields()
    {
        const string origins = "\"origins\":[{\"name\":\"api\",\"host\":\"example.com\"}],";
        Reject(Doc(origins
            + "\"credentials\":[{\"name\":\"c\",\"origins\":[\"api\"],\"usage\":\"http\"}]"))
            .Should().Contain("missing required field 'header'");
        Reject(Doc(origins
            + "\"credentials\":[{\"name\":\"c\",\"origins\":[\"api\"],\"usage\":\"http\",\"header\":\"Authorization\"}]"))
            .Should().Contain("missing required field 'setting'");

        var grants = Parse(Doc(origins
            + "\"credentials\":[{\"name\":\"c\",\"origins\":[\"api\"],\"usage\":\"http\",\"header\":\"X-Api-Key\",\"prefix\":\"Bearer \",\"setting\":\"RL_API_TOKEN\"}]"));
        grants.Credentials.Should().ContainSingle();
        grants.Credentials[0].Header.Should().Be("X-Api-Key");
        grants.Credentials[0].Prefix.Should().Be("Bearer ");
        grants.Credentials[0].Setting.Should().Be("RL_API_TOKEN");

        var emptyPrefix = Parse(Doc(origins
            + "\"credentials\":[{\"name\":\"c\",\"origins\":[\"api\"],\"usage\":\"http\",\"header\":\"X-Api-Key\",\"prefix\":\"\",\"setting\":\"RL_API_TOKEN\"}]"));
        emptyPrefix.Credentials[0].Prefix.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Host")]
    [InlineData("Connection")]
    [InlineData("Content-Type")]
    [InlineData("Content-Length")]
    [InlineData("Bad Header")]
    [InlineData("Bad:Header")]
    [InlineData("")]
    [InlineData("X\tHeader")]
    public void HttpCredentialHeaderMustBeATokenAndNotForbidden(string header)
    {
        var json = Doc(
            "\"origins\":[{\"name\":\"api\",\"host\":\"example.com\"}],"
            + $"\"credentials\":[{{\"name\":\"c\",\"origins\":[\"api\"],\"usage\":\"http\",\"header\":{JsonSerializer.Serialize(header)},\"setting\":\"RL_API_TOKEN\"}}]");
        Reject(json).Should().Contain("header");
    }

    [Theory]
    [InlineData("bad setting")]
    [InlineData("bad\u0001setting")]
    [InlineData("")]
    public void HttpCredentialSettingMustBeABoundedName(string setting)
    {
        var json = Doc(
            "\"origins\":[{\"name\":\"api\",\"host\":\"example.com\"}],"
            + $"\"credentials\":[{{\"name\":\"c\",\"origins\":[\"api\"],\"usage\":\"http\",\"header\":\"X-Api-Key\",\"setting\":{JsonSerializer.Serialize(setting)}}}]");
        Reject(json).Should().Contain("setting");
    }

    [Theory]
    [InlineData("Bearer\r\nX-Evil: 1")]
    [InlineData("bad\u0001prefix")]
    [InlineData("bad\u007fprefix")]
    public void HttpCredentialPrefixMustBePrintableAscii(string prefix)
    {
        var json = Doc(
            "\"origins\":[{\"name\":\"api\",\"host\":\"example.com\"}],"
            + $"\"credentials\":[{{\"name\":\"c\",\"origins\":[\"api\"],\"usage\":\"http\",\"header\":\"X-Api-Key\",\"prefix\":{JsonSerializer.Serialize(prefix)},\"setting\":\"RL_API_TOKEN\"}}]");
        Reject(json).Should().Contain("prefix");
    }

    [Theory]
    [InlineData("launch")]
    [InlineData("tool")]
    public void NonHttpCredentialsRequireSecretSettingAndBoundedPlaceholder(string usage)
    {
        const string origins = "\"origins\":[{\"name\":\"api\",\"host\":\"example.com\"}],";
        foreach (var field in new[]
        {
            "\"header\":\"Authorization\"",
            "\"prefix\":\"Bearer \"",
        })
        {
            Reject(Doc(origins
                + $"\"credentials\":[{{\"name\":\"c\",\"origins\":[\"api\"],\"usage\":\"{usage}\",{field},\"setting\":\"RL_API_TOKEN\",\"placeholder\":\"${{token}}\"}}]"))
                .Should().Contain("allowed only for usage 'http'");
        }

        Reject(Doc(origins
            + $"\"credentials\":[{{\"name\":\"c\",\"origins\":[\"api\"],\"usage\":\"{usage}\",\"placeholder\":\"${{token}}\"}}]"))
            .Should().Contain("missing required field 'setting'");
        Reject(Doc(origins
            + $"\"credentials\":[{{\"name\":\"c\",\"origins\":[\"api\"],\"usage\":\"{usage}\",\"setting\":\"RL_API_TOKEN\"}}]"))
            .Should().Contain("missing required field 'placeholder'");
        Reject(Doc(origins
            + $"\"credentials\":[{{\"name\":\"c\",\"origins\":[\"api\"],\"usage\":\"{usage}\",\"setting\":\"RL_API_URL\",\"placeholder\":\"${{token}}\"}}]"))
            .Should().Contain("secret-looking");
        foreach (var placeholder in new[]
        {
            "",
            "bad token",
            "bad\ttoken",
            "${token}\u0001",
            new string('p', 129),
        })
        {
            Reject(Doc(origins
                + $"\"credentials\":[{{\"name\":\"c\",\"origins\":[\"api\"],\"usage\":\"{usage}\",\"setting\":\"RL_API_TOKEN\",\"placeholder\":{JsonSerializer.Serialize(placeholder)}}}]"))
                .Should().Contain("placeholder");
        }

        var grants = Parse(Doc(origins
            + $"\"credentials\":[{{\"name\":\"c\",\"origins\":[\"api\"],\"usage\":\"{usage}\",\"setting\":\"RL_API_TOKEN\",\"placeholder\":\"${{token}}\"}}]"));
        var credential = grants.Credentials.Should().ContainSingle().Subject;
        credential.Usage.Should().Be(usage);
        credential.Setting.Should().Be("RL_API_TOKEN");
        credential.Placeholder.Should().Be("${token}");
        credential.Header.Should().BeNull();
        credential.Prefix.Should().BeNull();
    }

    [Fact]
    public void CredentialPlaceholdersMustBeDistinctAndHttpRefusesPlaceholder()
    {
        const string origins = "\"origins\":[{\"name\":\"api\",\"host\":\"example.com\"}],";
        Reject(Doc(origins
            + "\"credentials\":["
            + "{\"name\":\"c1\",\"origins\":[\"api\"],\"usage\":\"launch\",\"setting\":\"RL_LAUNCH_TOKEN\",\"placeholder\":\"${shared}\"},"
            + "{\"name\":\"c2\",\"origins\":[\"api\"],\"usage\":\"tool\",\"setting\":\"RL_TOOL_TOKEN\",\"placeholder\":\"${shared}\"}]"))
            .Should().Contain("repeats placeholder");
        Reject(Doc(origins
            + "\"credentials\":[{\"name\":\"c\",\"origins\":[\"api\"],\"usage\":\"http\",\"header\":\"Authorization\",\"setting\":\"RL_API_TOKEN\",\"placeholder\":\"${token}\"}]"))
            .Should().Contain("placeholder");
    }

    [Fact]
    public void CredentialCanReferenceOriginsDeclaredLaterAndRejectsOverEightOrigins()
    {
        var grants = Parse(Doc(
            "\"credentials\":[{\"name\":\"c\",\"origins\":[\"api\"],\"usage\":\"http\",\"header\":\"X-Api-Key\",\"setting\":\"RL_API_KEY\"}],"
            + "\"origins\":[{\"name\":\"api\",\"host\":\"example.com\"}]"));
        grants.Credentials.Should().ContainSingle();
        grants.Credentials[0].Header.Should().Be("X-Api-Key");
        grants.Credentials[0].Prefix.Should().BeNull();
        grants.Credentials[0].Setting.Should().Be("RL_API_KEY");

        var origins = string.Join(',', Enumerable.Range(0, 9)
            .Select(index => $"{{\"name\":\"o{index}\",\"host\":\"example.com\"}}"));
        var names = string.Join(',', Enumerable.Range(0, 9).Select(index => $"\"o{index}\""));
        Reject(Doc(
            $"\"origins\":[{origins}],"
            + $"\"credentials\":[{{\"name\":\"c\",\"origins\":[{names}],\"usage\":\"http\"}}]"))
            .Should().Contain("1 to 8");
    }

    [Theory]
    [InlineData("file")]
    [InlineData("http")]
    [InlineData("https")]
    [InlineData("javascript")]
    [InlineData("data")]
    [InlineData("smb")]
    [InlineData("ftp")]
    [InlineData("ws")]
    [InlineData("wss")]
    [InlineData("mailto")]
    public void LaunchableRejectsBlockedSchemes(string scheme)
    {
        var json = Doc(
            $"\"launchables\":[{{\"name\":\"l\",\"target\":\"external-uri\",\"schemes\":[{JsonSerializer.Serialize(scheme)}]}}]");
        Reject(json).Should().Contain("scheme");
    }

    [Theory]
    [InlineData("Steam")]
    [InlineData("1steam")]
    [InlineData("steam_app")]
    [InlineData("steam!")]
    [InlineData("")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void LaunchableRejectsInvalidSchemeTokens(string scheme)
    {
        var json = Doc(
            $"\"launchables\":[{{\"name\":\"l\",\"target\":\"external-uri\",\"schemes\":[{JsonSerializer.Serialize(scheme)}]}}]");
        Reject(json).Should().Contain("scheme");
    }

    [Fact]
    public void LaunchableSchemeRules()
    {
        Reject(Doc("\"launchables\":[{\"name\":\"l\",\"target\":\"external-uri\"}]"))
            .Should().Contain("requires 'schemes'");
        Reject(Doc("\"launchables\":[{\"name\":\"l\",\"target\":\"external-uri\",\"schemes\":[]}]"))
            .Should().Contain("1 to 8");
        Reject(Doc("\"launchables\":[{\"name\":\"l\",\"target\":\"external-uri\",\"schemes\":\"steam\"}]"))
            .Should().Contain("must be an array");
        Reject(Doc("\"launchables\":[{\"name\":\"l\",\"target\":\"external-uri\",\"schemes\":[\"steam\",\"steam\"]}]"))
            .Should().Contain("repeats scheme");

        var nine = string.Join(',', Enumerable.Range(0, 9).Select(index => $"\"s{index}\""));
        Reject(Doc($"\"launchables\":[{{\"name\":\"l\",\"target\":\"external-uri\",\"schemes\":[{nine}]}}]"))
            .Should().Contain("1 to 8");

        foreach (var target in new[] { "game", "tool", "store-app" })
        {
            Reject(Doc($"\"launchables\":[{{\"name\":\"l\",\"target\":\"{target}\",\"schemes\":[\"steam\"]}}]"))
                .Should().Contain("allowed only for target");
            Reject(Doc($"\"launchables\":[{{\"name\":\"l\",\"target\":\"{target}\",\"schemes\":[]}}]"))
                .Should().Contain("allowed only for target");
        }

        var grants = Parse(Doc(
            "\"launchables\":[{\"name\":\"l\",\"target\":\"external-uri\",\"schemes\":[\"steam\",\"discord\",\"custom+1.2-x\"]}]"));
        grants.Launchables[0].Schemes.Should().Equal("steam", "discord", "custom+1.2-x");
    }

    [Fact]
    public void ExportMaxBytesRules()
    {
        Parse(Doc("\"exports\":[{\"name\":\"root\",\"kind\":\"root\"}]"))
            .Exports.Should().ContainSingle().Which.MaxBytes.Should().BeNull();
        Parse(Doc("\"exports\":[{\"name\":\"d\",\"kind\":\"data\",\"maxBytes\":1}]"))
            .Exports[0].MaxBytes.Should().Be(1);
        Parse(Doc("\"exports\":[{\"name\":\"b\",\"kind\":\"blob\",\"maxBytes\":1073741824}]"))
            .Exports[0].MaxBytes.Should().Be(ModuleSandboxGrantsFile.MaxStorageBytes);

        Reject(Doc("\"exports\":[{\"name\":\"d\",\"kind\":\"data\"}]"))
            .Should().Contain("required for kind 'data'");
        Reject(Doc("\"exports\":[{\"name\":\"b\",\"kind\":\"blob\"}]"))
            .Should().Contain("required for kind 'blob'");
        Reject(Doc("\"exports\":[{\"name\":\"r\",\"kind\":\"root\",\"maxBytes\":1}]"))
            .Should().Contain("absent for kind 'root'");
        Reject(Doc("\"exports\":[{\"name\":\"r\",\"kind\":\"root\",\"maxBytes\":null}]"))
            .Should().Contain("absent for kind 'root'");

        foreach (var raw in new[] { "0", "-1", "1073741825", "1.5", "1.0", "true", "\"1\"", "null", "999999999999999999999999" })
        {
            var json = Doc($"\"exports\":[{{\"name\":\"d\",\"kind\":\"data\",\"maxBytes\":{raw}}}]");
            Reject(json).Should().Contain("maxBytes");
        }
    }

    [Fact]
    public void StorageMaxBytesBounds()
    {
        var max = ModuleSandboxGrantsFile.MaxStorageBytes;
        max.Should().Be(1073741824);

        Parse(Doc("\"state\":[{\"name\":\"s\",\"maxBytes\":1}]"))
            .State[0].MaxBytes.Should().Be(1);
        Parse(Doc("\"cache\":[{\"name\":\"c\",\"maxBytes\":1073741824}]"))
            .Cache[0].MaxBytes.Should().Be(max);

        foreach (var raw in new[] { "0", "-1", "1073741825", "1.5", "1.0", "true", "\"1\"", "null", "9223372036854775808" })
        {
            Reject(Doc($"\"state\":[{{\"name\":\"s\",\"maxBytes\":{raw}}}]")).Should().Contain("maxBytes");
            Reject(Doc($"\"cache\":[{{\"name\":\"c\",\"maxBytes\":{raw}}}]")).Should().Contain("maxBytes");
        }
    }

    [Fact]
    public void RejectsEachListOver32()
    {
        var generators = new Dictionary<string, Func<int, string>>
        {
            ["state"] = index => $"{{\"name\":\"g{index}\",\"maxBytes\":1}}",
            ["cache"] = index => $"{{\"name\":\"g{index}\",\"maxBytes\":1}}",
            ["roots"] = index => $"{{\"name\":\"g{index}\",\"role\":\"game\",\"access\":\"read\"}}",
            ["origins"] = index => $"{{\"name\":\"g{index}\",\"host\":\"example.com\"}}",
            ["credentials"] = index => $"{{\"name\":\"g{index}\",\"origins\":[\"api\"],\"usage\":\"http\",\"header\":\"X-Api-Key\",\"setting\":\"RL_API_KEY\"}}",
            ["launchables"] = index => $"{{\"name\":\"g{index}\",\"target\":\"game\"}}",
            ["endpoints"] = index => $"{{\"name\":\"g{index}\",\"access\":\"read\"}}",
            ["exports"] = index => $"{{\"name\":\"g{index}\",\"kind\":\"root\"}}",
        };

        foreach (var (list, make) in generators)
        {
            var items = string.Join(',', Enumerable.Range(0, 33).Select(make));
            var prefix = list == "credentials"
                ? "\"origins\":[{\"name\":\"api\",\"host\":\"example.com\"}],"
                : string.Empty;
            var json = Doc($"{prefix}\"{list}\":[{items}]");
            Reject(json).Should().Contain("at most 32");
        }
    }

    [Fact]
    public void RejectsMoreThan96TotalGrantsButAccepts96()
    {
        var state = string.Join(',', Enumerable.Range(0, 25)
            .Select(index => $"{{\"name\":\"s{index}\",\"maxBytes\":1}}"));
        var cache = string.Join(',', Enumerable.Range(0, 25)
            .Select(index => $"{{\"name\":\"c{index}\",\"maxBytes\":1}}"));
        var roots = string.Join(',', Enumerable.Range(0, 25)
            .Select(index => $"{{\"name\":\"r{index}\",\"role\":\"game\",\"access\":\"read\"}}"));
        var origins = string.Join(',', Enumerable.Range(0, 25)
            .Select(index => $"{{\"name\":\"o{index}\",\"host\":\"example.com\"}}"));
        Reject(Doc(
            $"\"state\":[{state}],\"cache\":[{cache}],\"roots\":[{roots}],\"origins\":[{origins}]"))
            .Should().Contain("too many grants");

        var thirtyTwoState = string.Join(',', Enumerable.Range(0, 32)
            .Select(index => $"{{\"name\":\"s{index}\",\"maxBytes\":1}}"));
        var thirtyTwoCache = string.Join(',', Enumerable.Range(0, 32)
            .Select(index => $"{{\"name\":\"c{index}\",\"maxBytes\":1}}"));
        var thirtyTwoRoots = string.Join(',', Enumerable.Range(0, 32)
            .Select(index => $"{{\"name\":\"r{index}\",\"role\":\"game\",\"access\":\"read\"}}"));
        var grants = Parse(Doc(
            $"\"state\":[{thirtyTwoState}],\"cache\":[{thirtyTwoCache}],\"roots\":[{thirtyTwoRoots}]"));
        grants.Count.Should().Be(ModuleSandboxGrantsFile.MaxTotalGrants);
        grants.Summarize().Should().HaveCount(ModuleSandboxGrantsFile.MaxTotalGrants);
    }

    [Theory]
    [InlineData("""{"schemaVersion":1,"state":[{"name":"s","maxBytes":1},]}""")]
    [InlineData("""{/* comment */"schemaVersion":1}""")]
    [InlineData("{\"schemaVersion\":1 // comment\n}")]
    [InlineData("""{"schemaVersion":1,}""")]
    [InlineData("""{"schemaVersion":1,"state":[{"name":"s","maxBytes":1.5}]}""")]
    [InlineData("""{"schemaVersion":1,"state":[{"name":"s","maxBytes":1.0}]}""")]
    [InlineData("""{"schemaVersion":1,"state":[{"name":"s","maxBytes":1e3}]}""")]
    [InlineData("""{"schemaVersion":1,"state":[{"name":"s","maxBytes":1,"maxBytes":2}]}""")]
    [InlineData("""{"schemaVersion":1,"origins":[{"name":"api","host":"example.com","port":1.0}]}""")]
    [InlineData("""{"schemaVersion":1,"state":[{"name":"s","maxBytes":999999999999999999999999999999}]}""")]
    [InlineData("""{"schemaVersion":1,"state":"not-an-array"}""")]
    [InlineData("""{"schemaVersion":1,"state":[null]}""")]
    [InlineData("""{"schemaVersion":1,"state":[{"name":"s","maxBytes":true}]}""")]
    [InlineData("""{"schemaVersion":1,"state":[{"name":"s","maxBytes":"1"}]}""")]
    [InlineData("""{"schemaVersion":1,"state":[{"name":"s","maxBytes":null}]}""")]
    [InlineData("""{"schemaVersion":1,"roots":[{"name":"r","role":"game","access":"read","optional":null}]}""")]
    [InlineData("""{"schemaVersion":1,"roots":[{"name":"r","role":"game","access":"read","optional":1}]}""")]
    [InlineData("""{"schemaVersion":1,"origins":[{"name":"api","host":null}]}""")]
    [InlineData("""{"schemaVersion":1,"origins":[{"name":"api","host":"example.com","pathPrefix":null}]}""")]
    [InlineData("""{"schemaVersion":1,"origins":[{"name":"api","host":"example.com","pathPrefix":""}]}""")]
    [InlineData("""{"schemaVersion":"1"}""")]
    [InlineData("""{"schemaVersion":true}""")]
    [InlineData("""{"schemaVersion":1.0}""")]
    [InlineData("""{"schemaVersion":2}""")]
    [InlineData("""{"schemaVersion":null}""")]
    [InlineData("""{"schemaVersion":1,"state":[{"name":"s\u0001","maxBytes":1}]}""")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("")]
    public void RejectsInvalidJsonAndValueKinds(string json)
    {
        Reject(json);
    }

    [Fact]
    public void RejectsExcessiveJsonDepth()
    {
        var nested = new string('[', 10) + new string(']', 10);
        var json = $"{{\"schemaVersion\":1,\"state\":{nested}}}";
        Reject(json).Should().Contain("not valid strict JSON");
    }

    [Fact]
    public void ErrorMessagesAreConciseAndDoNotEchoUntrustedContent()
    {
        var marker = new string('x', 10_000);
        var unknownField = $"{{\"schemaVersion\":1,\"{marker}\":1}}";
        var error = Reject(unknownField);
        error.Length.Should().BeLessThan(256);
        error.Should().NotContain(marker);

        var malformed = "{\"schemaVersion\":1,\"state\":\"" + marker;
        Reject(malformed).Length.Should().BeLessThan(256);

        var oversized = "{\"schemaVersion\":1}" + new string(' ', ModuleSandboxGrantsFile.MaxFileBytes);
        var oversizedError = Reject(oversized);
        oversizedError.Length.Should().BeLessThan(256);
        oversizedError.Should().Contain("exceeds");
    }

    [Fact]
    public void TryParseNeverThrowsOnNull()
    {
        var ok = ModuleSandboxGrants.TryParse(null!, out var grants, out var error);
        ok.Should().BeFalse();
        grants.Should().BeNull();
        error.Should().NotBeNullOrWhiteSpace();
    }
}
