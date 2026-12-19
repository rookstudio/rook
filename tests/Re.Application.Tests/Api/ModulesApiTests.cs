using System.Text.Json;
using FluentAssertions;
using Re.Application.Api;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Api;

namespace Re.Application.Tests.Api;

public sealed class ModulesApiTests
{
    private static readonly DateTimeOffset At = ApiFixtures.Start;

    [Fact]
    public async Task QueryModules_stamps_state_and_pages_the_catalog()
    {
        var source = new FakeModuleCatalogSource
        {
            Catalog = SampleCatalog(
                SampleInfo("module-a"),
                SampleInfo("module-b"),
                SampleInfo("module-c")),
        };
        var runtime = Runtime(source);

        var first = await runtime.Api.QueryModulesAsync(new ModulesQuery(
            IncludeHealth: false,
            Page: new PageRequest(2)));
        first.Items.Select(item => item.Id).Should().Equal("module-a", "module-b");
        first.NextCursor.Should().NotBeNullOrWhiteSpace();
        first.Generation.Should().Be("gen-1");
        first.StateRevision.Should().Be(runtime.State.Snapshot().Revision);
        first.DaemonEpoch.Should().Be(runtime.State.Snapshot().DaemonEpoch);
        first.TrustMode.Should().Be("permissive");
        first.Root.Should().Be("/modules");
        first.BundledRoots.Should().Equal("/bundle/modules");
        first.Audit.Should().BeEquivalentTo(SampleAudit());
        first.Warnings.Should().Equal("Modules run as trusted code.");
        first.DuplicateIds.Should().BeEmpty();
        first.HealthAvailable.Should().BeTrue();
        first.ObservedAt.Should().Be(At);
        source.LastIncludeHealth.Should().BeFalse();
        source.ModuleReads.Should().Be(1);

        var second = await runtime.Api.QueryModulesAsync(new ModulesQuery(
            IncludeHealth: false,
            Page: new PageRequest(2, first.NextCursor)));
        second.Items.Should().ContainSingle().Which.Id.Should().Be("module-c");
        second.NextCursor.Should().BeNull();
        source.ModuleReads.Should().Be(2);

        var defaults = await runtime.Api.QueryModulesAsync();
        defaults.Items.Should().HaveCount(3);
        defaults.NextCursor.Should().BeNull();
        source.LastIncludeHealth.Should().BeTrue();
        source.ModuleReads.Should().Be(3);
    }

    [Fact]
    public async Task Registry_query_stamps_state_and_pages_refresh()
    {
        var source = new FakeModuleCatalogSource
        {
            Registry = SampleRegistry(3),
        };
        var runtime = Runtime(source);

        var first = await runtime.Api.QueryModuleRegistryAsync(new ModuleRegistryQuery(
            Refresh: true,
            Page: new PageRequest(2)));
        first.Items.Should().HaveCount(2);
        first.NextCursor.Should().NotBeNullOrWhiteSpace();
        first.Generation.Should().Be("gen-1");
        first.StateRevision.Should().Be(runtime.State.Snapshot().Revision);
        first.DaemonEpoch.Should().Be(runtime.State.Snapshot().DaemonEpoch);
        first.Source.Should().Be("https://example.invalid/registry.json");
        first.Name.Should().Be("Test Registry");
        first.IssuedAt.Should().Be(At);
        first.ExpiresAt.Should().Be(At.AddDays(30));
        first.Stale.Should().BeFalse();
        first.Warning.Should().Be("unsigned registry accepted under permissive trust");
        first.Sources.Should().ContainSingle();
        first.HiddenForPlatform.Should().Be(1);
        first.Items[0].UpdateAvailable.Should().BeTrue();
        source.LastRefresh.Should().BeTrue();
        source.RegistryReads.Should().Be(1);

        var second = await runtime.Api.QueryModuleRegistryAsync(new ModuleRegistryQuery(
            Refresh: true,
            Page: new PageRequest(2, first.NextCursor)));
        second.Items.Should().ContainSingle().Which.Id.Should().Be("module-0002");
        second.NextCursor.Should().BeNull();
        source.RegistryReads.Should().Be(2);

        var defaults = await runtime.Api.QueryModuleRegistryAsync();
        defaults.Items.Should().HaveCount(3);
        source.LastRefresh.Should().BeFalse();
        source.RegistryReads.Should().Be(3);
    }

