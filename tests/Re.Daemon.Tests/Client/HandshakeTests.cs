using System.Collections.Concurrent;
using System.Text;
using FluentAssertions;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Daemon.Tests.Protocol;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Client;

public sealed class HandshakeTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static ConsentGrant WriteGrant => new(Granted: [EffectKind.Write]);

    [Fact]
    public async Task Handshake_sends_identity_and_accepts_compatible_daemon()
    {
        await using var daemon = new TestDaemon();
        daemon.CallHandler = (connection, call, correlation, ct) =>
            call is GetSettingsCall
                ? connection.SendReplyAsync(correlation, ClientTestData.SettingsReply(), ct)
                : Task.CompletedTask;
        await using var client = new DaemonClient(daemon.CreateOptions() with
        {
            ClientId = "test-client",
            ClientVersion = "9.9.9",
            RequiredCapabilities = DaemonCapabilities.Queries | DaemonCapabilities.Operations,
        });

        var settings = await client.GetSettingsAsync().WaitAsync(Timeout);

        settings.CatalogGeneration.Should().Be("catalog-1");
        var hello = daemon.Hellos.Should().ContainSingle().Subject;
        hello.Token.Should().BeEmpty("the raw bearer token must never cross the handshake");
        hello.ClientNonce.Should().HaveLength(DaemonHandshake.NonceHexLength);
        DaemonHandshake.VerifyClientProof(
            TestDaemon.TestToken,
            hello.ClientNonce,
            hello.ClientProof).Should().BeTrue();
        hello.ClientId.Should().Be("test-client");
        hello.ClientVersion.Should().Be("9.9.9");
        hello.WireVersion.Should().Be(DaemonWire.WireVersion);
        hello.ApiMajor.Should().Be(ApplicationApiVersion.Major);
        hello.ApiMinor.Should().Be(ApplicationApiVersion.Minor);
        hello.ModuleContractVersion.Should().Be("4");
        hello.RequiredCapabilities.Should().Be(
            DaemonCapabilities.Queries | DaemonCapabilities.Operations);
        hello.ExpectedCatalogGeneration.Should().BeNull();
        hello.ExpectedCatalogDigest.Should().BeNull();
        hello.ExpectedTrustMode.Should().BeNull();
        hello.ResumeDaemonEpoch.Should().BeNull();
    }

    [Fact]
    public async Task Handshake_rejects_a_server_that_cannot_prove_the_token()
    {
        await using var daemon = new TestDaemon();
        daemon.HelloResponseFactory = hello =>
            daemon.BuildHelloResponse(hello) with { ServerProof = new string('0', 64) };
        await using var client = daemon.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingsAsync().WaitAsync(Timeout));

        error.Error.Code.Should().Be(DaemonErrorCodes.Unauthorized);
        error.Message.Should().NotContain(TestDaemon.TestToken);
        var status = await client.GetStatusAsync().WaitAsync(Timeout);
        status.Listening.Should().BeTrue();
        status.IncompatibleReason.Should().Be(DaemonErrorCodes.Unauthorized);
    }

    [Fact]
    public async Task Handshake_maps_unauthorized_error_without_leaking_the_token()
    {
        await using var daemon = new TestDaemon
        {
            ExpectedToken = new string('b', 64),
        };
        await using var client = daemon.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingsAsync().WaitAsync(Timeout));

        error.Error.Code.Should().Be(DaemonErrorCodes.Unauthorized);
        error.Message.Should().NotContain(TestDaemon.TestToken);
        error.Message.Should().NotContain(new string('b', 64));
        error.Error.Details.Should().BeNull();

        var status = await client.GetStatusAsync().WaitAsync(Timeout);
        status.Listening.Should().BeTrue();
        status.Compatible.Should().BeFalse();
        status.IncompatibleReason.Should().Be(DaemonErrorCodes.Unauthorized);
        status.Snapshot.Should().BeNull();
    }

    [Fact]
    public async Task Handshake_rejects_wire_version_mismatch()
    {
        await using var daemon = new TestDaemon();
        daemon.HelloResponseFactory = hello =>
            daemon.BuildHelloResponse(hello) with { WireVersion = 2 };
        await using var client = daemon.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingsAsync().WaitAsync(Timeout));

        error.Error.Code.Should().Be(DaemonErrorCodes.ProtocolMismatch);
        error.Error.Details.Should().ContainKey("actual").WhoseValue.Should().Be("2");

        var status = await client.GetStatusAsync().WaitAsync(Timeout);
        status.Listening.Should().BeTrue();
        status.IncompatibleReason.Should().Be(DaemonErrorCodes.ProtocolMismatch);
    }

    [Fact]
    public async Task Handshake_rejects_api_major_mismatch()
    {
        await using var daemon = new TestDaemon();
        var invalidMajor = ApplicationApiVersion.Major + 1;
        daemon.HelloResponseFactory = hello =>
            daemon.BuildHelloResponse(hello) with { ApiMajor = invalidMajor };
        await using var client = daemon.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingsAsync().WaitAsync(Timeout));

        error.Error.Code.Should().Be(DaemonErrorCodes.ApiIncompatible);
        error.Error.Details.Should().ContainKey("actual")
            .WhoseValue.Should().Be(invalidMajor.ToString());
    }

    [Fact]
    public async Task Handshake_rejects_module_contract_mismatch()
    {
        await using var daemon = new TestDaemon();
        daemon.HelloResponseFactory = hello =>
            daemon.BuildHelloResponse(hello) with { ModuleContractVersion = "3" };
        await using var client = daemon.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingsAsync().WaitAsync(Timeout));

        error.Error.Code.Should().Be(DaemonErrorCodes.ModuleContractMismatch);
        error.Error.Details.Should().ContainKey("expected").WhoseValue.Should().Be("4");
        error.Error.Details.Should().ContainKey("actual").WhoseValue.Should().Be("3");
    }

    [Fact]
    public async Task Handshake_rejects_old_daemon_without_diagnostics_capability()
    {
        await using var daemon = new TestDaemon
        {
            Capabilities = DaemonCapabilities.Queries | DaemonCapabilities.Operations,
        };
        var options = daemon.CreateOptions() with
        {
            RequiredCapabilities = DaemonCapabilities.Diagnostics,
        };
        await using var client = new DaemonClient(options);

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingsAsync().WaitAsync(Timeout));

        error.Error.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);
        error.Error.Details.Should().ContainKey("unsupported");
        error.Error.Details!["unsupported"].Should().Contain("Diagnostics");
    }

    [Fact]
    public async Task Handshake_rejects_missing_required_capabilities()
    {
        await using var daemon = new TestDaemon
        {
            Capabilities = DaemonCapabilities.Queries,
        };
        var options = daemon.CreateOptions() with
        {
            RequiredCapabilities = DaemonCapabilities.Queries | DaemonCapabilities.Operations,
        };
        await using var client = new DaemonClient(options);

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingsAsync().WaitAsync(Timeout));

        error.Error.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);
        error.Error.Details.Should().ContainKey("unsupported");
        error.Error.Details!["unsupported"].Should().Contain("Operations");
    }

    [Fact]
    public async Task Optional_surface_install_refusal_leaves_old_daemon_data_surfaces_usable()
    {
        await using var daemon = new TestDaemon
        {
            Capabilities = DaemonCapabilities.Queries | DaemonCapabilities.Surfaces,
        };
        var surface = ProtocolTestData.Surface();
        var overview = new OverviewSnapshot(
            [],
            null,
            null,
            "catalog-1",
            1,
            ClientTestData.At,
            [])
        {
            Surfaces = [surface],
        };
        daemon.CallHandler = (connection, call, correlation, ct) =>
            call is GetOverviewCall
                ? connection.SendReplyAsync(correlation, new OverviewReply(overview), ct)
                : Task.CompletedTask;
        await using var client = daemon.CreateClient();
        var request = new SurfaceInstallRequest(
            surface.Id, surface.Sections[0].Items[0].Id, new string('b', 128));
        ISurfaceInstallApi installApi = client;

        var snapshot = await client.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: false, IncludeStats: false)
            {
                IncludeSurfaces = true,
            }).WaitAsync(Timeout);
        snapshot.Surfaces.Should().ContainSingle(item => item.Id == surface.Id);

        var planError = await ClientTestData.CaptureApiExceptionAsync(
            () => installApi.PlanSurfaceInstallAsync(request).WaitAsync(Timeout));
        planError.Error.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);
        var installError = await ClientTestData.CaptureApiExceptionAsync(
            () => installApi.InstallSurfacePackageAsync(
                request, WriteGrant, "key-old-daemon").WaitAsync(Timeout));
        installError.Error.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);
        daemon.Calls.Should().ContainSingle(call => call is GetOverviewCall);
    }

    [Fact]
    public async Task Removal_is_refused_before_sending_to_daemon_without_remove_capability()
    {
        await using var daemon = new TestDaemon
        {
            Capabilities = DaemonCapabilities.Queries
                | DaemonCapabilities.Plans
                | DaemonCapabilities.Surfaces
                | DaemonCapabilities.SurfaceInstall,
            ApiMinor = DaemonHandshake.SurfaceRemovalApiMinor - 1,
        };
        var surface = ProtocolTestData.Surface();
        var itemId = surface.Sections[0].Items[0].Id;
        var revision = new string('b', 128);
        var plan = new EffectPlanView(
            "surface.install:planned",
            "hash",
            CanApply: true,
            [new Effect(EffectKind.Write, $"surface:{surface.Id}/item:{itemId}")],
            [EffectKind.Write],
            []);
        daemon.CallHandler = (connection, call, correlation, ct) =>
            call is PlanSurfaceInstallCall planCall && !planCall.Request.Remove
                ? connection.SendReplyAsync(correlation, new EffectPlanReply(plan), ct)
                : Task.CompletedTask;
        await using var client = daemon.CreateClient();
        ISurfaceInstallApi installApi = client;
        var installRequest = new SurfaceInstallRequest(surface.Id, itemId, revision);
        var removeRequest = installRequest with { Remove = true };

        var installPlan = await installApi.PlanSurfaceInstallAsync(installRequest).WaitAsync(Timeout);
        installPlan.Should().BeEquivalentTo(plan);

        var planError = await ClientTestData.CaptureApiExceptionAsync(
            () => installApi.PlanSurfaceInstallAsync(removeRequest).WaitAsync(Timeout));
        planError.Error.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);
        planError.Error.Details.Should().ContainKey("capability").WhoseValue
            .Should().Be(nameof(DaemonCapabilities.SurfaceRemove));

        var deleteGrant = new ConsentGrant(Granted: [EffectKind.Delete]);
        var installError = await ClientTestData.CaptureApiExceptionAsync(
            () => installApi.InstallSurfacePackageAsync(
                removeRequest, deleteGrant, "key-remove-old-daemon").WaitAsync(Timeout));
        installError.Error.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);
        installError.Error.Details.Should().ContainKey("capability").WhoseValue
            .Should().Be(nameof(DaemonCapabilities.SurfaceRemove));

        daemon.Calls.Should().ContainSingle(call =>
            call is PlanSurfaceInstallCall
            && !((PlanSurfaceInstallCall)call).Request.Remove);
    }

    [Fact]
    public async Task Surface_form_calls_are_refused_before_sending_without_form_capability()
    {
        await using var daemon = new TestDaemon
        {
            Capabilities = DaemonCapabilities.Queries
                | DaemonCapabilities.Plans
                | DaemonCapabilities.Operations
                | DaemonCapabilities.Surfaces
                | DaemonCapabilities.SurfaceInstall
                | DaemonCapabilities.SurfaceRemove,
        };
        await using var client = daemon.CreateClient();
        ISurfaceFormApi formApi = client;
        var request = ProtocolTestData.SurfaceForm();

        var planError = await ClientTestData.CaptureApiExceptionAsync(
            () => formApi.PlanSurfaceFormAsync(request).WaitAsync(Timeout));
        planError.Error.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);
        planError.Error.Details.Should().ContainKey("capability").WhoseValue
            .Should().Be(nameof(DaemonCapabilities.SurfaceForm));

        var submitError = await ClientTestData.CaptureApiExceptionAsync(
            () => formApi.SubmitSurfaceFormAsync(
                request, WriteGrant, "key-form-old-daemon").WaitAsync(Timeout));
        submitError.Error.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);
        submitError.Error.Details.Should().ContainKey("capability").WhoseValue
            .Should().Be(nameof(DaemonCapabilities.SurfaceForm));
        daemon.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Surface_form_calls_are_refused_before_sending_below_form_api_minor()
    {
        await using var daemon = new TestDaemon
        {
            Capabilities = DaemonCapabilities.Queries
                | DaemonCapabilities.Plans
                | DaemonCapabilities.Operations
                | DaemonCapabilities.SurfaceForm,
            ApiMinor = DaemonHandshake.SurfaceFormApiMinor - 1,
        };
        await using var client = daemon.CreateClient();
        ISurfaceFormApi formApi = client;
        var request = ProtocolTestData.SurfaceForm();

        var planError = await ClientTestData.CaptureApiExceptionAsync(
            () => formApi.PlanSurfaceFormAsync(request).WaitAsync(Timeout));
        planError.Error.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);
        planError.Error.Details.Should().ContainKey("negotiatedApiMinor").WhoseValue
            .Should().Be((DaemonHandshake.SurfaceFormApiMinor - 1)
                .ToString(System.Globalization.CultureInfo.InvariantCulture));

        var submitError = await ClientTestData.CaptureApiExceptionAsync(
            () => formApi.SubmitSurfaceFormAsync(
                request, WriteGrant, "key-form-old-minor").WaitAsync(Timeout));
        submitError.Error.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);
        daemon.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Surface_exchange_calls_are_refused_before_sending_without_exchange_capability()
    {
        await using var daemon = new TestDaemon
        {
            Capabilities = DaemonCapabilities.Queries
                | DaemonCapabilities.Plans
                | DaemonCapabilities.Operations
                | DaemonCapabilities.Surfaces
                | DaemonCapabilities.SurfaceInstall
                | DaemonCapabilities.SurfaceRemove
                | DaemonCapabilities.SurfaceForm,
        };
        await using var client = daemon.CreateClient();
        ISurfaceExchangeApi exchangeApi = client;
        var request = ProtocolTestData.SurfaceExchange();

        var planError = await ClientTestData.CaptureApiExceptionAsync(
            () => exchangeApi.PlanSurfaceExchangeAsync(request).WaitAsync(Timeout));
        planError.Error.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);
        planError.Error.Details.Should().ContainKey("capability").WhoseValue
            .Should().Be(nameof(DaemonCapabilities.SurfaceExchange));

        var directError = await ClientTestData.CaptureApiExceptionAsync(
            () => exchangeApi.ExchangeSurfaceAsync(request).WaitAsync(Timeout));
        directError.Error.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);

        var submitError = await ClientTestData.CaptureApiExceptionAsync(
            () => exchangeApi.SubmitSurfaceExchangeAsync(
                request, WriteGrant).WaitAsync(Timeout));
        submitError.Error.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);
        daemon.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Surface_exchange_calls_are_refused_before_sending_below_exchange_api_minor()
    {
        await using var daemon = new TestDaemon
        {
            Capabilities = DaemonCapabilities.Queries
                | DaemonCapabilities.Plans
                | DaemonCapabilities.Operations
                | DaemonCapabilities.SurfaceExchange,
            ApiMinor = DaemonHandshake.SurfaceExchangeApiMinor - 1,
        };
        await using var client = daemon.CreateClient();
        ISurfaceExchangeApi exchangeApi = client;
        var request = ProtocolTestData.SurfaceExchange();

        var planError = await ClientTestData.CaptureApiExceptionAsync(
            () => exchangeApi.PlanSurfaceExchangeAsync(request).WaitAsync(Timeout));
        planError.Error.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);
        planError.Error.Details.Should().ContainKey("negotiatedApiMinor").WhoseValue
            .Should().Be((DaemonHandshake.SurfaceExchangeApiMinor - 1)
                .ToString(System.Globalization.CultureInfo.InvariantCulture));

        var directError = await ClientTestData.CaptureApiExceptionAsync(
            () => exchangeApi.ExchangeSurfaceAsync(request).WaitAsync(Timeout));
        directError.Error.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);

        var submitError = await ClientTestData.CaptureApiExceptionAsync(
            () => exchangeApi.SubmitSurfaceExchangeAsync(
                request, WriteGrant).WaitAsync(Timeout));
        submitError.Error.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);
        daemon.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Handshake_rejects_unexpected_minor_negotiation()
    {
        await using var daemon = new TestDaemon();
        var invalidMinor = ApplicationApiVersion.Minor + 1;
        daemon.HelloResponseFactory = hello =>
            daemon.BuildHelloResponse(hello) with { NegotiatedApiMinor = invalidMinor };
        await using var client = daemon.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingsAsync().WaitAsync(Timeout));

        error.Error.Code.Should().Be(DaemonErrorCodes.ProtocolMismatch);
        error.Error.Details.Should().ContainKey("actual").WhoseValue.Should().Be(
            invalidMinor.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Handshake_maps_typed_error_frame_from_server()
    {
        await using var daemon = new TestDaemon();
        daemon.HelloInterceptor = async (connection, hello, ct) =>
        {
            await connection.SendErrorAndCloseAsync(
                0,
                new ApiError(
                    DaemonErrorCodes.ProtocolMismatch,
                    "The wire version is not supported.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["expected"] = "1",
                        ["actual"] = "2",
                    }),
                ct);
        };
        await using var client = daemon.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingsAsync().WaitAsync(Timeout));

        error.Error.Code.Should().Be(DaemonErrorCodes.ProtocolMismatch);
        error.Message.Should().Be("The wire version is not supported.");
        error.Error.Details!["actual"].Should().Be("2");

        var status = await client.GetStatusAsync().WaitAsync(Timeout);
        status.Listening.Should().BeTrue();
        status.IncompatibleReason.Should().Be(DaemonErrorCodes.ProtocolMismatch);
    }

    [Fact]
    public async Task Handshake_maps_old_json_lines_to_restart_required()
    {
        await using var daemon = new TestDaemon();
        daemon.HelloInterceptor = async (connection, hello, ct) =>
        {
            await connection.WriteRawAsync(
                Encoding.UTF8.GetBytes("{\"type\":\"hello\",\"ok\":true}\n"), ct);
            connection.Close();
        };
        await using var client = daemon.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingsAsync().WaitAsync(Timeout));

        error.Error.Code.Should().Be(DaemonErrorCodes.RestartRequired);
        error.Message.Should().Be(
            "The running daemon speaks a pre-typed protocol; stop/restart it.");

        var status = await client.GetStatusAsync().WaitAsync(Timeout);
        status.Listening.Should().BeTrue();
        status.IncompatibleReason.Should().Be(DaemonErrorCodes.RestartRequired);
    }

    [Fact]
    public async Task Handshake_maps_eof_and_truncated_header_to_restart_required()
    {
        foreach (var bytes in new[] { Array.Empty<byte>(), Encoding.ASCII.GetBytes("RKD") })
        {
            await using var daemon = new TestDaemon();
            daemon.HelloInterceptor = async (connection, hello, ct) =>
            {
                if (bytes.Length > 0)
                    await connection.WriteRawAsync(bytes, ct);
                connection.Close();
            };
            await using var client = daemon.CreateClient();

            var error = await ClientTestData.CaptureApiExceptionAsync(
                () => client.GetSettingsAsync().WaitAsync(Timeout));

            error.Error.Code.Should().Be(DaemonErrorCodes.RestartRequired);
        }
    }

    [Fact]
    public async Task Handshake_timeout_maps_to_typed_unavailable_and_status_reports_connected()
    {
        await using var daemon = new TestDaemon();
        daemon.HelloInterceptor = async (connection, hello, ct) =>
            await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, ct);
        var options = daemon.CreateOptions() with
        {
            HandshakeTimeout = TimeSpan.FromMilliseconds(100),
        };
        await using var client = new DaemonClient(options);

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingsAsync().WaitAsync(Timeout));

        error.Error.Code.Should().Be(DaemonErrorCodes.Unavailable);
        error.Message.Should().Contain("handshake");

        var status = await client.GetStatusAsync().WaitAsync(Timeout);
        status.Listening.Should().BeTrue();
        status.IncompatibleReason.Should().Be(DaemonErrorCodes.Unavailable);
    }

    [Fact]
    public async Task Expected_catalog_mismatch_sets_resync_and_blocks_mutations_until_acknowledged()
    {
        await using var daemon = new TestDaemon();
        daemon.CallHandler = (connection, call, correlation, ct) => call switch
        {
            GetSettingsCall => connection.SendReplyAsync(
                correlation, ClientTestData.SettingsReply(), ct),
            SetSettingCall set => connection.SendReplyAsync(
                correlation, ClientTestData.SettingReply(set.Key, set.Value), ct),
            _ => Task.CompletedTask,
        };
        var options = daemon.CreateOptions() with
        {
            ExpectedCatalogGeneration = "catalog-old",
            ExpectedCatalogDigest = "digest-old",
            ExpectedTrustMode = "strict",
        };
        await using var client = new DaemonClient(options);

        await client.GetSettingsAsync().WaitAsync(Timeout);
        client.RequiresResync.Should().BeTrue();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.SetSettingAsync("theme", "light", WriteGrant));
        error.Error.Code.Should().Be(DaemonErrorCodes.ReloadRequired);
        error.Error.Details.Should().ContainKey("expectedCatalogGeneration")
            .WhoseValue.Should().Be("catalog-old");
        error.Error.Details.Should().ContainKey("actualCatalogGeneration")
            .WhoseValue.Should().Be("catalog-1");
        error.Error.Details.Should().ContainKey("expectedTrustMode").WhoseValue.Should().Be("strict");
        error.Error.Details.Should().ContainKey("actualTrustMode").WhoseValue.Should().Be("permissive");

        // Reads remain available against the fresh server identity.
        var settings = await client.GetSettingsAsync().WaitAsync(Timeout);
        settings.CatalogGeneration.Should().Be("catalog-1");

        client.AcknowledgeResync();
        client.RequiresResync.Should().BeFalse();
        var view = await client.SetSettingAsync("theme", "light", WriteGrant).WaitAsync(Timeout);
        view.Value.Should().Be("light");
    }

    [Fact]
    public async Task Expected_catalog_mismatch_blocks_first_mutation_before_it_is_sent()
    {
        await using var daemon = new TestDaemon();
        daemon.CallHandler = (connection, call, correlation, ct) =>
            connection.SendReplyAsync(
                correlation, ClientTestData.SettingReply("theme", "light"), ct);
        var options = daemon.CreateOptions() with
        {
            ExpectedCatalogGeneration = "catalog-old",
        };
        await using var client = new DaemonClient(options);

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.SetSettingAsync("theme", "light", WriteGrant));

        error.Error.Code.Should().Be(DaemonErrorCodes.ReloadRequired);
        error.Error.Details!["expectedCatalogGeneration"].Should().Be("catalog-old");
        error.Error.Details!["actualCatalogGeneration"].Should().Be("catalog-1");
        daemon.Calls.Should().BeEmpty("the mutating call must not reach the daemon");
    }

    [Fact]
    public async Task Reconnect_handshake_resumes_epoch_and_expected_catalog_identity()
    {
        await using var daemon = new TestDaemon();
        daemon.CallHandler = (connection, call, correlation, ct) =>
            call is GetSettingsCall
                ? connection.SendReplyAsync(correlation, ClientTestData.SettingsReply(), ct)
                : Task.CompletedTask;
        await using var client = daemon.CreateClient();

        await client.GetSettingsAsync().WaitAsync(Timeout);
        daemon.CatalogGeneration = "catalog-2";
        daemon.CatalogDigest = "digest-2";
        daemon.Epoch = "epoch-2";
        daemon.StateRevision = 42;
        daemon.CloseAllConnections();

        var settings = await client.GetSettingsAsync().WaitAsync(Timeout);
        settings.CatalogGeneration.Should().Be("catalog-1");

        var hellos = daemon.Hellos;
        hellos.Should().HaveCount(2);
        hellos[1].ExpectedCatalogGeneration.Should().Be("catalog-1");
        hellos[1].ExpectedCatalogDigest.Should().Be("digest-1");
        hellos[1].ExpectedTrustMode.Should().Be("permissive");
        hellos[1].ResumeDaemonEpoch.Should().Be("epoch-1");
        client.RequiresResync.Should().BeTrue();
    }

    [Fact]
    public async Task Reload_reply_updates_reconnect_catalog_expectations_without_spurious_resync()
    {
        await using var daemon = new TestDaemon();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            switch (call)
            {
                case ReloadCall:
                    daemon.CatalogGeneration = "gen-2";
                    daemon.CatalogDigest = "digest-2";
                    await connection.SendReplyAsync(
                        correlation,
                        new ReloadReply(
                            "gen-2", "digest-2", "permissive", "4", ["mod"]),
                        ct);
                    break;
                case GetSettingsCall:
                    await connection.SendReplyAsync(
                        correlation, ClientTestData.SettingsReply(), ct);
                    break;
            }
        };
        await using var client = daemon.CreateClient();

        await client.GetSettingsAsync().WaitAsync(Timeout);
        var reload = await client.ReloadAsync().WaitAsync(Timeout);
        reload.CatalogGeneration.Should().Be("gen-2");

        daemon.CloseAllConnections();
        await client.GetSettingsAsync().WaitAsync(Timeout);

        var hellos = daemon.Hellos;
        hellos.Should().HaveCount(2);
        hellos[1].ExpectedCatalogGeneration.Should().Be("gen-2");
        hellos[1].ExpectedCatalogDigest.Should().Be("digest-2");
        client.RequiresResync.Should().BeFalse();
    }

    [Fact]
    public async Task Catalog_changed_event_updates_reconnect_catalog_expectations_without_spurious_resync()
    {
        await using var daemon = new TestDaemon();
        var watches = new ConcurrentQueue<WatchStateCall>();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            if (call is not WatchStateCall watch)
                return;
            watches.Enqueue(watch);
            var stream = connection.NextStreamId();
            await connection.OpenStreamAsync(correlation, stream, ct);
            if (connection.Id == 1)
            {
                daemon.CatalogGeneration = "gen-2";
                daemon.CatalogDigest = "digest-2";
                await connection.SendStateEventAsync(
                    stream,
                    new CatalogChangedEvent(
                        5,
                        ClientTestData.At,
                        "gen-2",
                        "digest-2",
                        "permissive",
                        "4",
                        ["mod"])
                    {
                        DaemonEpoch = "epoch-1",
                    },
                    ct);
                connection.Close();
                return;
            }
            await connection.SendStreamEndAsync(stream, ct);
        };
        await using var client = daemon.CreateClient();

        var events = new List<StateEvent>();
        await foreach (var evt in client.WatchStateAsync(
                           new StateCursor(0, "catalog-1", "epoch-1")))
        {
            events.Add(evt);
        }

        events.Should().ContainSingle().Which.Should().BeOfType<CatalogChangedEvent>();
        var calls = watches.ToArray();
        calls.Should().HaveCount(2);
        calls[1].Cursor.Should().Be(new StateCursor(5, "gen-2", "epoch-1"));
        var hellos = daemon.Hellos;
        hellos.Should().HaveCount(2);
        hellos[1].ExpectedCatalogGeneration.Should().Be("gen-2");
        hellos[1].ExpectedCatalogDigest.Should().Be("digest-2");
        client.RequiresResync.Should().BeFalse();
    }

    [Fact]
    public async Task Client_answers_daemon_ping_with_matching_pong()
    {
        await using var daemon = new TestDaemon();
        daemon.CallHandler = (connection, call, correlation, ct) =>
            call is GetSettingsCall
                ? connection.SendReplyAsync(correlation, ClientTestData.SettingsReply(), ct)
                : Task.CompletedTask;
        await using var client = daemon.CreateClient();
        await client.GetSettingsAsync().WaitAsync(Timeout);

        var connection = daemon.Connections.Should().ContainSingle().Subject;
        await connection.SendPingAsync(12345);
        var nonce = await connection.FirstPong.WaitAsync(Timeout);
        nonce.Should().Be(12345);
    }
}
