using Avalonia.Headless.XUnit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Composition;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Core.Session;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class CompositionTests
{
    [Fact]
    public async Task Packaged_composition_uses_single_real_daemon_client_and_missing_rl_is_unavailable()
    {
        using var temp = new TempDirectory();
        var missingLauncher = Path.Combine(temp.Path, "missing-rl");
        var composition = DesktopComposition.CreateDefault(
            ["--profile", temp.Path],
            new DesktopCompositionOptions
            {
                PreferencesPath = temp.File("desktop.json"),
                BundledLauncherPath = missingLauncher,
                AutoStart = true,
            });

        await using (composition)
        {
            composition.IsTestComposition.Should().BeFalse();
            composition.Client.Should().NotBeNull();
            composition.Api.Should().BeSameAs(composition.Client);
            composition.Control.Should().BeSameAs(composition.Client);
            composition.EndpointPaths.RuntimeRoot.Should().StartWith(Path.GetFullPath(temp.Path));

            composition.Services.GetRequiredService<DaemonClient>().Should().BeSameAs(composition.Client);
            composition.Services.GetRequiredService<IApplicationApi>().Should().BeSameAs(composition.Client);
            composition.Services.GetRequiredService<IDaemonControl>().Should().BeSameAs(composition.Client);

            var options = composition.ClientOptions!;
            options.ClientId.Should().Be("rook.desktop");
            options.ModuleContractVersion.Should().Be(
                ModuleContract.Version.ToString(System.Globalization.CultureInfo.InvariantCulture));
            options.Launcher.Should().BeNull("a missing bundled rl must not produce a fake launcher");
            options.AutoStart.Should().BeFalse();
            options.RequiredCapabilities.Should().HaveFlag(DaemonCapabilities.Queries);
            options.RequiredCapabilities.Should().HaveFlag(DaemonCapabilities.Plans);
            options.RequiredCapabilities.Should().HaveFlag(DaemonCapabilities.Operations);
            options.RequiredCapabilities.Should().HaveFlag(DaemonCapabilities.Prompts);
            options.RequiredCapabilities.Should().HaveFlag(DaemonCapabilities.Cancel);
            options.RequiredCapabilities.Should().HaveFlag(DaemonCapabilities.StateWatch);
            options.RequiredCapabilities.Should().HaveFlag(DaemonCapabilities.OperationWatch);
            options.RequiredCapabilities.Should().HaveFlag(DaemonCapabilities.DaemonControl);
            options.RequiredCapabilities.Should().HaveFlag(DaemonCapabilities.Reload);
            options.RequiredCapabilities.Should().HaveFlag(DaemonCapabilities.Drain);
            options.RequiredCapabilities.Should().HaveFlag(DaemonCapabilities.Diagnostics);
            options.RequiredCapabilities.Should().NotHaveFlag(DaemonCapabilities.ModuleOperations);
            options.RequiredCapabilities.Should().NotHaveFlag(DaemonCapabilities.ScheduledOperations);

            await composition.InitializeAsync();
            composition.IsInitialized.Should().BeTrue();
            composition.Session.State.Should().Be(DaemonConnectionState.Unavailable);
            composition.Session.Error.Should().NotBeNull();
            composition.Session.Error!.Code.Should().Be(DaemonErrorCodes.Unavailable);
            composition.Shell.Should().NotBeNull();
            composition.Shell!.ConnectionState.Should().Be(DaemonConnectionState.Unavailable);
            composition.Shell.ConnectionError!.Code.Should().Be(DaemonErrorCodes.Unavailable);

            var start = await composition.Session.StartAsync().TimeoutAsync();
            start.Should().Be(DaemonConnectionState.Unavailable);
            composition.Session.Error.Should().NotBeNull();
            composition.Session.Error!.Code.Should().Be(DaemonErrorCodes.Unavailable);
        }
    }

    [Fact]
    public async Task Default_composition_refuses_injected_fake_api()
    {
        using var temp = new TempDirectory();
        var api = new ScriptedApplicationApi();
        var control = new FakeDaemonControl();
        var create = () => DesktopComposition.CreateDefault(
            ["--profile", temp.Path],
            new DesktopCompositionOptions
            {
                PreferencesPath = temp.File("desktop.json"),
                ApplicationApi = api,
                DaemonControl = control,
            });

        create.Should().Throw<InvalidOperationException>();
        await Task.CompletedTask;
    }

    [Fact]
    public void External_links_allow_only_http_and_https()
    {
        Rook.Desktop.App.Platform.ExternalLinkService.IsAllowed("https://example.com/docs").Should().BeTrue();
        Rook.Desktop.App.Platform.ExternalLinkService.IsAllowed("http://example.com").Should().BeTrue();
        Rook.Desktop.App.Platform.ExternalLinkService.IsAllowed("file:///etc/passwd").Should().BeFalse();
        Rook.Desktop.App.Platform.ExternalLinkService.IsAllowed("javascript:alert(1)").Should().BeFalse();
        Rook.Desktop.App.Platform.ExternalLinkService.IsAllowed("relative/path").Should().BeFalse();
        Rook.Desktop.App.Platform.ExternalLinkService.IsAllowed(null).Should().BeFalse();
    }

    [Fact]
    public void Malformed_startup_arguments_are_routed_to_typed_startup_failure()
    {
        var composition = Rook.Desktop.App.App.TryCreateComposition(["--profile"], out var failure);

        composition.Should().BeNull();
        failure.Should().NotBeNull();
        failure!.Code.Should().Be(ApiErrorCodes.Failed);
        failure.Message.Should().Contain("--profile");
    }

    [AvaloniaFact]
    public async Task Shutdown_cancels_pending_startup_initialization_without_ui_context_deadlock()
    {
        using var temp = new TempDirectory();
        var api = new ScriptedApplicationApi();
        var control = new FakeDaemonControl();
        var statusRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        control.GetStatus = async ct =>
        {
            statusRequested.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
            return TestStatus.Running(moduleContractVersion: "5");
        };
        var composition = DesktopComposition.CreateForTests(api, control, new DesktopCompositionOptions
        {
            PreferencesPath = temp.File("startup-close.json"),
        });
        var cts = new CancellationTokenSource();
        var initialization = composition.InitializeAsync(cts.Token);
        await statusRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Rook.Desktop.App.App.RegisterStartupForTests(composition, initialization, cts);
        try
        {
            // Program.Main blocks the UI thread after the classic lifetime exits.
            var shutdown = Rook.Desktop.App.App.DisposeCompositionAsync();
            shutdown.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue(
                "cancelled startup initialization must finish without waiting for UI dispatcher work");
        }
        finally
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            await composition.DisposeAsync();
            cts.Dispose();
        }
    }

    [Fact]
    public void Startup_parser_recognizes_only_profile_and_root()
    {
        var parsed = DesktopStartupOptions.Parse(
            ["--profile", "/tmp/profile", "--root=/tmp/portable", "--ignored", "value"]);
        parsed.ProfileRoot.Should().Be("/tmp/profile");
        parsed.PortableRoot.Should().Be("/tmp/portable");
        var empty = DesktopStartupOptions.Parse([]);
        empty.ProfileRoot.Should().BeNull();
        empty.PortableRoot.Should().BeNull();
    }
}
