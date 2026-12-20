using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Doctor;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Product;
using Re.Platform.Local;
using Re.Product.Sharing;
using Re.Vocab.Core;
using ProductCommandResult = Re.Product.ProductCommandResult;

namespace Re.Module.Testing.Tests;

/// <summary>The parity oracle must capture every registration family a real module can use:
/// module contributions, plugin declarations, extension points, dynamic sources, diagnostics and
/// the admitted CLI surface, without leaking configuration values or random host state.</summary>
public sealed class ModuleRegistrationOracleTests
{
    [Fact]
    public async Task CapturesCompleteRegistrationGraphDeterministically()
    {
        using var temp = new TestWorkspace("oracle-graph");
        var manifestPath = temp.Write(
            "module.json",
            """
            {
              "schemaVersion": 5,
              "kind": "game",
              "distribution": "bundled",
              "version": "2.3.4",
              "id": "rich-test",
              "minHostApi": 5,
              "packageFormat": 2,
              "settings": ["TEST_SETTING"],
              "permissions": ["fs.read", "net.use"],
              "capabilities": ["rich:cards"],
              "contributes": {
                "commandRoots": ["rich"],
                "games": [
                  { "id": "eco:rich", "name": "Rich", "roots": ["rich"] }
                ]
              }
            }
            """);
        var options = new ModuleTestHostOptions
        {
            ManifestPath = manifestPath,
            Configuration = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["TEST_SETTING"] = "super-secret-value",
                ["UNDECLARED"] = "not-visible",
            },
        };

        var richModule = new RichModule();
        var first = await ModuleRegistrationOracle.CaptureAsync(richModule, options);
        var second = await ModuleRegistrationOracle.CaptureAsync(new RichModule(), options);

        second.CanonicalJson.Should().Be(first.CanonicalJson);
        richModule.DynamicSourceListCalls.Should().Be(
            1, "the oracle reuses the surface built by ModuleTestHost instead of querying sources twice");
        first.CanonicalJson.Should().NotContain("super-secret-value");
        first.CanonicalJson.Should().NotContain("not-visible");
        first.CanonicalJson.Should().NotContain(Path.GetTempPath());
        first.CanonicalJson.Should().NotContain("test-generation");

        using var document = JsonDocument.Parse(first.CanonicalJson);
        var root = document.RootElement;
        root.GetProperty("schemaVersion").GetInt32().Should().Be(1);

        var module = root.GetProperty("modules")[0];
        module.GetProperty("id").GetString().Should().Be("rich-test");
        module.GetProperty("directRegistrations").GetArrayLength().Should().Be(0);
        module.GetProperty("groups").EnumerateArray()
            .Select(group => group.GetProperty("name").GetString())
            .Should().Equal("alpha", "rich");
        module.GetProperty("settings").EnumerateArray().Select(item => item.GetString())
            .Should().Equal("TEST_SETTING");
        module.GetProperty("permissions").EnumerateArray().Select(item => item.GetString())
            .Should().Equal("fs.read", "net.use");
        module.GetProperty("capabilities").EnumerateArray().Select(item => item.GetString())
            .Should().Equal("rich:cards");
        var manifest = module.GetProperty("manifest");
        manifest.GetProperty("settings").EnumerateArray().Select(item => item.GetString())
            .Should().Equal("TEST_SETTING");
        manifest.GetProperty("permissions").EnumerateArray().Select(item => item.GetString())
            .Should().Equal("fs.read", "net.use");
        manifest.GetProperty("capabilities").EnumerateArray().Select(item => item.GetString())
            .Should().Equal("rich:cards");
        manifest.GetProperty("contributes").GetProperty("commandRoots").EnumerateArray()
            .Select(item => item.GetString()).Should().Equal("rich");
        manifest.GetProperty("contributes").GetProperty("games")[0]
            .GetProperty("id").GetString().Should().Be("eco:rich");

        var plugins = module.GetProperty("plugins");
        plugins.GetArrayLength().Should().Be(2);
        plugins[0].GetProperty("id").GetString().Should().Be("re.test.helper");
        plugins[0].GetProperty("exports").EnumerateArray().Select(item => item.GetString())
            .Single().Should().EndWith("IHelperService");

        var richPlugin = plugins[1];
        richPlugin.GetProperty("id").GetString().Should().Be("re.test.rich");
        richPlugin.GetProperty("trust").GetString().Should().Be("Signed");
        richPlugin.GetProperty("state").GetString().Should().Be("Active");
        var commands = richPlugin.GetProperty("commands");
        commands.EnumerateArray().Select(command => command.GetProperty("id").GetString())
            .Should().Equal("re.product/rich.alpha", "re.product/rich.hidden");
        commands[0].GetProperty("name").GetString().Should().Be("RichAlphaCommand");
        commands[0].GetProperty("payloadName").GetString().Should().Be("RichPayload");
        commands[0].GetProperty("payloadContract").GetString().Should().EndWith("RichPayload");
        commands[0].GetProperty("declaration").GetProperty("params").GetArrayLength().Should().Be(2);
        commands[1].GetProperty("declaration").GetProperty("visibility").GetString()
            .Should().Be("Hidden");

        richPlugin.GetProperty("exports").EnumerateArray().Select(item => item.GetString())
            .Should().Contain(value => value.EndsWith("IRichOperations", StringComparison.Ordinal));
        var imports = richPlugin.GetProperty("imports");
        imports.EnumerateArray().Select(item => item.GetProperty("service").GetString())
            .Should().Equal(
                "Re.Module.Testing.Tests.ModuleRegistrationOracleTests+IHelperService",
                "Re.Module.Testing.Tests.ModuleRegistrationOracleTests+IOptionalService");
        imports[0].GetProperty("policy").GetString().Should().Be("Required");
        imports[0].GetProperty("available").GetBoolean().Should().BeTrue();
        imports[1].GetProperty("policy").GetString().Should().Be("Optional");
        imports[1].GetProperty("available").GetBoolean().Should().BeFalse();

