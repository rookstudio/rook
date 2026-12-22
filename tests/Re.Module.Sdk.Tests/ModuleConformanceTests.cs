using FluentAssertions;
using Re.Abi;
using Re.Module.Sdk;
using Re.Modules;
using Re.Product;
using Re.Sample.ExternalModule;

namespace Re.Module.Sdk.Tests;

/// <summary>The external sample must compile against one SDK reference and pass the same shape
/// checks a CI gate runs before a module is admitted.</summary>
public sealed class ModuleConformanceTests
{
    [Fact]
    public void ExternalSampleRegistersItsDeclaredCommand()
    {
        var report = ModuleConformance.Inspect(new ExternalModule());

        report.IsValid.Should().BeTrue(string.Join("; ", report.Issues.Select(i => i.Message)));
        report.ModuleId.Should().Be("external-sample");
        report.Commands.Should().ContainSingle()
            .Which.Name.Should().Be(nameof(HelloCommand));
    }

    [Fact]
    public void ModuleContractTypesLiveInTheContractsAssembly()
    {
        typeof(ILauncherModule).Assembly.GetName().Name.Should().Be("Re.Module.Contracts");
        typeof(IModuleConfiguration).Assembly.GetName().Name.Should().Be("Re.Module.Contracts");
        typeof(ModuleCommandGroup).Assembly.GetName().Name.Should().Be("Re.Module.Contracts");
        typeof(ModuleServices).Assembly.GetName().Name.Should().Be("Re.Module.Contracts");
        typeof(LauncherModuleContractAttribute).Assembly.GetName().Name.Should().Be("Re.Module.Contracts");
        ModuleContract.Version.Should().Be(5);
    }