    [Fact]
    public async Task GetModule_returns_detail_and_refuses_unknown_duplicate_and_invalid_ids()
    {
        var source = new FakeModuleCatalogSource
        {
            Catalog = SampleCatalog(SampleInfo("module-a"), SampleInfo("module-b")),
        };
        var runtime = Runtime(source);

        var detail = await runtime.Api.GetModuleAsync("module-a");
        detail.Module.Id.Should().Be("module-a");
        detail.TrustMode.Should().Be("permissive");
        detail.Audit.Should().BeEquivalentTo(SampleAudit());
        detail.Warnings.Should().Equal("Modules run as trusted code.");
        detail.HealthAvailable.Should().BeTrue();
        detail.CatalogGeneration.Should().Be("gen-1");
        detail.StateRevision.Should().Be(runtime.State.Snapshot().Revision);
        detail.DaemonEpoch.Should().Be(runtime.State.Snapshot().DaemonEpoch);
        source.LastIncludeHealth.Should().BeTrue();

        var missing = () => runtime.Api.GetModuleAsync("missing");
        (await missing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ModuleErrorCodes.NotFound);

        var invalid = () => runtime.Api.GetModuleAsync("  ");
        (await invalid.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);
        source.ModuleReads.Should().Be(2);

        var duplicateSource = new FakeModuleCatalogSource
        {
            Catalog = SampleCatalog(SampleInfo("module-a")) with
            {
                DuplicateIds = ["module-a"],
            },
        };
        var duplicateRuntime = Runtime(duplicateSource);
        var duplicate = () => duplicateRuntime.Api.GetModuleAsync("module-a");
        (await duplicate.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ModuleErrorCodes.DuplicateId);

        var repeatedSource = new FakeModuleCatalogSource
        {
            Catalog = SampleCatalog(SampleInfo("module-a"), SampleInfo("module-a")),
        };
        var repeatedRuntime = Runtime(repeatedSource);
        var repeated = () => repeatedRuntime.Api.GetModuleAsync("module-a");
        (await repeated.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ModuleErrorCodes.DuplicateId);
    }

    [Fact]
    public async Task Module_queries_page_large_inventories_and_reject_bad_or_stale_cursors()
    {
        var modules = Enumerable.Range(0, 1001)
            .Select(index => SampleInfo($"module-{index:D4}"))
            .ToArray();
        var source = new FakeModuleCatalogSource
        {
            Catalog = SampleCatalog(modules),
            Registry = SampleRegistry(1001),
        };
        var runtime = Runtime(source);

        var first = await runtime.Api.QueryModulesAsync();
        first.Items.Should().HaveCount(50);
        first.NextCursor.Should().NotBeNull();
        var ids = new List<string>(first.Items.Select(item => item.Id));
        var cursor = first.NextCursor;
        var pages = 1;
        while (cursor is not null)
        {
            var next = await runtime.Api.QueryModulesAsync(
                new ModulesQuery(Page: new PageRequest(50, cursor)));
            ids.AddRange(next.Items.Select(item => item.Id));
            cursor = next.NextCursor;
            pages++;
            pages.Should().BeLessThan(30);
        }
        ids.Should().HaveCount(1001).And.OnlyHaveUniqueItems();
        pages.Should().Be(21);

        var invalidLimit = () => runtime.Api.QueryModulesAsync(
            new ModulesQuery(Page: new PageRequest(0)));
        (await invalidLimit.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);
        var overLimit = () => runtime.Api.QueryModulesAsync(
            new ModulesQuery(Page: new PageRequest(201)));
        (await overLimit.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);

        var page = await runtime.Api.QueryModulesAsync(
            new ModulesQuery(Page: new PageRequest(10)));
        var invalidCursor = () => runtime.Api.QueryModulesAsync(
            new ModulesQuery(Page: new PageRequest(10, "not-a-cursor")));
        (await invalidCursor.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.InvalidCursor);
        var queryMismatch = () => runtime.Api.QueryModulesAsync(
            new ModulesQuery(IncludeHealth: false, Page: new PageRequest(10, page.NextCursor)));
        (await queryMismatch.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.InvalidCursor);

        runtime.NotifyCatalogChanged("gen-2", "digest-2", "pinned", "4");
        var stale = () => runtime.Api.QueryModulesAsync(
            new ModulesQuery(Page: new PageRequest(10, page.NextCursor)));
        (await stale.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.StaleCursor);

        var registryFirst = await runtime.Api.QueryModuleRegistryAsync(
            new ModuleRegistryQuery(Page: new PageRequest(10)));
        registryFirst.Items.Should().HaveCount(10);
        registryFirst.NextCursor.Should().NotBeNull();
        runtime.NotifyCatalogChanged("gen-3", "digest-3", "pinned", "4");
        var registryStale = () => runtime.Api.QueryModuleRegistryAsync(
            new ModuleRegistryQuery(Page: new PageRequest(10, registryFirst.NextCursor)));
        (await registryStale.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.StaleCursor);
    }

