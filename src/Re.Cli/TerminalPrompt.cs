using System.Globalization;
using Re.Abi;
using Re.Cli.UiKit;
using Respect.CommandLine;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli;

/// <summary>Terminal-backed prompt surface using caller-provided streams.</summary>
public sealed class TerminalPrompt : IPrompt
{
    private readonly TextReader _reader;
    private readonly TextWriter _writer;
    private readonly IAnsiConsole _console;

    /// <summary>Creates a prompt over the supplied input and output streams.</summary>
    public TerminalPrompt(TextReader reader, TextWriter writer) : this(reader, writer, TerminalCapabilities.Plain) { }

    internal TerminalPrompt(TextReader reader, TextWriter writer, TerminalCapabilities terminal)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _console = PageChrome.ConsoleFor(writer, terminal.Width, terminal.SupportsColor);
    }

    internal static TerminalPrompt OnStandardError(bool noColor)
    {
        var terminal = TerminalCapabilities.Detect(Environment.GetEnvironmentVariable,
            Console.IsErrorRedirected, TerminalCapabilities.Detect().Width);
        return new(Console.In, Console.Error, terminal with { SupportsColor = !noColor && terminal.SupportsColor });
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
            await AskLineAsync(question, defaultValue ? " [Y/n]" : " [y/N]", ct);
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
                    await LineAsync(PageChrome.Ink("Enter yes or no.", Tone.Warning), ct);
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
        await AskLineAsync(label, suffix + ":", ct);
        var answer = await _reader.ReadLineAsync(ct);
        ct.ThrowIfCancellationRequested();
        return string.IsNullOrEmpty(answer) ? defaultValue : answer;
    }

    /// <inheritdoc />
    public async Task<string?> AskSecretAsync(
        string label, string? defaultValue = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var suffix = defaultValue is null ? string.Empty : " [stored]";
        await AskLineAsync(label, suffix + ":", ct);

        // Console.ReadKey is the only portable way to suppress echo. The supplied reader is used
        // when no terminal is attached, which is also the case where echo has no observer.
        if (!Console.IsInputRedirected && ReferenceEquals(_reader, Console.In))
        {
            var value = new System.Text.StringBuilder();
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter)
                {
                    await _writer.WriteLineAsync().ConfigureAwait(false);
                    await _writer.FlushAsync(ct).ConfigureAwait(false);
                    break;
                }
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (value.Length > 0)
                        value.Length--;
                    continue;
                }
                if (!char.IsControl(key.KeyChar))
                    value.Append(key.KeyChar);
            }
            return value.Length == 0 ? defaultValue : value.ToString();
        }

        var answer = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return string.IsNullOrEmpty(answer) ? defaultValue : answer;
    }

    /// <inheritdoc />
    public async Task<int?> SelectAsync(
        string label, IReadOnlyList<string> options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ct.ThrowIfCancellationRequested();
        await LineAsync(PageChrome.Heading(_console, label), ct);
        var digits = options.Count.ToString(CultureInfo.InvariantCulture).Length;
        for (var index = 0; index < options.Count; index++)
        {
            var number = (index + 1).ToString(CultureInfo.InvariantCulture).PadLeft(digits) + ".";
            var row = PageChrome.Columns(digits + 1, 1).AddRow(PageChrome.Ink(number, Tone.Accent, bold: true), new Text(options[index]));
            await LineAsync(PageChrome.Inset(row, PageChrome.Gutter(_console.Profile.Width)), ct);
        }

        if (options.Count == 0)
            return null;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            await AskLineAsync($"Choose 1–{options.Count}", " (Enter to skip)", ct);
            var answer = await _reader.ReadLineAsync(ct);
            ct.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(answer))
                return null;

            if (int.TryParse(answer, NumberStyles.None, CultureInfo.InvariantCulture, out var selected)
                && selected >= 1
                && selected <= options.Count)
                return selected - 1;

            await LineAsync(PageChrome.Ink($"Enter a number from 1 to {options.Count}.", Tone.Warning), ct);
        }
    }

    /// <inheritdoc />
    public async Task ShowAsync(
        string title, IReadOnlyList<string> lines, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ct.ThrowIfCancellationRequested();
        await LineAsync(PageChrome.Heading(_console, title), ct);
        foreach (var line in lines)
            await LineAsync(new Text(line), ct);
    }

    private async Task AskLineAsync(string label, string suffix, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var mark = PageChrome.HasInk(_console) && _console.Profile.Capabilities.Unicode ? "› " : "> ";
        var prompt = new Paragraph().Append(mark, new Style(Theme.Current.AccentColor))
            .Append(label, new Style(decoration: Decoration.Bold)).Append(suffix, new Style(Theme.Current.InfoColor));
        ResultLayout.Write(_console, prompt);
        // The cursor stays on this line. Unlike table padding, this space belongs to input.
        await _writer.WriteAsync(" ".AsMemory(), ct);
        await _writer.FlushAsync(ct);
    }

    private async Task LineAsync(IRenderable value, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ResultLayout.Write(_console, new Rows(value));
        await _writer.FlushAsync(ct);
    }
}
