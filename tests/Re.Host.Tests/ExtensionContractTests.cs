using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Testing;

namespace Re.Host.Tests;

public sealed class ExtensionContractTests
{
    private static readonly ExtensionPointId Point = new("fixture/contract@1");
    private static readonly ExtensionPointId Single = new("fixture/single@1");
    private static readonly ExtensionPointId Signed = new("fixture/signed@1");
    private static readonly ExtensionPointId Broken = new("fixture/broken@1");

    private static byte[] Json(string text) => Encoding.UTF8.GetBytes(text);

    private static string Text(ExtensionOperationReply reply) =>
        Encoding.UTF8.GetString(reply.Value.Span);

    private static ExtensionPointContractDeclaration Declaration(
        ExtensionPointId point,
        params string[] operations) =>
        new(
            new ExtensionPointContract(point, "fixture/contract@1", Version: 2, Digest: "sha256-fixture"),
            operations.Length == 0 ? ["echo", "double", "fail", "invalid", "oversize"] : operations);

    private static ExtensionOperationHandler Handler() =>
        (operation, request, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            switch (operation)
            {
                case "fail":
                    return ValueTask.FromResult(
                        ExtensionOperationReply.Failure("fixture.refused", "fixture refused"));
                case "invalid":
                    return ValueTask.FromResult(
                        ExtensionOperationReply.Success(Json("{not-json")));
                case "oversize":
                    return ValueTask.FromResult(ExtensionOperationReply.Success(
                        Json(JsonSerializer.Serialize(new string('x', 50_000)))));
                case "double":
                    using (var document = JsonDocument.Parse(request))
                    {
                        var value = document.RootElement.GetProperty("value").GetInt32();
                        return ValueTask.FromResult(ExtensionOperationReply.Success(
                            Json(JsonSerializer.Serialize(new { value = value * 2 }))));
                    }
                default:
                    return ValueTask.FromResult(ExtensionOperationReply.Success(request.ToArray()));
            }
        };

    private sealed class Owner(
        ExtensionPointId point,
        ExtensionPointPolicy? policy = null,
        params string[] operations) : TestPlugin
    {
        public static readonly PluginId Id = new("test.contract-owner");

        public override void Configure(IPluginBuilder builder) =>
            builder.DefineExtensionPoint(
                Declaration(point, operations),
                policy ?? new ExtensionPointPolicy(
                    Cardinality.Many,
                    Ordering.Priority,
                    OnConflict.AllHonored,
                    MinimumTrust: TrustLevel.Unsigned,
                    Wire: WireMode.Serializable));
    }

    private sealed class Provider(
        PluginId id,
        ExtensionPointId point,
        string key,
        int priority = 0,
        string? descriptor = null,
        ExtensionOperationHandler? handler = null,
        string? description = null) : TestPlugin
    {
        public PluginId Id { get; } = id;

        public override void Configure(IPluginBuilder builder) =>
            builder.Contribute(
                point,
                new ExtensionContractContribution(
                    descriptor ?? """{"name":"fixture.provider"}""",
                    handler ?? Handler()),
                new ContributionMeta(priority, description ?? $"provider {key}") { Id = key });
    }

    private sealed class WrongType : TestPlugin
    {
        public static readonly PluginId Id = new("test.contract-wrong-type");

        public override void Configure(IPluginBuilder builder) =>
            builder.Contribute<IFoo>(Point, new Foo());
    }

    private sealed class BrokenDeclaration : TestPlugin
    {
        public static readonly PluginId Id = new("test.contract-broken");

        public override void Configure(IPluginBuilder builder) =>
            builder.DefineExtensionPoint(
                Declaration(Broken, "echo", "echo"),
                new ExtensionPointPolicy(Wire: WireMode.Serializable));
    }

    private sealed class BadProvider(
        PluginId id,
        ExtensionOperationHandler? handler = null,
        string? key = "bad-provider",
        string? descriptor = """{"bad":true}""") : TestPlugin
    {
        public PluginId Id { get; } = id;

        public override void Configure(IPluginBuilder builder) =>
            builder.Contribute(
                Point,
                new ExtensionContractContribution(descriptor ?? "{}", handler ?? Handler()),
                new ContributionMeta { Id = key });
    }