    [Fact]
    public async Task Missing_module_catalog_fails_closed_for_all_queries()
    {
        var runtime = Runtime(source: null);

        var modules = () => runtime.Api.QueryModulesAsync();
        (await modules.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);

        var detail = () => runtime.Api.GetModuleAsync("module-a");
        (await detail.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);

        var registry = () => runtime.Api.QueryModuleRegistryAsync();
        (await registry.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
    }

    [Fact]
    public async Task Module_queries_preserve_domain_errors_redact_unexpected_errors_and_honor_cancellation()
    {
        var unavailable = Runtime(new FakeModuleCatalogSource
        {
            RegistryError = new ApiException(new ApiError(
                ModuleErrorCodes.RegistryUnavailable,
                "The module registry could not be loaded.")),
        });
        var registryError = () => unavailable.Api.QueryModuleRegistryAsync();
        (await registryError.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ModuleErrorCodes.RegistryUnavailable);

        var failing = Runtime(new FakeModuleCatalogSource
        {
            ModulesError = new InvalidOperationException("registry read failed token=secret-token"),
        });
        var failure = () => failing.Api.QueryModulesAsync();
        var mapped = (await failure.Should().ThrowAsync<ApiException>()).Which;
        mapped.Error.Code.Should().Be(ApiErrorCodes.Failed);
        mapped.Message.Should().NotContain("secret-token");

        var cancelled = Runtime(new FakeModuleCatalogSource
        {
            ModulesError = new OperationCanceledException(),
        });
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancel = () => cancelled.Api.QueryModulesAsync(ct: cts.Token);
        await cancel.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void Module_contracts_roundtrip_through_the_application_json_context()
    {
        var modules = new ModulesPage(
            [SampleInfo()],
            NextCursor: "cursor-1",
            Generation: "gen-1",
            StateRevision: 7,
            DaemonEpoch: "epoch-1",
            TrustMode: "permissive",
            Root: "/modules",
            BundledRoots: ["/bundle/modules"],
            Audit: SampleAudit(),
            Warnings: ["Modules run as trusted code."],
            DuplicateIds: ["module-duplicate"],
            HealthAvailable: true,
            ObservedAt: At);
        var modulesJson = JsonSerializer.SerializeToUtf8Bytes(
            modules, ApplicationApiJsonContext.Default.ModulesPage);
        var modulesDecoded = JsonSerializer.Deserialize(
            modulesJson, ApplicationApiJsonContext.Default.ModulesPage);
        modulesDecoded.Should().NotBeNull();
        var decodedModules = modulesDecoded!;
        decodedModules.Items.Should().ContainSingle();
        decodedModules.Items[0].Health!.Plugins["re.sample"].Should().Be("active");
        decodedModules.Items[0].Games.Should().ContainSingle()
            .Which.Id.Should().Be("eco:fixture");
        decodedModules.DuplicateIds.Should().Equal("module-duplicate");
        JsonSerializer.Serialize(decodedModules, ApplicationApiJsonContext.Default.ModulesPage)
            .Should().Be(System.Text.Encoding.UTF8.GetString(modulesJson));

        var detail = SampleDetail();
        var detailJson = JsonSerializer.SerializeToUtf8Bytes(
            detail, ApplicationApiJsonContext.Default.ModuleDetail);
        var detailDecoded = JsonSerializer.Deserialize(
            detailJson, ApplicationApiJsonContext.Default.ModuleDetail);
        detailDecoded.Should().BeEquivalentTo(detail);

        var registry = SampleRegistry(1);
        var registryPage = new ModuleRegistryPage(
            registry.Modules,
            NextCursor: null,
            Generation: "gen-1",
            StateRevision: 7,
            DaemonEpoch: "epoch-1",
            Source: registry.Source,
            Name: registry.Name,
            IssuedAt: registry.IssuedAt,
            ExpiresAt: registry.ExpiresAt,
            Stale: registry.Stale,
            Warning: registry.Warning,
            Sources: registry.Sources,
            HiddenForPlatform: registry.HiddenForPlatform);
        var registryJson = JsonSerializer.SerializeToUtf8Bytes(
            registryPage, ApplicationApiJsonContext.Default.ModuleRegistryPage);
        var registryDecoded = JsonSerializer.Deserialize(
            registryJson, ApplicationApiJsonContext.Default.ModuleRegistryPage);
        registryDecoded.Should().NotBeNull();
        registryDecoded!.Items.Should().ContainSingle();
        registryDecoded.Items[0].Triggers.Should().Equal(
            "app-installed:discord", "app-installed:steam");
        registryDecoded.Items[0].Dependencies.Should().ContainSingle()
            .Which.Should().Be(new ModuleOfferDependency("re.base", "^1.0.0"));
        registryDecoded.Sources.Should().ContainSingle();
    }

    [Fact]
    public void Module_offer_missing_triggers_normalizes_to_empty()
    {
        const string offerJson = """
            {"id":"module-a","version":"2.0.0","kind":"extension","displayName":"Module A","summary":"A registry offer.","optional":false,"default":true,"group":"Samples","tags":["sample"],"platforms":["linux"],"dependencies":[{"id":"re.base","range":"^1.0.0"}],"packageUrl":"https://example.invalid/module-a-2.0.0.tar.gz","sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","license":"MIT","homepage":"https://example.invalid/module-a","source":"registry","installed":false,"installedVersion":null,"updateAvailable":false}
            """;
        var offer = JsonSerializer.Deserialize(
            offerJson, ApplicationApiJsonContext.Default.ModuleOffer);
        offer.Should().NotBeNull();
        offer!.Triggers.Should().NotBeNull().And.BeEmpty();

        var pageJson = $$"""
            {"items":[{{offerJson}}],"nextCursor":null,"generation":"gen-1","stateRevision":7,"daemonEpoch":"epoch-1","source":"https://example.invalid/registry.json","name":"Test Registry","issuedAt":"2026-12-20T12:00:00+00:00","expiresAt":"2027-01-19T12:00:00+00:00","stale":false,"warning":null,"sources":[{"name":"Test Registry","source":"https://example.invalid/registry.json","stale":false,"warning":null}],"hiddenForPlatform":0}
            """;
        var page = JsonSerializer.Deserialize(
            pageJson, ApplicationApiJsonContext.Default.ModuleRegistryPage);
        page.Should().NotBeNull();
        page!.Items.Should().ContainSingle();
        page.Items[0].Triggers.Should().NotBeNull().And.BeEmpty();
    }

    private static ApplicationRuntime Runtime(IModuleCatalogSource? source) =>
        ApiFixtures.Runtime(
            [],
            configure: dependencies =>
            {
                dependencies.Modules = source;
                dependencies.Settings = new ApiFakeSettings();
            });

    private static ModuleInfo SampleInfo(string id = "module-a") =>
        new(
            id,
            "1.0.0",
            ModuleKinds.Extension,
            "bundled",
            "in-process",
            "user",
            "/modules",
            "/modules/" + id,
            "Sample.Module",
            "Sample.Module.dll",
            Signed: false,
            Verification: "unsigned",
            Permissions: ["filesystem:read"],
            Settings: ["sample-setting"],
            Capabilities: ["example:hello"],
            Games:
            [
                new ModuleGameContribution(
                    "eco:fixture",
                    "Fixture Game",
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["local"] = "fixture" },
                    "game.exe",
                    ["fixture"],
                    ["java"]),
            ],
            Health: new ModuleHealthState(
                id,
                "loaded",
                [],
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["re.sample"] = "active",
                }));