    [Fact]
    public void ExternalSampleLoadsThroughTheRealModuleLoader()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-sdk-load-tests", Guid.NewGuid().ToString("n"));
        var module = Path.Combine(root, "external-sample");
        try
        {
            Directory.CreateDirectory(module);
            var source = Path.GetDirectoryName(typeof(ExternalModule).Assembly.Location)!;
            foreach (var file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(module, Path.GetFileName(file)));

            var loaded = LauncherModuleLoader.Load(root, new ModuleServices());

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            loaded.Modules.Should().ContainSingle();
            loaded.Plugins.Should().ContainSingle();
        }
        finally
        {
            if (Directory.Exists(root))
                TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void DuplicatePluginIdsAndUndeclaredRootsAreReported()
    {
        var report = ModuleConformance.Inspect(new BadModule());

        report.IsValid.Should().BeFalse();
        report.Issues.Select(issue => issue.Code).Should().Contain(
            "plugin.duplicate", "command.root-undeclared");
    }

    [Fact]
    public void GameModuleWithoutGameStatusIsReported()
    {
        var game = ModuleConformance.Inspect(new NoPresenceModule(), kind: ModuleKind.Game);
        game.Issues.Select(issue => issue.Code).Should().Contain("game.no-presence");

        var extension = ModuleConformance.Inspect(new NoPresenceModule());
        extension.Issues.Select(issue => issue.Code).Should().NotContain("game.no-presence");
        extension.IsValid.Should().BeTrue();
    }

    [Fact]
    public void UndeclaredGameOwnerIsReported()
    {
        var report = ModuleConformance.Inspect(new UndeclaredOwnerModule());

        report.IsValid.Should().BeFalse();
        report.Issues.Should().Contain(issue =>
            issue.Code == "game.owner-undeclared"
            && issue.Message.Contains("eco:conformance", StringComparison.Ordinal)
            && issue.Message.Contains("re.sample.missing", StringComparison.Ordinal));
    }

    [Fact]
    public void UndeclaredAttachmentPluginIsReported()
    {
        var report = ModuleConformance.Inspect(new UndeclaredAttachmentModule());

        report.IsValid.Should().BeFalse();
        report.Issues.Should().Contain(issue =>
            issue.Code == "attachment.plugin-undeclared"
            && issue.Message.Contains("re.sample.missing", StringComparison.Ordinal));
    }

    [Fact]
    public void DeclaredGameOwnerAndAttachmentAreAccepted()
    {
        var report = ModuleConformance.Inspect(new DeclaredOwnershipModule());

        report.IsValid.Should().BeTrue(string.Join("; ", report.Issues.Select(i => i.Message)));
    }

    [Fact]
    public void TypedPayloadIsAccepted()
    {
        var report = ModuleConformance.Inspect(new TypedPayloadModule());

        report.IsValid.Should().BeTrue(string.Join("; ", report.Issues.Select(i => i.Message)));
    }

    [Fact]
    public void InvalidPayloadDeclarationIsReported()
    {
        var report = ModuleConformance.Inspect(new BadPayloadModule());

        report.Issues.Select(issue => issue.Code).Should().Contain(
            "command.payload-type-invalid");
    }

    [Fact]
    public void GameManifestWithoutPresenceIsDiagnosedAndRefused()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-sdk-load-tests", Guid.NewGuid().ToString("n"));
        var module = Path.Combine(root, "external-sample");
        try
        {
            Directory.CreateDirectory(module);
            var source = Path.GetDirectoryName(typeof(ExternalModule).Assembly.Location)!;
            foreach (var file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(module, Path.GetFileName(file)));
            var manifestPath = Path.Combine(module, "module.json");
            File.WriteAllText(
                manifestPath,
                File.ReadAllText(manifestPath).Replace(
                    "\"schemaVersion\": 5,",
                    "\"schemaVersion\": 5,\n  \"kind\": \"game\","));

            var loaded = LauncherModuleLoader.Load(root, new ModuleServices());

            loaded.Errors.Should().Contain(error =>
                error.Contains("declares kind 'game'", StringComparison.Ordinal));
            loaded.Modules.Should().BeEmpty();
        }
        finally
        {
            if (Directory.Exists(root))
                TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void AccountProvidersAndShareGamesAreCapturedAndDeduplicated()
    {
        var report = ModuleConformance.Inspect(new DuplicateContributionModule());

        report.AccountProviders.Should().Equal("duplicate-provider", "duplicate-provider");
        report.ShareGames.Should().Equal("duplicate-game", "duplicate-game");
        report.Issues.Select(issue => issue.Code).Should().Contain(
            "account-provider.duplicate", "share-game.duplicate");
    }

    [Fact]
    public void ShareAdapterWithoutPayloadContractIsReported()
    {
        var report = ModuleConformance.Inspect(new MissingPayloadContractModule());

        report.Issues.Select(issue => issue.Code).Should().Contain(
            "share.payload-contract-missing");
    }

    [Fact]
    public void SortingContentGameNeedsASortProviderAndConflictKindMap()
    {
        var report = ModuleConformance.Inspect(new UnsatisfiedContentModule());

        report.Issues.Select(issue => issue.Code).Should().Contain(
            "content-sort-provider.missing", "content.conflict-kind-map-missing");
    }

    [Fact]
    public void ContentSortProvidersAreCapturedAndDeduplicated()
    {
        var report = ModuleConformance.Inspect(new DuplicateSortProviderModule());

        report.ContentSortProviders.Should().Equal("eco:sort", "eco:sort");
        report.Issues.Select(issue => issue.Code).Should().Contain(
            "content-sort-provider.duplicate");
    }

    private sealed class UndeclaredOwnerModule : ILauncherModule
    {
        public string Id => "undeclared-owner";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder)
        {
            builder.AddPlugin(new PluginId("re.sample.owner"), new NoopPlugin());
            builder.AddGame(new FakeGameStatus("eco:conformance"), new PluginId("re.sample.missing"));
        }
    }

    private sealed class UndeclaredAttachmentModule : ILauncherModule
    {
        public string Id => "undeclared-attachment";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder)
        {
            builder.AddPlugin(new PluginId("re.sample.owner"), new NoopPlugin());
            builder.Attach(new PluginId("re.sample.missing"), new FakeAttachment());
        }
    }

