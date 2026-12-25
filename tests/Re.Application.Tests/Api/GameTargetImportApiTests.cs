using System.Text.Json;
using FluentAssertions;
using Re.Application.Api;
using Re.Application.Product;
using Re.Product;
using Re.Product.Api;

namespace Re.Application.Tests.Api;

public sealed class GameTargetImportApiTests
{
    private static readonly ConsentGrant WriteGrant = new(Granted: [EffectKind.Write]);

    private static readonly ConsentGrant DownloadGrant =
        new(Granted: [EffectKind.Write, EffectKind.Network]);

    private static ApplicationRuntime Create(IGameStatus game)
    {
        var registry = new GameStatusRegistry();
        registry.Add(game);
        return ApplicationRuntime.Create(new ApplicationApiDependencies
        {
            Games = registry,
            Targets = new GameTargetRegistry(registry),
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
            Time = new FixedTimeProvider(ApiFixtures.Start),
        });
    }

    private static GameWorkspaceLayout Layout(bool downloads, params string[] extensions) =>
        new("Instances", GameTargetKind.Instance)
        {
            Import = new GameArchiveImport("Example pack", extensions, Downloads: downloads),
        };

    [Fact]
    public async Task Import_validates_declared_format_path_and_grants_then_refreshes_targets_content_and_games()
    {
        var root = Directory.CreateTempSubdirectory("rook-import-api-");
        try
        {
            var archive = Path.Combine(root.FullName, "My Pack.MRPACK");
            var other = Path.Combine(root.FullName, "notes.txt");
            var directory = Path.Combine(root.FullName, "folder.zip");
            await File.WriteAllTextAsync(archive, "pack");
            await File.WriteAllTextAsync(other, "notes");
            Directory.CreateDirectory(directory);

            var game = new ImportGame
            {
                Capabilities = new GameCapabilities { Workspace = Layout(true, ".mrpack", ".zip") },
            };
            var runtime = Create(game);

            var missingConsent = () => runtime.Api.CreateTargetAsync(
                new GameTargetCreateCommand("eco:import", "Pack")
                {
                    ImportPath = archive,
                });
            (await missingConsent.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

            var wrongExtension = () => runtime.Api.CreateTargetAsync(
                new GameTargetCreateCommand("eco:import", "Pack", Consent: WriteGrant)
                {
                    ImportPath = other,
                });
            (await wrongExtension.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);

            var relative = () => runtime.Api.CreateTargetAsync(
                new GameTargetCreateCommand("eco:import", "Pack", Consent: WriteGrant)
                {
                    ImportPath = "My Pack.mrpack",
                });
            (await relative.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);

            var missingFile = () => runtime.Api.CreateTargetAsync(
                new GameTargetCreateCommand("eco:import", "Pack", Consent: WriteGrant)
                {
                    ImportPath = Path.Combine(root.FullName, "missing.zip"),
                });
            (await missingFile.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);

            var directoryPath = () => runtime.Api.CreateTargetAsync(
                new GameTargetCreateCommand("eco:import", "Pack", Consent: WriteGrant)
                {
                    ImportPath = directory,
                });
            (await directoryPath.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);

            var options = () => runtime.Api.CreateTargetAsync(
                new GameTargetCreateCommand(
                    "eco:import",
                    "Pack",
                    GameTargetKind.Instance,
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["version"] = "1.20.1" },
                    WriteGrant)
                {
                    ImportPath = archive,
                });
            (await options.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);

            game.Requests.Should().BeEmpty("invalid imports must never reach the game lifecycle");

            var offline = await runtime.Api.CreateTargetAsync(
                new GameTargetCreateCommand(
                    "eco:import",
                    "Pack",
                    GameTargetKind.Instance,
                    Consent: WriteGrant)
                {
                    ImportPath = archive,
                });
            var offlineOutcome = await offline.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            offlineOutcome.IsSuccess.Should().BeTrue(offlineOutcome.Error?.Message);
            var request = game.Requests.Should().ContainSingle().Subject;
            request.ImportPath.Should().Be(Path.GetFullPath(archive));
            request.AllowDownload.Should().BeFalse();
            request.Options.Should().BeNull();
            request.Name.Should().Be("Pack");
            request.Kind.Should().Be(GameTargetKind.Instance);

            var targetId = offlineOutcome.Value!.Id;
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                var events = await ApiFixtures.CollectUntilAsync(
                    runtime.Api.WatchStateAsync(
                        new StateCursor(0, "gen-1", runtime.State.DaemonEpoch), null, cts.Token),
                    state => state.Revision >= 3);
                var domains = events.OfType<DomainChangedEvent>().ToArray();
                domains.Should().Contain(domain =>
                    domain.Domain == "games"
                    && domain.GameId == "eco:import"
                    && domain.TargetId == targetId
                    && domain.OperationId == offline.OperationId);
                domains.Should().Contain(domain =>
                    domain.Domain == "targets"
                    && domain.GameId == "eco:import"
                    && domain.TargetId == targetId
                    && domain.OperationId == offline.OperationId);
                domains.Should().Contain(domain =>
                    domain.Domain == "content"
                    && domain.GameId == "eco:import"
                    && domain.InstanceId == targetId
                    && domain.OperationId == offline.OperationId);
            }
            var targets = await runtime.Api.QueryTargetsAsync(
                new TargetsQuery(GameId: "eco:import"));
            targets.Items.Should().ContainSingle(target => target.Id == targetId);

            var online = await runtime.Api.CreateTargetAsync(
                new GameTargetCreateCommand(
                    "eco:import",
                    "Pack online",
                    GameTargetKind.Instance,
                    Consent: DownloadGrant)
                {
                    ImportPath = archive,
                });
            var onlineOutcome = await online.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            onlineOutcome.IsSuccess.Should().BeTrue(onlineOutcome.Error?.Message);
            game.Requests.Should().HaveCount(2);
            game.Requests[1].ImportPath.Should().Be(Path.GetFullPath(archive));
            game.Requests[1].AllowDownload.Should().BeTrue();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Import_refuses_undeclared_or_malformed_formats_and_ignores_undeclared_download_consent()
    {
        var root = Directory.CreateTempSubdirectory("rook-import-unsupported-");
        try
        {
            var archive = Path.Combine(root.FullName, "Pack.zip");
            await File.WriteAllTextAsync(archive, "pack");

            var plainGame = new ImportGame();
            var plainRuntime = Create(plainGame);
            var undeclared = () => plainRuntime.Api.CreateTargetAsync(
                new GameTargetCreateCommand("eco:import", "Pack", Consent: WriteGrant)
                {
                    ImportPath = archive,
                });
            (await undeclared.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be(GameTargetErrorCodes.NoCreate);

            var emptyDeclaration = new ImportGame
            {
                Capabilities = new GameCapabilities { Workspace = Layout(false) },
            };
            var emptyRuntime = Create(emptyDeclaration);
            var empty = () => emptyRuntime.Api.CreateTargetAsync(
                new GameTargetCreateCommand("eco:import", "Pack", Consent: WriteGrant)
                {
                    ImportPath = archive,
                });
            (await empty.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be(GameTargetErrorCodes.NoCreate);

            var malformedDeclaration = new ImportGame
            {
                Capabilities = new GameCapabilities { Workspace = Layout(false, "zip") },
            };
            var malformedRuntime = Create(malformedDeclaration);
            var malformed = () => malformedRuntime.Api.CreateTargetAsync(
                new GameTargetCreateCommand("eco:import", "Pack", Consent: WriteGrant)
                {
                    ImportPath = archive,
                });
            (await malformed.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be(GameTargetErrorCodes.NoCreate);

            var missingGame = () => plainRuntime.Api.CreateTargetAsync(
                new GameTargetCreateCommand("eco:missing", "Pack", Consent: WriteGrant)
                {
                    ImportPath = archive,
                });
            (await missingGame.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be(GameTargetErrorCodes.NoGame);

            var localOnly = new ImportGame
            {
                Capabilities = new GameCapabilities { Workspace = Layout(false, ".zip") },
            };
            var localRuntime = Create(localOnly);
            var local = await localRuntime.Api.CreateTargetAsync(
                new GameTargetCreateCommand("eco:import", "Local", Consent: DownloadGrant)
                {
                    ImportPath = archive,
                });
            var localOutcome = await local.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            localOutcome.IsSuccess.Should().BeTrue(localOutcome.Error?.Message);
            localOnly.Requests.Should().ContainSingle().Which.AllowDownload.Should().BeFalse(
                "a network grant must not enable downloads when the game did not declare them");
            plainGame.Requests.Should().BeEmpty();
            emptyDeclaration.Requests.Should().BeEmpty();
            malformedDeclaration.Requests.Should().BeEmpty();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Import_idempotency_binds_the_exact_archive_path_and_joins_a_live_retry()
    {
        var root = Directory.CreateTempSubdirectory("rook-import-idempotency-");
        try
        {
            var firstPath = Path.Combine(root.FullName, "first.zip");
            var secondPath = Path.Combine(root.FullName, "second.zip");
            await File.WriteAllTextAsync(firstPath, "first");
            await File.WriteAllTextAsync(secondPath, "second");

            var game = new ImportGame
            {
                Capabilities = new GameCapabilities { Workspace = Layout(true, ".zip") },
                Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
                Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            };
            var runtime = Create(game);
            var command = new GameTargetCreateCommand(
                "eco:import", "Pack", GameTargetKind.Instance, Consent: WriteGrant)
            {
                ImportPath = firstPath,
            };
            var live = await runtime.Api.CreateTargetAsync(command, idempotencyKey: "import-key");
            await game.Started!.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var duplicate = await runtime.Api.CreateTargetAsync(
                command, idempotencyKey: "import-key");
            duplicate.AlreadyRunning.Should().BeTrue();
            duplicate.OperationId.Should().Be(live.OperationId);

            var changedPath = command with { ImportPath = secondPath };
            var pathConflict = () => runtime.Api.CreateTargetAsync(
                changedPath, idempotencyKey: "import-key");
            (await pathConflict.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be(ApiErrorCodes.OperationIdConflict);

            var changedConsent = command with { Consent = DownloadGrant };
            var consentConflict = () => runtime.Api.CreateTargetAsync(
                changedConsent, idempotencyKey: "import-key");
            (await consentConflict.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be(ApiErrorCodes.OperationIdConflict);

            game.Gate!.TrySetResult();
            var outcome = await live.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            outcome.IsSuccess.Should().BeTrue(outcome.Error?.Message);
            game.Requests.Should().ContainSingle();
            game.Requests[0].ImportPath.Should().Be(Path.GetFullPath(firstPath));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Import_contract_roundtrips_through_the_application_json_context()
    {
        var command = new GameTargetCreateCommand(
            "eco:import", "Pack", GameTargetKind.Instance, Consent: WriteGrant)
        {
            ImportPath = "/tmp/pack.mrpack",
        };
        var json = JsonSerializer.Serialize(
            command, ApplicationApiJsonContext.Default.GameTargetCreateCommand);
        json.Should().Contain("\"importPath\":\"/tmp/pack.mrpack\"");
        var decoded = JsonSerializer.Deserialize(
            json, ApplicationApiJsonContext.Default.GameTargetCreateCommand)!;
        decoded.ImportPath.Should().Be("/tmp/pack.mrpack");
        decoded.Name.Should().Be("Pack");

        var layout = Layout(true, ".mrpack", ".zip");
        var layoutJson = JsonSerializer.Serialize(
            layout, ApplicationApiJsonContext.Default.GameWorkspaceLayout);
        var decodedLayout = JsonSerializer.Deserialize(
            layoutJson, ApplicationApiJsonContext.Default.GameWorkspaceLayout)!;
        decodedLayout.Import.Should().NotBeNull();
        decodedLayout.Import!.Label.Should().Be("Example pack");
        decodedLayout.Import.Extensions.Should().Equal(".mrpack", ".zip");
        decodedLayout.Import.Downloads.Should().BeTrue();
    }

    private sealed class ImportGame : IGameStatus, IGameTargetLifecycle
    {
        private readonly List<GameTarget> _targets = [];

        public string Id => "eco:import";
        public string DisplayName => "Import Game";
        public GameCapabilities Capabilities { get; set; } = new();
        public List<GameTargetCreateRequest> Requests { get; } = [];
        public TaskCompletionSource? Gate { get; set; }
        public TaskCompletionSource? Started { get; set; }

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", [])
            {
                Capabilities = Capabilities,
                Targets = _targets.ToArray(),
                SelectedInstanceId = _targets.FirstOrDefault(target => target.Active)?.Id,
            });

        public async Task<GameTarget> CreateTargetAsync(
            GameTargetCreateRequest request,
            CancellationToken ct = default)
        {
            Requests.Add(request);
            Started?.TrySetResult();
            var gate = Gate;
            if (gate is not null)
                await gate.Task.WaitAsync(ct);
            var id = request.Name.Trim().ToLowerInvariant().Replace(' ', '-');
            var target = new GameTarget(
                Id,
                DisplayName,
                id,
                request.Name,
                request.Kind,
                GameTargetIsolation.Isolated,
                "1.0",
                0,
                Active: _targets.Count == 0)
            {
                Capabilities = [GameTargetCapabilities.Launch],
                Rules = new GameTargetRules(CanSelect: true, CanCreate: true, CanDelete: true),
            };
            _targets.Add(target);
            return target;
        }

        public Task DeleteTargetAsync(string targetId, CancellationToken ct = default)
        {
            _targets.RemoveAll(target =>
                string.Equals(target.Id, targetId, StringComparison.Ordinal));
            return Task.CompletedTask;
        }
    }
}
