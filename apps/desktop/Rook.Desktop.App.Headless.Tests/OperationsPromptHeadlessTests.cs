using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using Re.Application;
using Re.Product.Api;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.State;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class OperationsPromptHeadlessTests
{
    private static readonly StateStamp Stamp = new("gen-1", 0, "epoch-1");

    private static OperationSummary Summary(string id, string title = "Sign in") =>
        new(id, title, "account.login", OperationStatus.Running, 0, null, WorkspaceTestData.At, null, 0);

    private static void ConfigureOperation(
        ScriptedApplicationApi api,
        OperationFeed feed,
        OperationSummary summary)
    {
        api.QueryOperations = (_, _) => Task.FromResult(
            WorkspaceTestData.Page<OperationSummary>([summary], null, Stamp));
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            string.Equals(id, summary.OperationId, StringComparison.Ordinal) ? summary : null);
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
    }

    private static async Task<UiTestHost> OpenOperationsAsync(
        ScriptedApplicationApi api,
        RecordingExternalLinkService? links = null)
    {
        var host = await UiTestHost.CreateAsync(api, links: links);
        host.ConfigureShellRoutes();
        host.ViewModel.NavigateOverviewCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.Overview.HasLoaded);
        host.ViewModel.NavigateOperationsCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastOperationsActivation,
            () => host.ViewModel.IsOperationsActive && host.ViewModel.Operations.HasLoaded);
        return host;
    }

    [AvaloniaFact]
    public async Task Prompt_queue_renders_all_kinds_answers_and_never_keeps_secret_values()
    {
        const string SecretValue = "super-secret-prompt-answer-42";
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi();
        var summary = Summary("op-prompts", "Prompting operation");
        ConfigureOperation(api, feed, summary);
        var answers = new List<PromptAnswer>();
        api.AnswerPrompt = (operationId, answer, _) =>
        {
            operationId.Should().Be("op-prompts");
            answers.Add(answer);
            return Task.FromResult(new PromptAnswerResult(true));
        };
        var links = new RecordingExternalLinkService();
        var host = await OpenOperationsAsync(api, links);
        try
        {
            await host.PumpUntilAsync(() =>
                host.ViewModel.OperationDock.Items.Any(item => item.OperationId == "op-prompts"));
            feed.Emit(new OperationPromptEvent(
                "op-prompts", 1, WorkspaceTestData.At,
                new OperationPrompt("p-confirm", PromptKind.Confirm, "Proceed?", DefaultConfirmed: false)));
            feed.Emit(new OperationPromptEvent(
                "op-prompts", 2, WorkspaceTestData.At,
                new OperationPrompt(
                    "p-select",
                    PromptKind.Select,
                    "Choose one",
                    Options: [new PromptOption("a", "Alpha"), new PromptOption("b", "Beta")],
                    DefaultIndex: 1)));
            feed.Emit(new OperationPromptEvent(
                "op-prompts", 3, WorkspaceTestData.At,
                new OperationPrompt("p-text", PromptKind.Text, "Display name", DefaultText: "default-user")));
            feed.Emit(new OperationPromptEvent(
                "op-prompts", 4, WorkspaceTestData.At,
                new OperationPrompt("p-secret", PromptKind.Secret, "API key", DefaultText: "never-display-this")));
            feed.Emit(new OperationPromptEvent(
                "op-prompts", 5, WorkspaceTestData.At,
                new OperationPrompt(
                    "p-show",
                    PromptKind.Show,
                    "Sign-in info",
                    Lines: ["Line one", "Line two"],
                    RequiresAnswer: false)));
            feed.Emit(new OperationPromptEvent(
                "op-prompts", 6, WorkspaceTestData.At,
                new OperationPrompt(
                    "p-open",
                    PromptKind.OpenUrl,
                    "Open browser",
                    DefaultText: "https://example.com/help",
                    RequiresAnswer: false)));

            await host.PumpUntilAsync(() =>
                host.Shell.PromptQueue.Count == 4
                && host.ViewModel.PromptDialog.IsOpen
                && host.ViewModel.OperationDock.Items.Any(item => item.InformationalPrompts.Count == 2));
            host.Shell.PromptQueue.Items.Select(item => item.Prompt.Kind).Should().Equal(
                PromptKind.Confirm,
                PromptKind.Select,
                PromptKind.Text,
                PromptKind.Secret);

            var item = host.ViewModel.OperationDock.Items.Single(entry => entry.OperationId == "op-prompts");
            item.InformationalPrompts.Should().Contain(prompt => prompt.PromptId == "p-show" && prompt.Lines.Count == 2);
            var open = item.InformationalPrompts.Single(prompt => prompt.PromptId == "p-open");
            open.Uri.Should().Be("https://example.com/help");
            open.CanOpenUrl.Should().BeTrue();
            await ((AsyncRelayCommand)open.OpenUrlCommand).ExecuteAsync();
            links.Opened.Should().ContainSingle(uri => uri.AbsoluteUri == "https://example.com/help");

            var dialog = host.ViewModel.PromptDialog;
            dialog.PromptId.Should().Be("p-confirm");
            dialog.IsConfirm.Should().BeTrue();
            dialog.ConfirmValue.Should().BeFalse();
            dialog.ConfirmValue = true;
            await dialog.SubmitAsync();
            await host.PumpUntilAsync(() => dialog.PromptId == "p-select" && dialog.IsSelect);
            answers[^1].PromptId.Should().Be("p-confirm");
            answers[^1].Confirmed.Should().BeTrue();

            dialog.Options.Select(option => option.Label).Should().Equal("Alpha", "Beta");
            dialog.SelectedIndex.Should().Be(1);
            dialog.SelectedIndex = 0;
            await dialog.SubmitAsync();
            await host.PumpUntilAsync(() => dialog.PromptId == "p-text" && dialog.IsText);
            answers[^1].PromptId.Should().Be("p-select");
            answers[^1].SelectedIndex.Should().Be(0);

            dialog.PromptText.Should().Be("default-user");
            dialog.PromptText = "alice";
            await dialog.SubmitAsync();
            await host.PumpUntilAsync(() => dialog.PromptId == "p-secret" && dialog.IsSecret);
            answers[^1].PromptId.Should().Be("p-text");
            answers[^1].Text.Should().Be("alice");

            dialog.SecretInput.Should().BeEmpty("secret defaults are never displayed");
            dialog.PromptText.Should().BeEmpty();
            dialog.Label.Should().Be("API key");
            dialog.SecretInput = SecretValue;
            await dialog.SubmitAsync();
            await host.PumpUntilAsync(() => !dialog.IsOpen && !host.Shell.PromptQueue.HasPending);
            answers[^1].PromptId.Should().Be("p-secret");
            answers[^1].Text.Should().Be(SecretValue);
            answers.Should().HaveCount(4, "informational prompts are never answered through the queue");
            dialog.SecretInput.Should().BeEmpty();
            dialog.PromptText.Should().BeEmpty();
            dialog.Error.Should().BeNull();
            host.ViewModel.ErrorBanner.Should().BeNull();
            host.ViewModel.OperationDock.Items.SelectMany(entry => entry.Logs)
                .Should().NotContain(log => log.Message.Contains(SecretValue, StringComparison.Ordinal));
            var preferencesText = File.Exists(host.PreferencesPath)
                ? await File.ReadAllTextAsync(host.PreferencesPath)
                : string.Empty;
            preferencesText.Should().NotContain(SecretValue);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Prompt_invalid_answer_keeps_prompt_open_and_clears_secret_input()
    {
        const string SecretValue = "invalid-secret-value";
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi();
        var summary = Summary("op-invalid", "Invalid answer operation");
        ConfigureOperation(api, feed, summary);
        var rejectSecret = false;
        api.AnswerPrompt = (operationId, answer, _) =>
        {
            if (rejectSecret)
            {
                throw new ApiException(new ApiError(
                    ApiErrorCodes.PromptInvalidAnswer,
                    "The answer did not match the prompt requirements."));
            }
            return Task.FromResult(new PromptAnswerResult(true));
        };
        var host = await OpenOperationsAsync(api);
        try
        {
            await host.PumpUntilAsync(() =>
                host.ViewModel.OperationDock.Items.Any(item => item.OperationId == "op-invalid"));
            feed.Emit(new OperationPromptEvent(
                "op-invalid", 1, WorkspaceTestData.At,
                new OperationPrompt("p-text", PromptKind.Text, "Display name")));
            feed.Emit(new OperationPromptEvent(
                "op-invalid", 2, WorkspaceTestData.At,
                new OperationPrompt("p-secret", PromptKind.Secret, "Password")));
            await host.PumpUntilAsync(() => host.ViewModel.PromptDialog.IsOpen && host.ViewModel.PromptDialog.IsText);
            var dialog = host.ViewModel.PromptDialog;
            dialog.PromptText = "typed-value";
            await dialog.SubmitAsync();
            await host.PumpUntilAsync(() => dialog.PromptId == "p-secret" && dialog.IsSecret);

            rejectSecret = true;
            dialog.SecretInput = SecretValue;
            await dialog.SubmitAsync();
            await host.PumpAsync();
            dialog.IsOpen.Should().BeTrue();
            dialog.PromptId.Should().Be("p-secret");
            dialog.IsSecret.Should().BeTrue();
            dialog.SecretInput.Should().BeEmpty();
            dialog.Error.Should().NotBeNull();
            dialog.Error!.Code.Should().Be(ApiErrorCodes.PromptInvalidAnswer);
            dialog.Error.Message.Should().NotContain(SecretValue);
            host.ViewModel.ErrorBanner.Should().BeNull();
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Prompt_stale_refusal_removes_prompt_shows_banner_and_reloads_next_prompt()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi();
        var summary = Summary("op-stale", "Stale prompt operation");
        ConfigureOperation(api, feed, summary);
        var answers = 0;
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            new OperationSummary(id, "Stale prompt operation", "account.login", OperationStatus.Running, 0, null, WorkspaceTestData.At, null, 1)
            {
                PendingPrompts = [],
            });
        api.AnswerPrompt = (operationId, answer, _) =>
        {
            Interlocked.Increment(ref answers);
            if (answer.PromptId == "p1")
            {
                throw new ApiException(new ApiError(
                    ApiErrorCodes.PromptStale,
                    "That prompt is no longer pending."));
            }
            return Task.FromResult(new PromptAnswerResult(true));
        };
        var host = await OpenOperationsAsync(api);
        try
        {
            await host.PumpUntilAsync(() =>
                host.ViewModel.OperationDock.Items.Any(item => item.OperationId == "op-stale"));
            feed.Emit(new OperationPromptEvent(
                "op-stale", 1, WorkspaceTestData.At,
                new OperationPrompt("p1", PromptKind.Confirm, "First?")));
            feed.Emit(new OperationPromptEvent(
                "op-stale", 2, WorkspaceTestData.At,
                new OperationPrompt("p2", PromptKind.Text, "Second?")));
            await host.PumpUntilAsync(() => host.Shell.PromptQueue.Count == 2 && host.ViewModel.PromptDialog.PromptId == "p1");
            var dialog = host.ViewModel.PromptDialog;
            dialog.ConfirmValue = true;
            await dialog.SubmitAsync();
            await host.PumpUntilAsync(() =>
                host.ViewModel.ErrorBanner is not null
                && host.Shell.PromptQueue.Count == 1
                && dialog.PromptId == "p2"
                && dialog.IsText);
            host.ViewModel.ErrorBanner!.Code.Should().Be(ApiErrorCodes.PromptStale);
            host.Shell.ErrorBanner!.Code.Should().Be(ApiErrorCodes.PromptStale);
            dialog.Error.Should().BeNull("a stale error belongs to the removed prompt, not the next prompt");
            var dismiss = host.ViewModel.ErrorBanner!.Actions
                .Single(action => action.Kind == PresentedActionKinds.DismissPrompt);
            dismiss.OperationId.Should().Be("op-stale");
            dismiss.Parameters["promptId"].Should().Be("p1");
            dialog.PromptText = "second";
            await dialog.SubmitAsync();
            await host.PumpUntilAsync(() => !dialog.IsOpen && !host.Shell.PromptQueue.HasPending);
            answers.Should().Be(2);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Activity_separates_same_named_tasks_by_game_and_keeps_all_running_tasks_above_recent_history()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi();
        var tasks = Enumerable.Range(0, 7).Select(i => Summary($"live-{i}", "Update") with
        {
            GameId = $"game-{i}", TargetId = "North",
        }).Append(Summary("done", "Update") with
        {
            GameId = "game-2", TargetId = "South", Status = OperationStatus.Succeeded,
            CompletedAt = WorkspaceTestData.At.AddDays(1),
        }).ToArray();
        api.QueryOperations = (_, _) => Task.FromResult(WorkspaceTestData.Page<OperationSummary>(tasks, null, Stamp));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        await using var host = await OpenOperationsAsync(api);
        var dock = host.ViewModel.OperationDock;
        await host.PumpUntilAsync(() => dock.Items.Count == tasks.Length);
        var window = host.Window!;
        window.KeyPressQwerty(PhysicalKey.J, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
        await host.PumpUntilAsync(() => dock.Activity.Count != 0);
        dock.Activity.TakeWhile(row => row.Item.IsLive).Select(row => row.Scope)
            .Should().BeEquivalentTo(Enumerable.Range(0, 7).Select(i => $"game-{i}  ·  North"));
        dock.Activity.Last().Item.OperationId.Should().Be("done");
        var flyout = window.GetVisualDescendants().OfType<Button>().Single(b => b.Flyout?.IsOpen == true).Flyout!;
        var content = (StackPanel)((Flyout)flyout).Content!;
        // A hidden button has no visual presenter. Inspect the declared content, not its template.
        var gameLink = content.Children.OfType<Button>().Single(button => button.Content is Grid grid
            && grid.Children.OfType<TextBlock>().Any(text => text.Text == "Open game page"));
        gameLink.IsEffectivelyVisible.Should().BeFalse();
        dock.Selected = dock.Activity[0];
        await host.PumpAsync();
        gameLink.IsEffectivelyVisible.Should().BeFalse("the game is absent from the library");
        flyout.Hide();
        await host.PumpUntilAsync(() => dock.Activity.Count == 0);
        dock.LiveCount.Should().Be(7);
        var history = host.ViewModel.Operations;
        history.Search = " GAME-2 ";
        history.Results.Select(row => row.OperationId).Should().BeEquivalentTo("live-2", "done");
        history.Search = "south";
        history.Results.Single().OperationId.Should().Be("done");
        history.Search = "absent";
        history.NoMatches.Should().BeTrue();
        history.Search = "";
        history.Results.Should().HaveCount(tasks.Length);
    }

    [AvaloniaFact]
    public async Task Operation_dock_shows_progress_logs_cancel_and_terminal_state()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi();
        var summary = Summary("op-dock", "Dock operation");
        ConfigureOperation(api, feed, summary);
        var cancelCalls = 0;
        api.CancelOperation = (operationId, _) =>
        {
            operationId.Should().Be("op-dock");
            Interlocked.Increment(ref cancelCalls);
            return Task.FromResult(new CancelResult(true));
        };
        var host = await OpenOperationsAsync(api);
        try
        {
            await host.PumpUntilAsync(() =>
                host.ViewModel.OperationDock.Items.Any(item => item.OperationId == "op-dock"));
            var starting = host.ViewModel.OperationDock.Items.Single(item => item.OperationId == "op-dock");
            starting.Indeterminate.Should().BeTrue();
            starting.ShowPercent.Should().BeFalse();
            feed.Emit(new OperationProgressEvent(
                "op-dock", 1, WorkspaceTestData.At,
                new OperationProgress(
                    "op-dock", OperationStatus.Running, "download", "Downloading", 0.25, 1, 4, 25, 100)));
            feed.Emit(new OperationLogEvent(
                "op-dock", 2, WorkspaceTestData.At, "info", "first line"));
            feed.Emit(new OperationLogEvent(
                "op-dock", 3, WorkspaceTestData.At, "warn", "second line"));
            await host.PumpUntilAsync(() =>
            {
                var current = host.ViewModel.OperationDock.Items.SingleOrDefault(item => item.OperationId == "op-dock");
                return current is { Fraction: 0.25, Stage: "Downloading", Logs.Count: 2 };
            });
            var item = host.ViewModel.OperationDock.Items.Single(entry => entry.OperationId == "op-dock");
            item.FractionText.Should().Be("25%");
            item.Indeterminate.Should().BeFalse();
            item.ShowPercent.Should().BeTrue();
            item.StatusText.Should().Be("Running");
            item.Logs.Select(log => log.Message).Should().Equal("first line", "second line");
            item.CanCancel.Should().BeTrue();
            item.CancelCommand.CanExecute(null).Should().BeTrue();

            await ((AsyncRelayCommand)item.CancelCommand).ExecuteAsync();
            await host.PumpUntilAsync(() =>
            {
                var current = host.ViewModel.OperationDock.Items.SingleOrDefault(entry => entry.OperationId == "op-dock");
                return current is { CancelRequested: true, CanCancel: false };
            });
            cancelCalls.Should().Be(1);
            var canceling = host.ViewModel.OperationDock.Items.Single(entry => entry.OperationId == "op-dock");
            canceling.LastCancelText.Should().Be("Cancellation accepted");
            canceling.Finished.Should().BeFalse();
            canceling.IsLive.Should().BeTrue();

            feed.Emit(new OperationFinishedEvent(
                "op-dock", 4, WorkspaceTestData.At, OperationStatus.Canceled, "canceled", null, null, []));
            await host.PumpUntilAsync(() =>
            {
                var current = host.ViewModel.OperationDock.Items.SingleOrDefault(entry => entry.OperationId == "op-dock");
                return current is { Finished: true, IsLive: false, CanCancel: false };
            });
            var finished = host.ViewModel.OperationDock.Items.Single(entry => entry.OperationId == "op-dock");
            finished.StatusText.Should().Be("Canceled");
            finished.CanCancel.Should().BeFalse();
            host.ViewModel.Operations.Results.Single().StatusText.Should().Be("Canceled");
            host.Shell.Operations.PromptQueue.Count.Should().Be(0);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Disposing_shell_and_composition_never_cancels_live_host_operations()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi();
        var summary = Summary("op-live", "Live operation");
        ConfigureOperation(api, feed, summary);
        var cancelCalls = 0;
        api.CancelOperation = (_, _) =>
        {
            Interlocked.Increment(ref cancelCalls);
            return Task.FromResult(new CancelResult(true));
        };
        var host = await OpenOperationsAsync(api);
        var board = host.Composition.Board;
        await host.PumpUntilAsync(() =>
            host.ViewModel.OperationDock.Items.Any(item => item.OperationId == "op-live"));
        feed.Emit(new OperationProgressEvent(
            "op-live", 1, WorkspaceTestData.At,
            new OperationProgress("op-live", OperationStatus.Running, "stage", "Working", 0.5, 1, 2, 0, 0)));
        await host.PumpUntilAsync(() =>
            host.ViewModel.OperationDock.Items.Any(item => item.OperationId == "op-live" && item.Fraction == 0.5));
        await host.DisposeAsync();
        cancelCalls.Should().Be(0);
        board.GetSession("op-live").Should().BeNull("disposal releases local tracking without cancelling host work");
    }

    [AvaloniaFact]
    public async Task Prompt_not_found_on_secret_refusal_clears_secret_and_keeps_next_prompt_clean()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi();
        var summary = Summary("op-stale-secret", "Stale secret operation");
        ConfigureOperation(api, feed, summary);
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            new OperationSummary(id, "Stale secret operation", "account.login", OperationStatus.Running, 0, null, WorkspaceTestData.At, null, 1)
            {
                PendingPrompts = [],
            });
        var answerCalls = 0;
        api.AnswerPrompt = (operationId, answer, _) =>
        {
            Interlocked.Increment(ref answerCalls);
            if (answer.PromptId == "ps1")
            {
                throw new ApiException(new ApiError(
                    ApiErrorCodes.PromptNotFound,
                    "That prompt is no longer available."));
            }
            return Task.FromResult(new PromptAnswerResult(true));
        };
        var host = await OpenOperationsAsync(api);
        try
        {
            await host.PumpUntilAsync(() =>
                host.ViewModel.OperationDock.Items.Any(item => item.OperationId == "op-stale-secret"));
            feed.Emit(new OperationPromptEvent(
                "op-stale-secret", 1, WorkspaceTestData.At,
                new OperationPrompt("ps1", PromptKind.Secret, "Secret?")));
            feed.Emit(new OperationPromptEvent(
                "op-stale-secret", 2, WorkspaceTestData.At,
                new OperationPrompt("ps2", PromptKind.Text, "Next?")));
            await host.PumpUntilAsync(() =>
                host.Shell.PromptQueue.Count == 2
                && host.ViewModel.PromptDialog.IsOpen
                && host.ViewModel.PromptDialog.PromptId == "ps1");
            var dialog = host.ViewModel.PromptDialog;
            dialog.SecretInput = "secret-value";
            await dialog.SubmitAsync();
            await host.PumpUntilAsync(() =>
                host.ViewModel.ErrorBanner is not null
                && host.Shell.PromptQueue.Count == 1
                && dialog.PromptId == "ps2"
                && dialog.IsText);
            dialog.Error.Should().BeNull("the removed secret prompt must not attach its error to the next prompt");
            dialog.SecretInput.Should().BeEmpty();
            host.ViewModel.ErrorBanner!.Code.Should().Be(ApiErrorCodes.PromptNotFound);
            dialog.PromptText = "second";
            await dialog.SubmitAsync();
            await host.PumpUntilAsync(() => !dialog.IsOpen && !host.Shell.PromptQueue.HasPending);
            answerCalls.Should().Be(2);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }
}