        var components = richPlugin.GetProperty("components");
        components.GetArrayLength().Should().Be(1);
        components[0].GetProperty("id").GetString().Should().Be("rich.component");
        components[0].GetProperty("version").GetInt32().Should().Be(3);
        components[0].GetProperty("repair").GetBoolean().Should().BeTrue();
        components[0].GetProperty("hasMigration").GetBoolean().Should().BeTrue();

        var declaredPoints = richPlugin.GetProperty("declaredExtensionPoints");
        declaredPoints.EnumerateArray().Select(point => point.GetProperty("id").GetString())
            .Should().Equal("test.many", "test.point");
        declaredPoints[0].GetProperty("policy").GetProperty("cardinality").GetString()
            .Should().Be("Many");
        declaredPoints[0].GetProperty("policy").GetProperty("ordering").GetString()
            .Should().Be("DeclarationOrder");

        var extensionPoints = root.GetProperty("extensionPoints");
        var pointIds = extensionPoints.EnumerateArray()
            .Select(point => point.GetProperty("id").GetString()).ToList();
        pointIds.Should().Equal("re.vocab/subject-kinds", "test.many", "test.missing", "test.point");

        var many = extensionPoints.EnumerateArray()
            .Single(point => point.GetProperty("id").GetString() == "test.many");
        many.GetProperty("knownToHost").GetBoolean().Should().BeTrue();
        many.GetProperty("declaredBy").GetString().Should().Be("re.test.rich");
        many.GetProperty("state").GetString().Should().Be("Ready");
        var manyContributions = many.GetProperty("contributions");
        manyContributions.GetArrayLength().Should().Be(3);
        manyContributions.EnumerateArray()
            .Single(item => item.GetProperty("lazy").GetBoolean())
            .GetProperty("valueType").GetString().Should().EndWith("TestContribution");
        manyContributions.EnumerateArray()
            .Single(item => item.TryGetProperty("description", out var description)
                && description.GetString() == "beta")
            .GetProperty("value").GetProperty("name").GetString().Should().Be("beta");

