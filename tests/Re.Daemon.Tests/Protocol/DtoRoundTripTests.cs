using System.Collections;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using FluentAssertions;
using Re.Daemon.Protocol;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Protocol;

public sealed class DtoRoundTripTests
{
    [Fact]
    public async Task Every_daemon_call_roundtrips_with_its_stable_discriminator()
    {
        ProtocolTestData.Calls.Should().HaveCount(79, "73 API calls plus 6 control calls");
        ProtocolTestData.Calls.Select(entry => entry.Type).Should().OnlyHaveUniqueItems();
        ProtocolTestData.Calls.Select(entry => entry.Call.GetType()).Should().OnlyHaveUniqueItems();

        foreach (var (call, type) in ProtocolTestData.Calls)
        {
            var (frame, bodyBytes) = await RoundTripAsync(
                DaemonFrameKind.Call, 7, call, DaemonProtocolJsonContext.Default.DaemonCall);
            frame.Payload.GetType().Should().Be(call.GetType(), "call type for {0}", type);
            AssertCanonicalJson(bodyBytes, frame.Payload, DaemonProtocolJsonContext.Default.DaemonCall);
            frame.Header.CorrelationId.Should().Be(7);
            Encoding.UTF8.GetString(bodyBytes)
                .Should().Contain($"\"type\":\"{type}\"", "discriminator for {0}", type);
        }
    }

    [Fact]
    public async Task Every_daemon_reply_roundtrips_with_its_stable_discriminator()
    {
        ProtocolTestData.Replies.Should().HaveCount(47);
        ProtocolTestData.Replies.Select(entry => entry.Type).Should().OnlyHaveUniqueItems();
        ProtocolTestData.Replies.Select(entry => entry.Reply.GetType()).Should().OnlyHaveUniqueItems();

        foreach (var (reply, type) in ProtocolTestData.Replies)
        {
            var (frame, bodyBytes) = await RoundTripAsync(
                DaemonFrameKind.Reply, 9, reply, DaemonProtocolJsonContext.Default.DaemonReply);
            frame.Payload.GetType().Should().Be(reply.GetType(), "reply type for {0}", type);
            AssertCanonicalJson(bodyBytes, frame.Payload, DaemonProtocolJsonContext.Default.DaemonReply);
            frame.Header.CorrelationId.Should().Be(9);
            Encoding.UTF8.GetString(bodyBytes)
                .Should().Contain($"\"type\":\"{type}\"", "discriminator for {0}", type);
        }
    }

    [Fact]
    public async Task Null_last_instance_diagnostics_reply_roundtrips()
    {
        var reply = new LastInstanceDiagnosticsReply(null);

        var (frame, bodyBytes) = await RoundTripAsync(
            DaemonFrameKind.Reply,
            17,
            reply,
            DaemonProtocolJsonContext.Default.DaemonReply);

        var decoded = frame.Payload.Should().BeOfType<LastInstanceDiagnosticsReply>().Which;
        decoded.Value.Should().BeNull();
        Encoding.UTF8.GetString(bodyBytes)
            .Should().Contain("\"type\":\"last-instance-diagnostics\"");
        AssertCanonicalJson(
            bodyBytes,
            frame.Payload,
            DaemonProtocolJsonContext.Default.DaemonReply);
    }

    [Fact]
    public void Trigger_snapshot_missing_and_null_triggers_normalize_in_both_contexts()
    {
        foreach (var json in new[]
                 {
                     """{}""",
                     """{"triggers":null,"observedAt":"2026-12-17T10:00:00+00:00","fromCache":true}""",
                 })
        {
            var application = JsonSerializer.Deserialize(
                json, ApplicationApiJsonContext.Default.ApplicationInstallTriggerSnapshot);
            var daemon = JsonSerializer.Deserialize(
                json, DaemonProtocolJsonContext.Default.ApplicationInstallTriggerSnapshot);
            application.Should().NotBeNull();
            daemon.Should().NotBeNull();
            application!.Triggers.Should().NotBeNull().And.BeEmpty();
            daemon!.Triggers.Should().NotBeNull().And.BeEmpty();
            Encoding.UTF8.GetString(JsonSerializer.SerializeToUtf8Bytes(
                    application, ApplicationApiJsonContext.Default.ApplicationInstallTriggerSnapshot))
                .Should().Contain("\"triggers\":[]");
            Encoding.UTF8.GetString(JsonSerializer.SerializeToUtf8Bytes(
                    daemon, DaemonProtocolJsonContext.Default.ApplicationInstallTriggerSnapshot))
                .Should().Contain("\"triggers\":[]");
        }
    }