    private static ModuleCatalogObservation SampleCatalog(params ModuleInfo[]? modules) =>
        new(
            modules is { Length: > 0 } ? modules : [SampleInfo()],
            "permissive",
            "/modules",
            ["/bundle/modules"],
            SampleAudit(),
            ["Modules run as trusted code."],
            DuplicateIds: [],
            HealthAvailable: true,
            At);

    private static ModuleDetail SampleDetail() =>
        new(
            SampleInfo(),
            "permissive",
            SampleAudit(),
            ["Modules run as trusted code."],
            HealthAvailable: true,
            "source-generation",
            StateRevision: 99);

    private static ModuleAuditSummary SampleAudit() =>
        new(
            Healthy: true,
            Errors: [],
            Notes: ["trust store note"],
            Revocation: "not-configured",
            TrustStore: "absent",
            TrustStorePath: "/modules/.trust/modules.json",
            TrustRecords: 0);

    private static ModuleRegistryObservation SampleRegistry(int count = 1) =>
        new(
            "https://example.invalid/registry.json",
            "Test Registry",
            At,
            At.AddDays(30),
            Stale: false,
            Warning: "unsigned registry accepted under permissive trust",
            Modules: Enumerable.Range(0, count)
                .Select(index => SampleOffer($"module-{index:D4}", installed: index == 0))
                .ToArray(),
            Sources:
            [
                new ModuleRegistrySourceInfo(
                    "Test Registry",
                    "https://example.invalid/registry.json",
                    Stale: false,
                    Warning: null),
            ],
            HiddenForPlatform: 1);

