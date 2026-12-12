using FluentAssertions;
using Re.Application.Doctor;
using Re.Product;
using Xunit;

namespace Re.Application.Tests.Doctor;

public sealed class ContentDeploymentDoctorProbeTests
{
    [Fact]
    public async Task InspectsEveryDeploymentStateWithoutPlanning()
    {
        var game = new DeploymentGame
        {
            State = new ContentDeploymentState(
                "main",
                "revision",
                ContentDeploymentMethods.Copy,
                [
                    new ContentFileState(
                        new ContentFileTarget("instance", "mods/missing.jar"),
                        "missing", ContentDeploymentStates.Missing, null, "a"),
                    new ContentFileState(
                        new ContentFileTarget("instance", "mods/edited.jar"),
                        "edited", ContentDeploymentStates.Modified, "b", "a"),
                    new ContentFileState(
                        new ContentFileTarget("instance", "mods/local.jar"),
                        null, ContentDeploymentStates.Untracked, "c", null),
                    new ContentFileState(
                        new ContentFileTarget("instance", "mods/adopted.jar"),
                        "adopted", ContentDeploymentStates.External, "d", "d"),
                ],
                [
                    new ContentFileConflict(
                        new ContentFileTarget("instance", "mods/a.jar"),
                        ["a", "b"],
                        ContentDeploymentErrorCodes.DuplicateTarget,
                        "absolute /secret/path must not escape",
                        "a"),
                ],
                []),
        };
        var registry = new GameStatusRegistry();
        registry.Add(game);

        var findings = await new ContentDeploymentDoctorProbe(registry).InspectAsync();

        findings.Select(finding => finding.Code).Should().BeEquivalentTo(
        [
            DoctorCodes.ContentDeploymentMissing,
            DoctorCodes.ContentDeploymentModified,
            DoctorCodes.ContentDeploymentUntracked,
            DoctorCodes.ContentDeploymentConflict,
        ]);
        findings.Should().NotContain(finding => finding.Code == DoctorCodes.ContentDeploymentOk);
        findings.Single(finding => finding.Code == DoctorCodes.ContentDeploymentMissing)
            .RepairDisposition.Should().Be(DoctorRepairDisposition.ManagedState);
        findings.Single(finding => finding.Code == DoctorCodes.ContentDeploymentModified)
            .RepairDisposition.Should().Be(DoctorRepairDisposition.UserOwnedData);
        findings.Single(finding => finding.Code == DoctorCodes.ContentDeploymentConflict)
            .Details!["kind"].Should().Be(ContentDeploymentErrorCodes.DuplicateTarget);
        findings.Single(finding => finding.Code == DoctorCodes.ContentDeploymentConflict)
            .Details!["entries"].Should().Be("a,b");
        findings.Should().NotContain(finding =>
            (finding.Message ?? string.Empty).Contains("/secret/path", StringComparison.Ordinal));
        game.InspectCalls.Should().Be(1);
        game.PlanCalls.Should().Be(0);
    }

