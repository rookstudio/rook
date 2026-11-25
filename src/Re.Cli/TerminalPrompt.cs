using System.Globalization;
using Re.Abi;

namespace Re.Cli;

/// <summary>Terminal-backed prompt surface using caller-provided streams.</summary>
public sealed class TerminalPrompt : IPrompt
{
    private readonly TextReader _reader;
    private readonly TextWriter _writer;

    /// <summary>Creates a prompt over the supplied input and output streams.</summary>
    public TerminalPrompt(TextReader reader, TextWriter writer)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
    }

    /// <summary>A terminal can ask only when its stdin is a terminal; a piped or redirected run
    /// keeps the deterministic non-interactive path. A GUI does not use this type.</summary>
    public bool IsInteractive => !Console.IsInputRedirected;

    /// <inheritdoc />
    public async Task<bool> ConfirmAsync(
        string question, bool defaultValue = false, CancellationToken ct = default)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            await WriteAsync($"{question} {(defaultValue ? "[Y/n]" : "[y/N]")} ", ct);
            var answer = await _reader.ReadLineAsync(ct);
            ct.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(answer))
                return defaultValue;

            switch (answer.Trim().ToLowerInvariant())
            {
                case "y":
                case "yes":
                    return true;
                case "n":
                case "no":
                    return false;
                default:
                    await WriteLineAsync("Enter yes or no.", ct);
                    break;
            }
        }
    }

    /// <inheritdoc />
    public async Task<string?> AskAsync(
        string label, string? defaultValue = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var suffix = defaultValue is null ? string.Empty : $" [{defaultValue}]";
        await WriteAsync($"{label}{suffix}: ", ct);
        var answer = await _reader.ReadLineAsync(ct);
        ct.ThrowIfCancellationRequested();
        return string.IsNullOrEmpty(answer) ? defaultValue : answer;
    }

    /// <inheritdoc />
    public async Task<int?> SelectAsync(
        string label, IReadOnlyList<string> options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ct.ThrowIfCancellationRequested();
        await WriteLineAsync(label, ct);
        for (var index = 0; index < options.Count; index++)
            await WriteLineAsync($"{index + 1}. {options[index]}", ct);

        if (options.Count == 0)
            return null;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            await WriteAsync("Selection: ", ct);
            var answer = await _reader.ReadLineAsync(ct);
            ct.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(answer))
                return null;

            if (int.TryParse(answer, NumberStyles.None, CultureInfo.InvariantCulture, out var selected)
                && selected >= 1
                && selected <= options.Count)
                return selected - 1;

            await WriteLineAsync($"Enter a number from 1 to {options.Count}.", ct);
        }
    }

    /// <inheritdoc />
    public async Task ShowAsync(
        string title, IReadOnlyList<string> lines, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ct.ThrowIfCancellationRequested();
        await WriteLineAsync(title, ct);
        foreach (var line in lines)
            await WriteLineAsync(line, ct);
    }

    private async Task WriteAsync(string value, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await _writer.WriteAsync(value.AsMemory(), ct);
        await _writer.FlushAsync(ct);
    }

    private async Task WriteLineAsync(string value, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await _writer.WriteLineAsync(value.AsMemory(), ct);
        await _writer.FlushAsync(ct);
    }
}