    private sealed class LazyProvider : TestPlugin
    {
        public static readonly PluginId Id = new("test.contract-lazy");

        public override void Configure(IPluginBuilder builder) =>
            builder.Contribute<ExtensionContractContribution>(
                Point,
                _ => new ExtensionContractContribution("{}", Handler()),
                new ContributionMeta { Id = "lazy" });
    }

    [Fact]
    public async Task ContractPoint_ResolvesOrderedContributionsAndInvokesHandlers()
    {
        var owner = new Owner(Point);
        var highId = new PluginId("test.provider-high");
        var lowId = new PluginId("test.provider-low");
        var host = await HostWith(
            (Owner.Id, owner, TrustLevel.Trusted),
            (highId, new Provider(highId, Point, "high-planner", priority: 10), TrustLevel.Trusted),
            (lowId, new Provider(lowId, Point, "low-planner", priority: 0), TrustLevel.Trusted));

        IExtensionContractRuntime runtime = host;
        var resolved = runtime.Resolve(Point);
        resolved.Contract.Should().Be(
            new ExtensionPointContract(Point, "fixture/contract@1", 2, "sha256-fixture"));
        resolved.Operations.Should().Equal("echo", "double", "fail", "invalid", "oversize");
        resolved.Status.Should().Be(ExtensionPointStatus.Ready);
        resolved.Contributions.Should().HaveCount(2);
        resolved.Contributions[0].Source.Should().Be(highId);
        resolved.Contributions[0].ContributionId.Should().Be(
            ExtensionContractRules.ContributionId(highId, "high-planner"));
        resolved.Contributions[0].Meta.Priority.Should().Be(10);
        resolved.Contributions[0].Meta.Id.Should().Be("high-planner");
        resolved.Contributions[0].Descriptor.Should().Be("""{"name":"fixture.provider"}""");
        resolved.Contributions[1].Source.Should().Be(lowId);
        resolved.TryGetSingle(out _).Should().BeFalse();

        var echo = await runtime.InvokeAsync(
            Point,
            resolved.Contributions[0].ContributionId,
            "echo",
            Json("""{"hello":"world"}"""));
        echo.Ok.Should().BeTrue();
        Text(echo).Should().Be("""{"hello":"world"}""");

        var doubled = await runtime.InvokeAsync(
            Point,
            resolved.Contributions[0].ContributionId,
            "double",
            Json("""{"value":21}"""));
        doubled.Ok.Should().BeTrue();
        Text(doubled).Should().Be("""{"value":42}""");

        host.Diagnostics(highId).Should().Contain(status =>
            status.Verdict == ContributionVerdict.Honored
            && status.ContributionId == ExtensionContractRules.ContributionId(highId, "high-planner")
            && status.ReasonCode == "honored");
    }