    [Fact]
    public async Task Every_registered_result_contract_has_one_value_union_member_that_roundtrips()
    {
        var contracts = OperationResultContracts.All;
        contracts.Should().HaveCount(19);
        ProtocolTestData.ResultValues.Should().HaveCount(19);
        ProtocolTestData.ResultValues.Select(entry => entry.Type).Should().OnlyHaveUniqueItems();
        contracts.Select(contract => contract.Id).Should().OnlyHaveUniqueItems();
        // Every registered contract is represented by a union member whose short suffix matches the
        // contract id suffix exactly.
        contracts.Select(contract => contract.Id)
            .Should().BeEquivalentTo(
                ProtocolTestData.ResultValues.Select(entry => "re.application.result." + entry.Type));

        foreach (var (value, type) in ProtocolTestData.ResultValues)
        {
            var contract = contracts.Single(item => item.Id == "re.application.result." + type);
            var json = JsonSerializer.SerializeToUtf8Bytes(
                value, DaemonProtocolJsonContext.Default.OperationResultValue);
            Encoding.UTF8.GetString(json).Should().Contain($"\"type\":\"{type}\"");
            var decoded = JsonSerializer.Deserialize(
                json, DaemonProtocolJsonContext.Default.OperationResultValue);
            decoded.Should().NotBeNull();
            decoded!.GetType().Should().Be(value.GetType());
            AssertCanonicalJson(json, decoded, DaemonProtocolJsonContext.Default.OperationResultValue);

            var reply = new OperationOutcomeReply(
                true,
                "op-1",
                Re.Application.OperationStatus.Succeeded,
                contract,
                value,
                null,
                []);
            var (frame, _) = await RoundTripAsync(
                DaemonFrameKind.Reply, 11, reply, DaemonProtocolJsonContext.Default.DaemonReply);
            var decodedReply = frame.Payload.Should().BeOfType<OperationOutcomeReply>().Which;
            decodedReply.Value.Should().NotBeNull();
            decodedReply.Value!.GetType().Should().Be(value.GetType());
            AssertCanonicalJson(json, decodedReply.Value, DaemonProtocolJsonContext.Default.OperationResultValue);
            decodedReply.Contract.Should().Be(contract);
        }
    }

    [Fact]
    public async Task Stream_event_wrappers_roundtrip_all_operation_and_state_variants()
    {
        ProtocolTestData.StreamEvents.Should().HaveCount(7);
        string[] innerTypes =
        [
            "progress", "log", "prompt", "finished",
            "domain-changed", "catalog-changed", "resync-required",
        ];
        for (var index = 0; index < ProtocolTestData.StreamEvents.Count; index++)
        {
            var (streamEvent, type) = ProtocolTestData.StreamEvents[index];
            var (frame, bodyBytes) = await RoundTripAsync(
                DaemonFrameKind.Event,
                13,
                streamEvent,
                DaemonProtocolJsonContext.Default.DaemonStreamEvent);
            frame.Payload.GetType().Should().Be(streamEvent.GetType());
            AssertCanonicalJson(
                bodyBytes, frame.Payload, DaemonProtocolJsonContext.Default.DaemonStreamEvent);
            var bodyJson = Encoding.UTF8.GetString(bodyBytes);
            bodyJson.Should().Contain($"\"type\":\"{type}\"");
            bodyJson.Should().Contain($"\"type\":\"{innerTypes[index]}\"");
        }
    }

