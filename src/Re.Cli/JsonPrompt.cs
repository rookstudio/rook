using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Abi;

namespace Re.Cli;

/// <summary>An <see cref="IPrompt"/> for a machine host. Requests are JSON lines on standard error;
/// answers are JSON lines on standard input. The daemon owns the other end of those pipes, so a
/// command never reads a terminal or silently takes a non-interactive fallback.</summary>
public sealed class JsonPrompt(TextReader answers, TextWriter requests) : IPrompt
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly TextReader _answers = answers ?? throw new ArgumentNullException(nameof(answers));
    private readonly TextWriter _requests = requests ?? throw new ArgumentNullException(nameof(requests));
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _nextId;

    /// <summary>The bridge can ask a person; the host supplies the transport.</summary>
    public bool IsInteractive => true;

    /// <inheritdoc />
    public async Task<bool> ConfirmAsync(
        string question,
        bool defaultValue = false,
        CancellationToken ct = default)
    {
        var id = NextId();
        await WriteAsync(new
        {
            type = "prompt",
            id,
            kind = "confirm",
            label = question,
            defaultConfirmed = defaultValue,
            requiresAnswer = true,
        }, ct).ConfigureAwait(false);
        var answer = await ReadAnswerAsync(id, ct).ConfigureAwait(false);
        return answer.Confirmed ?? defaultValue;
    }

    /// <inheritdoc />
    public async Task<string?> AskAsync(
        string label,
        string? defaultValue = null,
        CancellationToken ct = default)
    {
        var id = NextId();
        await WriteAsync(new
        {
            type = "prompt",
            id,
            kind = "ask",
            label,
            defaultText = defaultValue,
            requiresAnswer = true,
        }, ct).ConfigureAwait(false);
        var answer = await ReadAnswerAsync(id, ct).ConfigureAwait(false);
        return string.IsNullOrEmpty(answer.Text) ? defaultValue : answer.Text;
    }

    /// <inheritdoc />
    public async Task<string?> AskSecretAsync(
        string label,
        string? defaultValue = null,
        CancellationToken ct = default)
    {
        var id = NextId();
        await WriteAsync(new
        {
            type = "prompt",
            id,
            kind = "secret",
            label,
            defaultText = defaultValue,
            requiresAnswer = true,
        }, ct).ConfigureAwait(false);
        var answer = await ReadAnswerAsync(id, ct).ConfigureAwait(false);
        return string.IsNullOrEmpty(answer.Text) ? defaultValue : answer.Text;
    }

    /// <inheritdoc />
    public async Task<int?> SelectAsync(
        string label,
        IReadOnlyList<string> options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var id = NextId();
        await WriteAsync(new
        {
            type = "prompt",
            id,
            kind = "select",
            label,
            options,
            defaultIndex = options.Count == 0 ? -1 : 0,
            requiresAnswer = true,
        }, ct).ConfigureAwait(false);
        var answer = await ReadAnswerAsync(id, ct).ConfigureAwait(false);
        if (answer.HasSelection is not true
            || answer.SelectedIndex is not { } selected
            || selected < 0
            || selected >= options.Count)
        {
            return null;
        }
        return selected;
    }

    /// <inheritdoc />
    public async Task ShowAsync(
        string title,
        IReadOnlyList<string> lines,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lines);
        await WriteAsync(new
        {
            type = "prompt",
            id = NextId(),
            kind = "show",
            title,
            lines,
            requiresAnswer = false,
        }, ct).ConfigureAwait(false);
    }

    private string NextId() =>
        $"prompt-{Interlocked.Increment(ref _nextId).ToString(CultureInfo.InvariantCulture)}";

    private async Task WriteAsync(object frame, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var json = JsonSerializer.Serialize(frame, Json);
            await _requests.WriteLineAsync(json.AsMemory(), ct).ConfigureAwait(false);
            await _requests.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<Answer> ReadAnswerAsync(string id, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            while (true)
            {
                var line = await _answers.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                    throw new IOException(
                        "The graphical prompt channel closed before an answer was received.");
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                try
                {
                    using var document = JsonDocument.Parse(line);
                    var root = document.RootElement;
                    if (!root.TryGetProperty("type", out var type)
                        || type.GetString() != "promptAnswer"
                        || !root.TryGetProperty("id", out var answerId)
                        || answerId.GetString() != id)
                    {
                        continue;
                    }
                    return new Answer(
                        root.TryGetProperty("confirmed", out var confirmed)
                            && confirmed.ValueKind is JsonValueKind.True or JsonValueKind.False
                                ? confirmed.GetBoolean()
                                : null,
                        root.TryGetProperty("text", out var text)
                            && text.ValueKind == JsonValueKind.String
                                ? text.GetString()
                                : null,
                        root.TryGetProperty("hasSelection", out var hasSelection)
                            && hasSelection.ValueKind is JsonValueKind.True or JsonValueKind.False
                                ? hasSelection.GetBoolean()
                                : null,
                        root.TryGetProperty("selectedIndex", out var selectedIndex)
                            && selectedIndex.TryGetInt32(out var index)
                                ? index
                                : null);
                }
                catch (JsonException)
                {
                    // A stray log line is not an answer. Keep reading; the host is responsible
                    // for keeping its own stderr on stderr.
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed record Answer(
        bool? Confirmed,
        string? Text,
        bool? HasSelection,
        int? SelectedIndex);
}