    [Fact]
    public async Task ContractInvocation_RefusesMalformedUnknownOversizedAndBadReplies()
    {
        var owner = new Owner(Point);
        var providerId = new PluginId("test.provider");
        var host = await HostWith(
            (Owner.Id, owner, TrustLevel.Trusted),
            (providerId, new Provider(providerId, Point, "planner"), TrustLevel.Trusted));
        var runtime = host.ExtensionContracts;
        var contributionId = runtime.Resolve(Point).Contributions.Single().ContributionId;

        var malformed = await runtime.InvokeAsync(Point, contributionId, "echo", Json("{bad"));
        malformed.Ok.Should().BeFalse();
        malformed.ErrorCode.Should().Be("extension.request-invalid");

        var duplicate = await runtime.InvokeAsync(
            Point, contributionId, "echo", Json("""{"a":1,"a":2}"""));
        duplicate.Ok.Should().BeFalse();
        duplicate.ErrorCode.Should().Be("extension.request-invalid");

        var oversized = await runtime.InvokeAsync(
            Point,
            contributionId,
            "echo",
            Json(JsonSerializer.Serialize(new string('r', ExtensionContractRules.MaxRequestBytes + 1))));
        oversized.Ok.Should().BeFalse();
        oversized.ErrorCode.Should().Be("extension.request-too-large");

        var unknownOperation = await runtime.InvokeAsync(
            Point, contributionId, "missing", Json("{}"));
        unknownOperation.Ok.Should().BeFalse();
        unknownOperation.ErrorCode.Should().Be("extension.operation-unknown");

        var unknownContribution = await runtime.InvokeAsync(
            Point, "test.provider/missing", "echo", Json("{}"));
        unknownContribution.Ok.Should().BeFalse();
        unknownContribution.ErrorCode.Should().Be("extension.contribution-unknown");

        var unknownPoint = await runtime.InvokeAsync(
            new ExtensionPointId("fixture/missing@1"), contributionId, "echo", Json("{}"));
        unknownPoint.Ok.Should().BeFalse();
        unknownPoint.ErrorCode.Should().Be("extension.point-unknown");

        var failure = await runtime.InvokeAsync(Point, contributionId, "fail", Json("{}"));
        failure.Ok.Should().BeFalse();
        failure.ErrorCode.Should().Be("fixture.refused");
        failure.ErrorMessage.Should().Be("fixture refused");

        var invalidReply = await runtime.InvokeAsync(Point, contributionId, "invalid", Json("{}"));
        invalidReply.Ok.Should().BeFalse();
        invalidReply.ErrorCode.Should().Be("extension.reply-invalid");

        var oversizedReply = await runtime.InvokeAsync(Point, contributionId, "oversize", Json("{}"));
        oversizedReply.Ok.Should().BeFalse();
        oversizedReply.ErrorCode.Should().Be("extension.reply-too-large");

        var throwingId = new PluginId("test.provider-throwing");
        var throwingHost = await HostWith(
            (Owner.Id, new Owner(Point), TrustLevel.Trusted),
            (throwingId, new Provider(
                throwingId,
                Point,
                "throwing",
                handler: (_, _, _) => throw new InvalidOperationException("fixture boom")),
                TrustLevel.Trusted));
        var throwingContribution = throwingHost.ExtensionContracts.Resolve(Point)
            .Contributions.Single().ContributionId;
        var thrown = await throwingHost.ExtensionContracts.InvokeAsync(
            Point, throwingContribution, "echo", Json("{}"));
        thrown.Ok.Should().BeFalse();
        thrown.ErrorCode.Should().Be("extension.handler-failed");
        thrown.ErrorMessage.Should().Contain("fixture boom");
    }

    [Fact]
    public async Task CardinalityOne_ReusesConflictPriorityAndTrustPolicy()
    {
        var failureHost = await HostWith(
            (Owner.Id, new Owner(Single, new ExtensionPointPolicy(
                Cardinality: Cardinality.One,
                Ordering: Ordering.Priority,
                Conflict: OnConflict.Fail,
                MinimumTrust: TrustLevel.Unsigned,
                Wire: WireMode.Serializable)), TrustLevel.Trusted),
            (new PluginId("test.one-a"), new Provider(new PluginId("test.one-a"), Single, "a"), TrustLevel.Trusted),
            (new PluginId("test.one-b"), new Provider(new PluginId("test.one-b"), Single, "b"), TrustLevel.Trusted));
        var conflicted = failureHost.ExtensionContracts.Resolve(Single);
        conflicted.Contributions.Should().BeEmpty();
        conflicted.Status.Should().Be(ExtensionPointStatus.Conflicted);
        conflicted.Verdicts.Should().NotBeEmpty()
            .And.OnlyContain(verdict => verdict.Verdict == ContributionVerdict.Conflicted);
        conflicted.TryGetSingle(out _).Should().BeFalse();

        var allHonoredHost = await HostWith(
            (Owner.Id, new Owner(Single, new ExtensionPointPolicy(
                Cardinality: Cardinality.One,
                Ordering: Ordering.Priority,
                Conflict: OnConflict.AllHonored,
                MinimumTrust: TrustLevel.Unsigned,
                Wire: WireMode.Serializable)), TrustLevel.Trusted),
            (new PluginId("test.one-low"), new Provider(
                new PluginId("test.one-low"), Single, "low", priority: 0), TrustLevel.Trusted),
            (new PluginId("test.one-high"), new Provider(
                new PluginId("test.one-high"), Single, "high", priority: 10), TrustLevel.Trusted));
        var one = allHonoredHost.ExtensionContracts.Resolve(Single);
        one.Contributions.Should().ContainSingle();
        one.Contributions[0].Source.Should().Be(new PluginId("test.one-high"));
        one.TryGetSingle(out var only).Should().BeTrue();
        only!.ContributionId.Should().Be(
            ExtensionContractRules.ContributionId(new PluginId("test.one-high"), "high"));
        one.Status.Should().Be(ExtensionPointStatus.Ready);

        var trustHost = await HostWith(
            (Owner.Id, new Owner(Signed, new ExtensionPointPolicy(
                Cardinality: Cardinality.Many,
                Ordering: Ordering.Priority,
                Conflict: OnConflict.AllHonored,
                MinimumTrust: TrustLevel.Signed,
                Wire: WireMode.Serializable)), TrustLevel.Trusted),
            (new PluginId("test.unsigned-provider"), new Provider(
                new PluginId("test.unsigned-provider"), Signed, "unsigned"), TrustLevel.Unsigned));
        var denied = trustHost.ExtensionContracts.Resolve(Signed);
        denied.Contributions.Should().BeEmpty();
        denied.Status.Should().Be(ExtensionPointStatus.DeniedByTrust);
        trustHost.Diagnostics(new PluginId("test.unsigned-provider")).Should().Contain(status =>
            status.Verdict == ContributionVerdict.DeniedByTrust && status.Point == Signed);
    }

