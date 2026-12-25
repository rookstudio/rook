using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Application;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;
using Rook.Desktop.App.Composition;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.App.Input;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.App.Views;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class SurfaceFormHeadlessTests
{
    private const string SurfaceId = "gallery.tools";
    private const string ItemId = "proton";

    private static SettingField Field(
        string name,
        string type,
        string label,
        string? value = null,
        IReadOnlyList<string>? choices = null,
        bool readOnly = false) =>
        new(name, type, label, value, choices, readOnly);

    private static SurfaceForm EditableForm(string revision = "rev-1", string profile = "Default") =>
        new(
            [
                Field("name", "string", "Profile name", profile),
                Field("memory_mb", "int", "Memory limit", "2048"),
                Field("enabled", "bool", "Enabled", "true"),
                Field("mode", "enum", "Mode", "local", ["local", "remote"]),
                Field("version", "string", "Version", "9-20", readOnly: true),
            ],
            Submit: "Save",
            Revision: revision,
            Effects: ["write", "network"]);

    private static SurfaceForm ReadOnlyForm() =>
        new(
            [
                Field("version", "string", "Version", "9-20", readOnly: true),
                Field("enabled", "bool", "Enabled", "true", readOnly: true),
                Field("mode", "enum", "Mode", "local", ["local", "remote"], readOnly: true),
            ],
            Submit: null,
            Revision: null,
            Effects: null);

    private static SurfaceForm BoolAndStringForm(string revision = "rev-1") =>
        new(
            [
                Field("name", "string", "Profile name", "Default"),
                Field("enabled", "bool", "Enabled", "true"),
            ],
            Submit: "Save",
            Revision: revision,
            Effects: ["write", "network"]);

    private static ModuleSurface Screen(params SurfaceItem[] items) =>
        new(SurfaceId, "Gallery tools", [new SurfaceSection("settings", "Settings", items)]);

    private static SurfaceItem FormItem(
        SurfaceForm? form,
        string id = ItemId,
        string title = "Proton settings",
        string? subtitle = "Tune the compatibility tool") =>
        new(id, title, subtitle) { Form = form };

    private static EffectPlanView FormPlan() =>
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

    private static OperationHandle<bool> Handle(string operationId, OperationFeed feed) =>
        new(
            operationId,
            alreadyRunning: false,
            _ => throw new InvalidOperationException("WaitAsync must stay lazy."),
            (after, token) => feed.Watch(operationId, after, token));

    private static void ConfigureRunningOperation(
        ScriptedApplicationApi api,
        OperationFeed feed,
        string operationId)
    {
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            new OperationSummary(
                id,
                "Submit form",
                "surface.form",
                OperationStatus.Running,
                0,
                null,
                WorkspaceTestData.At,
                null,
                0));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<bool>(id, OperationStatus.Succeeded, true, null, []));
    }

    private static async Task<UiTestHost> OpenSurfaceAsync(
        ScriptedApplicationApi api,
        ModuleSurface surface,
        Func<OverviewQuery?, CancellationToken, Task<OverviewSnapshot>>? overview = null,
        DesktopCompositionOptions? options = null)
    {
        api.GetOverview = overview
            ?? ((_, _) => Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [surface])));
        var host = await UiTestHost.CreateAsync(api, options: options);
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.Library.HasLoaded && host.ViewModel.SurfaceScreens.Count == 1);
        host.ViewModel.SurfaceScreens[0].Open.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastSurfaceActivation,
            () => host.ViewModel.IsSurfaceActive
                && host.ViewModel.Surface.SurfaceId == SurfaceId
                && host.ViewModel.Surface.Sections.Count > 0);
        return host;
    }

    private static async Task<UiTestHost> OpenFormAsync(
        ScriptedApplicationApi api,
        ModuleSurface surface,
        string itemId = ItemId,
        Func<OverviewQuery?, CancellationToken, Task<OverviewSnapshot>>? overview = null,
        DesktopCompositionOptions? options = null,
        bool detailed = true)
    {
        var host = await OpenSurfaceAsync(api, surface, overview, options);
        if (detailed)
            await host.EnableDetailedReviewAsync();
        var item = host.ViewModel.Surface.Items.Single(candidate => candidate.Id == itemId);
        item.ActivateCommand.Execute(null);
        await host.PumpUntilAsync(
            () => host.ViewModel.HasSurfaceForm && host.ViewModel.SurfaceForm?.ItemId == itemId);
        host.Window!.UpdateLayout();
        return host;
    }

    private static SurfaceFormView FormView(UiTestHost host) =>
        host.Window!.FindControl<SurfaceFormView>("SurfaceFormPage")!;

    private static TextBox TextBoxByLabel(SurfaceFormView view, string label) =>
        view.GetVisualDescendants().OfType<TextBox>()
            .Single(box => box.IsEffectivelyVisible && AutomationProperties.GetName(box) == label);

    private static CheckBox CheckBoxByLabel(SurfaceFormView view, string label) =>
        view.GetVisualDescendants().OfType<CheckBox>()
            .Single(box => box.IsEffectivelyVisible && AutomationProperties.GetName(box) == label);

    private static ComboBox ComboBoxByLabel(SurfaceFormView view, string label) =>
        view.GetVisualDescendants().OfType<ComboBox>()
            .Single(combo => combo.IsEffectivelyVisible && AutomationProperties.GetName(combo) == label);

    private static Button? VisibleButton(SurfaceFormView view, string content) =>
        view.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(button => button.IsEffectivelyVisible && button.Content as string == content);

    private static void Invoke(Button button) => button.Command!.Execute(button.CommandParameter);

    [AvaloniaFact]
    public async Task Typed_form_fields_render_editable_and_read_only_controls()
    {
        var api = new ScriptedApplicationApi();
        await using var host = await OpenFormAsync(api, Screen(FormItem(EditableForm())));
        var form = host.ViewModel.SurfaceForm!;

        form.Title.Should().Be("Proton settings");
        form.Description.Should().Be("Tune the compatibility tool");
        form.IsEditable.Should().BeTrue();
        form.Fields.Select(field => (field.Name, field.Type, field.Label)).Should().Equal(
            ("name", "string", "Profile name"),
            ("memory_mb", "int", "Memory limit"),
            ("enabled", "bool", "Enabled"),
            ("mode", "enum", "Mode"),
            ("version", "string", "Version"));

        var view = FormView(host);
        var name = TextBoxByLabel(view, "Profile name");
        name.Text.Should().Be("Default");
        name.IsReadOnly.Should().BeFalse();
        var memory = TextBoxByLabel(view, "Memory limit");
        memory.Text.Should().Be("2048");
        memory.IsReadOnly.Should().BeFalse();
        var version = TextBoxByLabel(view, "Version");
        version.Text.Should().Be("9-20");
        version.IsReadOnly.Should().BeTrue("provider read-only fields remain visible but not editable");
        var enabled = CheckBoxByLabel(view, "Enabled");
        enabled.IsChecked.Should().BeTrue();
        enabled.IsEnabled.Should().BeTrue();
        var mode = ComboBoxByLabel(view, "Mode");
        mode.SelectedItem.Should().Be("local");
        mode.IsEnabled.Should().BeTrue();
        VisibleButton(view, "Save changes").Should().NotBeNull();
        VisibleButton(view, "Cancel").Should().NotBeNull();
    }

    [AvaloniaFact]
    public async Task Read_only_form_and_missing_form_show_details_without_review()
    {
        var api = new ScriptedApplicationApi();
        var surface = Screen(
            FormItem(ReadOnlyForm()),
            new SurfaceItem("info", "About this tool", "Informational details"));
        await using var host = await OpenFormAsync(api, surface);
        var form = host.ViewModel.SurfaceForm!;

        form.IsReadOnly.Should().BeTrue();
        form.IsEditable.Should().BeFalse();
        form.CancelLabel.Should().Be("Close");
        var view = FormView(host);
        VisibleButton(view, "Save changes").Should().BeNull();
        VisibleButton(view, "Close").Should().NotBeNull();
        TextBoxByLabel(view, "Version").IsReadOnly.Should().BeTrue();
        CheckBoxByLabel(view, "Enabled").IsEnabled.Should().BeFalse();
        ComboBoxByLabel(view, "Mode").IsEnabled.Should().BeFalse();

        form.CancelCommand.Execute(null);
        await host.PumpUntilAsync(() => !host.ViewModel.HasSurfaceForm);
        host.ViewModel.Surface.Items.Single(item => item.Id == "info").ActivateCommand.Execute(null);
        await host.PumpUntilAsync(
            () => host.ViewModel.HasSurfaceForm && host.ViewModel.SurfaceForm?.ItemId == "info");

        var details = host.ViewModel.SurfaceForm!;
        details.IsReadOnly.Should().BeTrue();
        details.Title.Should().Be("About this tool");
        details.Description.Should().Be("Informational details");
        details.Fields.Should().BeEmpty();
        VisibleButton(FormView(host), "Save changes").Should().BeNull();
    }

    [AvaloniaFact]
    public async Task Review_changes_cancel_then_confirm_and_refresh_after_submit()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        var current = Screen(FormItem(EditableForm()));
        var surfaceReads = 0;
        Func<OverviewQuery?, CancellationToken, Task<OverviewSnapshot>> overview = (query, _) =>
        {
            if (query?.IncludeSurfaces == true)
                surfaceReads++;
            return Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [current]));
        };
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
            return Task.FromResult(FormPlan());
        };
        api.SubmitSurfaceForm = (request, grant, key, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            submitCalls++;
            submitted = request;
            capturedGrant = grant;
            capturedKey = key;
            return Task.FromResult(Handle("op-form", feed));
        };
        ConfigureRunningOperation(api, feed, "op-form");
        await using var host = await OpenFormAsync(api, current, overview: overview);
        var view = FormView(host);
        TextBoxByLabel(view, "Profile name").Text = "Custom";
        CheckBoxByLabel(view, "Enabled").IsChecked = false;
        ComboBoxByLabel(view, "Mode").SelectedItem = "remote";
        await host.PumpAsync();

        Invoke(VisibleButton(view, "Save changes")!);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        var dialog = host.ViewModel.ConsentDialog!;
        await dialog.PlanningTask.WaitAsync(TimeSpan.FromSeconds(8));
        await host.PumpUntilAsync(() => !dialog.IsBusy);

        planCalls.Should().Be(1);
        planned.Should().NotBeNull();
        planned!.Values.Should().HaveCount(4);
        planned.Values["name"].Should().Be("Custom");
        planned.Values["memory_mb"].Should().Be("2048");
        planned.Values["enabled"].Should().Be("false");
        planned.Values["mode"].Should().Be("remote");
        planned.Values.ContainsKey("version").Should().BeFalse();
        dialog.Title.Should().Be("Review changes to Proton settings");
        dialog.Description.Should().Contain("Profile name: Custom")
            .And.Contain("Enabled: false")
            .And.Contain("Mode: remote");
        dialog.Effects.Select(effect => effect.KindToken).Should().Equal("write", "network");
        dialog.Grants.Select(grant => grant.KindToken).Should().Equal("write", "network");
        dialog.Grants.Should().OnlyContain(grant => !grant.IsConfirmed);
        dialog.CanApply.Should().BeFalse();

        dialog.CloseCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);
        host.ViewModel.HasSurfaceForm.Should().BeTrue("cancelling review returns to the same form with values");
        host.ViewModel.SurfaceForm!.Fields[0].Text.Should().Be("Custom");
        submitCalls.Should().Be(0);

        Invoke(VisibleButton(FormView(host), "Save changes")!);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        var confirm = host.ViewModel.ConsentDialog!;
        await confirm.PlanningTask.WaitAsync(TimeSpan.FromSeconds(8));
        await host.PumpUntilAsync(() => !confirm.IsBusy);
        foreach (var grant in confirm.Grants)
            grant.IsConfirmed = true;
        confirm.CanApply.Should().BeTrue();
        await confirm.ApplyAsync();
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);

        submitCalls.Should().Be(1);
        submitted.Should().NotBeNull();
        submitted!.Revision.Should().Be("rev-1");
        submitted.Values.Should().BeEquivalentTo(planned.Values);
        capturedKey.Should().NotBeNullOrWhiteSpace();
        capturedGrant.Should().NotBeNull();
        capturedGrant!.PlanId.Should().Be("form-plan-1");
        capturedGrant.PlanHash.Should().Be("form-plan-hash-1");
        capturedGrant.Granted.Should().Equal(EffectKind.Write, EffectKind.Network);
        var busyForm = host.ViewModel.SurfaceForm!;
        busyForm.IsBusy.Should().BeTrue("the submit operation is running");
        busyForm.CanReview.Should().BeFalse();

        current = Screen(FormItem(EditableForm(revision: "rev-2", profile: "Updated")));
        var readsBefore = surfaceReads;
        feed.Emit(new OperationFinishedEvent(
            "op-form",
            1,
            WorkspaceTestData.At,
            OperationStatus.Succeeded,
            "saved",
            null,
            null,
            []));
        await host.PumpUntilAsync(() =>
            !host.ViewModel.HasSurfaceForm
            && surfaceReads > readsBefore
            && host.ViewModel.Surface.Items.Single().Form?.Revision == "rev-2");

        host.Shell.Library.Surfaces.Single().Sections.Single().Items.Single()
            .Form!.Revision.Should().Be("rev-2");
        host.ViewModel.Surface.Items.Single().ActivateCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.HasSurfaceForm);
        host.ViewModel.SurfaceForm!.Fields[0].Text.Should().Be("Updated");
    }

    [AvaloniaFact]
    public async Task Simple_default_form_save_applies_directly_once_with_exact_plan_grant()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        var current = Screen(FormItem(EditableForm()));
        Func<OverviewQuery?, CancellationToken, Task<OverviewSnapshot>> overview = (_, _) =>
            Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [current]));
        var planCalls = 0;
        var submitCalls = 0;
        ConsentGrant? capturedGrant = null;
        api.PlanSurfaceForm = (request, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            planCalls++;
            return Task.FromResult(FormPlan());
        };
        api.SubmitSurfaceForm = (request, grant, key, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            submitCalls++;
            capturedGrant = grant;
            return Task.FromResult(Handle("op-form-simple", feed));
        };
        ConfigureRunningOperation(api, feed, "op-form-simple");
        await using var host = await OpenFormAsync(api, current, overview: overview, detailed: false);
        var view = FormView(host);
        TextBoxByLabel(view, "Profile name").Text = "Custom";
        await host.PumpAsync();

        Invoke(VisibleButton(view, "Save changes")!);
        await host.PumpUntilAsync(() =>
            submitCalls == 1 && host.ViewModel.ConsentDialog is null);

        planCalls.Should().Be(1);
        submitCalls.Should().Be(1, "one explicit Save gesture applies without a plan dialog or extra click");
        capturedGrant.Should().NotBeNull();
        capturedGrant!.PlanId.Should().Be("form-plan-1");
        capturedGrant.PlanHash.Should().Be("form-plan-hash-1");
        capturedGrant.Granted.Should().Equal(EffectKind.Write, EffectKind.Network);
    }

    [AvaloniaFact]
    public async Task Stale_revision_refusal_reports_form_error_without_consent_and_refreshes()
    {
        var api = new ScriptedApplicationApi();
        var current = Screen(FormItem(EditableForm()));
        var surfaceReads = 0;
        Func<OverviewQuery?, CancellationToken, Task<OverviewSnapshot>> overview = (query, _) =>
        {
            if (query?.IncludeSurfaces == true)
                surfaceReads++;
            return Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [current]));
        };
        var planCalls = 0;
        api.PlanSurfaceForm = (_, _) =>
        {
            planCalls++;
            return Task.FromResult(FormPlan());
        };
        await using var host = await OpenFormAsync(api, current, overview: overview);
        var form = host.ViewModel.SurfaceForm!;
        var nameBox = TextBoxByLabel(FormView(host), "Profile name");
        nameBox.Text = "Typed while stale";
        await host.PumpAsync();

        current = Screen(FormItem(EditableForm(revision: "rev-2", profile: "New provider default")));
        await host.AwaitProjectedAsync(
            host.ViewModel.RefreshCurrentRouteAsync(),
            () => host.ViewModel.Surface.Items.Single().Form?.Revision == "rev-2");
        host.ViewModel.HasSurfaceForm.Should().BeTrue("a background refresh keeps the open form and its input");
        var readsBefore = surfaceReads;

        Invoke(VisibleButton(FormView(host), "Save changes")!);
        await host.PumpUntilAsync(() => form.HasError && surfaceReads > readsBefore);

        host.ViewModel.ConsentDialog.Should().BeNull();
        planCalls.Should().Be(0);
        form.Error.Should().NotBeNull();
        form.Error!.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
        form.Error.Message.Should().Contain("changed");
        form.Fields[0].Text.Should().Be("Typed while stale");
    }

    [AvaloniaFact]
    public async Task Host_stale_plan_refusal_shows_dialog_and_form_error_and_refreshes()
    {
        var api = new ScriptedApplicationApi();
        var current = Screen(FormItem(EditableForm()));
        var surfaceReads = 0;
        Func<OverviewQuery?, CancellationToken, Task<OverviewSnapshot>> overview = (query, _) =>
        {
            if (query?.IncludeSurfaces == true)
                surfaceReads++;
            return Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [current]));
        };
        var submitCalls = 0;
        api.PlanSurfaceForm = (_, _) =>
            throw new ApiException(new ApiError("surface.form-stale", "The form revision is stale."));
        api.SubmitSurfaceForm = (_, _, _, _) =>
        {
            submitCalls++;
            throw new InvalidOperationException("A stale plan must never be submitted.");
        };
        await using var host = await OpenFormAsync(api, current, overview: overview);
        var form = host.ViewModel.SurfaceForm!;
        var readsBefore = surfaceReads;

        Invoke(VisibleButton(FormView(host), "Save changes")!);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        var dialog = host.ViewModel.ConsentDialog!;
        await dialog.PlanningTask.WaitAsync(TimeSpan.FromSeconds(8));
        await host.PumpUntilAsync(() => !dialog.IsBusy && form.HasError && surfaceReads > readsBefore);

        dialog.Error.Should().NotBeNull();
        dialog.Error!.Code.Should().Be("surface.form-stale");
        dialog.CanApply.Should().BeFalse();
        submitCalls.Should().Be(0);
        form.Error.Should().NotBeNull();
        form.Error!.Code.Should().Be("surface.form-stale");
        host.ViewModel.HasSurfaceForm.Should().BeTrue();
        dialog.CloseCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);
    }

    [AvaloniaFact]
    public async Task Invalid_field_value_shows_local_error_and_clears_when_fixed()
    {
        var api = new ScriptedApplicationApi();
        SurfaceFormRequest? planned = null;
        var planCalls = 0;
        api.PlanSurfaceForm = (request, _) =>
        {
            planCalls++;
            planned = request;
            return Task.FromResult(FormPlan());
        };
        await using var host = await OpenFormAsync(api, Screen(FormItem(EditableForm())));
        var form = host.ViewModel.SurfaceForm!;
        var view = FormView(host);
        var memory = TextBoxByLabel(view, "Memory limit");
        memory.Text = "not-a-number secret";
        await host.PumpAsync();

        Invoke(VisibleButton(view, "Save changes")!);
        await host.PumpUntilAsync(() => form.HasError);

        host.ViewModel.ConsentDialog.Should().BeNull();
        planCalls.Should().Be(0);
        form.Error!.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);
        form.Error.Message.Should().Contain("Memory limit");
        form.Error.Message.Should().NotContain("not-a-number");
        form.Error.Message.Should().NotContain("secret");

        memory.Text = "4096";
        await host.PumpAsync();
        form.HasError.Should().BeFalse();
        Invoke(VisibleButton(view, "Save changes")!);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        await host.ViewModel.ConsentDialog!.PlanningTask.WaitAsync(TimeSpan.FromSeconds(8));
        planned.Should().NotBeNull();
        planned!.Values["memory_mb"].Should().Be("4096");
        planCalls.Should().Be(1);
    }

    [AvaloniaFact]
    public async Task Native_context_request_form_is_scoped_to_surface_and_missing_item_reports_error()
    {
        var api = new ScriptedApplicationApi();
        var surface = Screen(
            FormItem(EditableForm()),
            new SurfaceItem("info", "About this tool", "Informational details"));
        var native = new RecordingDesktopSurface(SurfaceId);
        await using var host = await OpenSurfaceAsync(
            api,
            surface,
            options: new DesktopCompositionOptions { DesktopSurfaces = [native] });
        await host.PumpUntilAsync(() => host.ViewModel.HasNativeSurface);

        native.LastContext!.RequestForm.Should().NotBeNull();
        native.LastContext.RequestForm!(ItemId);
        await host.PumpUntilAsync(() => host.ViewModel.HasSurfaceForm);
        host.ViewModel.SurfaceForm!.SurfaceId.Should().Be(SurfaceId);
        host.ViewModel.SurfaceForm.ItemId.Should().Be(ItemId);
        host.ViewModel.SurfaceForm.Fields.Should().NotBeEmpty();
        host.ViewModel.CloseSurfaceForm();
        await host.PumpUntilAsync(() => !host.ViewModel.HasSurfaceForm);

        native.LastContext.RequestForm!("missing");
        await host.PumpUntilAsync(() => host.ViewModel.ErrorBanner is not null);
        host.ViewModel.ErrorBanner!.Code.Should().Be(ApiErrorCodes.NotFound);
        host.ViewModel.HasSurfaceForm.Should().BeFalse();
        host.ViewModel.DismissErrorCommand.Execute(null);

        native.LastContext.RequestForm!("info");
        await host.PumpUntilAsync(() => host.ViewModel.HasSurfaceForm);
        host.ViewModel.SurfaceForm!.IsReadOnly.Should().BeTrue();
        host.ViewModel.SurfaceForm.Title.Should().Be("About this tool");
        host.ViewModel.SurfaceForm.Description.Should().Be("Informational details");
    }

    [AvaloniaFact]
    public async Task Escape_dismisses_the_dropdown_without_dismissing_its_form()
    {
        await using var host = await OpenFormAsync(new ScriptedApplicationApi(), Screen(FormItem(EditableForm())));
        var mode = ComboBoxByLabel(FormView(host), "Mode");
        mode.Focus();
        mode.IsDropDownOpen = true;
        await host.PumpAsync();
        mode.IsDropDownOpen.Should().BeTrue();

        var window = host.Window!;
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await host.PumpAsync();
        mode.IsDropDownOpen.Should().BeFalse();
        mode.SelectedItem.Should().Be("local");
        host.ViewModel.HasSurfaceForm.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task Keyboard_and_gamepad_navigate_form_controls_and_back_dismisses()
    {
        var api = new ScriptedApplicationApi();
        var planCalls = 0;
        api.PlanSurfaceForm = (_, _) =>
        {
            planCalls++;
            return Task.FromResult(FormPlan());
        };
        await using var host = await OpenFormAsync(api, Screen(FormItem(BoolAndStringForm())));
        var window = host.Window!;
        var name = TextBoxByLabel(FormView(host), "Profile name");
        await host.PumpUntilAsync(() => name.IsFocused);

        window.HandlePad(PadKey.Down);
        await host.PumpAsync();
        var enabled = CheckBoxByLabel(FormView(host), "Enabled");
        enabled.IsFocused.Should().BeTrue();
        window.HandlePad(PadKey.Accept);
        await host.PumpAsync();
        enabled.IsChecked.Should().BeFalse();
        host.ViewModel.SurfaceForm!.Fields[1].BoolValue.Should().BeFalse();

        window.HandlePad(PadKey.Down);
        window.HandlePad(PadKey.Down);
        await host.PumpAsync();
        var review = VisibleButton(FormView(host), "Save changes")!;
        review.IsFocused.Should().BeTrue();
        window.HandlePad(PadKey.Accept);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        await host.ViewModel.ConsentDialog!.PlanningTask.WaitAsync(TimeSpan.FromSeconds(8));
        planCalls.Should().Be(1);

        host.ViewModel.ConsentDialog!.CloseCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);
        window.HandlePad(PadKey.Back);
        await host.PumpUntilAsync(() => !host.ViewModel.HasSurfaceForm);

        host.ViewModel.Surface.Items.Single().ActivateCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.HasSurfaceForm);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await host.PumpUntilAsync(() => !host.ViewModel.HasSurfaceForm);
    }

    private sealed class RecordingDesktopSurface : IDesktopSurface
    {
        private readonly Func<DesktopSurfaceContext, Control> _create;

        public RecordingDesktopSurface(
            string surfaceId,
            Func<DesktopSurfaceContext, Control>? create = null)
        {
            SurfaceId = surfaceId;
            _create = create ?? (_ => new Border());
        }

        public string SurfaceId { get; }

        public DesktopSurfaceContext? LastContext { get; private set; }

        public Control CreateView(DesktopSurfaceContext context)
        {
            LastContext = context;
            return _create(context);
        }
    }
}