    private sealed class DeclaredOwnershipModule : ILauncherModule
    {
        public string Id => "declared-ownership";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder)
        {
            builder.AddPlugin(new PluginId("re.sample.owner"), new NoopPlugin());
            builder.AddGame(new FakeGameStatus("eco:conformance"), new PluginId("re.sample.owner"));
            builder.Attach(new PluginId("re.sample.owner"), new FakeAttachment());
        }
    }

    private sealed class NoopPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) => _ = builder;

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeGameStatus(string id) : IGameStatus
    {
        public string Id => id;

        public string DisplayName => id;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(id, id, false, string.Empty, []));
    }

    private sealed class FakeAttachment : IPluginAttachment
    {
        public bool IsSuspended { get; private set; }

        public void Suspend() => IsSuspended = true;

        public void Resume() => IsSuspended = false;

        public void Dispose() { }
    }

    private sealed class DuplicateContributionModule : ILauncherModule
    {
        public string Id => "duplicate-contributions";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder)
        {
            builder.AddAccountProvider(new FakeAccountProvider());
            builder.AddAccountProvider(new FakeAccountProvider());
            builder.AddShareGame(new FakeShareGame());
            builder.AddShareGame(new FakeShareGame());
        }
    }

    private sealed class FakeAccountProvider : Re.Accounts.IAccountProvider
    {
        public string Id => "duplicate-provider";

        public string DisplayName => "Duplicate provider";

        public IReadOnlyCollection<string> Capabilities => ["test:login"];

        public Task<Re.Accounts.AccountLoginResult> LoginAsync(
            Re.Accounts.AccountLoginRequest request,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<Re.Accounts.AccountLoginResult> RefreshAsync(
            Re.Accounts.Account account,
            Re.Accounts.AccountCredential current,
            CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeShareGame
        : Re.Product.Sharing.IShareGame, Re.Product.Sharing.IShareGamePayloadContract
    {
        public Re.Product.Sharing.SharePayloadContract PayloadContract =>
            Re.Product.Sharing.SharePayloadContract.Normalized;

        public string GameId => "duplicate-game";

        public string DisplayName => "Duplicate game";

        public Task<IReadOnlyList<Re.Product.Sharing.ShareLocalTarget>> ListTargetsAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Re.Product.Sharing.ShareLocalTarget>>([]);

        public Task<Re.Product.Sharing.ShareCapture> CaptureAsync(
            Re.Product.Sharing.ShareCaptureRequest request,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<Re.Product.Sharing.SharePreview> PreviewAsync(
            Re.Product.Sharing.SharePreviewRequest request,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<Re.Product.Sharing.ShareApplyResult> ApplyAsync(
            Re.Product.Sharing.ShareApplyRequest request,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<string?> FingerprintAsync(
            string localTargetId,
            CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
    }

    private sealed class MissingPayloadContractModule : ILauncherModule
    {
        public string Id => "missing-payload-contract";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder) =>
            builder.AddShareGame(new NoContractShareGame());
    }

    private sealed class NoContractShareGame : Re.Product.Sharing.IShareGame
    {
        public string GameId => "no-contract";
        public string DisplayName => "No contract";

        public Task<IReadOnlyList<Re.Product.Sharing.ShareLocalTarget>> ListTargetsAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Re.Product.Sharing.ShareLocalTarget>>([]);

        public Task<Re.Product.Sharing.ShareCapture> CaptureAsync(
            Re.Product.Sharing.ShareCaptureRequest request,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<Re.Product.Sharing.SharePreview> PreviewAsync(
            Re.Product.Sharing.SharePreviewRequest request,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<Re.Product.Sharing.ShareApplyResult> ApplyAsync(
            Re.Product.Sharing.ShareApplyRequest request,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<string?> FingerprintAsync(
            string localTargetId,
            CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
    }

    private sealed class UnsatisfiedContentModule : ILauncherModule
    {
        public string Id => "unsatisfied-content";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder)
        {
            builder.AddGame(new SortingNoProviderGame());
            builder.AddGame(new ContentGameWithoutMap());
        }
    }

    private sealed class SortingNoProviderGame : IGameStatus, IContentEdit
    {
        public string Id => "eco:sorting";
        public string DisplayName => Id;
        public string GameId => Id;
        public ContentEditView Edits { get; } = new(Sort: true);

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));

        public Task<ContentProfile> SetEnabledAsync(
            ContentToggleRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ContentProfile> ReorderAsync(
            ContentOrderRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ContentProfile> SortAsync(
            ContentSortRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class ContentGameWithoutMap : IGameStatus, IContentGame
    {
        public string Id => "eco:content";
        public string DisplayName => Id;
        public string GameId => Id;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));

        public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentProfile>>([]);

        public Task<IReadOnlyList<ContentPackage>> SearchAsync(
            ContentQuery query, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentPackage>>([]);

        public Task<ContentResolution> ResolveAsync(
            ContentPlanRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ContentResolution(true, []));
    }

    private sealed class DuplicateSortProviderModule : ILauncherModule
    {
        public string Id => "duplicate-sort-provider";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder)
        {
            builder.AddContentSortProvider(new FakeSortProvider());
            builder.AddContentSortProvider(new FakeSortProvider());
        }
    }

    private sealed class FakeSortProvider : IContentSortProvider
    {
        public string GameId => "eco:sort";

        public Task<ContentSortPlan> PlanAsync(
            ContentSortProviderRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ContentSortPlan(
                request.InstanceId, [], [], []));
    }

    private sealed class TypedPayloadModule : ILauncherModule
    {
        public string Id => "typed-payload";

        public IReadOnlyList<ModuleCommandGroup> Groups => [new("payload", "Payload root")];

        public void Configure(IModuleConfiguration builder) =>
            builder.AddPlugin(new PluginId("re.sample.payload"), new TypedPayloadPlugin());
    }

    private sealed class TypedPayloadPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.AddCommand<TypedPayloadCommand, EmptyPayloadInput, ProductCommandResult>();

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    [Payload(typeof(TypedPayloadView))]
    [Command("re.product/payload.typed")]
    private sealed class TypedPayloadCommand : ICommand<EmptyPayloadInput, ProductCommandResult>
    {
        public Task<ProductCommandResult> HandleAsync(
            EmptyPayloadInput input, IExecutionContext context, CancellationToken ct) =>
            Task.FromResult(ProductCommandResult.Success("ok", "yes"));
    }

    private sealed record TypedPayloadView(string Value);

    private sealed class BadPayloadModule : ILauncherModule
    {
        public string Id => "bad-payload";

        public IReadOnlyList<ModuleCommandGroup> Groups => [new("payload", "Payload root")];

        public void Configure(IModuleConfiguration builder) =>
            builder.AddPlugin(new PluginId("re.sample.bad-payload"), new BadPayloadPlugin());
    }

    private sealed class BadPayloadPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.AddCommand<GenericPayloadCommand, EmptyPayloadInput, ProductCommandResult>();

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    [Payload(typeof(GenericPayload<>))]
    [Command("re.product/payload.generic")]
    private sealed class GenericPayloadCommand : ICommand<EmptyPayloadInput, ProductCommandResult>
    {
        public Task<ProductCommandResult> HandleAsync(
            EmptyPayloadInput input, IExecutionContext context, CancellationToken ct) =>
            Task.FromResult(ProductCommandResult.Success("ok", "yes"));
    }

    private sealed record GenericPayload<T>(T Value);

    private sealed record EmptyPayloadInput;

    [Fact]
    public void ValidContractPointAndContributionPassConformance()
    {
        var report = ModuleConformance.Inspect(new ValidContractModule());

        report.IsValid.Should().BeTrue(string.Join("; ", report.Issues.Select(i => i.Message)));
    }

    [Fact]
    public void MalformedContractDeclarationsAndPoliciesAreReported()
    {
        var report = ModuleConformance.Inspect(new BadContractDeclarationModule());

        report.IsValid.Should().BeFalse();
        report.Issues.Select(issue => issue.Code).Should().Contain(
            "plugin.id-invalid",
            "contract.point-id-invalid",
            "contract.version-invalid",
            "contract.operation-duplicate",
            "contract.policy-invalid",
            "contract.point-duplicate");
    }

    [Fact]
    public void MalformedContractContributionsAreReported()
    {
        var report = ModuleConformance.Inspect(new BadContractContributionModule());

        report.IsValid.Should().BeFalse();
        report.Issues.Select(issue => issue.Code).Should().Contain(
            "contract.contribution-id-invalid",
            "contract.contribution-invalid",
            "contract.contribution-handler-invalid",
            "contract.contribution-descriptor-invalid",
            "contract.contribution-description-invalid",
            "contract.contribution-duplicate",
            "contract.contribution-type-invalid");
    }

    private sealed class ValidContractModule : ILauncherModule
    {
        public string Id => "valid-contract";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder)
        {
            builder.AddPlugin(new PluginId("re.contract.owner"), new ValidContractOwnerPlugin());
            builder.AddPlugin(new PluginId("re.contract.provider"), new ValidContractProviderPlugin());
        }
    }

    private sealed class ValidContractOwnerPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.DefineExtensionPoint(
                new ExtensionPointContractDeclaration(
                    new ExtensionPointContract(
                        new ExtensionPointId("acme/extensions@1"),
                        "acme/extension-contract@1",
                        Version: 1,
                        Digest: "sha256-fixture"),
                    ["plan", "echo"]),
                new ExtensionPointPolicy(
                    Cardinality.Many,
                    Ordering.Priority,
                    OnConflict.AllHonored,
                    MinimumTrust: TrustLevel.Unsigned,
                    Wire: WireMode.Serializable));

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class ValidContractProviderPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.Contribute(
                new ExtensionPointId("acme/extensions@1"),
                new ExtensionContractContribution(
                    """{"name":"acme.planner"}""",
                    (_, _, _) => ValueTask.FromResult(
                        ExtensionOperationReply.Success("{}"u8.ToArray()))),
                new ContributionMeta(10, "Acme planner") { Id = "planner" });

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class BadContractDeclarationModule : ILauncherModule
    {
        public string Id => "bad-contract-declarations";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder)
        {
            builder.AddPlugin(new PluginId("re.contract.bad"), new BadDeclarationPlugin());
            builder.AddPlugin(new PluginId("bad/plugin"), new DuplicatePolicyPlugin());
        }
    }

    private sealed class BadDeclarationPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            builder.DefineExtensionPoint(
                new ExtensionPointContractDeclaration(
                    new ExtensionPointContract(
                        new ExtensionPointId("acme/bad-ops@1"), "acme/bad", 1, null),
                    ["plan", "plan"]),
                new ExtensionPointPolicy());
            builder.DefineExtensionPoint(
                new ExtensionPointContractDeclaration(
                    new ExtensionPointContract(
                        new ExtensionPointId("acme/zero@1"), "acme/zero", 0, null),
                    ["plan"]),
                new ExtensionPointPolicy());
            builder.DefineExtensionPoint(
                new ExtensionPointContractDeclaration(
                    new ExtensionPointContract(
                        new ExtensionPointId("bad point id"), "acme/bad-point", 1, null),
                    ["plan"]),
                new ExtensionPointPolicy());
            builder.DefineExtensionPoint(
                new ExtensionPointContractDeclaration(
                    new ExtensionPointContract(
                        new ExtensionPointId("acme/dup@1"), "acme/dup", 1, null),
                    ["plan"]),
                new ExtensionPointPolicy());
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class DuplicatePolicyPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.DefineExtensionPoint(
                new ExtensionPointContractDeclaration(
                    new ExtensionPointContract(
                        new ExtensionPointId("acme/dup@1"), "acme/dup", 1, null),
                    ["plan"]),
                new ExtensionPointPolicy((Cardinality)99));

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class BadContractContributionModule : ILauncherModule
    {
        public string Id => "bad-contract-contributions";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder)
        {
            builder.AddPlugin(new PluginId("re.contract.owner"), new ValidContractOwnerPlugin());
            builder.AddPlugin(new PluginId("re.contract.provider"), new BadContractProviderPlugin());
            builder.AddPlugin(
                new PluginId(new string('p', 120)), new LongContributionIdPlugin());
        }
    }

    private sealed class BadContractProviderPlugin : IPlugin
    {
        private static readonly ExtensionPointId Point = new("acme/extensions@1");

        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(
                Point,
                new ExtensionContractContribution(
                    """{"ok":true}""",
                    (_, _, _) => ValueTask.FromResult(
                        ExtensionOperationReply.Success("{}"u8.ToArray()))),
                new ContributionMeta { Id = "bad key" });
            builder.Contribute(
                Point,
                new ExtensionContractContribution(
                    """{"ok":true}""",
                    null!),
                new ContributionMeta { Id = "no-handler" });
            builder.Contribute(
                Point,
                new ExtensionContractContribution(
                    "{not-json",
                    (_, _, _) => ValueTask.FromResult(
                        ExtensionOperationReply.Success("{}"u8.ToArray()))),
                new ContributionMeta { Id = "bad-descriptor" });
            builder.Contribute(
                Point,
                new ExtensionContractContribution(
                    """{"ok":true}""",
                    (_, _, _) => ValueTask.FromResult(
                        ExtensionOperationReply.Success("{}"u8.ToArray()))),
                new ContributionMeta(0, new string('d', 513)) { Id = "long-description" });
            builder.Contribute(
                Point,
                new ExtensionContractContribution(
                    """{"ok":true}""",
                    (_, _, _) => ValueTask.FromResult(
                        ExtensionOperationReply.Success("{}"u8.ToArray()))),
                new ContributionMeta { Id = "dup" });
            builder.Contribute(
                Point,
                new ExtensionContractContribution(
                    """{"ok":true}""",
                    (_, _, _) => ValueTask.FromResult(
                        ExtensionOperationReply.Success("{}"u8.ToArray()))),
                new ContributionMeta { Id = "dup" });
            builder.Contribute(Point, (ExtensionContractContribution)null!);
            builder.Contribute(
                Point,
                new ExtensionContractContribution(
                    """{"ok":true}""",
                    (_, _, _) => ValueTask.FromResult(
                        ExtensionOperationReply.Success("{}"u8.ToArray()))),
                new ContributionMeta { Id = "bad/key" });
            builder.Contribute<string>(Point, "wrong-type");
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class LongContributionIdPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.Contribute(
                new ExtensionPointId("acme/extensions@1"),
                new ExtensionContractContribution(
                    """{"ok":true}""",
                    (_, _, _) => ValueTask.FromResult(
                        ExtensionOperationReply.Success("{}"u8.ToArray()))),
                new ContributionMeta { Id = "provider" });

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class NoPresenceModule : ILauncherModule
    {
        public string Id => "no-presence";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder)
        {
        }
    }

    private sealed class BadModule : ILauncherModule
    {
        public string Id => "bad";

        public IReadOnlyList<ModuleCommandGroup> Groups => [new("good", "declared root")];

        public void Configure(IModuleConfiguration builder)
        {
            var id = new PluginId("re.sample.bad");
            builder.AddPlugin(id, new BadPlugin());
            builder.AddPlugin(id, new BadPlugin());
        }
    }

    private sealed class BadPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.AddCommand<BadCommand, BadInput, ProductCommandResult>();

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    [Command("re.product/other.hello")]
    private sealed class BadCommand : ICommand<BadInput, ProductCommandResult>
    {
        public Task<ProductCommandResult> HandleAsync(
            BadInput input, IExecutionContext context, CancellationToken ct) =>
            Task.FromResult(ProductCommandResult.Success("ok", "yes"));
    }

    private sealed record BadInput;
}
