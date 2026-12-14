using System.Text.Json.Nodes;
using Re.Abi;
using Respect.CommandLine;

namespace Re.Cli;

/// <summary>An <see cref="IPrompt"/> in an isolated module worker. It sends each prompt intent to
/// the host over Respect's host-call channel; the host's real prompt decides how to ask.</summary>
internal sealed class WorkerPrompt(bool isInteractive) : IPrompt
{
    /// <summary>Whether the host prompt can ask a person; sent by the parent with the worker
    /// environment so <see cref="IExecutionContext.CanPrompt"/> is accurate before any call.</summary>
    public bool IsInteractive => isInteractive;

    /// <inheritdoc />
    public async Task<bool> ConfirmAsync(
        string question, bool defaultValue = false, CancellationToken ct = default)
    {
        var result = await ProcessHost.CallAsync(
            WorkerPromptProtocol.ConfirmMethod,
            new JsonObject
            {
                ["question"] = question,
                ["defaultValue"] = defaultValue,
            },
            ct).ConfigureAwait(false);
        return result is JsonValue value && value.TryGetValue<bool>(out var confirmed)
            ? confirmed
            : defaultValue;
    }

    /// <inheritdoc />
    public async Task<string?> AskAsync(
        string label, string? defaultValue = null, CancellationToken ct = default)
    {
        var payload = new JsonObject { ["label"] = label };
        if (defaultValue is not null)
            payload["defaultValue"] = defaultValue;
        var result = await ProcessHost.CallAsync(
            WorkerPromptProtocol.AskMethod, payload, ct).ConfigureAwait(false);
        return result is JsonValue value && value.TryGetValue<string>(out var answer)
            ? answer
            : defaultValue;
    }

    /// <inheritdoc />
    public async Task<string?> AskSecretAsync(
        string label, string? defaultValue = null, CancellationToken ct = default)
    {
        var payload = new JsonObject { ["label"] = label };
        if (defaultValue is not null)
            payload["defaultValue"] = defaultValue;
        var result = await ProcessHost.CallAsync(
            WorkerPromptProtocol.SecretMethod, payload, ct).ConfigureAwait(false);
        return result is JsonValue value && value.TryGetValue<string>(out var answer)
            ? answer
            : defaultValue;
    }

    /// <inheritdoc />
    public async Task<int?> SelectAsync(
        string label, IReadOnlyList<string> options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var payload = new JsonObject
        {
            ["label"] = label,
            ["options"] = ToArray(options),
        };
        var result = await ProcessHost.CallAsync(
            WorkerPromptProtocol.SelectMethod, payload, ct).ConfigureAwait(false);
        return result is JsonValue value && value.TryGetValue<int>(out var selected)
            ? selected
            : null;
    }

    /// <inheritdoc />
    public async Task ShowAsync(
        string title, IReadOnlyList<string> lines, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lines);
        await ProcessHost.CallAsync(
            WorkerPromptProtocol.ShowMethod,
            new JsonObject
            {
                ["title"] = title,
                ["lines"] = ToArray(lines),
            },
            ct).ConfigureAwait(false);
    }

    private static JsonArray ToArray(IReadOnlyList<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
            array.Add(value);
        return array;
    }
}

/// <summary>The small JSON contract between <see cref="WorkerPrompt"/> and the host prompt
/// implementation. Both ends live here so the method names and payload members cannot drift.</summary>
internal static class WorkerPromptProtocol
{
    internal const string InteractiveEnvironment = "RL_MODULE_WORKER_INTERACTIVE";

    internal const string ConfirmMethod = "prompt.confirm";
    internal const string AskMethod = "prompt.ask";
    internal const string SecretMethod = "prompt.secret";
    internal const string SelectMethod = "prompt.select";
    internal const string ShowMethod = "prompt.show";

    internal static bool IsInteractiveFromEnvironment()
        => string.Equals(
            Environment.GetEnvironmentVariable(InteractiveEnvironment),
            "1",
            StringComparison.Ordinal);

    internal static async ValueTask<JsonNode?> HandleAsync(
        IPrompt prompt, string method, JsonNode? payload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        var body = payload as JsonObject ?? new JsonObject();

        switch (method)
        {
            case ConfirmMethod:
            {
                var confirmed = await prompt.ConfirmAsync(
                    RequiredText(body, "question"),
                    Flag(body, "defaultValue") ?? false,
                    cancellationToken).ConfigureAwait(false);
                return JsonValue.Create(confirmed);
            }

            case AskMethod:
            {
                var answer = await prompt.AskAsync(
                    RequiredText(body, "label"),
                    Text(body, "defaultValue"),
                    cancellationToken).ConfigureAwait(false);
                return answer is null ? null : JsonValue.Create(answer);
            }

            case SecretMethod:
            {
                var answer = await prompt.AskSecretAsync(
                    RequiredText(body, "label"),
                    Text(body, "defaultValue"),
                    cancellationToken).ConfigureAwait(false);
                return answer is null ? null : JsonValue.Create(answer);
            }

            case SelectMethod:
            {
                var selected = await prompt.SelectAsync(
                    RequiredText(body, "label"),
                    TextArray(body, "options"),
                    cancellationToken).ConfigureAwait(false);
                return selected is { } index ? JsonValue.Create(index) : null;
            }

            case ShowMethod:
                await prompt.ShowAsync(
                    RequiredText(body, "title"),
                    TextArray(body, "lines"),
                    cancellationToken).ConfigureAwait(false);
                return null;

            default:
                throw new InvalidOperationException(
                    $"Unknown worker prompt call '{method}'.");
        }
    }

    private static string RequiredText(JsonObject body, string name)
        => Text(body, name) ?? throw new InvalidOperationException(
            $"Worker prompt call is missing '{name}'.");

    private static string? Text(JsonObject body, string name)
        => body[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool? Flag(JsonObject body, string name)
        => body[name] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;

    private static IReadOnlyList<string> TextArray(JsonObject body, string name)
    {
        if (body[name] is not JsonArray array)
            return [];
        var values = new List<string>(array.Count);
        foreach (var item in array)
        {
            if (item is JsonValue value && value.TryGetValue<string>(out var text))
                values.Add(text);
        }
        return values;
    }
}