    [Fact]
    public async Task InvalidContractDeclarationAndContributionsAreDiagnosed()
    {
        var owner = new Owner(Point);
        var wrongId = new PluginId("test.wrong-type");
        var badDescriptorId = new PluginId("test.bad-descriptor");
        var badKeyId = new PluginId("test.bad-key");
        var lazyId = new PluginId("test.lazy");
        var host = await HostWith(
            (Owner.Id, owner, TrustLevel.Trusted),
            (BrokenDeclaration.Id, new BrokenDeclaration(), TrustLevel.Trusted),
            (wrongId, new WrongType(), TrustLevel.Trusted),
            (badDescriptorId, new BadProvider(badDescriptorId, descriptor: "{not-json"), TrustLevel.Trusted),
            (badKeyId, new BadProvider(badKeyId, key: "bad key"), TrustLevel.Trusted),
            (lazyId, new LazyProvider(), TrustLevel.Trusted));

        host.State(BrokenDeclaration.Id).Should().Be(PluginState.Failed);
        host.Diagnostics(BrokenDeclaration.Id).Should().Contain(status =>
            status.Point.Value == "re.extension-point"
            && status.Reason != null
            && status.Reason.Contains("more than once", StringComparison.Ordinal));

        var point = host.ExtensionContracts.Resolve(Point);
        point.Status.Should().Be(ExtensionPointStatus.Misconfigured);
        point.Contributions.Should().BeEmpty();
        host.State(wrongId).Should().Be(PluginState.Active);
        host.Diagnostics(wrongId).Should().Contain(status =>
            status.Verdict == ContributionVerdict.Misconfigured && status.ReasonCode == "type-mismatch");
        host.Diagnostics(badDescriptorId).Should().Contain(status =>
            status.ReasonCode == "contract-descriptor");
        host.Diagnostics(badKeyId).Should().Contain(status =>
            status.ReasonCode == "contract-id");
        host.Diagnostics(lazyId).Should().Contain(status =>
            status.ReasonCode == "contract-lazy");
    }

