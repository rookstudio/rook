using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using FluentAssertions;
using Re.Application;
using Re.Application.Operations;
using Re.Daemon.Protocol;
using Re.LauncherHost;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Server;

public sealed class MalformedAndOversizeTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task Malformed_truncated_trailing_duplicate_and_oversize_calls_close_after_typed_error()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var paths = fixture.EndpointPaths;

        await ExpectErrorAsync(paths, 5, "{\"type\":", DaemonErrorCodes.FrameMalformed, 5);
        await ExpectErrorAsync(
            paths,
            6,
            "{\"type\":\"get-settings\"}{}",
            DaemonErrorCodes.FrameMalformed,
            6);
        await ExpectErrorAsync(
            paths,
            7,
            "{\"type\":\"get-settings\",\"type\":\"get-settings\"}",
            DaemonErrorCodes.FrameMalformed,
            7);
        await ExpectErrorAsync(
            paths, 8, "{\"query\":null}", DaemonErrorCodes.FrameMalformed, 8);
        await ExpectErrorAsync(
            paths,
            9,
            "{\"type\":\"get-settings\",\"extra\":1}tail",
            DaemonErrorCodes.FrameMalformed,
            9);

        var paddedControl = "{\"type\":\"status\",\"pad\":\""
            + new string('a', 70_000) + "\"}";
        await ExpectErrorAsync(
            paths, 12, paddedControl, DaemonErrorCodes.FrameTooLarge, 12);

        // A truncated body arrives after a valid header; half-closing the send side lets the
        // server still write the typed refusal before closing.
        await using (var raw = await RawDaemonClient.ConnectAsync(paths))
        {
            var header = new DaemonFrameHeader(DaemonFrameKind.Call, 10, 128);
            var headerBytes = new byte[DaemonFrameHeader.Size];
            header.Encode(headerBytes);
            await raw.WriteRawAsync([.. headerBytes, .. Encoding.UTF8.GetBytes("{\"type\":")]);
            raw.Socket.Shutdown(SocketShutdown.Send);
            var errorHeader = await raw.ReadHeaderAsync().WaitAsync(Timeout);
            errorHeader.Should().NotBeNull();
            errorHeader!.Value.Kind.Should().Be(DaemonFrameKind.Error);
            errorHeader.Value.CorrelationId.Should().Be(10);
            var error = await raw.ReadErrorAsync(errorHeader.Value);
            error.Code.Should().Be(DaemonErrorCodes.FrameMalformed);
            await AssertClosedAsync(raw);
        }

        // A Call header advertising more than the 1 MiB call budget is rejected from the header
        // alone before any body is read or allocated.
        await using (var raw = await RawDaemonClient.ConnectAsync(paths))
        {
            var headerBytes = new byte[DaemonFrameHeader.Size];
            "RKD1"u8.CopyTo(headerBytes);
            headerBytes[4] = (byte)DaemonWire.WireVersion;
            headerBytes[5] = (byte)DaemonFrameKind.Call;
            BinaryPrimitives.WriteUInt32LittleEndian(headerBytes.AsSpan(8, 4), 11);
            BinaryPrimitives.WriteUInt32LittleEndian(
                headerBytes.AsSpan(12, 4), (uint)(DaemonLimits.MaxCallFrameBytes + 1));
            await raw.WriteRawAsync(headerBytes);
            var errorHeader = await raw.ReadHeaderAsync().WaitAsync(Timeout);
            errorHeader.Should().NotBeNull();
            errorHeader!.Value.Kind.Should().Be(DaemonFrameKind.Error);
            errorHeader.Value.CorrelationId.Should().Be(0);
            var error = await raw.ReadErrorAsync(errorHeader.Value);
            error.Code.Should().Be(DaemonErrorCodes.FrameTooLarge);
            await AssertClosedAsync(raw);
        }

        // A disallowed frame kind after the handshake is a protocol mismatch.
        await using (var raw = await RawDaemonClient.ConnectAsync(paths))
        {
            await raw.WriteFrameAsync(
                DaemonFrameKind.Reply, 3, new OverviewReply(new OverviewSnapshot(
                    [], null, null, "g", 0, DateTimeOffset.UtcNow, [])));
            var header = await raw.ReadHeaderAsync().WaitAsync(Timeout);
            header.Should().NotBeNull();
            header!.Value.Kind.Should().Be(DaemonFrameKind.Error);
            header.Value.CorrelationId.Should().Be(0);
            var error = await raw.ReadErrorAsync(header.Value);
            error.Code.Should().Be(DaemonErrorCodes.ProtocolMismatch);
            await AssertClosedAsync(raw);
        }

        // The daemon still accepts a fresh healthy connection afterwards.
        await using var healthy = await RawDaemonClient.ConnectAsync(paths);
        healthy.Hello.Should().NotBeNull();
        (await healthy.CallAsync(100, new GetSettingsCall()).WaitAsync(Timeout))
            .Should().BeOfType<SettingsReply>();
    }

    [Fact]
    public async Task Error_and_outcome_envelopes_are_bounded_redacted_and_fit_protocol_budgets()
    {
        var hugeDetails = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["token"] = "secret-token-value",
        };
        for (var index = 0; index < 100; index++)
            hugeDetails["key" + index] = new string('v', 5000);
        var hugeDiagnostics = Enumerable.Range(0, 50)
            .Select(index => new ApiDiagnostic(
                $"diag.{index}",
                ApiSeverity.Error,
                new string('d', 5000),
                Hint: new string('h', 5000),
                Details: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["password"] = "super-secret",
                    ["detail"] = new string('x', 5000),
                }))
            .ToArray();
        var bounded = DaemonServerErrors.Bound(new ApiError(
            "test.error",
            new string('m', 10_000),
            hugeDetails,
            hugeDiagnostics));
        bounded.Message.Length.Should().BeLessThanOrEqualTo(1024);
        bounded.Details!.Count.Should().BeLessThanOrEqualTo(16);
        bounded.Diagnostics!.Count.Should().BeLessThanOrEqualTo(8);
        var errorFrame = DaemonWireWriter.Prepare(DaemonFrameKind.Error, 42, bounded);
        errorFrame.Body.Length.Should().BeLessThanOrEqualTo(DaemonLimits.MaxControlFrameBytes);
        Encoding.UTF8.GetString(errorFrame.Body).Should().NotContain("secret-token-value");
        Encoding.UTF8.GetString(errorFrame.Body).Should().NotContain("super-secret");
        var redacted = DaemonServerErrors.Bound(new ApiError(
            "test.redaction",
            "Authorization: Bearer abc.def token=xyz",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["token"] = "secret-token-value",
                ["safe"] = "token=xyz",
            }));
        redacted.Details!["token"].Should().Be("***");
        redacted.Details["safe"].Should().Be("token=***");
        redacted.Message.Should().NotContain("abc.def");
        redacted.Message.Should().NotContain("xyz");

        var target = ServerFixtureGame.Target();
        OperationResultContracts.TrySerialize(
            target, typeof(GameTarget), out var payload, out var serializeError)
            .Should().BeTrue();
        serializeError.Should().BeNull();
        var record = new OperationRecord
        {
            OperationId = "op_outcome_bounds",
            Status = OperationStatus.Succeeded,
            ResultContract = OperationResultContracts.For(typeof(GameTarget)),
            ResultPayload = payload,
            Diagnostics = hugeDiagnostics,
        };
        var reply = DaemonOutcomeMapper.ToReply(record);
        reply.Found.Should().BeTrue();
        reply.Value.Should().BeOfType<GameTargetValue>();
        reply.Diagnostics.Count.Should().BeLessThanOrEqualTo(8);
        var outcomeFrame = DaemonWireWriter.Prepare(DaemonFrameKind.Reply, 7, reply);
        outcomeFrame.Body.Length.Should()
            .BeLessThanOrEqualTo(DaemonLimits.MaxOperationOutcomeReplyBytes);

        // A stored canonical payload that could not fit even the widened outcome envelope
        // degrades to a typed unserializable error instead of producing an unsendable frame.
        var oversized = new OperationRecord
        {
            OperationId = "op_outcome_oversize",
            Status = OperationStatus.Succeeded,
            ResultContract = OperationResultContracts.For(typeof(string)),
            ResultPayload = "\"" + new string('a', 1_200_000) + "\"",
        };
        var degraded = DaemonOutcomeMapper.ToReply(oversized);
        degraded.Value.Should().BeNull();
        degraded.Error.Should().NotBeNull();
        degraded.Error!.Code.Should().Be(ApiErrorCodes.OperationResultUnserializable);
        var degradedFrame = DaemonWireWriter.Prepare(DaemonFrameKind.Reply, 8, degraded);
        degradedFrame.Body.Length.Should()
            .BeLessThanOrEqualTo(DaemonLimits.MaxOperationOutcomeReplyBytes);
    }

    [Fact]
    public async Task Max_populated_error_and_stream_error_frames_fit_the_control_budget()
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < 32; index++)
            details[$"detail-{index}"] = new string('v', 512);
        var actions = new List<NextAction>();
        for (var index = 0; index < 8; index++)
        {
            var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var parameter = 0; parameter < 8; parameter++)
                parameters[$"ap-{parameter}"] = new string('q', 128);
            actions.Add(new NextAction(
                "action." + new string('a', 120),
                Subject: new string('s', 256),
                OperationId: new string('o', 64),
                Parameters: parameters));
        }
        var diagnostics = new List<ApiDiagnostic>();
        for (var index = 0; index < 16; index++)
        {
            var diagnosticDetails = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var detail = 0; detail < 8; detail++)
                diagnosticDetails[$"dd-{detail}"] = new string('x', 256);
            diagnostics.Add(new ApiDiagnostic(
                "diag." + new string('c', 120),
                ApiSeverity.Error,
                new string('m', 512),
                Hint: new string('h', 256),
                Details: diagnosticDetails,
                Actions: actions,
                Path: new string('p', 256)));
        }
        var error = new ApiError(
            "test." + new string('e', 120),
            new string('M', 1024),
            details,
            diagnostics);

        var bounded = DaemonServerErrors.Bound(error);
        bounded.Message.Length.Should().Be(1024);
        bounded.Details!.Count.Should().Be(16);
        bounded.Diagnostics!.Count.Should().Be(8);
        bounded.Diagnostics.Should().AllSatisfy(diagnostic =>
        {
            diagnostic.Message.Length.Should().Be(512);
            diagnostic.Hint!.Length.Should().Be(256);
            diagnostic.Path!.Length.Should().Be(256);
            diagnostic.Details!.Count.Should().Be(4);
            diagnostic.Actions!.Count.Should().Be(4);
            diagnostic.Actions.Should().AllSatisfy(action =>
            {
                action.Subject!.Length.Should().Be(256);
                action.OperationId!.Length.Should().Be(64);
                action.Parameters!.Count.Should().Be(4);
            });
        });

        var errorFrame = DaemonWireWriter.Prepare(DaemonFrameKind.Error, 42, bounded);
        errorFrame.Body.Length.Should().BeLessThanOrEqualTo(DaemonLimits.MaxControlFrameBytes);
        var streamFrame = DaemonWireWriter.Prepare(
            DaemonFrameKind.StreamControl, 9, new StreamError(bounded));
        streamFrame.Body.Length.Should().BeLessThanOrEqualTo(DaemonLimits.MaxControlFrameBytes);

        using var wire = new MemoryStream();
        await wire.WriteAsync(errorFrame.Header);
        await wire.WriteAsync(errorFrame.Body);
        await wire.WriteAsync(streamFrame.Header);
        await wire.WriteAsync(streamFrame.Body);
        wire.Position = 0;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var errorHeader = await DaemonFrameCodec.ReadHeaderAsync(wire, cts.Token);
        errorHeader.Should().NotBeNull();
        errorHeader!.Value.Kind.Should().Be(DaemonFrameKind.Error);
        var decodedError = await DaemonFrameCodec.ReadBodyAsync(
            wire, errorHeader.Value, DaemonProtocolJsonContext.Default.ApiError, cts.Token);
        decodedError.Code.Should().Be(bounded.Code);
        decodedError.Message.Should().Be(bounded.Message);
        var streamHeader = await DaemonFrameCodec.ReadHeaderAsync(wire, cts.Token);
        streamHeader.Should().NotBeNull();
        streamHeader!.Value.Kind.Should().Be(DaemonFrameKind.StreamControl);
        var decodedControl = await DaemonFrameCodec.ReadBodyAsync(
            wire,
            streamHeader.Value,
            DaemonProtocolJsonContext.Default.DaemonStreamControl,
            cts.Token);
        decodedControl.Should().BeOfType<StreamError>().Which.Error.Code.Should().Be(bounded.Code);

        // JSON-escaping expansion must stay inside the same shared budget: control characters
        // serialize to six ASCII bytes each while the per-field caps count raw UTF-8 bytes.
        var escaped = DaemonServerErrors.Bound(new ApiError(
            "escaped.error",
            new string('\u0001', 1024),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [new string('\u0001', 128)] = new string('\u0001', 512),
            },
            diagnostics.Select(diagnostic => diagnostic with
            {
                Message = new string('\u0001', 512),
                Details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [new string('\u0001', 64)] = new string('\u0001', 256),
                },
                Actions =
                [
                    new NextAction(
                        new string('\u0001', 120),
                        Subject: new string('\u0001', 256),
                        OperationId: new string('\u0001', 64),
                        Parameters: new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            [new string('\u0001', 64)] = new string('\u0001', 128),
                        }),
                ],
            }).ToArray()));
        DaemonWireWriter.Prepare(DaemonFrameKind.Error, 43, escaped)
            .Body.Length.Should().BeLessThanOrEqualTo(DaemonLimits.MaxControlFrameBytes);
        DaemonWireWriter.Prepare(DaemonFrameKind.StreamControl, 10, new StreamError(escaped))
            .Body.Length.Should().BeLessThanOrEqualTo(DaemonLimits.MaxControlFrameBytes);
    }

    [Fact]
    public async Task Near_limit_terminal_result_roundtrips_within_the_outcome_envelope_headroom()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();
        const int Length = 1_048_500;
        var value = new string('a', Length);
        var handle = await fixture.Server!.Launcher.Generations.Current.StartOperationAsync<string>(
            "large-outcome-key",
            "large-outcome-fp",
            "Large outcome operation",
            "test.large-outcome",
            (_, _) => Task.FromResult(HostedOperationOutcome<string>.Success(value)));
        (await handle.WaitAsync().WaitAsync(Timeout)).Status.Should().Be(OperationStatus.Succeeded);

        var outcome = await client.GetOperationOutcomeAsync<string>(handle.OperationId)
            .WaitAsync(Timeout);
        outcome.Should().NotBeNull();
        outcome!.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Error.Should().BeNull();
        outcome.Value.Should().NotBeNull();
        outcome.Value!.Length.Should().Be(Length);
        outcome.Value.Should().Be(value);
        (await client.GetOperationAsync(handle.OperationId).WaitAsync(Timeout))!
            .ResultContract!.Id.Should().Be("re.application.result.string");
    }

    private static async Task ExpectErrorAsync(
        Re.Product.DaemonEndpointPathInfo paths,
        uint correlationId,
        string json,
        string code,
        uint expectedErrorCorrelation)
    {
        await using var raw = await RawDaemonClient.ConnectAsync(paths);
        raw.Hello.Should().NotBeNull();
        var body = Encoding.UTF8.GetBytes(json);
        var header = new DaemonFrameHeader(DaemonFrameKind.Call, correlationId, body.Length);
        var headerBytes = new byte[DaemonFrameHeader.Size];
        header.Encode(headerBytes);
        await raw.WriteRawAsync([.. headerBytes, .. body]);
        var errorHeader = await raw.ReadHeaderAsync().WaitAsync(Timeout);
        errorHeader.Should().NotBeNull();
        errorHeader!.Value.Kind.Should().Be(DaemonFrameKind.Error);
        errorHeader.Value.CorrelationId.Should().Be(expectedErrorCorrelation);
        var error = await raw.ReadErrorAsync(errorHeader.Value);
        error.Code.Should().Be(code);
        error.Message.Should().NotBeNullOrWhiteSpace();
        await AssertClosedAsync(raw);
    }

    private static async Task AssertClosedAsync(RawDaemonClient raw)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var header = await raw.ReadHeaderAsync(cts.Token);
            header.Should().BeNull();
        }
        catch (Exception exception) when (
            exception is IOException
                or SocketException
                or ObjectDisposedException
                or EndOfStreamException)
        {
        }
    }
}
