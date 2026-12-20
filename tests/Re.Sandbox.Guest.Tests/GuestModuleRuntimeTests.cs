using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Contracts.Commands;
using Re.Product;
using Re.Sandbox.Guest;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestModuleRuntimeTests
{
    [Fact]
    public async Task Runtime_LoadsFixtureAndReportsRegistrationSnapshot()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        var config = TestSupport.Config(temp);

        await using var runtime = await GuestModuleRuntime.StartAsync(config.ToJson(), transport);

        runtime.ModuleId.Should().Be("fixture");
        runtime.Groups.Should().Contain(group => group.Name == "fixture");
        runtime.PluginIds.Should().Contain(new PluginId("fixture.plugin"));
        runtime.RecordedContributions.Should().Contain(item =>
            item.Kind == "accountProvider" && item.Id == "fixture.account");
        runtime.UnsupportedContributions.Should().Contain(item =>
            item.Kind == "daemonHandler" && item.Id == "fixture.daemon");

        using var document = JsonDocument.Parse(runtime.GetRegistrationSnapshotJson());
        var root = document.RootElement;
        root.GetProperty("moduleId").GetString().Should().Be("fixture");
        var groups = root.GetProperty("groups").EnumerateArray().ToArray();
        groups.Should().Contain(group =>
            group.GetProperty("name").GetString() == "fixture"
            && group.GetProperty("rank").GetInt32() == 50);

        var games = root.GetProperty("games").EnumerateArray().ToArray();
        games.Should().HaveCount(2);
        var mainGame = games.Single(game => game.GetProperty("id").GetString() == "eco:fixture");
        mainGame.GetProperty("displayName").GetString().Should().Be("Fixture Game");
        mainGame.GetProperty("ownerPluginId").GetString().Should().Be("fixture.plugin");
        var extraGame = games.Single(game => game.GetProperty("id").GetString() == "eco:fixture-extra");
        extraGame.GetProperty("ownerPluginId").ValueKind.Should().Be(JsonValueKind.Null);

        var plugin = root.GetProperty("plugins").EnumerateArray().Single();
        plugin.GetProperty("id").GetString().Should().Be("fixture.plugin");
        plugin.GetProperty("state").GetString().Should().Be("Active");
        plugin.GetProperty("trust").GetString().Should().Be("Signed");

        var commands = plugin.GetProperty("commands").EnumerateArray().ToArray();
        var declarations = commands
            .Select(command => command.Deserialize<CommandDeclaration>(TestSupport.Json)!)
            .ToArray();
        declarations.Select(declaration => declaration.Id.Value).Should().Contain(
            "re.product/fixture.echo",
            "re.product/fixture.http",
            "re.product/fixture.proxies",
            "re.product/fixture.store-write");
        declarations.Single(declaration => declaration.Id.Value == "re.product/fixture.echo")
            .Params.Should().Contain(parameter => parameter.Name == "message" && parameter.Kind == ParamKind.Argument);

        root.GetProperty("unsupportedContributions").EnumerateArray().Should().Contain(item =>
            item.GetProperty("kind").GetString() == "daemonHandler"
            && item.GetProperty("id").GetString() == "fixture.daemon");
    }

    [Fact]
    public async Task Command_Echo_UsesModuleOptionsAndReturnsProductResultWithPayload()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            TestSupport.Config(temp).ToJson(), transport);

        var reply = TestSupport.SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.echo","input":{"message":"hi"}}"""));

        reply.GetProperty("commandId").GetString().Should().Be("re.product/fixture.echo");
        reply.GetProperty("pluginId").GetString().Should().Be("fixture.plugin");
        reply.GetProperty("kind").GetString().Should().Be("productCommandResult");
        reply.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        reply.GetProperty("error").ValueKind.Should().Be(JsonValueKind.Null);
        reply.GetProperty("payload").GetProperty("message").GetString().Should().Be("hi");
        reply.GetProperty("payload").GetProperty("setting").GetString().Should().Be("hello");
        reply.GetProperty("payload").GetProperty("configurationCount").GetInt32().Should().Be(1);
        reply.GetProperty("fields").EnumerateArray().Should().Contain(field =>
            field.GetProperty("label").GetString() == "Message"
            && field.GetProperty("value").GetString() == "hi");

        var failed = TestSupport.SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.echo","input":{"message":"bad","fail":true}}"""));
        failed.GetProperty("succeeded").GetBoolean().Should().BeFalse();
        failed.GetProperty("error").GetProperty("code").GetString().Should().Be("fixture.failed");
        failed.GetProperty("payload").GetProperty("message").GetString().Should().Be("bad");

        var payload = await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.echo","input":{"message":"x","readUndeclared":true}}""");
        TestSupport.ShouldFail(payload, "command.failed");
        TestSupport.Reply(payload).ErrorMessage.Should().Contain("fixture.undeclared");
    }

    [Fact]
    public async Task Command_Bind_UsesDynamicValuesDefaultsEnumsIdsAndPassthrough()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            TestSupport.Config(temp).ToJson(), transport);

        var bound = TestSupport.SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.bind","values":{"target":"custom","game-dir":"/games/foo","allow-launch":true,"mode":"safe","plugin":"fixture.plugin","count":"7"},"rawTokens":["--raw","x=y"]}"""));
        var payload = bound.GetProperty("payload");
        payload.GetProperty("target").GetString().Should().Be("custom");
        payload.GetProperty("gameDirectory").GetString().Should().Be("/games/foo");
        payload.GetProperty("allowLaunch").GetBoolean().Should().BeTrue();
        payload.GetProperty("mode").GetString().Should().Be("Safe");
        payload.GetProperty("plugin").GetString().Should().Be("fixture.plugin");
        payload.GetProperty("count").GetInt32().Should().Be(7);
        payload.GetProperty("raw").EnumerateArray().Select(item => item.GetString())
            .Should().Equal("--raw", "x=y");

        var defaults = TestSupport.SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.bind","values":{}}"""));
        var defaultPayload = defaults.GetProperty("payload");
        defaultPayload.GetProperty("target").GetString().Should().Be("default-target");
        defaultPayload.GetProperty("gameDirectory").ValueKind.Should().Be(JsonValueKind.Null);
        defaultPayload.GetProperty("allowLaunch").GetBoolean().Should().BeFalse();
        defaultPayload.GetProperty("mode").GetString().Should().Be("Fast");
        defaultPayload.GetProperty("plugin").ValueKind.Should().Be(JsonValueKind.Null);
        defaultPayload.GetProperty("count").GetInt32().Should().Be(1);
        defaultPayload.GetProperty("raw").GetArrayLength().Should().Be(0);

        var direct = TestSupport.SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.bind","values":{"allow-launch":true,"plugin":"fixture.other"}}"""));
        direct.GetProperty("payload").GetProperty("allowLaunch").GetBoolean().Should().BeTrue();
        direct.GetProperty("payload").GetProperty("plugin").GetString().Should().Be("fixture.other");
        direct.GetProperty("payload").GetProperty("target").GetString().Should().Be("default-target");

        var unknown = await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.bind","values":{"bogus":1}}""");
        TestSupport.ShouldFail(unknown, "input.invalid");
        TestSupport.Reply(unknown).ErrorMessage.Should().Contain("bogus");

        var badEnum = await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.bind","values":{"mode":"turbo"}}""");
        TestSupport.ShouldFail(badEnum, "input.invalid");
        TestSupport.Reply(badEnum).ErrorMessage.Should().Contain("turbo");

        var badId = await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.bind","values":{"plugin":42}}""");
        TestSupport.ShouldFail(badId, "input.invalid");
        TestSupport.Reply(badId).ErrorMessage.Should().Contain("plugin");

        var badBinary = await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.bind","values":{"count":"not-an-int"}}""");
        TestSupport.ShouldFail(badBinary, "input.invalid");

        var both = await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.bind","input":{},"values":{}}""");
        TestSupport.ShouldFail(both, "request.invalid");

        var tokensWithoutValues = await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.bind","rawTokens":["x"]}""");
        TestSupport.ShouldFail(tokensWithoutValues, "request.invalid");

        var tokensWithoutPassthrough = await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.echo","values":{"message":"hi"},"rawTokens":["x"]}""");
        TestSupport.ShouldFail(tokensWithoutPassthrough, "input.invalid");

        var malformedValues = await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.bind","values":[]}""");
        TestSupport.ShouldFail(malformedValues, "request.invalid");
    }

    [Fact]
    public async Task Command_Http_GoesThroughHostTransportOnly()
    {
        using var temp = new TempRoot();
        var calls = new List<string>();
        var postCalls = new List<string>();
        var transport = new FakeHostTransport().On("http.request", arguments =>
        {
            calls.Add(arguments);
            var response = new
            {
                status = 201,
                headers = new[] { new { name = "X-Test", values = new[] { "yes" } } },
                bodyBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("hello")),
            };
            return GuestHostReplyCodec.Serialize(new GuestHostCallReply(
                true,
                JsonSerializer.SerializeToElement(response)));
        });
        await using var runtime = await GuestModuleRuntime.StartAsync(
            TestSupport.Config(temp).ToJson(), transport);

        var value = TestSupport.SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.http","input":{"url":"https://example.test/data"}}"""));

        value.GetProperty("payload").GetProperty("status").GetInt32().Should().Be(201);
        value.GetProperty("payload").GetProperty("body").GetString().Should().Be("hello");
        value.GetProperty("payload").GetProperty("header").GetString().Should().Be("yes");

        var hostCall = transport.Calls.Should().ContainSingle().Subject;
        hostCall.Operation.Should().Be("http.request");
        hostCall.ResourceId.Should().BeNull();
        calls.Should().ContainSingle().Which.Should().Be(hostCall.Arguments);
        using var arguments = JsonDocument.Parse(hostCall.Arguments);
        arguments.RootElement.GetProperty("method").GetString().Should().Be("GET");
        arguments.RootElement.GetProperty("url").GetString().Should().Be("https://example.test/data");
        arguments.RootElement.GetProperty("headers").ValueKind.Should().Be(JsonValueKind.Array);
        arguments.RootElement.GetProperty("bodyBase64").ValueKind.Should().Be(JsonValueKind.Null);

        var postTransport = new FakeHostTransport().On("http.request", arguments =>
        {
            postCalls.Add(arguments);
            return GuestHostReplyCodec.Serialize(new GuestHostCallReply(
                true,
                JsonSerializer.SerializeToElement(new
                {
                    status = 200,
                    headers = Array.Empty<object>(),
                    bodyBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("posted")),
                })));
        });
        await using var postRuntime = await GuestModuleRuntime.StartAsync(
            TestSupport.Config(temp).ToJson(), postTransport);
        var posted = TestSupport.SuccessValue(await postRuntime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.http-post","input":{"url":"https://example.test/submit","body":"payload"}}"""));
        posted.GetProperty("payload").GetProperty("body").GetString().Should().Be("posted");
        var postCall = postTransport.Calls.Should().ContainSingle().Subject;
        using var postArgs = JsonDocument.Parse(postCall.Arguments);
        postArgs.RootElement.GetProperty("method").GetString().Should().Be("POST");
        postArgs.RootElement.GetProperty("url").GetString().Should().Be("https://example.test/submit");
        Convert.FromBase64String(
                postArgs.RootElement.GetProperty("bodyBase64").GetString()!)
            .Should().Equal(Encoding.UTF8.GetBytes("payload"));
        postArgs.RootElement.GetProperty("headers").EnumerateArray().Should().Contain(header =>
            header.GetProperty("name").GetString() == "Content-Type"
            && header.GetProperty("values")[0].GetString() == "text/plain; charset=utf-8");

        var rejected = await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.http","input":{"url":"file:///etc/passwd"}}""");
        TestSupport.ShouldFail(rejected, "command.failed");
        TestSupport.Reply(rejected).ErrorMessage.Should().Contain("http");
        transport.Calls.Should().ContainSingle();

        var malformedTransport = new FakeHostTransport().On("http.request", _ => "{not-json");
        await using var malformedRuntime = await GuestModuleRuntime.StartAsync(
            TestSupport.Config(temp).ToJson(), malformedTransport);
        var malformed = await malformedRuntime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.http","input":{"url":"https://example.test/data"}}""");
        TestSupport.ShouldFail(malformed, "command.failed");
        TestSupport.Reply(malformed).ErrorMessage.Should().Contain("host.invalid-reply");
    }

    [Fact]
    public async Task Command_Http_RejectsOversizedAndInvalidHostResponses()
    {
        using var temp = new TempRoot();
        var badStatus = new FakeHostTransport().Reply(
            "http.request",
            """{"status":999,"headers":[],"bodyBase64":null}""");
        await using var runtime = await GuestModuleRuntime.StartAsync(
            TestSupport.Config(temp).ToJson(), badStatus);
        var reply = await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.http","input":{"url":"https://example.test/"}}""");
        TestSupport.ShouldFail(reply, "command.failed");
        TestSupport.Reply(reply).ErrorMessage.Should().Contain("status");

        var invalidBase64 = new FakeHostTransport().Reply(
            "http.request",
            """{"status":200,"headers":[],"bodyBase64":"***"}""");
        await using var runtime2 = await GuestModuleRuntime.StartAsync(
            TestSupport.Config(temp).ToJson(), invalidBase64);
        var reply2 = await runtime2.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.http","input":{"url":"https://example.test/"}}""");
        TestSupport.ShouldFail(reply2, "command.failed");
        TestSupport.Reply(reply2).ErrorMessage.Should().Contain("base64");
    }

    [Fact]
    public async Task Store_PersistsAcrossRuntimeInstances_AndSeedsGameStatus()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        await using (var first = await GuestModuleRuntime.StartAsync(
                         TestSupport.Config(temp).ToJson(), transport))
        {
            TestSupport.SuccessValue(await first.InvokeCommandJsonAsync(
                """{"commandId":"re.product/fixture.store-write","input":{"key":"status","value":"stored"}}"""));
            TestSupport.SuccessValue(await first.InvokeCommandJsonAsync(
                """{"commandId":"re.product/fixture.store-write","input":{"key":"../escape","value":"safe"}}"""));
            Directory.GetFiles(Path.Combine(temp.State, "store"), "*.json")
                .Should().HaveCount(2);
            File.Exists(Path.Combine(temp.Root, "escape")).Should().BeFalse();
        }

        await using var second = await GuestModuleRuntime.StartAsync(
            TestSupport.Config(temp).ToJson(), transport);
        var read = TestSupport.SuccessValue(await second.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.store-read","input":{"key":"status"}}"""));
        read.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        read.GetProperty("payload").GetProperty("value").GetString().Should().Be("stored");

        var missing = TestSupport.SuccessValue(await second.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.store-read","input":{"key":"absent"}}"""));
        missing.GetProperty("succeeded").GetBoolean().Should().BeFalse();
        missing.GetProperty("payload").GetProperty("value").ValueKind.Should().Be(JsonValueKind.Null);

        var status = await second.InspectGameAsync("eco:fixture");
        status.Id.Should().Be("eco:fixture");
        status.DisplayName.Should().Be("Fixture Game");
        status.Summary.Should().Be("stored:hello");
        status.Instances.Should().ContainSingle();
        status.Capabilities.ContributesInstances.Should().BeTrue();
    }

    [Fact]
    public async Task GameStatus_ReturnsSerializedJsonAndFailsForUnknownGame()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            TestSupport.Config(temp).ToJson(), transport);

        var value = TestSupport.SuccessValue(await runtime.InvokeGameStatusJsonAsync(
            """{"gameId":"eco:fixture"}"""));
        value.GetProperty("id").GetString().Should().Be("eco:fixture");
        value.GetProperty("displayName").GetString().Should().Be("Fixture Game");
        value.GetProperty("ready").GetBoolean().Should().BeTrue();
        value.GetProperty("summary").GetString().Should().Be("ready:hello");
        value.GetProperty("steps").GetArrayLength().Should().Be(1);
        value.GetProperty("installState").GetString().Should().Be("installed");
        var deserialized = value.Deserialize<GameStatus>(TestSupport.Json)!;
        deserialized.Id.Should().Be("eco:fixture");
        deserialized.Instances.Should().ContainSingle();

        var missing = await runtime.InvokeGameStatusJsonAsync("""{"gameId":"eco:missing"}""");
        TestSupport.ShouldFail(missing, "game.not-found");

        var invalid = await runtime.InvokeGameStatusJsonAsync("""{"gameId":1}""");
        TestSupport.ShouldFail(invalid, "request.invalid");

        await FluentActions.Awaiting(() => runtime.InspectGameAsync("eco:missing"))
            .Should().ThrowAsync<KeyNotFoundException>();
    }

    [Fact]
    public async Task Proxies_CallDocumentedHostOperations()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport()
            .Reply("gate.launch", """{"allowed":true,"warnings":["launch-warning"]}""")
            .Reply("gate.update", """{"attempted":true,"satisfied":true,"installedVersion":"2.0"}""")
            .Reply("process.query", """{"running":true,"processIds":[42,43]}""")
            .Reply("java.inspect", """{"executable":"/usr/bin/java","exists":true,"compatible":true,"major":21,"detail":null}""")
            .Reply("external-play.stop", """{"stopped":true}""")
            .Reply("account.list", "[]")
            .Reply("account.session.supports", "true");

        await using var runtime = await GuestModuleRuntime.StartAsync(
            TestSupport.Config(temp).ToJson(), transport);

        var value = TestSupport.SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.proxies","input":{}}"""));
        var payload = value.GetProperty("payload");
        payload.GetProperty("launchAllowed").GetBoolean().Should().BeTrue();
        payload.GetProperty("launchWarningCount").GetInt32().Should().Be(1);
        payload.GetProperty("updateSatisfied").GetBoolean().Should().BeTrue();
        payload.GetProperty("installedVersion").GetString().Should().Be("2.0");
        payload.GetProperty("processRunning").GetBoolean().Should().BeTrue();
        payload.GetProperty("processCount").GetInt32().Should().Be(2);
        payload.GetProperty("javaCompatible").GetBoolean().Should().BeTrue();
        payload.GetProperty("javaMajor").GetInt32().Should().Be(21);
        payload.GetProperty("externalStopped").GetBoolean().Should().BeTrue();
        payload.GetProperty("accountCount").GetInt32().Should().Be(0);
        payload.GetProperty("sessionSupports").GetBoolean().Should().BeTrue();
        payload.GetProperty("environmentValue").GetString().Should().Be("fixture-env");
        payload.GetProperty("userProfileFolder").GetString().Should().Be("/home/fixture");
        payload.GetProperty("homePath").GetString().Should().Be("/home/fixture");
        payload.GetProperty("hostExecutable").GetString().Should().Be("rl");
        payload.GetProperty("hostIsDaemon").GetBoolean().Should().BeFalse();
        payload.GetProperty("timeAvailable").GetBoolean().Should().BeTrue();

        var calls = transport.Calls;
        calls.Select(call => call.Operation).Should().Contain(
            "gate.launch", "gate.update", "process.query", "java.inspect",
            "external-play.stop", "account.list", "account.session.supports");
        using var launchArgs = JsonDocument.Parse(
            calls.Single(call => call.Operation == "gate.launch").Arguments);
        launchArgs.RootElement.GetProperty("gameId").GetString().Should().Be("eco:fixture");
        launchArgs.RootElement.GetProperty("instanceId").GetString().Should().Be("default");
        using var processArgs = JsonDocument.Parse(
            calls.Single(call => call.Operation == "process.query").Arguments);
        processArgs.RootElement.GetProperty("names")[0].GetString().Should().Be("fixture-game");
    }

    [Fact]
    public async Task Command_ValueContextAndThrowCoverRemainingEnvelopes()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            TestSupport.Config(temp).ToJson(), transport);

        var value = TestSupport.SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.value","input":{"text":"raw"}}"""));
        value.GetProperty("kind").GetString().Should().Be("value");
        value.GetProperty("value").GetProperty("text").GetString().Should().Be("raw");

        var context = TestSupport.SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.context","input":{}}"""));
        context.GetProperty("payload").GetProperty("assemblyName").GetString()
            .Should().Be("Re.Sandbox.Guest.Fixture");
        context.GetProperty("payload").GetProperty("loadContextName").GetString()
            .Should().StartWith("rook.guest.module.fixture.");
        context.GetProperty("payload").GetProperty("isCollectible").GetBoolean().Should().BeTrue();

        var thrown = await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture.throw","input":{}}""");
        TestSupport.ShouldFail(thrown, "command.failed");
        TestSupport.Reply(thrown).ErrorMessage.Should().Contain("fixture command boom");
    }

    [Fact]
    public async Task Command_RejectsMalformedRequestsUnknownTargetsAndBadInput()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            TestSupport.Config(temp).ToJson(), transport);

        TestSupport.ShouldFail(
            await runtime.InvokeCommandJsonAsync("{"), "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeCommandJsonAsync("""{"commandId":"x","extra":true}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeCommandJsonAsync("""{"commandId":"re.product/missing"}"""),
            "command.not-found");
        TestSupport.ShouldFail(
            await runtime.InvokeCommandJsonAsync(
                """{"commandId":"re.product/missing","pluginId":"fixture.missing"}"""),
            "plugin.not-found");
        TestSupport.ShouldFail(
            await runtime.InvokeCommandJsonAsync(
                """{"commandId":"re.product/fixture.echo","input":"not-an-object"}"""),
            "input.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeCommandJsonAsync(
                """{"commandId":"re.product/fixture.echo","input":{"message":42}}"""),
            "input.invalid");
    }

    [Fact]
    public async Task Loader_RejectsMissingContractWrongContractBadEntryAndIdMismatch()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();

        var noContract = TestSupport.Config(
            temp,
            moduleId: "no-contract",
            assembly: "Re.Sandbox.Guest.dll",
            entry: "Re.Sandbox.Guest.GuestModuleRuntime");
        var missingContract = await FluentActions.Awaiting(
                () => GuestModuleRuntime.StartAsync(noContract.ToJson(), transport))
            .Should().ThrowAsync<GuestModuleLoadException>();
        missingContract.WithMessage("*LauncherModuleContract*");

        var wrongContract = TestSupport.Config(
            temp,
            moduleId: "fixture-wrong-contract",
            assembly: "Re.Sandbox.Guest.WrongContractFixture.dll",
            entry: "Re.Sandbox.Guest.WrongContractFixture.WrongContractModule");
        var wrong = await FluentActions.Awaiting(
                () => GuestModuleRuntime.StartAsync(wrongContract.ToJson(), transport))
            .Should().ThrowAsync<GuestModuleLoadException>();
        wrong.WithMessage("*module contract version*");

        var notModule = TestSupport.Config(
            temp, entry: "Re.Sandbox.Guest.Fixture.NotAModule");
        var notModuleError = await FluentActions.Awaiting(
                () => GuestModuleRuntime.StartAsync(notModule.ToJson(), transport))
            .Should().ThrowAsync<GuestModuleLoadException>();
        notModuleError.WithMessage("*ILauncherModule*");

        var missingEntry = TestSupport.Config(
            temp, entry: "Re.Sandbox.Guest.Fixture.DoesNotExist");
        var missingError = await FluentActions.Awaiting(
                () => GuestModuleRuntime.StartAsync(missingEntry.ToJson(), transport))
            .Should().ThrowAsync<GuestModuleLoadException>();
        missingError.WithMessage("*was not found*");

        var wrongId = TestSupport.Config(temp, moduleId: "other-module");
        var mismatch = await FluentActions.Awaiting(
                () => GuestModuleRuntime.StartAsync(wrongId.ToJson(), transport))
            .Should().ThrowAsync<GuestModuleLoadException>();
        mismatch.WithMessage("*does not match*");
    }

    [Fact]
    public async Task Loader_MissingServiceFailureIsClear()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        var config = TestSupport.Config(
            temp,
            moduleId: "fixture-missing",
            entry: "Re.Sandbox.Guest.Fixture.MissingServiceModule");

        var failure = await FluentActions.Awaiting(
                () => GuestModuleRuntime.StartAsync(config.ToJson(), transport))
            .Should().ThrowAsync<GuestModuleLoadException>();
        failure.WithMessage("*configure failed*IFixtureMissingService*not available*");
    }

    [Fact]
    public async Task Runtime_DeactivatesPluginsAndRejectsCommandsAfterDispose()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        var runtime = await GuestModuleRuntime.StartAsync(
            TestSupport.Config(temp).ToJson(), transport);
        await runtime.DeactivateAsync();
        runtime.GetRegistrationSnapshot().Plugins.Should().OnlyContain(
            plugin => plugin.State == PluginState.Disabled);
        TestSupport.ShouldFail(
            await runtime.InvokeCommandJsonAsync(
                """{"commandId":"re.product/fixture.echo","pluginId":"fixture.plugin"}"""),
            "plugin.not-active");
        await runtime.DisposeAsync();
        await runtime.DisposeAsync();
    }
}
