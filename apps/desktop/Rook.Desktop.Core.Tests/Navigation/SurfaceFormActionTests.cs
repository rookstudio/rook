using FluentAssertions;
using Re.Application;
using Re.Daemon.Protocol;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;
using Rook.Desktop.Core.Actions;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Actions;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Navigation;

public sealed class SurfaceFormActionTests
{
    private const string SurfaceId = "gallery.tools";
    private const string ItemId = "proton";
    private const string Revision = "rev-1";
    private static readonly StateStamp Stamp = new("gen-1", 0, "epoch-1");

    private static SettingField Field(
        string name,
        string type,
        string label,
        string? value = null,
        IReadOnlyList<string>? choices = null,
        bool readOnly = false) =>
        new(name, type, label, value, choices, readOnly);

    private static ModuleSurface Screen(SurfaceItem item) =>
        new(SurfaceId, "Gallery tools",
            [new SurfaceSection("settings", "Settings", [item])]);

    private static SurfaceItem FormItem(SurfaceForm? form, string id = ItemId) =>
        new(id, "Proton settings", "Tune the compatibility tool", "eco:test")
        {
            Form = form,
        };

    private static SurfaceForm SettingsForm(
        string? revision = Revision,
        IReadOnlyList<SettingField>? fields = null,
        string? submit = "Save",
        IReadOnlyList<string>? effects = null) =>
        new(
            fields ??
            [
                Field("name", "string", "Profile name", "Default"),
                Field("memory_mb", "int", "Memory limit", "2048"),
                Field("enabled", "bool", "Enabled", "true"),
                Field("mode", "enum", "Mode", "local", ["local", "remote"]),
                Field("version", "string", "Version", "9-20", readOnly: true),
            ],
            submit,
            revision,
            effects ?? ["write"]);

    private static EffectPlanView Plan() =>
        new(
            "form-plan-1",
            "form-plan-hash-1",
            CanApply: true,
            [
                new Effect(EffectKind.Write, $"surface:{SurfaceId}/item:{ItemId}"),
                new Effect(EffectKind.Network, $"provider:{SurfaceId}/{ItemId}"),
            ],
            [EffectKind.Write, EffectKind.Network],
            []);