        var point = extensionPoints.EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == "test.point");
        point.GetProperty("policy").GetProperty("cardinality").GetString().Should().Be("One");
        point.GetProperty("verdicts")[0].GetProperty("verdict").GetString().Should().Be("Honored");

        var missing = extensionPoints.EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == "test.missing");
        missing.GetProperty("knownToHost").GetBoolean().Should().BeFalse();
        missing.GetProperty("contributions")[0].GetProperty("point").GetString()
            .Should().Be("test.missing");
        richPlugin.GetProperty("diagnostics").EnumerateArray()
            .Select(item => item.GetProperty("verdict").GetString())
            .Should().Contain("UnknownToHost");

        var subjectKind = extensionPoints.EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == "re.vocab/subject-kinds");
        subjectKind.GetProperty("knownToHost").GetBoolean().Should().BeTrue();
        subjectKind.GetProperty("declaredBy").GetString().Should().Be("re.vocab");
        subjectKind.GetProperty("contributions")[0].GetProperty("value")
            .GetProperty("kind").GetString().Should().Be("eco:rich/profile");

        var games = module.GetProperty("games");
        games.GetArrayLength().Should().Be(1);
        games[0].GetProperty("id").GetString().Should().Be("eco:rich");
        games[0].GetProperty("owner").GetString().Should().Be("re.test.rich");
        games[0].GetProperty("capabilities").EnumerateArray().Select(item => item.GetString())
            .Should().Contain(value => value.EndsWith("IExternalStoreGame", StringComparison.Ordinal));

        module.GetProperty("accountProviders")[0].GetProperty("id").GetString()
            .Should().Be("rich-provider");
        module.GetProperty("accountProviders")[0].GetProperty("capabilities")[0].GetString()
            .Should().Be("rich:session");
        var share = module.GetProperty("shareGames")[0];
        share.GetProperty("gameId").GetString().Should().Be("eco:rich");
        share.GetProperty("payloadContract").GetProperty("normalizedReferences").GetBoolean()
            .Should().BeTrue();
        module.GetProperty("contentSortProviders")[0].GetProperty("gameId").GetString()
            .Should().Be("eco:rich");
        module.GetProperty("launchExtensions")[0].GetProperty("id").GetString()
            .Should().Be("rich.launch");
        module.GetProperty("storeIntegrations")[0].GetProperty("kind").GetString()
            .Should().Be("rich-store");
        module.GetProperty("daemonHandlers").EnumerateArray().Select(item => item.GetString())
            .Should().Equal("rich.operation");
        module.GetProperty("doctorProbes")[0].GetProperty("id").GetString()
            .Should().Be("rich.probe");
        module.GetProperty("doctorProbes")[0].GetProperty("area").GetString()
            .Should().Be("Ecosystem");
        module.GetProperty("attachments")[0].GetProperty("plugin").GetString()
            .Should().Be("re.test.rich");
        module.GetProperty("attachments")[0].GetProperty("type").GetString()
            .Should().EndWith("RichAttachment");

        var source = module.GetProperty("dynamicSources")[0];
        source.GetProperty("id").GetString().Should().Be("rich.dynamic");
        source.GetProperty("commandRoot").GetString().Should().Be("rich");
        source.GetProperty("registered").GetBoolean().Should().BeTrue();

        var cli = root.GetProperty("cliSurface");
        cli.GetProperty("commands").EnumerateArray()
            .Select(command => command.GetProperty("route").GetString())
            .Should().Contain("re.product.rich.alpha");
        var dynamicCommands = cli.GetProperty("dynamicCommands");
        dynamicCommands.GetArrayLength().Should().Be(1);
        dynamicCommands[0].GetProperty("source").GetString().Should().Be("rich.dynamic");
        dynamicCommands[0].GetProperty("sourceRoot").GetString().Should().Be("rich");
        dynamicCommands[0].GetProperty("route").GetString().Should().Be("rich.dyn.ping");
        cli.GetProperty("diagnostics").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task CaptureDetectsAChangedCommandSurface()
    {
        using var temp = new TestWorkspace("oracle-change");
        var manifestPath = temp.Write("module.json", """
            {
              "schemaVersion": 5,
              "kind": "game",
              "id": "rich-test",
              "version": "2.3.4",
              "commandRoots": ["rich"]
            }
            """);

        var baseline = await ModuleRegistrationOracle.CaptureAsync(
            new RichModule(),
            new ModuleTestHostOptions { ManifestPath = manifestPath });
        var changed = await ModuleRegistrationOracle.CaptureAsync(
            new RichModule(addExtraCommand: true),
            new ModuleTestHostOptions { ManifestPath = manifestPath });

        changed.CanonicalJson.Should().NotBe(baseline.CanonicalJson);
        using var document = JsonDocument.Parse(changed.CanonicalJson);
        document.RootElement.GetProperty("modules")[0].GetProperty("plugins")[1]
            .GetProperty("commands").GetArrayLength().Should().Be(3);
    }

    [Fact]
    public async Task CapturesDirectSeededRegistryRegistrationsAndDetectsChanges()
    {
        var baseline = await ModuleRegistrationOracle.CaptureAsync(new DirectRegistryModule());
        using var document = JsonDocument.Parse(baseline.CanonicalJson);
        var direct = document.RootElement.GetProperty("modules")[0]
            .GetProperty("directRegistrations");

        AssertDirectChange(direct, "serverBrowsers", "added", "eco:browser", "DirectBrowser");
        AssertDirectChange(direct, "netplayGames", "added", "eco:netplay", "DirectNetplayGame");
        AssertDirectChange(direct, "partySources", "added", "party.source", "DirectPartySource");
        AssertDirectChange(direct, "partyJoiners", "added", "party.joiner", "DirectPartyJoiner");
        AssertDirectChange(direct, "launchExtensions", "added", "rich.launch", "RichLaunchExtension");
        AssertDirectChange(direct, "storeIntegrations", "added", "rich-store", "RichStoreIntegration");
        AssertDirectChange(direct, "shareGames", "added", "eco:rich", "RichShareGame");
        AssertDirectChange(direct, "accountProviders", "added", "rich-provider", "RichAccountProvider");
        AssertDirectChange(direct, "contentSortProviders", "added", "eco:rich", "RichSortProvider");
        var game = AssertDirectChange(
            direct, "gameStatuses", "added", "eco:direct", "DirectGameStatus");
        game.GetProperty("type").GetString().Should().EndWith("DirectGameStatus");
        var provider = direct.EnumerateArray().Single(item =>
            item.GetProperty("registry").GetString() == "gameStatusProviders"
            && item.GetProperty("change").GetString() == "added"
            && item.GetProperty("id").GetString()!.EndsWith(
                "DirectGameStatusProvider", StringComparison.Ordinal));
        provider.GetProperty("type").GetString().Should().EndWith("DirectGameStatusProvider");

        var changed = await ModuleRegistrationOracle.CaptureAsync(new DirectRegistryModule(extraBrowser: true));
        changed.CanonicalJson.Should().NotBe(baseline.CanonicalJson);
        using var changedDocument = JsonDocument.Parse(changed.CanonicalJson);
        var browserAdds = changedDocument.RootElement.GetProperty("modules")[0]
            .GetProperty("directRegistrations").EnumerateArray()
            .Where(item => item.GetProperty("registry").GetString() == "serverBrowsers"
                && item.GetProperty("change").GetString() == "added")
            .Select(item => item.GetProperty("id").GetString())
            .ToList();
        browserAdds.Should().Equal("eco:browser", "eco:browser2");
    }

    [Fact]
    public async Task DirectRegistryDiffReportsRemovalsAndReplacementsByKey()
    {
        var services = new ModuleServices();
        var browsers = new ServerBrowserRegistry();
        browsers.Add(new DirectBrowser("eco:removed"));
        browsers.Add(new DirectBrowser("eco:replaced"));
        services.Provide(browsers);

        var snapshot = await ModuleRegistrationOracle.CaptureAsync(
            new DirectRegistryModule(removeAndReplace: true),
            new ModuleTestHostOptions { Services = services });
        using var document = JsonDocument.Parse(snapshot.CanonicalJson);
        var direct = document.RootElement.GetProperty("modules")[0]
            .GetProperty("directRegistrations");

        var removed = AssertDirectChange(
            direct, "serverBrowsers", "removed", "eco:removed", "DirectBrowser");
        removed.GetProperty("type").GetString().Should().EndWith("DirectBrowser");
        var replaced = direct.EnumerateArray().Single(item =>
            item.GetProperty("registry").GetString() == "serverBrowsers"
            && item.GetProperty("change").GetString() == "replaced"
            && item.GetProperty("id").GetString() == "eco:replaced");
        replaced.GetProperty("type").GetString().Should().EndWith("ReplacementBrowser");
        replaced.GetProperty("previousType").GetString().Should().EndWith("DirectBrowser");
        direct.EnumerateArray().Should().NotContain(item =>
            item.GetProperty("registry").GetString() == "serverBrowsers"
            && item.GetProperty("change").GetString() == "added"
            && item.GetProperty("id").GetString() == "eco:replaced");
    }

    [Fact]
    public async Task HostGlobalContributionOrderSpansPlugins()
    {
        var baseline = await ModuleRegistrationOracle.CaptureAsync(new TwoPluginOrderModule(reverse: false));
        var reordered = await ModuleRegistrationOracle.CaptureAsync(new TwoPluginOrderModule(reverse: true));

        reordered.CanonicalJson.Should().NotBe(baseline.CanonicalJson);
        using var baselineDocument = JsonDocument.Parse(baseline.CanonicalJson);
        var baselineContributions = baselineDocument.RootElement
            .GetProperty("extensionPoints")[0].GetProperty("contributions");
        baselineContributions.EnumerateArray()
            .Select(item => item.GetProperty("value").GetProperty("name").GetString())
            .Should().Equal("alpha", "zeta");
        baselineContributions.EnumerateArray()
            .Select(item => item.GetProperty("declarationIndex").GetInt32())
            .Should().Equal(0, 1);

        using var reorderedDocument = JsonDocument.Parse(reordered.CanonicalJson);
        var reorderedContributions = reorderedDocument.RootElement
            .GetProperty("extensionPoints")[0].GetProperty("contributions");
        reorderedContributions.EnumerateArray()
            .Select(item => item.GetProperty("value").GetProperty("name").GetString())
            .Should().Equal("zeta", "alpha");
        reorderedContributions.EnumerateArray()
            .Select(item => item.GetProperty("declarationIndex").GetInt32())
            .Should().Equal(0, 1);
    }

    [Fact]
    public async Task BoundsFailTypedInsteadOfTruncating()
    {
        var text = await Assert.ThrowsAsync<ModuleRegistrationBoundException>(
            () => ModuleRegistrationOracle.CaptureAsync(new OversizedGroupModule()));
        text.JsonPath.Should().Be("$.modules[0].groups[0].summary");
        text.Bound.Should().Be("MaxTextLength");
        text.Limit.Should().Be(1024);
        text.Actual.Should().Be(1025);

        var modules = Enumerable.Range(0, 65)
            .Select(index => (ILauncherModule)new EmptyModule($"module-{index:00}"))
            .ToArray();
        var moduleBound = await Assert.ThrowsAsync<ModuleRegistrationBoundException>(
            () => ModuleRegistrationOracle.CaptureAsync(modules));
        moduleBound.JsonPath.Should().Be("$.modules");
        moduleBound.Bound.Should().Be("MaxModules");
        moduleBound.Limit.Should().Be(64);

        var valueBound = await Assert.ThrowsAsync<ModuleRegistrationBoundException>(
            () => ModuleRegistrationOracle.CaptureAsync(new OversizedValueModule()));
        valueBound.JsonPath.Should().EndWith(".value.map");
        valueBound.Bound.Should().Be("MaxValueEntries");
        valueBound.Limit.Should().Be(64);

        using var temp = new TestWorkspace("oracle-manifest-bound");
        var manifest = temp.Write("module.json", new string('x', 300 * 1024));
        var manifestBound = await Assert.ThrowsAsync<ModuleRegistrationBoundException>(
            () => ModuleRegistrationOracle.CaptureAsync(
                new EmptyModule("manifest-bound"),
                new ModuleTestHostOptions
                {
                    ManifestPath = manifest,
                    Settings = ["TEST_SETTING"],
                }));
        manifestBound.JsonPath.Should().Be("$.modules[0].manifest");
        manifestBound.Bound.Should().Be("MaxManifestBytes");
    }

    [Fact]
    public async Task SnapshotDoesNotInvokeExportFactoriesForOptionalImports()
    {
        var module = new ThrowingFactoryModule();

        var snapshot = await ModuleRegistrationOracle.CaptureAsync(module);

        module.FactoryInvoked.Should().BeFalse(
            "availability is structural and must not call an export factory");
        using var document = JsonDocument.Parse(snapshot.CanonicalJson);
        var imports = document.RootElement.GetProperty("modules")[0]
            .GetProperty("plugins")[0].GetProperty("imports");
        var throwing = imports.EnumerateArray().Single(item =>
            item.GetProperty("service").GetString()!.EndsWith("IThrowingService", StringComparison.Ordinal));
        throwing.GetProperty("available").GetBoolean().Should().BeTrue();
        throwing.GetProperty("policy").GetString().Should().Be("Optional");
        var missing = imports.EnumerateArray().Single(item =>
            item.GetProperty("service").GetString()!.EndsWith("IMissingService", StringComparison.Ordinal));
        missing.GetProperty("available").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task CanonicalValuesAreStableForDictionariesSetsAndVolatileTypes()
    {
        var firstGuid = Guid.NewGuid();
        var secondGuid = Guid.NewGuid();
        var otherFirstGuid = Guid.NewGuid();
        var otherSecondGuid = Guid.NewGuid();
        var first = await ModuleRegistrationOracle.CaptureAsync(new CanonicalValueModule(
            firstGuid, secondGuid, new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc),
            reverse: false, opaqueText: "opaque-A"));
        var second = await ModuleRegistrationOracle.CaptureAsync(new CanonicalValueModule(
            otherFirstGuid, otherSecondGuid, new DateTime(2026, 7, 8, 9, 10, 11, DateTimeKind.Utc),
            reverse: true, opaqueText: "opaque-B"));

        second.CanonicalJson.Should().Be(first.CanonicalJson);
        first.CanonicalJson.Should().NotContain(firstGuid.ToString());
        first.CanonicalJson.Should().NotContain(otherFirstGuid.ToString());
        first.CanonicalJson.Should().NotContain("2001");
        first.CanonicalJson.Should().NotContain("opaque-A");
        first.CanonicalJson.Should().NotContain("opaque-B");

        using var document = JsonDocument.Parse(first.CanonicalJson);
        var value = document.RootElement.GetProperty("extensionPoints")[0]
            .GetProperty("contributions")[0].GetProperty("value");
        value.GetProperty("numbers").EnumerateArray()
            .Select(item => item.GetProperty("key").GetString())
            .Should().Equal("a", "b");
        value.GetProperty("guids").EnumerateArray()
            .Select(item => item.GetProperty("key").GetProperty("kind").GetString())
            .Should().Equal("guid", "guid");
        value.GetProperty("set").EnumerateArray().Select(item => item.GetString())
            .Should().Equal("a", "b", "c");
        value.GetProperty("frozen").EnumerateArray().Select(item => item.GetString())
            .Should().Equal("y", "z");
        value.GetProperty("immutableSet").EnumerateArray().Select(item => item.GetString())
            .Should().Equal("p", "q");
        value.GetProperty("frozenMap").EnumerateArray()
            .Select(item => item.GetProperty("key").GetString())
            .Should().Equal("a", "b");
        value.GetProperty("when").GetProperty("kind").GetString().Should().Be("timestamp");
        value.GetProperty("opaque").GetProperty("kind").GetString().Should().Be("opaque");
    }

    [Fact]
    public async Task ContributionDeclarationOrderIsPreserved()
    {
        var first = await ModuleRegistrationOracle.CaptureAsync(
            new OrderedContributionModule("alpha", "beta"));
        var second = await ModuleRegistrationOracle.CaptureAsync(
            new OrderedContributionModule("beta", "alpha"));

        second.CanonicalJson.Should().NotBe(first.CanonicalJson);
        using var document = JsonDocument.Parse(first.CanonicalJson);
        var contributions = document.RootElement.GetProperty("extensionPoints")[0]
            .GetProperty("contributions");
        contributions.EnumerateArray()
            .Select(item => item.GetProperty("declarationIndex").GetInt32())
            .Should().Equal(0, 1);
        contributions.EnumerateArray()
            .Select(item => item.GetProperty("value").GetProperty("name").GetString())
            .Should().Equal("alpha", "beta");

        using var secondDocument = JsonDocument.Parse(second.CanonicalJson);
        secondDocument.RootElement.GetProperty("extensionPoints")[0]
            .GetProperty("contributions").EnumerateArray()
            .Select(item => item.GetProperty("value").GetProperty("name").GetString())
            .Should().Equal("beta", "alpha");
    }

    [Fact]
    public async Task FailedStartupDeletesItsTemporaryRoot()
    {
        var configureFailure = new ConfigureFailureModule();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => ModuleTestHost.StartAsync(configureFailure));
        configureFailure.TempRoot.Should().NotBeNull();
        Directory.Exists(configureFailure.TempRoot!).Should().BeFalse();

        var duplicateFailure = new DuplicatePluginModule();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => ModuleTestHost.StartAsync(duplicateFailure));
        duplicateFailure.TempRoot.Should().NotBeNull();
        Directory.Exists(duplicateFailure.TempRoot!).Should().BeFalse();
    }

    private sealed class RichModule(bool addExtraCommand = false) : ILauncherModule
    {
        private readonly RichDynamicSource _dynamicSource = new();

        public int DynamicSourceListCalls => _dynamicSource.ListCalls;

        public string Id => "rich-test";

        public IReadOnlyList<ModuleCommandGroup> Groups =>
        [
            new("rich", "Rich fixture", 7),
            new("alpha", "Alpha fixture", 1),
        ];

        public void Configure(IModuleConfiguration builder)
        {
            builder.AddPlugin(new PluginId("re.test.helper"), new HelperPlugin());
            builder.AddPlugin(
                new PluginId("re.test.rich"),
                new RichPlugin(addExtraCommand));
            builder.AddGame(new RichGameStatus(), new PluginId("re.test.rich"));
            builder.AddAccountProvider(new RichAccountProvider());
            builder.AddShareGame(new RichShareGame());
            builder.AddContentSortProvider(new RichSortProvider());
            builder.AddLaunchExtension(new RichLaunchExtension());
            builder.AddStoreIntegration(new RichStoreIntegration());
            builder.AddDaemonHandler("rich.operation", (_, _) => throw new NotSupportedException());
            builder.AddDoctorProbe(new RichDoctorProbe());
            builder.Attach(new PluginId("re.test.rich"), new RichAttachment());
            builder.Services.Require<DynamicCommandSourceRegistry>().Add(_dynamicSource);
        }
    }

    private sealed class HelperPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.Export<IHelperService>(_ => new HelperService());

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class RichPlugin(bool addExtraCommand) : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            builder.DefineExtensionPoint<TestContribution>(
                new ExtensionPointId("test.point"),
                new ExtensionPointPolicy(
                    Cardinality.One,
                    Ordering.Priority,
                    OnConflict.AllHonored,
                    MinimumTrust: TrustLevel.Signed,
                    Wire: WireMode.InProcessOnly));
            builder.DefineExtensionPoint<TestContribution>(
                new ExtensionPointId("test.many"),
                new ExtensionPointPolicy(
                    Cardinality.Many,
                    Ordering.DeclarationOrder,
                    OnConflict.AllHonored,
                    MinimumTrust: TrustLevel.Unsigned,
                    Wire: WireMode.Serializable));
            builder.Contribute(
                new ExtensionPointId("test.point"),
                new TestContribution("only", 0));
            builder.Contribute(
                new ExtensionPointId("test.many"),
                new TestContribution("alpha", 1));
            builder.Contribute(
                new ExtensionPointId("test.many"),
                new TestContribution("beta", 2),
                new ContributionMeta(20, "beta"));
            builder.Contribute(
                new ExtensionPointId("test.many"),
                _ => new TestContribution("gamma", 3),
                new ContributionMeta(5, "lazy"));
            builder.Contribute(
                new ExtensionPointId("test.missing"),
                new TestContribution("missing", 0));
            builder.Contribute(
                VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(
                    "eco:rich/profile", [Aspects.Launchable], "Rich profile"));

            builder.Component<RichComponent>(_ => null);
            builder.Export<IRichOperations>(_ => new RichOperations());
            var required = builder.Import<IHelperService>(ImportPolicy.Required);
            _ = required;
            _ = builder.Import<IOptionalService>(ImportPolicy.Optional);
            builder.AddCommand<RichAlphaCommand, RichInput, ProductCommandResult>();
            builder.AddCommand<RichHiddenCommand, RichInput, ProductCommandResult>();
            if (addExtraCommand)
                builder.AddCommand<RichExtraCommand, RichInput, ProductCommandResult>();
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed record TestContribution(string Name, int Value);

    [Component("rich.component", 3, Repair = true)]
    private sealed record RichComponent(string Value);

    private interface IHelperService;

    private sealed class HelperService : IHelperService;

    private interface IOptionalService;

    private interface IRichOperations : IProductOperations;

    private sealed class RichOperations : IRichOperations
    {
        public Task<ProductCommandResult> ExecuteAsync(
            string operation, object input, IExecutionContext context, CancellationToken ct) =>
            Task.FromResult(ProductCommandResult.Success("operation", operation));
    }

    [Payload(typeof(RichPayload))]
    [Command("re.product/rich.alpha", Summary = "Rich alpha",
        Execution = CommandExecution.ReadOnly,
        Description = "Alpha description",
        Examples = new[] { "rl rich alpha demo" })]
    private sealed class RichAlphaCommand : ICommand<RichInput, ProductCommandResult>
    {
        public Task<ProductCommandResult> HandleAsync(
            RichInput input, IExecutionContext context, CancellationToken ct) =>
            Task.FromResult(ProductCommandResult.Success("name", input.Name));
    }

    [Payload(typeof(RichPayload))]
    [Command("re.product/rich.hidden", Summary = "Hidden rich command",
        Visibility = CommandVisibility.Hidden)]
    private sealed class RichHiddenCommand : ICommand<RichInput, ProductCommandResult>
    {
        public Task<ProductCommandResult> HandleAsync(
            RichInput input, IExecutionContext context, CancellationToken ct) =>
            Task.FromResult(ProductCommandResult.Success("name", input.Name));
    }

    [Command("re.product/rich.extra", Summary = "Extra rich command")]
    private sealed class RichExtraCommand : ICommand<RichInput, ProductCommandResult>
    {
        public Task<ProductCommandResult> HandleAsync(
            RichInput input, IExecutionContext context, CancellationToken ct) =>
            Task.FromResult(ProductCommandResult.Success("name", input.Name));
    }

    private sealed record RichInput(
        [property: Argument("name", help: "Name to show.")] string Name,
        [property: Option("--tag", help: "Optional tag.")] string? Tag = null);

    private sealed record RichPayload(string Name);

    private sealed class RichGameStatus : IGameStatus, IExternalStoreGame
    {
        public string Id => "eco:rich";

        public string DisplayName => "Rich Game";

        public IReadOnlyList<string> ExternalStores => ["rich-store"];

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "Ready", []));
    }

    private sealed class RichAccountProvider : IAccountProvider
    {
        public string Id => "rich-provider";

        public string DisplayName => "Rich Provider";

        public IReadOnlyCollection<string> Capabilities => ["rich:session"];

        public Task<AccountLoginResult> LoginAsync(
            AccountLoginRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AccountLoginResult> RefreshAsync(
            Account account, AccountCredential current, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class RichShareGame : IShareGame, IShareGamePayloadContract
    {
        public string GameId => "eco:rich";

        public string DisplayName => "Rich Game";

        public SharePayloadContract PayloadContract => SharePayloadContract.Normalized;

        public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<ShareCapture> CaptureAsync(
            ShareCaptureRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<SharePreview> PreviewAsync(
            SharePreviewRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ShareApplyResult> ApplyAsync(
            ShareApplyRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<string?> FingerprintAsync(
            string localTargetId, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class RichSortProvider : IContentSortProvider
    {
        public string GameId => "eco:rich";

        public Task<ContentSortPlan> PlanAsync(
            ContentSortProviderRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ContentSortPlan(request.InstanceId, [], [], []));
    }

    private sealed class RichLaunchExtension : ILaunchExtension
    {
        public string Id => "rich.launch";

        public Task<LaunchDescription> ExtendAsync(
            LaunchExtensionContext context,
            LaunchDescription description,
            CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class RichStoreIntegration : IStoreIntegration
    {
        public string Kind => "rich-store";

        public string DisplayName => "Rich Store";

        public string InstallEvidenceKind => "rich-store-root";

        public bool IsAvailable => false;

        public string? Root => null;

        public IReadOnlyList<StoreApp> Discover(IReadOnlyCollection<string> appIds) => [];

        public StoreApp? FindApp(string appId) => null;

        public StoreLaunchCommand BuildLaunchCommand(StoreLaunchRequest request) =>
            throw new NotSupportedException();

        public Task<StoreLaunchResult> LaunchAsync(
            StoreLaunchRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public IReadOnlyDictionary<string, string> LaunchEnvironment(StoreApp app) =>
            new Dictionary<string, string>(StringComparer.Ordinal);

        public string? CompatibilityPrefix(StoreApp app) => null;

        public IReadOnlyList<CaptureRoot> CaptureRoots(string appId, string? instanceId = null) => [];

        public GameExternalIdentity ExternalIdentity(string appId) =>
            new("rich-store", appId);

        public string DescribeInstall(StoreApp? app) => "not installed";
    }

    private sealed class RichDoctorProbe : IDoctorProbe
    {
        public string Id => "rich.probe";

        public DoctorArea Area => DoctorArea.Ecosystem;

        public Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DoctorFinding>>([]);
    }

    private sealed class RichAttachment : IPluginAttachment
    {
        public bool IsSuspended => false;

        public void Suspend()
        {
        }

        public void Resume()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class RichDynamicSource : IDynamicCommandSource
    {
        public int ListCalls { get; private set; }

        public string Id => "rich.dynamic";

        public string CommandRoot => "rich";

        public ValueTask<IReadOnlyList<CommandDeclaration>> GetCommandsAsync(
            CancellationToken ct = default)
        {
            ListCalls++;
            return ValueTask.FromResult<IReadOnlyList<CommandDeclaration>>(
            [
                new CommandDeclaration(
                    new Re.Abi.CommandId("rich/dyn.ping"),
                    Summary: "Dynamic rich ping",
                    Stability: Stability.Stable,
                    Params: []),
            ]);
        }

        public ValueTask<object?> ExecuteAsync(
            DynamicCommandInvocation invocation, CancellationToken ct = default) =>
            ValueTask.FromResult<object?>("pong");

        public ValueTask<IReadOnlyList<CompletionCandidate>> CompleteAsync(
            DynamicCompletionRequest request, CancellationToken ct = default) =>
            ValueTask.FromResult<IReadOnlyList<CompletionCandidate>>([]);
    }

    private static JsonElement AssertDirectChange(
        JsonElement direct, string registry, string change, string id, string typeSuffix)
    {
        var match = direct.EnumerateArray().Single(item =>
            item.GetProperty("registry").GetString() == registry
            && item.GetProperty("change").GetString() == change
            && item.GetProperty("id").GetString() == id);
        match.GetProperty("type").GetString().Should().EndWith(typeSuffix);
        return match;
    }

    private sealed class DirectRegistryModule(
        bool extraBrowser = false, bool removeAndReplace = false) : ILauncherModule
    {
        public string Id => "direct-registry";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder)
        {
            var services = builder.Services;
            var browsers = services.Require<ServerBrowserRegistry>();
            if (removeAndReplace)
            {
                browsers.Remove("eco:removed");
                browsers.Remove("eco:replaced");
                browsers.Add(new ReplacementBrowser("eco:replaced"));
            }
            else
            {
                browsers.Add(new DirectBrowser("eco:browser"));
                if (extraBrowser)
                    browsers.Add(new DirectBrowser("eco:browser2"));
            }
            services.Require<PartyInviteRegistry>().AddSource(new DirectPartySource("party.source"));
            services.Require<PartyInviteRegistry>().AddJoiner(new DirectPartyJoiner("party.joiner"));
            services.Require<NetplayGameRegistry>().Register(new DirectNetplayGame("eco:netplay"));
            services.Require<LaunchExtensionRegistry>().Add(new RichLaunchExtension());
            services.Require<StoreIntegrationRegistry>().Add(new RichStoreIntegration());
            services.Require<ShareGameRegistry>().Add(new RichShareGame());
            services.Require<AccountProviderRegistry>().Register(new RichAccountProvider());
            services.Require<ContentSortProviderRegistry>().Add(new RichSortProvider());
            var games = services.Require<IGameStatusRegistry>();
            games.Add(new DirectGameStatus());
            games.AddProvider(new DirectGameStatusProvider());
        }
    }

    private sealed class ReplacementBrowser(string gameId) : IServerBrowser
    {
        public string GameId => gameId;

        public Task<LauncherServerBrowserList> ListAsync(
            ServerBrowserQuery query, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class TwoPluginOrderModule(bool reverse) : ILauncherModule
    {
        public string Id => "two-plugin-order";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder)
        {
            if (reverse)
            {
                builder.AddPlugin(new PluginId("re.test.zeta"), new ZetaPlugin());
                builder.AddPlugin(new PluginId("re.test.alpha"), new AlphaPlugin());
            }
            else
            {
                builder.AddPlugin(new PluginId("re.test.alpha"), new AlphaPlugin());
                builder.AddPlugin(new PluginId("re.test.zeta"), new ZetaPlugin());
            }
        }
    }

    private sealed class AlphaPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            var point = new ExtensionPointId("test.two.plugins");
            builder.DefineExtensionPoint<TestContribution>(
                point,
                new ExtensionPointPolicy(
                    Cardinality.Many,
                    Ordering.DeclarationOrder,
                    OnConflict.AllHonored,
                    MinimumTrust: TrustLevel.Unsigned,
                    Wire: WireMode.InProcessOnly));
            builder.Contribute(point, new TestContribution("alpha", 1));
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class ZetaPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.Contribute(
                new ExtensionPointId("test.two.plugins"),
                new TestContribution("zeta", 2));

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class DirectBrowser(string gameId) : IServerBrowser
    {
        public string GameId => gameId;

        public Task<LauncherServerBrowserList> ListAsync(
            ServerBrowserQuery query, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class DirectPartySource(string id) : IPartyInviteSource
    {
        public string SourceId => id;

        public Task<ActivePartyInvite?> CurrentAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class DirectPartyJoiner(string id) : IPartyJoinService
    {
        public string SourceId => id;

        public Task<ProductCommandResult> JoinAsync(
            string code, bool launch, string? instance, bool confirmed,
            IExecutionContext context, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class DirectNetplayGame(string gameId) : INetplayGame
    {
        public string GameId => gameId;

        public Task<NetplayHostEndpoint?> DiscoverHostAsync(CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<NetplayJoinResult> LaunchJoinAsync(
            string? instance, string host, int port,
            IExecutionContext context, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class DirectGameStatus : IGameStatus
    {
        public string Id => "eco:direct";

        public string DisplayName => "Direct Game";

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "Ready", []));
    }

    private sealed class DirectGameStatusProvider : IGameStatusProvider
    {
        public Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<IGameStatus>>([]);
    }

    private sealed class OversizedGroupModule : ILauncherModule
    {
        public string Id => "oversized-group";

        public IReadOnlyList<ModuleCommandGroup> Groups =>
            [new("group", new string('x', 1025))];

        public void Configure(IModuleConfiguration builder)
        {
        }
    }

    private sealed class EmptyModule(string id) : ILauncherModule
    {
        public string Id => id;

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder)
        {
        }
    }

    private sealed class OversizedValueModule : ILauncherModule
    {
        public string Id => "oversized-value";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder) =>
            builder.AddPlugin(new PluginId("re.test.oversized"), new OversizedValuePlugin());
    }

    private sealed class OversizedValuePlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            var point = new ExtensionPointId("test.oversized");
            builder.DefineExtensionPoint<OversizedValueContribution>(
                point,
                new ExtensionPointPolicy(
                    Cardinality.Many,
                    Ordering.DeclarationOrder,
                    OnConflict.AllHonored,
                    MinimumTrust: TrustLevel.Unsigned,
                    Wire: WireMode.InProcessOnly));
            builder.Contribute(
                point,
                new OversizedValueContribution(
                    Enumerable.Range(0, 65).ToDictionary(
                        index => $"key-{index:00}",
                        index => index,
                        StringComparer.Ordinal)));
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed record OversizedValueContribution(Dictionary<string, int> Map);

    private sealed class ThrowingFactoryModule : ILauncherModule
    {
        public bool FactoryInvoked { get; set; }

        public string Id => "throwing-factory";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder) =>
            builder.AddPlugin(new PluginId("re.test.throwing"), new ThrowingFactoryPlugin(this));
    }

    private interface IThrowingService;

    private interface IMissingService;

    private sealed class ThrowingFactoryPlugin(ThrowingFactoryModule owner) : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            builder.Export<IThrowingService>(_ =>
            {
                owner.FactoryInvoked = true;
                throw new InvalidOperationException("factory must not be invoked");
            });
            _ = builder.Import<IThrowingService>(ImportPolicy.Optional);
            _ = builder.Import<IMissingService>(ImportPolicy.Optional);
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class CanonicalValueModule : ILauncherModule
    {
        private readonly CanonicalContribution _value;

        public CanonicalValueModule(
            Guid firstKey, Guid secondKey, DateTime when, bool reverse, string opaqueText)
        {
            var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
            var keys = reverse ? new[] { "b", "a" } : new[] { "a", "b" };
            foreach (var key in keys)
                numbers[key] = key == "a" ? 1 : 2;

            var guids = new Dictionary<Guid, string>
            {
                [firstKey] = "first",
                [secondKey] = "second",
            };

            var set = new HashSet<string>(StringComparer.Ordinal);
            var setItems = reverse ? new[] { "c", "b", "a" } : new[] { "a", "b", "c" };
            foreach (var item in setItems)
                set.Add(item);

            var frozen = (reverse ? new[] { "z", "y" } : new[] { "y", "z" })
                .ToFrozenSet(StringComparer.Ordinal);
            var immutableSet = (reverse ? new[] { "q", "p" } : new[] { "p", "q" })
                .ToImmutableHashSet(StringComparer.Ordinal);
            var frozenMap = numbers.ToFrozenDictionary(StringComparer.Ordinal);
            _value = new CanonicalContribution(
                numbers, guids, set, frozen, immutableSet, frozenMap, when,
                new OpaqueToString(opaqueText));
        }

        public string Id => "canonical-values";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder) =>
            builder.AddPlugin(new PluginId("re.test.canonical"), new CanonicalValuePlugin(_value));
    }

    private sealed class CanonicalValuePlugin(CanonicalContribution value) : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            var point = new ExtensionPointId("test.canonical");
            builder.DefineExtensionPoint<CanonicalContribution>(
                point,
                new ExtensionPointPolicy(
                    Cardinality.Many,
                    Ordering.DeclarationOrder,
                    OnConflict.AllHonored,
                    MinimumTrust: TrustLevel.Unsigned,
                    Wire: WireMode.InProcessOnly));
            builder.Contribute(point, value);
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed record CanonicalContribution(
        Dictionary<string, int> Numbers,
        Dictionary<Guid, string> Guids,
        HashSet<string> Set,
        FrozenSet<string> Frozen,
        ImmutableHashSet<string> ImmutableSet,
        FrozenDictionary<string, int> FrozenMap,
        DateTime When,
        OpaqueToString Opaque);

    private sealed class OpaqueToString(string text)
    {
        public string Text => text;

        public override string ToString() => Text;
    }

    private sealed class OrderedContributionModule(string first, string second) : ILauncherModule
    {
        public string Id => "ordered-contribution";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder) =>
            builder.AddPlugin(
                new PluginId("re.test.ordered"), new OrderedContributionPlugin(first, second));
    }

    private sealed class OrderedContributionPlugin(string first, string second) : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            var point = new ExtensionPointId("test.order");
            builder.DefineExtensionPoint<TestContribution>(
                point,
                new ExtensionPointPolicy(
                    Cardinality.Many,
                    Ordering.DeclarationOrder,
                    OnConflict.AllHonored,
                    MinimumTrust: TrustLevel.Unsigned,
                    Wire: WireMode.InProcessOnly));
            builder.Contribute(point, new TestContribution(first, 1));
            builder.Contribute(point, new TestContribution(second, 2));
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class ConfigureFailureModule : ILauncherModule
    {
        public string? TempRoot { get; private set; }

        public string Id => "configure-failure";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder)
        {
            var paths = builder.Services.Require<ProductPaths>();
            TempRoot = Directory.GetParent(paths.Data)!.FullName;
            throw new InvalidOperationException("configure failed");
        }
    }

    private sealed class DuplicatePluginModule : ILauncherModule
    {
        public string? TempRoot { get; private set; }

        public string Id => "duplicate-plugin-failure";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder)
        {
            var paths = builder.Services.Require<ProductPaths>();
            TempRoot = Directory.GetParent(paths.Data)!.FullName;
            builder.AddPlugin(new PluginId("re.vocab"), new NoopPlugin());
        }
    }

    private sealed class NoopPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