    [Fact]
    public void Stream_control_union_roundtrips_every_variant()
    {
        DaemonStreamControl[] controls =
        [
            new StreamEnd(),
            new StreamError(new ApiError(DaemonErrorCodes.Overloaded, "busy")),
            new StreamCancel(),
        ];
        string[] types = ["end", "error", "cancel"];
        for (var index = 0; index < controls.Length; index++)
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(
                controls[index], DaemonProtocolJsonContext.Default.DaemonStreamControl);
            Encoding.UTF8.GetString(json).Should().Contain($"\"type\":\"{types[index]}\"");
            var decoded = JsonSerializer.Deserialize(
                json, DaemonProtocolJsonContext.Default.DaemonStreamControl);
            decoded.Should().NotBeNull();
            decoded!.GetType().Should().Be(controls[index].GetType());
            AssertCanonicalJson(json, decoded, DaemonProtocolJsonContext.Default.DaemonStreamControl);
        }
    }

    [Fact]
    public void Protocol_and_application_contexts_share_the_same_json_shape_for_every_reused_root()
    {
        var daemonRootNames = JsonSerializableRootNames(Path.Combine(
            RepoRoot(), "src", "Re.Daemon.Protocol", "DaemonProtocolJsonContext.cs"));
        var applicationRootNames = JsonSerializableRootNames(Path.Combine(
            RepoRoot(), "src", "Re.Product", "Api", "ApplicationApiJsonContext.cs"));
        var daemonTypesByName = typeof(DaemonProtocolJsonContext)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => property.GetValue(DaemonProtocolJsonContext.Default))
            .OfType<JsonTypeInfo>()
            .Select(typeInfo => typeInfo.Type)
            .Where(type => Nullable.GetUnderlyingType(type) is null)
            .GroupBy(JsonTypeName, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var sharedTypes = daemonRootNames
            .Intersect(applicationRootNames, StringComparer.Ordinal)
            .Select(name => daemonTypesByName.TryGetValue(name, out var type)
                ? type
                : throw new InvalidOperationException($"Context metadata not found for {name}."))
            .OrderBy(type => type.FullName, StringComparer.Ordinal)
            .ToArray();
        sharedTypes.Should().HaveCountGreaterThan(100);

        var samples = new Dictionary<Type, object>();
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var (call, _) in ProtocolTestData.Calls)
            CollectSamples(call, samples, visited);
        foreach (var (reply, _) in ProtocolTestData.Replies)
            CollectSamples(reply, samples, visited);
        foreach (var (value, _) in ProtocolTestData.ResultValues)
            CollectSamples(value, samples, visited);
        foreach (var (streamEvent, _) in ProtocolTestData.StreamEvents)
            CollectSamples(streamEvent, samples, visited);
        samples.TryAdd(
            typeof(ApiError),
            new ApiError(DaemonErrorCodes.Overloaded, "busy"));
        samples.TryAdd(
            typeof(OperationEvent),
            ProtocolTestData.StreamEvents
                .Select(entry => entry.Event)
                .OfType<OperationStreamEvent>()
                .First()
                .Event);
        samples.TryAdd(
            typeof(StateEvent),
            ProtocolTestData.StreamEvents
                .Select(entry => entry.Event)
                .OfType<StateStreamEvent>()
                .First()
                .Event);
        var overview = ProtocolTestData.Replies
            .Select(entry => entry.Reply)
            .OfType<OverviewReply>()
            .First()
            .Value;
        samples.TryAdd(
            typeof(Page<GameCard>),
            new Page<GameCard>(
                overview.Games,
                null,
                overview.CatalogGeneration,
                overview.StateRevision,
                "epoch-1"));
        samples.TryAdd(
            typeof(ContentDeploymentPlan),
            new ContentDeploymentPlan(
                "instance",
                "op-1",
                "hash-1",
                "auto",
                true,
                [new ContentOperation("link", new ContentFileTarget("mods", "mod.jar"), "pkg", "planned")],
                [new ContentFileConflict(new ContentFileTarget("mods", "mod.jar"), ["pkg"], "duplicate", "message")],
                ["warning"]));

        var missing = sharedTypes
            .Where(type => !samples.ContainsKey(type))
            .Select(type => JsonTypeName(type))
            .ToArray();
        missing.Length.Should().Be(
            0, "every reused Product root needs a cross-context sample; missing: {0}",
            string.Join(", ", missing));

        foreach (var type in sharedTypes)
        {
            var value = samples[type];
            var protocolJson = JsonSerializer.SerializeToUtf8Bytes(
                value, type, DaemonProtocolJsonContext.Default);
            var applicationJson = JsonSerializer.SerializeToUtf8Bytes(
                value, type, ApplicationApiJsonContext.Default);
            AssertSameJson(applicationJson, protocolJson);
        }
    }

    private static HashSet<string> JsonSerializableRootNames(string contextPath)
    {
        var text = File.ReadAllText(contextPath);
        return Regex.Matches(text, @"\[JsonSerializable\(typeof\(([^)]+)\)\)\]")
            .Select(match => match.Groups[1].Value.Trim())
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string JsonTypeName(Type type) =>
        type.IsGenericType
            ? type.Name[..type.Name.IndexOf('`')]
                + "<" + string.Join(",", type.GetGenericArguments().Select(JsonTypeName)) + ">"
            : type switch
            {
                _ when type == typeof(bool) => "bool",
                _ when type == typeof(int) => "int",
                _ when type == typeof(long) => "long",
                _ when type == typeof(string) => "string",
                _ => type.Name,
            };

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "rook.slnx")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }

    private static void CollectSamples(
        object? value,
        Dictionary<Type, object> samples,
        HashSet<object> visited)
    {
        if (value is null)
            return;
        var type = value.GetType();
        if (type.IsPrimitive || type.IsEnum || type == typeof(string))
        {
            samples.TryAdd(type, value);
            return;
        }
        if (value is IEnumerable enumerable)
        {
            foreach (var item in enumerable)
                CollectSamples(item, samples, visited);
            return;
        }
        if (type.Namespace?.StartsWith("Re.", StringComparison.Ordinal) != true)
            return;
        if (!visited.Add(value))
            return;
        samples.TryAdd(type, value);
        foreach (var property in type.GetProperties(
                     BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length != 0)
                continue;
            CollectSamples(property.GetValue(value), samples, visited);
        }
    }

    [Fact]
    public void Module_offer_missing_triggers_normalizes_to_empty_in_daemon_context()
    {
        const string offerJson = """
            {"id":"module-a","version":"2.0.0","kind":"extension","displayName":"Module A","summary":"A registry offer.","optional":false,"default":true,"group":"Samples","tags":["sample"],"platforms":["linux"],"dependencies":[{"id":"re.base","range":"^1.0.0"}],"packageUrl":"https://example.invalid/module-a-2.0.0.tar.gz","sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","license":"MIT","homepage":"https://example.invalid/module-a","source":"registry","installed":false,"installedVersion":null,"updateAvailable":false}
            """;
        var offer = JsonSerializer.Deserialize(
            offerJson, DaemonProtocolJsonContext.Default.ModuleOffer);
        offer.Should().NotBeNull();
        offer!.Triggers.Should().NotBeNull().And.BeEmpty();

        var pageJson = $$"""
            {"items":[{{offerJson}}],"nextCursor":null,"generation":"gen-1","stateRevision":7,"daemonEpoch":"epoch-1","source":"https://example.invalid/registry.json","name":"Test Registry","issuedAt":"2026-12-20T12:00:00+00:00","expiresAt":"2027-01-19T12:00:00+00:00","stale":false,"warning":null,"sources":[{"name":"Test Registry","source":"https://example.invalid/registry.json","stale":false,"warning":null}],"hiddenForPlatform":0}
            """;
        var page = JsonSerializer.Deserialize(
            pageJson, DaemonProtocolJsonContext.Default.ModuleRegistryPage);
        page.Should().NotBeNull();
        page!.Items.Should().ContainSingle();
        page.Items[0].Triggers.Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public async Task Null_and_defaulted_fields_roundtrip_through_ignore_null_writing()
    {
        var outcome = new OperationOutcomeReply(
            false,
            null,
            Re.Application.OperationStatus.Pending,
            null,
            null,
            null,
            []);
        var outcomeJson = JsonSerializer.SerializeToUtf8Bytes(
            outcome, DaemonProtocolJsonContext.Default.DaemonReply);
        var outcomeText = Encoding.UTF8.GetString(outcomeJson);
        outcomeText.Should().NotContain("\"operationId\"").And.NotContain("\"value\"")
            .And.NotContain("\"error\"");
        var decodedOutcome = JsonSerializer.Deserialize(
            outcomeJson, DaemonProtocolJsonContext.Default.DaemonReply);
        decodedOutcome.Should().BeOfType<OperationOutcomeReply>().Which.Found.Should().BeFalse();
        decodedOutcome.Should().BeOfType<OperationOutcomeReply>().Which.Value.Should().BeNull();
        AssertCanonicalJson(outcomeJson, decodedOutcome!, DaemonProtocolJsonContext.Default.DaemonReply);

        var localIdentity = new LocalIdentityReply(null);
        var identityJson = JsonSerializer.SerializeToUtf8Bytes(
            localIdentity, DaemonProtocolJsonContext.Default.DaemonReply);
        var decodedIdentity = JsonSerializer.Deserialize(
            identityJson, DaemonProtocolJsonContext.Default.DaemonReply);
        decodedIdentity.Should().BeOfType<LocalIdentityReply>().Which.Value.Should().BeNull();
        AssertCanonicalJson(identityJson, decodedIdentity!, DaemonProtocolJsonContext.Default.DaemonReply);

        foreach (DaemonCall call in new DaemonCall[]
                 {
                     new QueryAccountsCall(null),
                     new GetOverviewCall(null),
                 })
        {
            using var stream = new MemoryStream();
            await DaemonFrameCodec.WriteFrameAsync(
                stream, DaemonFrameKind.Call, 1, call);
            stream.Position = 0;
            var frame = await DaemonFrameCodec.ReadFrameAsync(
                stream, DaemonFrameKind.Call, DaemonProtocolJsonContext.Default.DaemonCall);
            frame.Should().NotBeNull();
            frame!.Payload.GetType().Should().Be(call.GetType());
        }

        var request = ProtocolTestData.HelloRequest() with
        {
            ExpectedCatalogGeneration = null,
            ExpectedCatalogDigest = null,
            ExpectedTrustMode = null,
            ResumeDaemonEpoch = null,
        };
        var requestJson = JsonSerializer.SerializeToUtf8Bytes(
            request, DaemonProtocolJsonContext.Default.HelloRequest);
        Encoding.UTF8.GetString(requestJson).Should().NotContain("\"expected")
            .And.NotContain("\"resumeDaemonEpoch\"");
        var decodedRequest = JsonSerializer.Deserialize(
            requestJson, DaemonProtocolJsonContext.Default.HelloRequest);
        AssertCanonicalJson(requestJson, decodedRequest!, DaemonProtocolJsonContext.Default.HelloRequest);
    }

    [Fact]
    public void Handshake_private_records_and_ping_roundtrip_through_the_source_generated_context()
    {
        var hello = ProtocolTestData.HelloRequest();
        var helloJson = JsonSerializer.SerializeToUtf8Bytes(
            hello, DaemonProtocolJsonContext.Default.HelloRequest);
        var decodedHello = JsonSerializer.Deserialize(
            helloJson, DaemonProtocolJsonContext.Default.HelloRequest);
        decodedHello.Should().NotBeNull();
        AssertCanonicalJson(helloJson, decodedHello!, DaemonProtocolJsonContext.Default.HelloRequest);

        var response = ProtocolTestData.HelloResponse();
        var responseJson = JsonSerializer.SerializeToUtf8Bytes(
            response, DaemonProtocolJsonContext.Default.HelloResponse);
        var decodedResponse = JsonSerializer.Deserialize(
            responseJson, DaemonProtocolJsonContext.Default.HelloResponse);
        decodedResponse.Should().NotBeNull();
        AssertCanonicalJson(
            responseJson, decodedResponse!, DaemonProtocolJsonContext.Default.HelloResponse);

        var status = ProtocolTestData.StatusSnapshot();
        var statusJson = JsonSerializer.SerializeToUtf8Bytes(
            status, DaemonProtocolJsonContext.Default.DaemonStatusSnapshot);
        var decodedStatus = JsonSerializer.Deserialize(
            statusJson, DaemonProtocolJsonContext.Default.DaemonStatusSnapshot);
        decodedStatus.Should().NotBeNull();
        AssertCanonicalJson(
            statusJson, decodedStatus!, DaemonProtocolJsonContext.Default.DaemonStatusSnapshot);

        var endpoint = new DaemonEndpointRecord(43123, DaemonEndpointStore.NewToken(), 1);
        var endpointJson = JsonSerializer.SerializeToUtf8Bytes(
            endpoint, DaemonProtocolJsonContext.Default.DaemonEndpointRecord);
        Encoding.UTF8.GetString(endpointJson).Should().Contain("\"wireVersion\":1");
        JsonSerializer.Deserialize(endpointJson, DaemonProtocolJsonContext.Default.DaemonEndpointRecord)
            .Should().Be(endpoint);

        var pid = new DaemonPidRecord(43123, 1700000000000, 1000);
        var pidJson = JsonSerializer.SerializeToUtf8Bytes(
            pid, DaemonProtocolJsonContext.Default.DaemonPidRecord);
        Encoding.UTF8.GetString(pidJson).Should().Contain("\"startedAtUnixMs\":1700000000000");
        JsonSerializer.Deserialize(pidJson, DaemonProtocolJsonContext.Default.DaemonPidRecord)
            .Should().Be(pid);

        var ping = new PingCall(42);
        var pingJson = JsonSerializer.SerializeToUtf8Bytes(
            ping, DaemonProtocolJsonContext.Default.PingCall);
        var decodedPing = JsonSerializer.Deserialize(pingJson, DaemonProtocolJsonContext.Default.PingCall);
        decodedPing.Should().NotBeNull();
        AssertCanonicalJson(pingJson, decodedPing!, DaemonProtocolJsonContext.Default.PingCall);

        var pong = new PongReply(42);
        var pongJson = JsonSerializer.SerializeToUtf8Bytes(
            pong, DaemonProtocolJsonContext.Default.PongReply);
        var decodedPong = JsonSerializer.Deserialize(pongJson, DaemonProtocolJsonContext.Default.PongReply);
        decodedPong.Should().NotBeNull();
        AssertCanonicalJson(pongJson, decodedPong!, DaemonProtocolJsonContext.Default.PongReply);
    }

    private static void AssertCanonicalJson<TPayload>(
        byte[] expectedJson,
        TPayload actual,
        JsonTypeInfo<TPayload> typeInfo)
    {
        var actualJson = JsonSerializer.SerializeToUtf8Bytes(actual, typeInfo);
        AssertSameJson(actualJson, expectedJson);
    }

    private static void AssertSameJson(byte[] expected, byte[] actual) =>
        Encoding.UTF8.GetString(actual).Should().Be(Encoding.UTF8.GetString(expected));

    private static async Task<(DaemonFrame<TPayload> Frame, byte[] BodyBytes)> RoundTripAsync<TPayload>(
        DaemonFrameKind kind,
        uint correlationId,
        object payload,
        JsonTypeInfo<TPayload> typeInfo)
        where TPayload : notnull
    {
        using var stream = new MemoryStream();
        await DaemonFrameCodec.WriteFrameAsync(stream, kind, correlationId, payload);
        var bytes = stream.ToArray();
        var bodyBytes = bytes.AsSpan(DaemonFrameHeader.Size).ToArray();
        stream.Position = 0;
        var frame = await DaemonFrameCodec.ReadFrameAsync(stream, kind, typeInfo);
        frame.Should().NotBeNull();
        frame!.Header.Kind.Should().Be(kind);
        frame.Header.CorrelationId.Should().Be(correlationId);
        return (frame, bodyBytes);
    }
}