    private static async Task<ShellViewModel> CreateShellAsync(ScriptedApplicationApi api, ModuleSurface surface)
    {
        api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.SnapshotAt([], Stamp) with { Surfaces = [surface] });
        };
        ConfigureFeeds(api);
        var board = new OperationBoard(api);
        var session = new DaemonSessionCoordinator(api, new FakeDaemonControl());
        var navigation = new NavigationCoordinator(initialRoute: new SurfaceRoute(SurfaceId));
        var shell = new ShellViewModel(
            session,
            board,
            navigation,
            new PlanConsentCoordinator());
        await shell.LastSurfaceActivation.TimeoutAsync();
        await AsyncWait.UntilAsync(
            () => shell.Library.HasLoaded
                && shell.Library.Surfaces.Any(candidate => candidate.Id == SurfaceId),
            because: "the surface route loads the shared snapshot before form actions are built");
        return shell;
    }

    private static void ConfigureFeeds(ScriptedApplicationApi api)
    {
        api.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new ModuleRegistryPage(
                [], null, Stamp.CatalogGeneration, Stamp.Revision, Stamp.DaemonEpoch,
                "fixture", "Fixture registry", WorkspaceTestData.At, WorkspaceTestData.At.AddDays(1),
                false, null, [], 0));
        };
        api.QueryApplicationInstallTriggers = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new ApplicationInstallTriggerSnapshot(
                Array.Empty<string>(), WorkspaceTestData.At, false));
        };
        api.QueryTargets = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<GameTarget>([], null, Stamp));
        };
        api.QueryCheckpoints = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<GameTargetCheckpoint>([], null, Stamp));
        };
        api.QueryContentProfiles = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<ContentProfile>([], null, Stamp));
        };
        api.QueryContentUpdates = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<ContentUpdateStatus>([], null, Stamp));
        };
    }

    [Fact]
    public async Task Plan_surface_form_shows_reviewed_effects_and_applies_exact_grant()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        var surface = Screen(FormItem(SettingsForm()));
        PlanSurfaceFormActionTests.ConfigureOperation(api, feed, "op-form");
        SurfaceFormRequest? planned = null;
        SurfaceFormRequest? submitted = null;
        ConsentGrant? capturedGrant = null;
        string? capturedKey = null;
        var planCalls = 0;
        var submitCalls = 0;
        api.PlanSurfaceForm = (request, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            planCalls++;
            planned = request;
            return Task.FromResult(Plan());
        };
        api.SubmitSurfaceForm = (request, grant, key, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            submitCalls++;
            submitted = request;
            capturedGrant = grant;
            capturedKey = key;
            return Task.FromResult(ActionTestSupport.Handle<bool>(
                "op-form",
                (after, token) => feed.Watch("op-form", after, token)));
        };
        using var shell = await CreateShellAsync(api, surface);
        var request = new SurfaceFormRequest(
            SurfaceId,
            ItemId,
            Revision,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["name"] = "Default",
                ["memory_mb"] = "2048",
                ["enabled"] = "true",
                ["mode"] = "local",
            });

        var accepted = shell.TryCreateSurfaceForm(SurfaceId, ItemId, request, out var review, out var error);

        accepted.Should().BeTrue();
        error.Should().BeNull();
        review.Should().NotBeNull();
        review!.ItemTitle.Should().Be("Proton settings");
        review.Revision.Should().Be(Revision);
        review.Submit.Should().Be("Save");
        review.Changes.Select(change => (change.Name, change.Label, change.Value)).Should().Equal(
            ("name", "Profile name", "Default"),
            ("memory_mb", "Memory limit", "2048"),
            ("enabled", "Enabled", "true"),
            ("mode", "Mode", "local"));
        review.Changes.Should().NotContain(change => change.Name == "version",
            "read-only fields are displayed but never submitted");

        var planReview = await review.Action.PlanAsync();

        planReview.Should().NotBeNull();
        planCalls.Should().Be(1);
        planned.Should().Be(request);
        review.Action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        review.Action.RequiredGrants.Should().Equal(EffectKind.Write, EffectKind.Network);
        review.Action.Effects.Select(effect => effect.Kind).Should().Equal(EffectKind.Write, EffectKind.Network);
        review.Action.CanApply.Should().BeTrue();

        var refused = await review.Action.ApplyAsync(new PlanApproval(true, []));
        refused.Should().BeNull();
        submitCalls.Should().Be(0);
        review.Action.Error!.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var session = await review.Action.ApplyAsync(PlanApproval.Confirm(planReview!.Plan));

        session.Should().NotBeNull();
        submitCalls.Should().Be(1);
        submitted.Should().Be(request);
        capturedKey.Should().Be(review.Action.IdempotencyKey);
        capturedGrant.Should().NotBeNull();
        capturedGrant!.PlanId.Should().Be("form-plan-1");
        capturedGrant.PlanHash.Should().Be("form-plan-hash-1");
        capturedGrant.Granted.Should().Equal(EffectKind.Write, EffectKind.Network);
        feed.Emit(new OperationFinishedEvent(
            "op-form",
            1,
            ActionTestSupport.At,
            OperationStatus.Succeeded,
            "saved",
            null,
            null,
            []));
        await review.Action.Completion.TimeoutAsync();
        review.Action.Phase.Should().Be(DesktopActionPhase.Succeeded);
    }

    [Fact]
    public async Task Stale_revision_refused_locally_without_plan_or_submit()
    {
        var api = new ScriptedApplicationApi();
        var planCalls = 0;
        var submitCalls = 0;
        api.PlanSurfaceForm = (_, _) =>
        {
            planCalls++;
            return Task.FromResult(Plan());
        };
        api.SubmitSurfaceForm = (_, _, _, _) =>
        {
            submitCalls++;
            throw new InvalidOperationException("A stale form must never be submitted.");
        };
        using var shell = await CreateShellAsync(api, Screen(FormItem(SettingsForm())));
        var stale = new SurfaceFormRequest(
            SurfaceId,
            ItemId,
            "rev-0",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["name"] = "Default",
                ["memory_mb"] = "2048",
                ["enabled"] = "true",
                ["mode"] = "local",
            });

        var accepted = shell.TryCreateSurfaceForm(SurfaceId, ItemId, stale, out var review, out var error);

        accepted.Should().BeFalse();
        review.Should().BeNull();
        error.Should().NotBeNull();
        error!.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
        error.Details!["reason"].Should().Be("form.changed");
        planCalls.Should().Be(0);
        submitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Read_only_and_missing_form_items_refuse_action_without_host_call()
    {
        var api = new ScriptedApplicationApi();
        var planCalls = 0;
        api.PlanSurfaceForm = (_, _) =>
        {
            planCalls++;
            return Task.FromResult(Plan());
        };
        var readOnly = Screen(FormItem(new SurfaceForm(
            [Field("version", "string", "Version", "9-20", readOnly: true)],
            Submit: null,
            Revision: null,
            Effects: null)));
        using var shell = await CreateShellAsync(api, readOnly);
        var request = new SurfaceFormRequest(
            SurfaceId,
            ItemId,
            string.Empty,
            new Dictionary<string, string>(StringComparer.Ordinal));

        var accepted = shell.TryCreateSurfaceForm(SurfaceId, ItemId, request, out var review, out var error);

        accepted.Should().BeFalse();
        review.Should().BeNull();
        error!.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
        error.Details!["reason"].Should().Be("form.read-only");
        planCalls.Should().Be(0);

        var missing = shell.TryCreateSurfaceForm(SurfaceId, "absent", request, out _, out var missingError);
        missing.Should().BeFalse();
        missingError!.Code.Should().Be(ApiErrorCodes.NotFound);
        planCalls.Should().Be(0);
    }

    [Fact]
    public async Task Invalid_values_refuse_without_echoing_raw_input()
    {
        var api = new ScriptedApplicationApi();
        using var shell = await CreateShellAsync(api, Screen(FormItem(SettingsForm())));
        var request = new SurfaceFormRequest(
            SurfaceId,
            ItemId,
            Revision,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["name"] = "safe-label",
                ["memory_mb"] = "not-a-number secret-raw-value",
                ["enabled"] = "true",
                ["mode"] = "local",
            });

        var accepted = shell.TryCreateSurfaceForm(SurfaceId, ItemId, request, out var review, out var error);

        accepted.Should().BeFalse();
        review.Should().BeNull();
        error!.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
        error.Details!["reason"].Should().Be("form.value-invalid");
        error.Message.Should().Contain("Memory limit");
        error.Message.Should().NotContain("secret-raw-value");
        error.Message.Should().NotContain("not-a-number");
    }

    [Fact]
    public async Task Zero_field_action_plans_and_submits_empty_values()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        PlanSurfaceFormActionTests.ConfigureOperation(api, feed, "op-zero");
        var surface = Screen(FormItem(new SurfaceForm([], "Sync", "rev-zero", ["process"])));
        SurfaceFormRequest? submitted = null;
        api.PlanSurfaceForm = (_, _) => Task.FromResult(new EffectPlanView(
            "form-plan-zero",
            "form-plan-zero-hash",
            CanApply: true,
            [new Effect(EffectKind.Process, $"surface:{SurfaceId}/item:{ItemId}")],
            [EffectKind.Process],
            []));
        api.SubmitSurfaceForm = (request, _, _, _) =>
        {
            submitted = request;
            return Task.FromResult(ActionTestSupport.Handle<bool>(
                "op-zero",
                (after, token) => feed.Watch("op-zero", after, token)));
        };
        using var shell = await CreateShellAsync(api, surface);
        var request = new SurfaceFormRequest(
            SurfaceId,
            ItemId,
            "rev-zero",
            new Dictionary<string, string>(StringComparer.Ordinal));

        var accepted = shell.TryCreateSurfaceForm(SurfaceId, ItemId, request, out var review, out var error);

        accepted.Should().BeTrue();
        error.Should().BeNull();
        review!.Changes.Should().BeEmpty();
        var planReview = await review.Action.PlanAsync();
        planReview.Should().NotBeNull();
        review.Action.RequiredGrants.Should().Equal(EffectKind.Process);
        var session = await review.Action.ApplyAsync(PlanApproval.Confirm(planReview!.Plan));
        session.Should().NotBeNull();
        submitted.Should().Be(request);
        submitted!.Values.Should().BeEmpty();
    }
}

internal static class PlanSurfaceFormActionTests
{
    public static void ConfigureOperation(
        ScriptedApplicationApi api,
        OperationFeed feed,
        string operationId)
    {
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(id, "Submit form", "surface.form"));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<bool>(id, OperationStatus.Succeeded, true, null, []));
    }
}