    [Fact]
    public async Task DynamicContractContributionFollowsPointLifecycle()
    {
        var dynamicPoint = new ExtensionPointId("fixture/dynamic@1");
        var owner = new Owner(dynamicPoint, new ExtensionPointPolicy(
            Cardinality.Many,
            Ordering.DeclarationOrder,
            OnConflict.AllHonored,
            MinimumTrust: TrustLevel.Unsigned,
            Wire: WireMode.InProcessOnly));
        var contributor = new DynamicContractContributor(dynamicPoint);
        var host = await HostWith(
            (Owner.Id, owner, TrustLevel.Trusted),
            (DynamicContractContributor.PluginId, contributor, TrustLevel.Trusted));

        var point = host.ExtensionContracts.Resolve(dynamicPoint);
        point.Contributions.Should().ContainSingle();
        var id = point.Contributions[0].ContributionId;
        var reply = await host.ExtensionContracts.InvokeAsync(
            dynamicPoint, id, "echo", Json("""{"dynamic":true}"""));
        reply.Ok.Should().BeTrue();
        Text(reply).Should().Be("""{"dynamic":true}""");

        await host.DeactivateAsync();
        var after = host.ExtensionContracts.Resolve(dynamicPoint);
        after.Contributions.Should().BeEmpty("deactivation withdraws runtime contributions");
        host.Diagnostics(DynamicContractContributor.PluginId).Should().NotContain(status =>
            status.Verdict == ContributionVerdict.Honored);
    }

    private sealed class DynamicContractContributor(ExtensionPointId point) : TestPlugin
    {
        public static readonly PluginId PluginId = new("test.dynamic-contract");

        public override void Configure(IPluginBuilder builder) => _ = builder;

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            context.Contribute(
                point,
                new ExtensionContractContribution("""{"dynamic":true}""", Handler()),
                new ContributionMeta { Id = "dynamic-provider" });
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ContractContribution_RejectsInvalidDescriptionAndOverlongDerivedId()
    {
        var owner = new Owner(Point);
        var longDescriptionId = new PluginId("test.long-description");
        var controlDescriptionId = new PluginId("test.control-description");
        var longPluginId = new PluginId(new string('a', 120));
        var badKeyId = new PluginId("test.bad-key-slash");
        var host = await HostWith(
            (Owner.Id, owner, TrustLevel.Trusted),
            (longDescriptionId, new Provider(longDescriptionId, Point, "long-description",
                description: new string('d', 513)), TrustLevel.Trusted),
            (controlDescriptionId, new Provider(controlDescriptionId, Point, "control-description",
                description: "bad\u0001description"), TrustLevel.Trusted),
            (longPluginId, new Provider(longPluginId, Point, "provider", description: "ok"),
                TrustLevel.Trusted),
            (badKeyId, new Provider(badKeyId, Point, "bad/key", description: "ok"),
                TrustLevel.Trusted));

        var point = host.ExtensionContracts.Resolve(Point);
        point.Contributions.Should().BeEmpty();
        host.Diagnostics(longDescriptionId).Should().Contain(status =>
            status.ReasonCode == "contract-description");
        host.Diagnostics(controlDescriptionId).Should().Contain(status =>
            status.ReasonCode == "contract-description");
        host.Diagnostics(longPluginId).Should().Contain(status =>
            status.ReasonCode == "contract-id");
        host.Diagnostics(badKeyId).Should().Contain(status =>
            status.ReasonCode == "contract-id");
    }

    [Fact]
    public void PluginIdsMustBeBoundedAndSlashFree()
    {
        var host = new PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());

        foreach (var invalid in new[] { "acme/bad", " bad", new string('p', 129) })
        {
            var id = new PluginId(invalid);
            var add = () => host.AddPlugin(
                id, new Provider(id, Point, "provider"), TrustLevel.Trusted);
            add.Should().Throw<ArgumentException>();
        }

        var valid = new PluginId("acme.valid-plugin");
        host.AddPlugin(valid, new Provider(valid, Point, "provider"), TrustLevel.Trusted);
        host.InstalledPlugins.Should().ContainSingle().Which.Id.Should().Be(valid);
    }

    private static async Task<PluginHost> HostWith(
        params (PluginId Id, IPlugin Plugin, TrustLevel Trust)[] plugins)
    {
        var host = new PluginHost(
            new InMemoryStore(),
            new InMemoryEvents(),
            new InMemoryJobs(),
            new InMemorySecretVault());
        foreach (var (id, plugin, trust) in plugins)
            host.AddPlugin(id, plugin, trust);
        await host.BuildAsync();
        return host;
    }
}