    private static ModuleOffer SampleOffer(string id, bool installed) =>
        new(
            id,
            "2.0.0",
            ModuleKinds.Extension,
            "Module A",
            "A registry offer.",
            Optional: false,
            Default: true,
            Group: "Samples",
            Tags: ["sample"],
            Platforms: ["linux"],
            Dependencies: [new ModuleOfferDependency("re.base", "^1.0.0")],
            PackageUrl: "https://example.invalid/module-a-2.0.0.tar.gz",
            Sha256: new string('a', 64),
            License: "MIT",
            Homepage: "https://example.invalid/module-a",
            Source: "registry",
            Installed: installed,
            InstalledVersion: installed ? "1.0.0" : null,
            UpdateAvailable: installed)
        {
            Triggers = ["app-installed:discord", "app-installed:steam"],
        };

    private sealed class FakeModuleCatalogSource : IModuleCatalogSource
    {
        public ModuleCatalogObservation Catalog { get; set; } = SampleCatalog();
        public ModuleRegistryObservation Registry { get; set; } = SampleRegistry();
        public Exception? ModulesError { get; set; }
        public Exception? RegistryError { get; set; }
        public bool? LastIncludeHealth { get; private set; }
        public bool? LastRefresh { get; private set; }
        public int ModuleReads { get; private set; }
        public int RegistryReads { get; private set; }

        public Task<ModuleCatalogObservation> ReadModulesAsync(
            bool includeHealth, CancellationToken ct = default)
        {
            ModuleReads++;
            LastIncludeHealth = includeHealth;
            if (ModulesError is not null)
                return Task.FromException<ModuleCatalogObservation>(ModulesError);
            return Task.FromResult(Catalog);
        }

        public Task<ModuleRegistryObservation> ReadRegistryAsync(
            bool refresh, CancellationToken ct = default)
        {
            RegistryReads++;
            LastRefresh = refresh;
            if (RegistryError is not null)
                return Task.FromException<ModuleRegistryObservation>(RegistryError);
            return Task.FromResult(Registry);
        }
    }
}