    [Fact]
    public async Task HealthyDeploymentAndNoCapabilityAreInformationOnly()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new DeploymentGame());
        var healthy = await new ContentDeploymentDoctorProbe(registry).InspectAsync();
        healthy.Should().ContainSingle()
            .Which.Code.Should().Be(DoctorCodes.ContentDeploymentOk);

        var empty = new GameStatusRegistry();
        empty.Add(new PlainGame());
        var none = await new ContentDeploymentDoctorProbe(empty).InspectAsync();
        none.Should().ContainSingle()
            .Which.Code.Should().Be(DoctorCodes.ContentDeploymentNone);
    }

    [Fact]
    public async Task AFailedInspectionDropsTheExceptionText()
    {
        const string sentinel = "refresh-token-sentinel";
        var registry = new GameStatusRegistry();
        registry.Add(new DeploymentGame { Failure = new IOException(sentinel) });

        var findings = await new ContentDeploymentDoctorProbe(registry).InspectAsync();

        var finding = findings.Should().ContainSingle().Subject;
        finding.Code.Should().Be(DoctorCodes.ContentDeploymentInspectFailed);
        finding.Severity.Should().Be(DoctorSeverity.Warning);
        finding.Message.Should().NotContain(sentinel);
        finding.Details!["game"].Should().Be("eco:deploy");
        finding.Details!["instance"].Should().Be("main");
    }

    [Fact]
    public async Task NullProfilesAndNullStatesBecomeInspectFailures()
    {
        var profiles = new GameStatusRegistry();
        profiles.Add(new DeploymentGame { NullProfiles = true });
        var profileFindings = await new ContentDeploymentDoctorProbe(profiles).InspectAsync();
        profileFindings.Should().ContainSingle()
            .Which.Code.Should().Be(DoctorCodes.ContentDeploymentInspectFailed);

        var state = new GameStatusRegistry();
        state.Add(new DeploymentGame { NullState = true });
        var stateFindings = await new ContentDeploymentDoctorProbe(state).InspectAsync();
        stateFindings.Should().ContainSingle()
            .Which.Code.Should().Be(DoctorCodes.ContentDeploymentInspectFailed);
    }

    [Fact]
    public async Task NullStateListsAreTreatedAsEmpty()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new DeploymentGame
        {
            State = new ContentDeploymentState(
                "main", "revision", ContentDeploymentMethods.Copy,
                null!, null!, null!),
        });

        var findings = await new ContentDeploymentDoctorProbe(registry).InspectAsync();

        findings.Should().ContainSingle()
            .Which.Code.Should().Be(DoctorCodes.ContentDeploymentOk);
    }

    [Fact]
    public async Task NullConflictTargetsAndEntryListsAreIgnored()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new DeploymentGame
        {
            State = new ContentDeploymentState(
                "main", "revision", ContentDeploymentMethods.Copy,
                [],
                [new ContentFileConflict(null!, null!, "kind", "message", null)],
                []),
        });

        var findings = await new ContentDeploymentDoctorProbe(registry).InspectAsync();

        findings.Should().ContainSingle()
            .Which.Code.Should().Be(DoctorCodes.ContentDeploymentOk);
    }

    private sealed class DeploymentGame : IGameStatus, IContentGame, IContentDeployment
    {
        public string Id => "eco:deploy";

        public string DisplayName => "Deploy";

        public string GameId => Id;

        public int InspectCalls { get; private set; }

        public int PlanCalls { get; private set; }

        public ContentDeploymentState State { get; init; } = new(
            "main", "revision", ContentDeploymentMethods.Copy, [], [], []);

        public Exception? Failure { get; init; }

        public bool NullProfiles { get; init; }

        public bool NullState { get; init; }

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));

        public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(
            CancellationToken ct = default) =>
            NullProfiles
                ? Task.FromResult<IReadOnlyList<ContentProfile>>(null!)
                : Task.FromResult<IReadOnlyList<ContentProfile>>(
                [
                    new ContentProfile(Id, "main", "Main", "1.0", [], new ContentPolicy()),
                ]);

        public Task<IReadOnlyList<ContentPackage>> SearchAsync(
            ContentQuery query, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentPackage>>([]);

        public Task<ContentResolution> ResolveAsync(
            ContentPlanRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ContentResolution(true, []));

        public Task<ContentDeploymentState> InspectAsync(
            string instanceId, bool deep = false, CancellationToken ct = default)
        {
            InspectCalls++;
            if (Failure is not null)
                return Task.FromException<ContentDeploymentState>(Failure);
            return NullState
                ? Task.FromResult<ContentDeploymentState>(null!)
                : Task.FromResult(State with { InstanceId = instanceId });
        }

        public Task<ContentDeploymentPlan> PlanAsync(
            string instanceId,
            string method = ContentDeploymentMethods.Auto,
            CancellationToken ct = default)
        {
            PlanCalls++;
            throw new NotSupportedException();
        }

        public Task<ContentDeploymentResult> ApplyAsync(
            ContentDeploymentRequest request,
            IProgress<ContentApplyProgress>? progress = null,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ContentDeploymentRecovery> RecoverAsync(
            string instanceId, CancellationToken ct = default) =>
            Task.FromResult(new ContentDeploymentRecovery(
                instanceId, false, null, ContentDeploymentRecoveryOutcomes.None, []));

        public Task<ContentDeploymentResult> PurgeAsync(
            ContentDeploymentPurgeRequest request,
            IProgress<ContentApplyProgress>? progress = null,
            CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class PlainGame : IGameStatus
    {
        public string Id => "eco:plain";

        public string DisplayName => "Plain";

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));
    }
}
