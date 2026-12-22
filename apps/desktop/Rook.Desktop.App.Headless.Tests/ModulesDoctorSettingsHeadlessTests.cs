using Avalonia.Headless.XUnit;
using FluentAssertions;
using Re.Application;
using Re.Application.Doctor;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Core.Modules;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class ModulesDoctorSettingsHeadlessTests
{
    private static readonly StateStamp Stamp = new("gen-1", 0, "epoch-1");

    private static ModuleInfo Module(string id, string version = "1.0.0", bool signed = true) =>
        new(
            Id: id,
            Version: version,
            Kind: "game",
            Distribution: "bundled",
            Execution: "in-process",
            Origin: "manifest",
            Root: "/modules",
            Directory: "/modules/" + id,
            Entry: id + ".dll",
            Assembly: id + ".dll",
            Signed: signed,
            Verification: signed ? "verified" : "unsigned",
            Permissions: [],
            Settings: [],
            Capabilities: ["sample:status"],
            Games: [],
            Health: new ModuleHealthState(id, "Loaded", [], new Dictionary<string, string>(StringComparer.Ordinal)));

    private static ModuleAuditSummary Audit() =>
        new(
            Healthy: false,
            Errors: ["audit error"],
            Notes: ["audit note"],
            Revocation: "none",
            TrustStore: "test",
            TrustStorePath: "/trust",
            TrustRecords: 2);

    [AvaloniaFact]
    public async Task Modules_read_only_surface_loads_detail_and_registry_without_mutation_commands()
    {
        var api = new ScriptedApplicationApi();
        var audit = Audit();
        var module = Module("sample-game");
        var installedQueries = new List<ModulesQuery>();
        api.QueryModules = (query, _) =>
        {
            installedQueries.Add(query);
            if (query?.Page?.Cursor == "cursor-1")
            {
                return Task.FromResult(new ModulesPage(
                    [Module("second-game", "2.0.0", signed: false)],
                    null,
                    Stamp.CatalogGeneration,
                    Stamp.Revision,
                    Stamp.DaemonEpoch,
                    "permissive",
                    "/modules",
                    ["/bundled"],
                    audit,
                    ["inventory warning"],
                    ["dup-id"],
                    true,
                    WorkspaceTestData.At));
            }
            return Task.FromResult(new ModulesPage(
                [module],
                "cursor-1",
                Stamp.CatalogGeneration,
                Stamp.Revision,
                Stamp.DaemonEpoch,
                "permissive",
                "/modules",
                ["/bundled"],
                audit,
                ["inventory warning"],
                ["dup-id"],
                true,
                WorkspaceTestData.At));
        };
        var detailCalls = 0;
        api.GetModule = (id, _) =>
        {
            Interlocked.Increment(ref detailCalls);
            return Task.FromResult(new ModuleDetail(
                Module(id),
                "permissive",
                audit,
                ["detail warning"],
                true,
                Stamp.CatalogGeneration,
                Stamp.Revision)
            {
                DaemonEpoch = Stamp.DaemonEpoch,
            });
        };
        var registryQueries = new List<ModuleRegistryQuery>();
        api.QueryModuleRegistry = (query, _) =>
        {
            registryQueries.Add(query ?? new ModuleRegistryQuery());
            return Task.FromResult(new ModuleRegistryPage(
                [
                    new ModuleOffer(
                        "external-sample",
                        "2.0.0",
                        "extension",
                        "External Sample",
                        "Fixture registry offer.",
                        Optional: true,
                        Default: false,
                        Group: null,
                        Tags: [],
                        Platforms: ["linux"],
                        Dependencies: [],
                        PackageUrl: "https://example.invalid/pkg.tar.gz",
                        Sha256: new string('a', 64),
                        License: "MIT",
                        Homepage: null,
                        Source: "fixture",
                        Installed: true,
                        InstalledVersion: "1.0.0",
                        UpdateAvailable: true),
                ],
                null,
                Stamp.CatalogGeneration,
                Stamp.Revision,
                Stamp.DaemonEpoch,
                "fixture",
                "Fixture Registry",
                WorkspaceTestData.At,
                WorkspaceTestData.At.AddDays(1),
                false,
                "registry warning",
                [new ModuleRegistrySourceInfo("fixture", "fixture-source", false, null)],
                3));
        };

        await using var host = await UiTestHost.CreateAsync(api);
        await host.AwaitProjectedAsync(host.Shell.LastLibraryActivation);
        installedQueries.Clear();
        registryQueries.Clear();
        host.ViewModel.NavigateModulesCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastModulesActivation,
            () => host.ViewModel.IsModulesActive
                && host.ViewModel.Modules.HasLoadedInstalled
                && host.ViewModel.Modules.InstalledModules.Count == 1);

        var modules = host.ViewModel.Modules;
        modules.CanMutate.Should().BeFalse();
        modules.CanManageUnsandboxed.Should().BeTrue();
        modules.ReadOnlyNotice.Should().Contain(ApiErrorCodes.CapabilityUnavailable);
        modules.ReadOnlyNotice.Should().Contain("unsandboxed");
        modules.TrustMode.Should().Be("permissive");
        modules.ModulesRoot.Should().Be("/modules");
        modules.AuditHealthy.Should().Be("issues");
        modules.AuditErrors.Should().Contain("audit error");
        modules.Warnings.Should().Contain("inventory warning");
        modules.DuplicateIds.Should().Contain("dup-id");
        modules.InstalledModules[0].Id.Should().Be("sample-game");
        modules.InstalledModules[0].HealthState.Should().Be("Loaded");
        installedQueries.Should().ContainSingle(query => query.Page == null || query.Page.Cursor == null);

        await modules.SelectModuleAsync("sample-game");
        await host.PumpUntilAsync(() => modules.HasSelectedModule && modules.SelectedModuleTitle == "sample-game");
        detailCalls.Should().Be(1);
        modules.SelectedModuleVersion.Should().Be("1.0.0");
        modules.SelectedAuditSummary.Should().Be("audit issues");
        modules.SelectedHealthState.Should().Be("Loaded");
        modules.SelectedWarnings.Should().Contain("detail warning");

        await modules.LoadMoreInstalledAsync();
        await host.PumpUntilAsync(() => modules.InstalledModules.Count == 2);
        modules.InstalledModules.Select(item => item.Id).Should().Equal("sample-game", "second-game");
        modules.InstalledModules[1].Signed.Should().BeFalse();
        installedQueries.Should().Contain(query => query.Page != null && query.Page.Cursor == "cursor-1");

        await modules.SelectTabAsync(ModulesTab.Registry);
        await host.PumpUntilAsync(() => modules.HasLoadedRegistry && modules.RegistryOffers.Count == 1);
        modules.IsRegistryTab.Should().BeTrue();
        modules.IsInstalledTab.Should().BeFalse();
        modules.RegistryName.Should().Be("Fixture Registry");
        modules.RegistrySource.Should().Be("fixture");
        modules.RegistryWarning.Should().Be("registry warning");
        modules.RegistryHiddenForPlatform.Should().Be("3");
        modules.RegistryOffers[0].Id.Should().Be("external-sample");
        modules.RegistryOffers[0].UpdateAvailable.Should().BeTrue();
        registryQueries.Should().ContainSingle(query => !query.Refresh);

        await modules.RefreshAsync();
        await host.PumpUntilAsync(() => registryQueries.Count >= 2);
        registryQueries[^1].Refresh.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task Settings_operations_and_doctor_routes_load_their_surfaces()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        var settingsCalls = 0;
        var identityCalls = 0;
        api.GetSettings = _ =>
        {
            Interlocked.Increment(ref settingsCalls);
            return Task.FromResult(new SettingsSnapshot(
                [new SettingView("theme", "dark", "file", "system", "Theme selection", ["system", "dark"], "string")],
                Stamp.CatalogGeneration,
                Stamp.Revision)
            {
                DaemonEpoch = Stamp.DaemonEpoch,
            });
        };
        api.GetLocalIdentity = _ =>
        {
            Interlocked.Increment(ref identityCalls);
            return Task.FromResult<LocalIdentity?>(new LocalIdentity("local-1", "Player", WorkspaceTestData.At, WorkspaceTestData.At));
        };
        var operationSummary = new OperationSummary(
            "op-route",
            "Route operation",
            "account.login",
            OperationStatus.Running,
            0.5,
            "stage",
            WorkspaceTestData.At,
            null,
            0);
        api.QueryOperations = (_, _) => Task.FromResult(
            WorkspaceTestData.Page([operationSummary], null, Stamp));
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            string.Equals(id, operationSummary.OperationId, StringComparison.Ordinal) ? operationSummary : null);
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        var doctorCalls = 0;
        api.GetDoctorReport = _ =>
        {
            Interlocked.Increment(ref doctorCalls);
            return Task.FromResult(new DoctorReport(
                [
                    new DoctorDiagnostic(DoctorArea.ProductState, "probe", "product.state.ok", DoctorSeverity.Information, null, DoctorRepairDisposition.None)
                    {
                        Message = "info finding",
                    },
                    new DoctorDiagnostic(DoctorArea.StorageCapacity, "probe", "storage.warning", DoctorSeverity.Warning, "free-space", DoctorRepairDisposition.None)
                    {
                        Message = "warning finding",
                    },
                    new DoctorDiagnostic(DoctorArea.EffectJournal, "probe", "journal.error", DoctorSeverity.Error, "recover", DoctorRepairDisposition.ExplicitRecovery)
                    {
                        Message = "error finding",
                    },
                ],
                Truncated: true));
        };

        await using var host = await UiTestHost.CreateAsync(api);
        host.ConfigureShellRoutes();

        host.ViewModel.NavigateSettingsCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastSettingsActivation,
            () => host.ViewModel.IsSettingsActive && host.ViewModel.Settings.HasLoaded);
        host.ViewModel.Settings.Settings.Should().ContainSingle(item => item.Key == "theme" && item.Value == "dark");
        host.ViewModel.Settings.HasIdentity.Should().BeTrue();
        host.ViewModel.Settings.IdentityId.Should().Be("local-1");
        host.ViewModel.Settings.IdentityDisplayName.Should().Be("Player");
        settingsCalls.Should().Be(1);
        identityCalls.Should().Be(1);
        await host.ViewModel.Settings.RefreshCommand.ExecuteAsync();
        await host.PumpUntilAsync(() => settingsCalls == 2 && identityCalls == 2);

        host.ViewModel.NavigateOperationsCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastOperationsActivation,
            () => host.ViewModel.IsOperationsActive
                && host.ViewModel.Operations.HasLoaded
                && host.ViewModel.Operations.Operations.Count == 1);
        await host.PumpUntilAsync(() => host.ViewModel.OperationDock.Items.Any(item => item.OperationId == "op-route"));
        host.ViewModel.Operations.Operations[0].Title.Should().Be("Route operation");
        host.ViewModel.Operations.Operations[0].FractionText.Should().Be("50%");

        host.ViewModel.NavigateDiagnosticsCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastDiagnosticsActivation,
            () => host.ViewModel.IsDiagnosticsActive
                && host.ViewModel.Doctor.HasLoaded
                && host.ViewModel.Doctor.Errors.Count == 1
                && host.ViewModel.Doctor.Warnings.Count == 1
                && host.ViewModel.Doctor.Info.Count == 1);
        host.ViewModel.Doctor.IsHealthy.Should().BeFalse();
        host.ViewModel.Doctor.Truncated.Should().BeTrue();
        host.ViewModel.Doctor.Summary.Should().Contain("Blocking findings");
        host.ViewModel.Doctor.Errors[0].Code.Should().Be("journal.error");
        doctorCalls.Should().Be(1);

        await host.ViewModel.Doctor.RefreshCommand.ExecuteAsync();
        await host.PumpUntilAsync(() => doctorCalls == 2);
        api.GetDoctorReport = _ => throw new ApiException(new ApiError("doctor.failed", "inspection failed"));
        await host.ViewModel.Doctor.RefreshAsync();
        await host.PumpUntilAsync(() => host.ViewModel.Doctor.Error is not null);
        host.ViewModel.Doctor.Error!.Code.Should().Be("doctor.failed");
        host.ViewModel.Doctor.Errors.Should().ContainSingle(item => item.Code == "journal.error");
    }
}
